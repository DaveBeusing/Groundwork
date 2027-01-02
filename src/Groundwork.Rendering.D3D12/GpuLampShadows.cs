using System.Numerics;
using TerraFX.Interop.DirectX;
using static Groundwork.Rendering.D3D12.GpuNative;
using static TerraFX.Interop.Windows.Windows;

namespace Groundwork.Rendering.D3D12;

/// <summary>Depth maps of the lamps that cast a shadow: one atlas with a row for each lamp and a square for each face of the
/// cube around it. A row is drawn again only when its lamp, the terrain or the props changed.</summary>
internal sealed unsafe partial class GpuDevice
{
    internal const int LampShadowWidth = RenderLampShadow.FaceCount * RenderLampShadow.Edge;
    internal const int LampShadowHeight = RenderLampShadow.Lamps * RenderLampShadow.Edge;
    private ID3D12Resource* _lampShadowAtlas;
    private ID3D12DescriptorHeap* _lampShadowDsv;
    private ID3D12RootSignature* _lampShadowRoot;
    private ID3D12PipelineState* _lampShadowPipeline;
    private ID3D12PipelineState* _lampPropShadowPipeline;
    private ID3D12PipelineState* _lampPropShadowFadePipeline;
    private ID3D12PipelineState* _lampPropShadowMaskPipeline;
    private ID3D12PipelineState* _lampPropShadowLeafPipeline;
    private ID3D12Resource* _lampShadowReferences;
    private byte* _lampShadowMapped;
    private bool _lampShadowsUnavailable, _lampPropShadowsUnavailable;
    // What each row of the atlas holds, and what this recording put there.
    private readonly LampShadowKey?[] _lampShadowKeys = new LampShadowKey?[RenderLampShadow.Lamps];
    private readonly LampShadowKey?[] _recordedLampShadowKeys = new LampShadowKey?[RenderLampShadow.Lamps];
    // Props appear and fade with the distance to the eye, which is no part of the keys.
    private readonly LampShadowEye[] _lampShadowEyes = new LampShadowEye[RenderLampShadow.Lamps];
    private readonly LampShadowEye[] _recordedLampShadowEyes = new LampShadowEye[RenderLampShadow.Lamps];
    private uint _lampShadowDraws;
    private D3D12PropCells? _lampShadowProps;

    /// <summary>Rows of the atlas that were drawn since the device exists.</summary>
    internal ulong RecordedLampShadows { get; private set; }

    private readonly record struct LampShadowKey(RenderLampShadow Shadow, MeshGeometry Mesh, PropShadowState Props);

    /// <param name="Dropped">Whether more props qualified than fit.</param>
    /// <param name="Slack">How far the eye can move from there with the same map. Found when the eye first moves, so a lamp that
    /// moves in every frame never pays for it.</param>
    private readonly record struct LampShadowEye(PropPoint Eye, bool Dropped, double? Slack = null);

    /// <summary>Sorts the lamps of the frame and finds the rows to draw. The material bindings of this frame must be selected before.</summary>
    private ShadowPassKind SelectLampShadows(RenderScene? submitted)
    {
        _lampShadowDraws = 0;
        _lampShadowProps = null;
        if (submitted is not { Lamps.IsDefaultOrEmpty: false } scene || !PrepareLamps())
            return ShadowPassKind.Disabled;
        var mesh = ActiveMeshGeometry;
        BuildLamps(scene, shadows: mesh is not null && AnyLampCastsShadow(scene) && PrepareLampShadows());
        if (!_lampGrid!.HasShadows)
            return ShadowPassKind.Disabled;
        var props = scene.PropOrigin.HasValue ? ReadPropShadowState(scene, ShowsPropSurfaces(scene)) : default;
        if (props.Stream is { } stream && !PrepareLampPropShadows(stream))
            props = default;
        for (var row = 0; row < RenderLampShadow.Lamps; row++)
            if (_lampGrid.Shadow(row) is { } shadow &&
                (props.Stream is not null && IsFading(props, shadow, scene.PropOrigin.GetValueOrDefault(), scene.PropEye) ||
                _lampShadowKeys[row] != new LampShadowKey(shadow, mesh!, props) ||
                props.Stream is not null && EyeLeftLampShadow(props, shadow, row, scene)))
                _lampShadowDraws |= 1u << row;
        if (_lampShadowDraws == 0)
            return ShadowPassKind.Cached;
        _lampShadowProps = props.Stream;
        return ShadowPassKind.Draw;
    }

    private static bool AnyLampCastsShadow(in RenderScene scene)
    {
        foreach (ref readonly var lamp in scene.Lamps.AsSpan())
            if (lamp.CastsShadow)
                return true;
        return false;
    }

    private bool IsFading(in PropShadowState state, in RenderLampShadow shadow, PropPoint origin, PropPoint eye)
    {
        if (state.FadingCasters.IsEmpty || !_propFadeRunning)
            return false;
        lock (state.Stream!.Gate)
            return state.Stream.Admission.HasFadingShadowCaster(eye, origin, ColumnOf(shadow), state.FadingCasters, _propFadeProgress);
    }

    // The caller found the same key as at the recording, so the cells are the same too.
    private bool EyeLeftLampShadow(in PropShadowState state, in RenderLampShadow shadow, int row, in RenderScene scene)
    {
        const double step = 0.25;
        ref var eye = ref _lampShadowEyes[row];
        if (eye.Eye == scene.PropEye)
            return false;
        if (eye.Slack is null)
        {
            var stream = state.Stream!;
            lock (stream.Gate)
                eye = eye with
                {
                    Slack = eye.Dropped ? step : stream.Admission.ShadowEyeSlack(eye.Eye, scene.PropOrigin.GetValueOrDefault(), ColumnOf(shadow),
                        state.Casters, state.FadingCasters, stream.Fade.DistanceFraction, step),
                };
        }
        var moved = scene.PropEye.RelativeTo(eye.Eye);
        return moved.LengthSquared >= eye.Slack * eye.Slack;
    }

    // All props beside, above and below the lamp. The faces clip them.
    private static PropShadowColumn ColumnOf(in RenderLampShadow shadow) =>
        new(Vector3.UnitX, Vector3.UnitZ, shadow.Position.X, shadow.Position.Z, shadow.Range);

    private bool PrepareLampShadows()
    {
        if (_lampShadowsUnavailable) return false;
        if (_lampShadowPipeline != null) return true;
        try
        {
            EnsureFrameSrv();
            _lampShadowRoot = CreateFrameRoot(16);
            var heap = new D3D12_DESCRIPTOR_HEAP_DESC { Type = D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_DSV, NumDescriptors = 1 };
            ID3D12DescriptorHeap* dsv = null;
            Check(_device->CreateDescriptorHeap(&heap, __uuidof<ID3D12DescriptorHeap>(), (void**)&dsv), "Create lamp shadow descriptor heap");
            _lampShadowDsv = dsv;
            var clear = new D3D12_CLEAR_VALUE { Format = DXGI_FORMAT.DXGI_FORMAT_D32_FLOAT };
            clear.DepthStencil.Depth = 1;
            _lampShadowAtlas = CreateResource(_device, D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_DEFAULT,
                Texture(LampShadowWidth, LampShadowHeight, DXGI_FORMAT.DXGI_FORMAT_R32_TYPELESS,
                    D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_ALLOW_DEPTH_STENCIL),
                D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE, &clear);
            ObserveResource(_lampShadowAtlas, D3D12ResourceOwner.Shadow);
            var view = new D3D12_DEPTH_STENCIL_VIEW_DESC
            {
                Format = DXGI_FORMAT.DXGI_FORMAT_D32_FLOAT, ViewDimension = D3D12_DSV_DIMENSION.D3D12_DSV_DIMENSION_TEXTURE2D,
            };
            _device->CreateDepthStencilView(_lampShadowAtlas, &view, dsv->GetCPUDescriptorHandleForHeapStart());
            _lampShadowPipeline = CreateFramePipeline(_lampShadowRoot, sky: false, depthOnly: true);
            return true;
        }
        catch (GpuNativeException) when (!IsRemoved)
        {
            // The lamps keep their light, and later frames do not try again.
            _lampShadowsUnavailable = true;
            ReleaseLampShadows();
            return false;
        }
    }

    // Unlike the maps of the sun, these cut off what lies before their first depth.
    private bool PrepareLampPropShadows(D3D12PropCells stream)
    {
        if (_lampPropShadowsUnavailable) return false;
        if (_lampShadowMapped != null) return true;
        try
        {
            _lampPropShadowPipeline = CreatePropShadowPipeline("PropShadow.vs.dxil", null, clipsDepth: true);
            if (_propFadeSpans.Length != 0)
                _lampPropShadowFadePipeline = CreatePropShadowPipeline("PropShadow.vs.dxil", "PropShadowFade.ps.dxil", clipsDepth: true);
            if (stream.HasMaskedShadowCasters)
                _lampPropShadowMaskPipeline = CreatePropShadowPipeline("PropShadowMask.vs.dxil", "PropShadowMask.ps.dxil", clipsDepth: true);
            if (_propShadowLeafPipeline != null)
                _lampPropShadowLeafPipeline = CreatePropShadowPipeline("PropShadowLeaves.vs.dxil", "PropShadowLeaves.ps.dxil", clipsDepth: true);
            _lampShadowReferences = CreateResource(_device, D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_UPLOAD,
                Buffer((ulong)(_frames.Length * RenderLampShadow.Lamps * PropShadowReferenceBytes)), D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_GENERIC_READ);
            ObserveResource(_lampShadowReferences, D3D12ResourceOwner.Shadow);
            _lampShadowMapped = MapProp(_lampShadowReferences);
            return true;
        }
        catch (GpuNativeException) when (!IsRemoved)
        {
            _lampPropShadowsUnavailable = true;
            ReleaseLampPropShadows();
            return false;
        }
    }

    private void RecordLampShadows(ID3D12GraphicsCommandList* commands, in RenderScene scene)
    {
        Array.Clear(_recordedLampShadowKeys);
        ObserveUse(_lampShadowAtlas);
        RecordTransition(commands, _lampShadowAtlas, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE,
            D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_DEPTH_WRITE);
        var handle = _lampShadowDsv->GetCPUDescriptorHandleForHeapStart();
        commands->OMSetRenderTargets(0, null, false, &handle);
        commands->IASetPrimitiveTopology(D3D_PRIMITIVE_TOPOLOGY.D3D_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
        var mesh = ActiveMeshGeometry!;
        for (var row = 0; row < RenderLampShadow.Lamps; row++)
        {
            if ((_lampShadowDraws >> row & 1) == 0)
                continue;
            var shadow = _lampGrid!.Shadow(row)!.Value;
            var bounds = new TerraFX.Interop.Windows.RECT
            {
                top = row * RenderLampShadow.Edge, right = LampShadowWidth, bottom = (row + 1) * RenderLampShadow.Edge,
            };
            commands->ClearDepthStencilView(handle, D3D12_CLEAR_FLAGS.D3D12_CLEAR_FLAG_DEPTH, 1, 0, 1, &bounds);
            commands->SetPipelineState(_lampShadowPipeline);
            commands->SetGraphicsRootSignature(_lampShadowRoot);
            for (var face = 0; face < RenderLampShadow.FaceCount; face++)
            {
                if ((shadow.Faces >> face & 1) == 0)
                    continue;
                SetLampShadowFace(commands, row, face);
                var transform = shadow.Matrix(face);
                commands->SetGraphicsRoot32BitConstants(0, 16, &transform, 0);
                mesh.DrawLampShadow(commands, shadow, face);
            }
            _recordedLampShadowKeys[row] = new(shadow, mesh, RecordLampPropShadows(commands, scene, shadow, row));
        }
        ObserveUse(mesh.Resource);
        RecordTransition(commands, _lampShadowAtlas, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_DEPTH_WRITE,
            D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE);
    }

    private static void SetLampShadowFace(ID3D12GraphicsCommandList* commands, int row, int face)
    {
        const int edge = RenderLampShadow.Edge;
        var viewport = new D3D12_VIEWPORT { TopLeftX = face * edge, TopLeftY = row * edge, Width = edge, Height = edge, MaxDepth = 1 };
        var scissor = new TerraFX.Interop.Windows.RECT { left = face * edge, top = row * edge, right = (face + 1) * edge, bottom = (row + 1) * edge };
        commands->RSSetViewports(1, &viewport);
        commands->RSSetScissorRects(1, &scissor);
    }

    // The caller holds the stream gate until the props of this frame are recorded, as for the maps of the sun.
    private PropShadowState RecordLampPropShadows(ID3D12GraphicsCommandList* commands, in RenderScene scene, in RenderLampShadow shadow, int row)
    {
        if (_lampShadowProps is not { } stream)
            return default;
        lock (stream.Gate)
        {
            var state = ReadPropShadowState(scene, ShowsPropSurfaces(scene));
            if (!ReferenceEquals(state.Stream, stream))
                return default;
            _propFrameStream = stream;
            _propFrameVersion = stream.ViewVersion;
            var selection = _propShadowSelection!;
            var origin = scene.PropOrigin.GetValueOrDefault();
            var fading = IsFading(state, shadow, origin, scene.PropEye);
            stream.Admission.SelectShadowCasters(scene.PropEye, origin, ColumnOf(shadow), state.Casters, state.FadingCasters,
                _propResidentPayloads, _propFadeProgress, stream.Fade.DistanceFraction, selection, state.BlendedCasters);
            _recordedLampShadowEyes[row] = new(scene.PropEye, selection.Dropped);
            if (selection.Count != 0)
            {
                var offset = (_nextFrame * RenderLampShadow.Lamps + row) * PropShadowReferenceBytes;
                selection.Write(new Span<PropFrameReference>(_lampShadowMapped + offset, selection.Count));
                ObserveUse(_propData);
                ObserveUse(_propGeometry);
                ObserveUse(_lampShadowReferences);
                for (var face = 0; face < RenderLampShadow.FaceCount; face++)
                {
                    if ((shadow.Faces >> face & 1) == 0)
                        continue;
                    SetLampShadowFace(commands, row, face);
                    DrawPropShadows(commands, stream, state, shadow.Matrix(face), _lampShadowReferences->GetGPUVirtualAddress() + (ulong)offset,
                        _lampPropShadowPipeline, _lampPropShadowFadePipeline, _lampPropShadowMaskPipeline, _lampPropShadowLeafPipeline);
                }
            }
            return state with { Fading = fading };
        }
    }

    /// <summary>A recording that loses its props draws the terrain alone. The next frame then draws these rows again.</summary>
    private void AbortLampPropShadows() => _lampShadowProps = null;

    private void PublishLampShadows()
    {
        for (var row = 0; row < RenderLampShadow.Lamps; row++)
            if ((_lampShadowDraws >> row & 1) != 0)
            {
                _lampShadowKeys[row] = _recordedLampShadowKeys[row];
                _lampShadowEyes[row] = _recordedLampShadowEyes[row];
                RecordedLampShadows++;
            }
        _lampShadowDraws = 0;
    }

    private void ForgetLampShadows(MeshGeometry mesh)
    {
        foreach (ref var key in _lampShadowKeys.AsSpan())
            if (ReferenceEquals(key?.Mesh, mesh)) key = null;
        foreach (ref var key in _recordedLampShadowKeys.AsSpan())
            if (ReferenceEquals(key?.Mesh, mesh)) key = null;
    }

    // An empty view reads as zero, and the table of the lamps then names no row.
    private void WriteLampShadowDescriptor(bool draws, D3D12_CPU_DESCRIPTOR_HANDLE destination)
    {
        var view = new D3D12_SHADER_RESOURCE_VIEW_DESC
        {
            Format = DXGI_FORMAT.DXGI_FORMAT_R32_FLOAT, ViewDimension = D3D12_SRV_DIMENSION.D3D12_SRV_DIMENSION_TEXTURE2D,
            Shader4ComponentMapping = 5768, // Identity component mapping.
        };
        view.Texture2D.MipLevels = 1;
        _device->CreateShaderResourceView(draws ? _lampShadowAtlas : null, &view, destination);
        if (draws) ObserveUse(_lampShadowAtlas);
    }

    private void ReleaseLampPropShadows()
    {
        if (_lampShadowMapped != null) _lampShadowReferences->Unmap(0, null);
        ReleaseObservedResource(_lampShadowReferences);
        Release(_lampPropShadowLeafPipeline);
        Release(_lampPropShadowMaskPipeline);
        Release(_lampPropShadowFadePipeline);
        Release(_lampPropShadowPipeline);
        _lampShadowReferences = null;
        _lampShadowMapped = null;
        _lampPropShadowLeafPipeline = _lampPropShadowMaskPipeline = _lampPropShadowFadePipeline = _lampPropShadowPipeline = null;
    }

    private void ReleaseLampShadows()
    {
        ReleaseLampPropShadows();
        ReleaseObservedResource(_lampShadowAtlas);
        Release(_lampShadowPipeline);
        Release(_lampShadowRoot);
        Release(_lampShadowDsv);
        _lampShadowAtlas = null;
        _lampShadowPipeline = null;
        _lampShadowRoot = null;
        _lampShadowDsv = null;
        Array.Clear(_lampShadowKeys);
        Array.Clear(_recordedLampShadowKeys);
    }
}
