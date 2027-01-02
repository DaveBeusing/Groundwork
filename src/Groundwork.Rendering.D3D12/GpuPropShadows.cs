using System.Numerics;
using System.Runtime.InteropServices;
using TerraFX.Interop.DirectX;
using static Groundwork.Rendering.D3D12.GpuNative;
using static TerraFX.Interop.Windows.Windows;

namespace Groundwork.Rendering.D3D12;

// Opt-in shadows of opaque props on the terrain (#113). They are added to the finished terrain depth of a cascade.
// The projection, its depth range and every terrain draw stay as they are without props. A frame that never asks
// for prop shadows creates none of these objects.
internal sealed unsafe partial class GpuDevice
{
    private const uint PropShadowConstantCount = 20;
    private const int PropShadowReferenceBytes = PropShadowSelection.Capacity * 16;
    private ID3D12RootSignature* _propShadowRoot;
    private ID3D12PipelineState* _propShadowPipeline;
    private ID3D12PipelineState* _propShadowFadePipeline;
    private ID3D12PipelineState* _propShadowMaskPipeline;
    private ID3D12PipelineState* _propShadowLeafPipeline;
    private ID3D12PipelineState* _propWindShadowLeafPipeline;
    private ID3D12Resource* _propShadowReferences;
    private byte* _propShadowMapped;
    private PropShadowSelection? _propShadowSelection;
    private bool _propShadowUnavailable;
    private PropShadowState _nearShadowProps, _farShadowProps;
    private PropShadowState _recordedNearShadowProps, _recordedFarShadowProps;
    private int _propShadowDraws, _propShadowInstances;
    /// <summary>Triangles of the prop draws in the shadow maps of the last frame.</summary>
    internal long PropShadowTriangles { get; private set; }

    // Everything besides the terrain key that decides the prop depth of a cascade.
    private readonly record struct PropShadowState(D3D12PropCells? Stream, ulong ViewVersion, ulong ResidentRevision,
        PropModelSet Casters, PropModelSet FadingCasters, PropModelSet BlendedCasters, PropPoint BlendEye, GpuPropMaterialSet? Materials, bool Fading,
        PropWindState Wind, bool CutsLeaves);

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct PropShadowConstants(Matrix4x4 LightViewProjection, float AlphaCutoff, float Complements, Vector2 Padding);

    // Material bindings of this frame must be selected before. A cascade that is cached for the terrain is drawn
    // again when its props changed.
    private ShadowWork SelectPropShadows(in ShadowWork work, in RenderScene scene)
    {
        _propShadowDraws = _propShadowInstances = 0;
        PropShadowTriangles = 0;
        var state = scene.PropShadows && work.Constants.Enabled
            ? ReadPropShadowState(scene, ShowsPropSurfaces(scene)) : default;
        if (state.Stream is null && _nearShadowProps.Stream is null && _farShadowProps.Stream is null)
            return work;
        return work with
        {
            Props = state.Stream,
            PropOrigin = scene.PropOrigin.GetValueOrDefault(),
            PropEye = scene.PropEye,
            CutsLeaves = state.CutsLeaves,
            NearKind = Kind(work.NearKind, WithMotion(state, work.Near, scene), _nearShadowProps),
            FarKind = Kind(work.FarKind, WithMotion(state, work.Far, scene), _farShadowProps),
        };

        // A fade changes the depth in every frame, and the last faded depth is not the settled one.
        static ShadowPassKind Kind(ShadowPassKind kind, in PropShadowState current, in PropShadowState cached) =>
            kind == ShadowPassKind.Cached && (current.Fading || current != cached) ? ShadowPassKind.Draw : kind;
    }

    // Only a running fade or a plant that the wind moves inside the light of this map changes its depth.
    private PropShadowState WithMotion(in PropShadowState state, in ShadowMapKey map, in RenderScene scene)
    {
        if (state.Stream is not { } stream || !map.Cascade.Valid)
            return state;
        var fading = _propFadeRunning ? state.FadingCasters : default;
        var swaying = _propWindFrame.Moving ? state.Casters & stream.WindModels : default;
        if (fading.IsEmpty && swaying.IsEmpty)
            return state;
        var origin = scene.PropOrigin.GetValueOrDefault();
        var column = PropShadowColumnOf(map);
        lock (stream.Gate)
            return state with
            {
                Fading = !fading.IsEmpty && stream.Admission.HasFadingShadowCaster(scene.PropEye, origin, column, fading, _propFadeProgress),
                Wind = !swaying.IsEmpty && stream.Admission.HasSwayingShadowCaster(scene.PropEye, origin, column, swaying) ? _propWindFrame : default,
            };
    }

    private static PropShadowColumn PropShadowColumnOf(in ShadowMapKey map) =>
        new(map.Basis.X, map.Basis.Y, map.Cascade.Area.X, map.Cascade.Area.Y, 1.0 / map.Cascade.Area.Z);

    private PropShadowState ReadPropShadowState(in RenderScene scene, bool cutsLeaves)
    {
        if (_volumeOpticalAdmission.OmitsProps || _propUnavailable || _propMeshes is null ||
            _propMeshCursor != _propMeshes.Length || PropStream is not { ShadowCasters.IsEmpty: false } stream ||
            PropTerrain is not { } terrain || scene.PropOrigin is not { IsValid: true } || !scene.PropEye.IsValid)
            return default;
        lock (stream.Gate)
        {
            if (!CanDrawProps(stream, terrain) || !TryPreparePropShadows(stream))
                return default;
            PropModelSet casters = default, fading = default;
            for (var asset = 0; asset < stream.Assets.Length; asset++)
                if (stream.ShadowCasters.Contains(asset) && CanDrawPropShadow(stream.Assets[asset]))
                {
                    casters = casters.With(asset);
                    if (_propFadeShown && FadesWhenDrawn(stream.Assets[asset])) fading = fading.With(asset);
                }
            // The shares of blended meshes change with the eye, also where the map itself stays in place.
            var blended = casters & stream.Admission.BlendedModels;
            var eye = blended.IsEmpty ? default : new PropPoint(Math.Round(scene.PropEye.X * 4) / 4,
                Math.Round(scene.PropEye.Y * 4) / 4, Math.Round(scene.PropEye.Z * 4) / 4);
            return casters.IsEmpty ? default : new(stream, stream.ViewVersion, stream.Admission.ResidentColorRevision, casters, fading, blended, eye,
                stream.HasMaskedShadowCasters ? _frameTerrainMaterials?.PropMaterials : null, Fading: false, Wind: default,
                CutsLeaves: cutsLeaves && _propShadowLeafPipeline != null && !_propSurfacesUnavailable);
        }
    }

    // A group without its exact alpha mask is not drawn, so it has no shadow either.
    private bool CanDrawPropShadow(in D3D12PropAsset asset) =>
        PropMaterialBindingMatches(asset.Model.Material, asset.AlphaMaskRequired) &&
        (!asset.AlphaMaskRequired || _propShadowMaskPipeline != null && !_propMaterialUnavailable);

    // Without the fade pipeline of its material a prop appears at once, and so does its shadow.
    private bool FadesWhenDrawn(in D3D12PropAsset asset) =>
        asset.NearAttributes is null || FramePropMaterialAddress == 0 || _propMaterialUnavailable || _propMaterialFadePipeline != null;

    private bool TryPreparePropShadows(D3D12PropCells stream)
    {
        if (_propShadowUnavailable)
            return false;
        if (_propShadowSelection is not null)
            return true;
        try
        {
            EnsureFrameSrv();
            PreparePropShadowPipelines(stream);
            _propShadowReferences = CreateResource(_device, D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_UPLOAD,
                Buffer((ulong)(_frames.Length * 2 * PropShadowReferenceBytes)), D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_GENERIC_READ);
            ObserveResource(_propShadowReferences, D3D12ResourceOwner.Shadow);
            _propShadowMapped = MapProp(_propShadowReferences);
            _propShadowSelection = new(stream.Assets.Length);
            return true;
        }
        catch (GpuNativeException) when (!IsRemoved)
        {
            // The terrain keeps its shadows, and later frames do not try again.
            ReleasePropShadows();
            _propShadowUnavailable = true;
            return false;
        }
    }

    // A failure leaves what exists to the caller.
    private void PreparePropShadowPipelines(D3D12PropCells stream)
    {
        // The root follows the mip tail option and the wind. Session pipelines have the default one.
        var wind = !stream.WindModels.IsEmpty;
        var session = PropMipTailPreview || wind ? null : _session;
        if (!TryAcquirePipeline(session, _device, D3D12DeviceSession.AtlasPipelineSet.PropShadow,
            ref _propShadowRoot, ref _propShadowPipeline))
        {
            _propShadowRoot = CreatePropShadowRoot(wind);
            _propShadowPipeline = CreatePropShadowPipeline("PropShadow.vs.dxil", null);
            session?.RetainAtlasPipelines(_device, D3D12DeviceSession.AtlasPipelineSet.PropShadow,
                [(nint)_propShadowRoot, (nint)_propShadowPipeline]);
        }
        if (_propFadeSpans.Length != 0)
            _propShadowFadePipeline = Share(D3D12DeviceSession.AtlasPipelineSet.PropShadowFade, "PropShadow.vs.dxil", "PropShadowFade.ps.dxil");
        if (wind)
        {
            _propWindShadowPipeline = CreatePropShadowPipeline("PropShadowWind.vs.dxil", null);
            if (_propFadeSpans.Length != 0)
                _propWindShadowFadePipeline = CreatePropShadowPipeline("PropShadowWind.vs.dxil", "PropShadowFade.ps.dxil");
        }
        if (stream.HasMaskedShadowCasters)
            _propShadowMaskPipeline = Share(D3D12DeviceSession.AtlasPipelineSet.PropShadowMask, "PropShadowMask.vs.dxil", "PropShadowMask.ps.dxil");
        if (stream.HasLeafAssets && _groundCutouts != 0)
        {
            _propShadowLeafPipeline = Share(D3D12DeviceSession.AtlasPipelineSet.PropShadowLeaves, "PropShadowLeaves.vs.dxil", "PropShadowLeaves.ps.dxil");
            if (wind)
                _propWindShadowLeafPipeline = CreatePropShadowPipeline("PropShadowLeavesWind.vs.dxil", "PropShadowLeaves.ps.dxil");
            var handle = _shadowSrv->GetCPUDescriptorHandleForHeapStart();
            handle.ptr += LeafShadowDescriptor * _device->GetDescriptorHandleIncrementSize(D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV);
            WriteGroundLayers(handle);
        }

        ID3D12PipelineState* Share(D3D12DeviceSession.AtlasPipelineSet set, string vertexName, string pixelName)
        {
            var pipeline = AcquirePipeline(session, _device, set);
            if (pipeline != null)
                return pipeline;
            pipeline = CreatePropShadowPipeline(vertexName, pixelName);
            session?.RetainAtlasPipelines(_device, set, [(nint)pipeline]);
            return pipeline;
        }
    }

    // The caller holds the stream gate from here until the props of this frame are recorded, so an evicted cell
    // cannot give its payload to a new one in between.
    private void RecordPropShadowCascade(ID3D12GraphicsCommandList* commands, in ShadowWork work, uint index, in Matrix4x4 transform)
    {
        ref var recorded = ref index == 0 ? ref _recordedNearShadowProps : ref _recordedFarShadowProps;
        recorded = default;
        if (work.Props is not { } stream)
            return;
        lock (stream.Gate)
        {
            var state = ReadPropShadowState(new RenderScene { PropOrigin = work.PropOrigin, PropEye = work.PropEye }, work.CutsLeaves);
            if (!ReferenceEquals(state.Stream, stream))
                return;
            var map = index == 0 ? work.Near : work.Far;
            recorded = WithMotion(state, map, new RenderScene { PropOrigin = work.PropOrigin, PropEye = work.PropEye });
            // The submission must refuse this recording when the cut changes, even if no prop is drawn.
            _propFrameStream = stream;
            _propFrameVersion = stream.ViewVersion;

            var selection = _propShadowSelection!;
            stream.Admission.SelectShadowCasters(work.PropEye, work.PropOrigin, PropShadowColumnOf(map), state.Casters,
                state.FadingCasters, _propResidentPayloads, _propFadeProgress, stream.Fade.DistanceFraction, selection, state.BlendedCasters);
            if (selection.Count == 0)
                return;
            var offset = (_nextFrame * 2 + (int)index) * PropShadowReferenceBytes;
            selection.Write(new Span<PropFrameReference>(_propShadowMapped + offset, selection.Count));

            ObserveUse(_propData);
            ObserveUse(_propGeometry);
            ObserveUse(_propShadowReferences);
            DrawPropShadows(commands, stream, state, transform, _propShadowReferences->GetGPUVirtualAddress() + (ulong)offset,
                _propShadowPipeline, _propShadowFadePipeline, _propShadowMaskPipeline, index == 0 ? _propShadowLeafPipeline : null, // A texel of the far map is wider than most leaves.
                _propWindShadowPipeline, _propWindShadowFadePipeline, _propWindShadowLeafPipeline);
            _propShadowInstances += selection.Count;
        }
    }

    // Draws what the selection wrote, for one light. Without the last three pipelines all plants stand still, and without the one for
    // leaves these keep their whole triangles.
    private void DrawPropShadows(ID3D12GraphicsCommandList* commands, D3D12PropCells stream, in PropShadowState state, in Matrix4x4 transform,
        ulong references, ID3D12PipelineState* whole, ID3D12PipelineState* fading, ID3D12PipelineState* masked,
        ID3D12PipelineState* cut, ID3D12PipelineState* swaying = null, ID3D12PipelineState* swayingFading = null, ID3D12PipelineState* swayingCut = null)
    {
        commands->SetGraphicsRootSignature(_propShadowRoot);
        var constants = new PropShadowConstants(transform, 0, 0, default);
        commands->SetGraphicsRoot32BitConstants(0, PropShadowConstantCount, &constants, 0);
        commands->SetGraphicsRootShaderResourceView(1, _propData->GetGPUVirtualAddress());
        ID3D12PipelineState* bound = null;
        var selection = _propShadowSelection!;
        var counts = selection.Counts;
        for (var group = 0; group < counts.Length; group++)
        {
            if (counts[group] == 0)
                continue;
            ref readonly var asset = ref stream.Assets[group / 2];
            var moving = swaying != null && (group & 1) == 0 && MovesInWind(group / 2);
            var leaves = cut != null && state.CutsLeaves && HasLeafTexture(asset);
            var pipeline = moving ? leaves ? swayingCut : selection.Fading[group] ? swayingFading : swaying :
                asset.AlphaMaskRequired ? masked : leaves ? cut : selection.Fading[group] ? fading : whole;
            if (pipeline != bound)
            {
                commands->SetPipelineState(pipeline);
                bound = pipeline;
            }
            // The far mesh of a blended model takes the other end of the pattern, so both meshes fill the map together.
            var complements = BitConverter.SingleToUInt32Bits((group & 1) != 0 && state.BlendedCasters.Contains(group / 2) ? 1f : 0f);
            commands->SetGraphicsRoot32BitConstant(0, complements, 17);
            if (asset.AlphaMaskRequired)
                BindPropShadowMask(commands, asset.Model.Material, group);
            if (moving)
                BindPropWindInputs(commands, group / 2, rootParameter: 4);
            if (leaves)
                BindPropShadowLeaves(commands, group);
            var vertices = _propMeshes![group].Vertices;
            var indices = _propMeshes[group].Indices;
            commands->IASetVertexBuffers(0, 1, &vertices);
            commands->IASetIndexBuffer(&indices);
            commands->SetGraphicsRootShaderResourceView(2, references);
            commands->DrawIndexedInstanced(_propMeshes[group].DrawCount, (uint)counts[group], 0, 0, 0);
            references += (ulong)counts[group] * (uint)sizeof(PropFrameReference);
            _propShadowDraws++;
            PropShadowTriangles += _propMeshes[group].DrawCount / 3L * counts[group];
        }
    }

    private void BindPropShadowMask(ID3D12GraphicsCommandList* commands, uint material, int group)
    {
        var materials = _frameTerrainMaterials!.PropMaterials!;
        // The caster mask admitted this exact ready map under the same gate.
        materials.TryGetAlphaMaskMap(material, out var map);
        ObserveUse(FindTexture(map.Identity)!.Resource);
        var heap = _shadowSrv;
        commands->SetDescriptorHeaps(1, &heap);
        commands->SetGraphicsRootDescriptorTable(3, TextureGpuDescriptor(map.Identity.Slot));
        var cutoff = materials.Palette.Entries[materials.FindRow(material)].AlphaMaskCutoff!.Value;
        commands->SetGraphicsRoot32BitConstants(0, 1, &cutoff, 16);
        var attributes = _propAttributeViews![group];
        commands->IASetVertexBuffers(1, 1, &attributes);
    }

    // The last descriptor of the frame heap.
    private uint LeafShadowDescriptor => SnowGroundFirstDescriptor + (uint)_frames.Length * SnowGroundSceneSlots * SnowGroundDescriptorCount;

    private void BindPropShadowLeaves(ID3D12GraphicsCommandList* commands, int group)
    {
        ObserveUse(_groundLayers);
        var heap = _shadowSrv;
        commands->SetDescriptorHeaps(1, &heap);
        var table = heap->GetGPUDescriptorHandleForHeapStart();
        table.ptr += LeafShadowDescriptor * _device->GetDescriptorHandleIncrementSize(D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV);
        commands->SetGraphicsRootDescriptorTable(3, table);
        var attributes = _propAttributeViews![group];
        commands->IASetVertexBuffers(1, 1, &attributes);
    }

    private ID3D12PipelineState* CreatePropShadowPipeline(string vertexName, string? pixelName, bool clipsDepth = false)
    {
        var vertexShader = LoadShader(vertexName);
        var pixelShader = pixelName is null ? [] : LoadShader(pixelName);
        var masked = pixelName == "PropShadowMask.ps.dxil";
        var leaves = pixelName == "PropShadowLeaves.ps.dxil";
        fixed (byte* vs = vertexShader, ps = pixelShader, position = "POSITION\0"u8, texcoord = "TEXCOORD\0"u8, color = "COLOR\0"u8,
            tangent = "TANGENT\0"u8, wind = "WIND\0"u8)
        {
            D3D12_INPUT_ELEMENT_DESC* elements = stackalloc D3D12_INPUT_ELEMENT_DESC[5]
            {
                new() { SemanticName = (sbyte*)position, Format = DXGI_FORMAT.DXGI_FORMAT_R32G32B32_FLOAT },
                // Texture coordinates follow the normal in the attribute stream.
                new() { SemanticName = (sbyte*)texcoord, Format = DXGI_FORMAT.DXGI_FORMAT_R32G32_FLOAT, InputSlot = 1, AlignedByteOffset = 12 },
                // The opacity marks leaves, and the last lane of the tangent holds the numbers of the textures.
                new() { SemanticName = (sbyte*)color, Format = DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_UNORM, AlignedByteOffset = 12 },
                new() { SemanticName = (sbyte*)tangent, Format = DXGI_FORMAT.DXGI_FORMAT_R32_FLOAT, InputSlot = 1, AlignedByteOffset = 32 },
                default,
            };
            var count = leaves ? 4u : masked ? 2u : 1u;
            if (vertexName.EndsWith("Wind.vs.dxil", StringComparison.Ordinal))
                elements[count++] = PropWindElement((sbyte*)wind);
            var description = new D3D12_GRAPHICS_PIPELINE_STATE_DESC
            {
                pRootSignature = _propShadowRoot,
                VS = new D3D12_SHADER_BYTECODE { pShaderBytecode = vs, BytecodeLength = (nuint)vertexShader.Length },
                PS = new D3D12_SHADER_BYTECODE { pShaderBytecode = ps, BytecodeLength = (nuint)pixelShader.Length },
                InputLayout = new D3D12_INPUT_LAYOUT_DESC { pInputElementDescs = elements, NumElements = count },
                SampleMask = uint.MaxValue,
                RasterizerState = new D3D12_RASTERIZER_DESC
                {
                    FillMode = D3D12_FILL_MODE.D3D12_FILL_MODE_SOLID,
                    CullMode = D3D12_CULL_MODE.D3D12_CULL_MODE_NONE,
                    // The depth range fits the terrain. A crown above it is clamped to the nearest depth and still
                    // shadows all of the terrain, so the range and the terrain precision need not change.
                    DepthClipEnable = clipsDepth,
                },
                DepthStencilState = new D3D12_DEPTH_STENCIL_DESC
                {
                    DepthEnable = true,
                    DepthWriteMask = D3D12_DEPTH_WRITE_MASK.D3D12_DEPTH_WRITE_MASK_ALL,
                    DepthFunc = D3D12_COMPARISON_FUNC.D3D12_COMPARISON_FUNC_LESS,
                },
                PrimitiveTopologyType = D3D12_PRIMITIVE_TOPOLOGY_TYPE.D3D12_PRIMITIVE_TOPOLOGY_TYPE_TRIANGLE,
                DSVFormat = DXGI_FORMAT.DXGI_FORMAT_D32_FLOAT,
                SampleDesc = new DXGI_SAMPLE_DESC { Count = 1 },
            };
            ID3D12PipelineState* pipeline = null;
            var created = CreateGraphicsState(&description, &pipeline, pixelName ?? vertexName);
            if (created.Value < 0)
                Release(pipeline);
            Check(created, "Create prop shadow pipeline");
            return pipeline;
        }
    }

    private ID3D12RootSignature* CreatePropShadowRoot(bool wind)
    {
        var map = new D3D12_DESCRIPTOR_RANGE
        {
            RangeType = D3D12_DESCRIPTOR_RANGE_TYPE.D3D12_DESCRIPTOR_RANGE_TYPE_SRV,
            NumDescriptors = 1,
            BaseShaderRegister = 4,
        };
        D3D12_ROOT_PARAMETER* parameters = stackalloc D3D12_ROOT_PARAMETER[5];
        parameters[0] = new()
        {
            ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_32BIT_CONSTANTS,
            Constants = new() { Num32BitValues = PropShadowConstantCount },
        };
        for (var i = 1u; i < 3; i++)
            parameters[i] = new()
            {
                ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_SRV,
                ShaderVisibility = D3D12_SHADER_VISIBILITY.D3D12_SHADER_VISIBILITY_VERTEX,
                Descriptor = new() { ShaderRegister = i + 1 },
            };
        parameters[3] = new()
        {
            ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_DESCRIPTOR_TABLE,
            ShaderVisibility = D3D12_SHADER_VISIBILITY.D3D12_SHADER_VISIBILITY_PIXEL,
            DescriptorTable = new() { NumDescriptorRanges = 1, pDescriptorRanges = &map },
        };
        parameters[4] = PropWindParameter;
        // The filter of the drawn props, so the mask has the same edge.
        var samplers = stackalloc D3D12_STATIC_SAMPLER_DESC[2];
        samplers[0] = new D3D12_STATIC_SAMPLER_DESC
        {
            Filter = PropMipTailPreview ? D3D12_FILTER.D3D12_FILTER_MIN_MAG_MIP_LINEAR : D3D12_FILTER.D3D12_FILTER_MIN_MAG_MIP_POINT,
            AddressU = D3D12_TEXTURE_ADDRESS_MODE.D3D12_TEXTURE_ADDRESS_MODE_WRAP,
            AddressV = D3D12_TEXTURE_ADDRESS_MODE.D3D12_TEXTURE_ADDRESS_MODE_WRAP,
            AddressW = D3D12_TEXTURE_ADDRESS_MODE.D3D12_TEXTURE_ADDRESS_MODE_CLAMP,
            ComparisonFunc = D3D12_COMPARISON_FUNC.D3D12_COMPARISON_FUNC_ALWAYS,
            MaxAnisotropy = 1,
            MaxLOD = PropMipTailPreview ? float.MaxValue : 0,
            ShaderVisibility = D3D12_SHADER_VISIBILITY.D3D12_SHADER_VISIBILITY_PIXEL,
        };
        // Outlines of leaves have all mips.
        samplers[1] = samplers[0] with { Filter = D3D12_FILTER.D3D12_FILTER_MIN_MAG_MIP_LINEAR, MaxLOD = float.MaxValue, ShaderRegister = 1 };
        var description = new D3D12_ROOT_SIGNATURE_DESC
        {
            NumParameters = wind ? 5u : 4u,
            pParameters = parameters,
            NumStaticSamplers = 2,
            pStaticSamplers = samplers,
            Flags = D3D12_ROOT_SIGNATURE_FLAGS.D3D12_ROOT_SIGNATURE_FLAG_ALLOW_INPUT_ASSEMBLER_INPUT_LAYOUT,
        };
        ID3DBlob* blob = null;
        ID3DBlob* error = null;
        try
        {
            Check(SerializeRootSignature(&description, D3D_ROOT_SIGNATURE_VERSION.D3D_ROOT_SIGNATURE_VERSION_1,
                &blob, &error), "Serialize prop shadow root");
            ID3D12RootSignature* root = null;
            var result = _device->CreateRootSignature(0, blob->GetBufferPointer(), blob->GetBufferSize(),
                __uuidof<ID3D12RootSignature>(), (void**)&root);
            if (result.Value < 0)
                Release(root);
            Check(result, "Create prop shadow root");
            return root;
        }
        finally
        {
            Release(error);
            Release(blob);
        }
    }

    private void ReleasePropShadows()
    {
        if (_propShadowMapped != null) _propShadowReferences->Unmap(0, null);
        ReleaseObservedResource(_propShadowReferences);
        Release(_propShadowLeafPipeline);
        Release(_propShadowMaskPipeline);
        Release(_propWindShadowLeafPipeline);
        Release(_propWindShadowPipeline);
        Release(_propWindShadowFadePipeline);
        _propWindShadowLeafPipeline = _propWindShadowPipeline = _propWindShadowFadePipeline = null;
        Release(_propShadowFadePipeline);
        Release(_propShadowPipeline);
        Release(_propShadowRoot);
        _propShadowReferences = null;
        _propShadowMapped = null;
        _propShadowLeafPipeline = _propShadowMaskPipeline = _propShadowFadePipeline = _propShadowPipeline = null;
        _propShadowRoot = null;
        _propShadowSelection = null;
    }
}
