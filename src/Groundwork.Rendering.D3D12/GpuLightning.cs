using System.Numerics;
using System.Runtime.InteropServices;
using TerraFX.Interop.DirectX;
using static Groundwork.Rendering.D3D12.GpuNative;
using static TerraFX.Interop.Windows.Windows;

namespace Groundwork.Rendering.D3D12;

/// <summary>Bolts, and the light of their flashes on the ground.</summary>
internal sealed unsafe partial class GpuDevice
{
    private static readonly int s_cloudFlashOffset = sizeof(LightningFrameConstants) + RenderLightning.Maximum * sizeof(LightningGlow);
    private static readonly int s_lightningPointOffset = (s_cloudFlashOffset + RenderLightning.Maximum * sizeof(CloudFlash) + 255) & ~255;
    private static readonly int s_lightningStride = (s_lightningPointOffset + RenderLightning.Maximum * LightningBolt.Points * sizeof(LightningPoint) + 255) & ~255;
    private ID3D12RootSignature* _lightningRoot;
    private ID3D12PipelineState* _boltPipeline;
    private ID3D12PipelineState* _glowPipeline;
    private ID3D12PipelineState* _glowOpticalPipeline;
    private ID3D12PipelineState* _glowBothPipeline;
    private ID3D12Resource* _lightningConstants;
    private byte* _lightningMapped;
    private bool _lightningUnavailable;
    private uint _cloudFlashes;
    private uint _groundFlashes;

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct LightningFrameConstants(Matrix4x4 ToClip, Vector3 Right, float NearTimesFar, Vector3 Rise, float Far,
        Vector3 Forward, float DepthRange, Vector2 Size, float PixelTangent, uint GlowCount, Vector3 SunDirection, float DepthStep,
        Vector3 SunDirect, float FogStart, Vector3 SunAmbient, float FogScale, Vector3 Up, float FogOpacity);

    private readonly record struct LightningDrawConstants(Vector3 Radiance, uint First);

    // The first flash creates everything. Frames between flashes never reach this.
    private bool PrepareLightning(in RenderFrame frame)
    {
        if (_lightningUnavailable || !UsesSceneColor || frame.Scene is not { Lightning.Visible: true })
            return false;
        try
        {
            if (_lightningRoot == null)
                _lightningRoot = CreateLightningRoot();
            if (_boltPipeline == null)
                _boltPipeline = CreateLightningPipeline("LightningBolt", SceneColorFormat, D3D12_BLEND.D3D12_BLEND_ONE);
            // The image is the light that the ground sent before. So its own color takes up the flash.
            if (_glowPipeline == null)
                _glowPipeline = CreateLightningPipeline("LightningGlow", SceneColorFormat, D3D12_BLEND.D3D12_BLEND_DEST_COLOR);
            // Clouds in front of terrain keep the world in a target of their own until the composite.
            var lit = CompositeLightsGround(frame);
            if (_recordingVolumeForeground && !lit && _compositeOwnsOpaque && _glowOpticalPipeline == null)
                _glowOpticalPipeline = CreateLightningPipeline("LightningGlow", OpticalSceneFormat, D3D12_BLEND.D3D12_BLEND_DEST_COLOR);
            // The second image shows where the composite has no proof.
            if (_recordingVolumeForeground && !lit && !_compositeOwnsOpaque && _glowBothPipeline == null)
                _glowBothPipeline = CreateLightningPipeline("LightningGlow", OpticalSceneFormat, D3D12_BLEND.D3D12_BLEND_DEST_COLOR,
                    second: SceneColorFormat);
            if (_lightningMapped != null)
                return true;
            _lightningConstants = CreateResource(_device, D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_UPLOAD,
                Buffer((ulong)(_frames.Length * s_lightningStride)), D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_GENERIC_READ);
            ObserveResource(_lightningConstants, D3D12ResourceOwner.SceneColor);
            void* mapped = null;
            var unread = new D3D12_RANGE();
            Check(_lightningConstants->Map(0, &unread, &mapped), "Map lightning constants");
            _lightningMapped = (byte*)mapped;
            return true;
        }
        catch (GpuNativeException) when (!IsRemoved)
        {
            // The frame stays without lightning, and later frames do not try again. Earlier frames can still use what
            // exists, so only the device releases it.
            _lightningUnavailable = true;
            return false;
        }
    }

    /// <summary>The composite of cloud layers reads the ground anyway. Lighting it there saves a pass that blends 16 bytes a pixel.</summary>
    private bool CompositeLightsGround(in RenderFrame frame) => _recordingVolumeForeground && frame.Sky is { CloudLayers: not null };

    /// <summary>Returns the numbers of flashes that light the layers of this frame and the ground behind them.</summary>
    private (uint Clouds, uint Ground) WriteCloudFlashes(GpuTarget target, in RenderFrame frame)
    {
        if (_lightningUnavailable || _lightningMapped == null || frame.Scene is not { Lightning: { Visible: true } lightning } scene)
            return default;
        var ground = _recordingVolumeForeground ? WriteLightningConstants(target, scene) : 0;
        return ((uint)LightningBolt.InClouds(lightning, scene.View, frame.Sky!.Value,
            new Span<CloudFlash>(_lightningMapped + _nextFrame * s_lightningStride + s_cloudFlashOffset, RenderLightning.Maximum)), (uint)ground);
    }

    /// <summary>Every root argument needs an address. Without a flash no shader reads it.</summary>
    private void BindCloudFlashes(ID3D12GraphicsCommandList* commands, uint parameter, ulong unread)
    {
        var lit = _cloudFlashes != 0 || _groundFlashes != 0;
        if (lit) ObserveUse(_lightningConstants);
        commands->SetGraphicsRootConstantBufferView(parameter, lit
            ? _lightningConstants->GetGPUVirtualAddress() + (ulong)(_nextFrame * s_lightningStride) : unread);
    }

    /// <summary>Lights the ground by its depth, before clouds, fog and water around the camera come in front of it.</summary>
    private void LightGround(ID3D12GraphicsCommandList* commands, GpuTarget target, D3D12_CPU_DESCRIPTOR_HANDLE rtv, in RenderFrame frame)
    {
        if (WriteLightningConstants(target, frame.Scene!.Value) == 0)
            return;
        var optical = _recordingVolumeForeground && !CompositeLightsGround(frame);
        var both = optical && !_compositeOwnsOpaque;
        if (!optical) rtv = target.Rtv;
        if (optical) ObserveUse(_opticalColor);
        if (!optical || both) ObserveUse(target.Buffer);
        BeginLightning(commands, target, rtv, both);
        commands->IASetPrimitiveTopology(D3D_PRIMITIVE_TOPOLOGY.D3D_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
        commands->SetPipelineState(both ? _glowBothPipeline : optical ? _glowOpticalPipeline : _glowPipeline);
        commands->DrawInstanced(3, 1, 0, 0);
        EndLightning(commands);
    }

    private void DrawLightning(ID3D12GraphicsCommandList* commands, GpuTarget target, in RenderScene scene)
    {
        var lightning = scene.Lightning!;
        WriteLightningConstants(target, scene);
        ObserveUse(target.Buffer);
        BeginLightning(commands, target, target.Rtv);
        commands->IASetPrimitiveTopology(D3D_PRIMITIVE_TOPOLOGY.D3D_PRIMITIVE_TOPOLOGY_TRIANGLESTRIP);
        commands->SetPipelineState(_boltPipeline);
        var points = new Span<LightningPoint>(_lightningMapped + _nextFrame * s_lightningStride + s_lightningPointOffset,
            RenderLightning.Maximum * LightningBolt.Points);
        var first = 0;
        foreach (ref readonly var flash in lightning.Flashes.AsSpan())
        {
            var level = lightning.Level(flash);
            if (!flash.Bolt || level <= 0)
                continue;
            var count = LightningBolt.Build(flash, level, lightning.BranchLevel(flash), points[first..]);
            var draw = new LightningDrawConstants(flash.Radiance, (uint)first);
            commands->SetGraphicsRoot32BitConstants(1, (uint)(sizeof(LightningDrawConstants) / sizeof(uint)), &draw, 0);
            commands->DrawInstanced(4, (uint)count - 1, 0, 0);
            first += count;
        }
        commands->IASetPrimitiveTopology(D3D_PRIMITIVE_TOPOLOGY.D3D_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
        EndLightning(commands);
    }

    private void BeginLightning(ID3D12GraphicsCommandList* commands, GpuTarget target, D3D12_CPU_DESCRIPTOR_HANDLE rtv, bool both = false)
    {
        ObserveUse(_depth);
        ObserveUse(_lightningConstants);
        BindFrameRaster(commands, target);
        var targets = stackalloc D3D12_CPU_DESCRIPTOR_HANDLE[] { rtv, target.Rtv };
        commands->OMSetRenderTargets(both ? 2u : 1, targets, false, null);
        RecordTransition(commands, _depth, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_DEPTH_WRITE,
            D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE);
        var heap = _sceneColorSrv;
        commands->SetDescriptorHeaps(1, &heap);
        commands->SetGraphicsRootSignature(_lightningRoot);
        var constants = _lightningConstants->GetGPUVirtualAddress() + (ulong)(_nextFrame * s_lightningStride);
        commands->SetGraphicsRootConstantBufferView(0, constants);
        commands->SetGraphicsRootShaderResourceView(2, constants + (ulong)s_lightningPointOffset);
        // Water reads the same view of the depth.
        var depth = heap->GetGPUDescriptorHandleForHeapStart();
        depth.ptr += _device->GetDescriptorHandleIncrementSize(D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV);
        commands->SetGraphicsRootDescriptorTable(3, depth);
    }

    private void EndLightning(ID3D12GraphicsCommandList* commands) => RecordTransition(commands, _depth,
        D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_DEPTH_WRITE);

    /// <summary>All passes of a frame share these values, so every one writes the same. Returns the number of flashes that light the ground.</summary>
    private int WriteLightningConstants(GpuTarget target, in RenderScene scene)
    {
        var mapped = _lightningMapped + _nextFrame * s_lightningStride;
        var glowCount = LightningBolt.Glows(scene.Lightning!, new Span<LightningGlow>(mapped + sizeof(LightningFrameConstants), RenderLightning.Maximum));
        var view = scene.View;
        view.Translation = Vector3.Zero;
        var aspect = (float)target.Width / target.Height;
        var tangent = MathF.Tan(scene.VerticalFieldOfView / 2);
        var sun = LightningSun(scene);
        // No fog ends at a distance that no bolt reaches.
        var (fogStart, fogScale, fogOpacity) = scene.Fog is { MaxOpacity: > 0 } fog
            ? (fog.StartDepthMeters, 1 / (fog.EndDepthMeters - fog.StartDepthMeters), fog.MaxOpacity) : (0, 0, 0);
        var frame = new LightningFrameConstants(
            view * Matrix4x4.CreatePerspectiveFieldOfView(scene.VerticalFieldOfView, aspect, scene.NearPlane, scene.FarPlane),
            new Vector3(view.M11, view.M21, view.M31) * (tangent * aspect), scene.NearPlane * scene.FarPlane,
            new Vector3(view.M12, view.M22, view.M32) * tangent, scene.FarPlane,
            -new Vector3(view.M13, view.M23, view.M33), scene.FarPlane - scene.NearPlane, new(target.Width, target.Height),
            2 * tangent / target.Height, (uint)glowCount, sun.Direction, MathF.ScaleB(1, -24) / scene.NearPlane,
            sun.Direct, fogStart, sun.Ambient, fogScale, scene.Lightning!.Up, fogOpacity);
        *(LightningFrameConstants*)mapped = frame;
        return glowCount;
    }

    /// <summary>The light that the ground had before the flash. A head lamp is left out, because it fades with the distance.</summary>
    internal static RenderSunlight LightningSun(in RenderScene scene) => scene.Sunlight switch
    {
        null => new(Vector3.UnitY, Vector3.Zero, Vector3.One),
        { EyeRangeMeters: > 0 } lamp => lamp with { Direct = Vector3.Zero, Ambient = lamp.Ambient + lamp.Direct },
        { } sun => sun,
    };

    private ID3D12PipelineState* CreateLightningPipeline(string name, DXGI_FORMAT color, D3D12_BLEND source,
        DXGI_FORMAT second = DXGI_FORMAT.DXGI_FORMAT_UNKNOWN)
    {
        var vertexShader = LoadShader(name + ".vs.dxil");
        var both = second != DXGI_FORMAT.DXGI_FORMAT_UNKNOWN;
        var pixelName = name + (both ? ".Both.ps.dxil" : ".ps.dxil");
        var pixelShader = LoadShader(pixelName);
        fixed (byte* vs = vertexShader, ps = pixelShader)
        {
            var description = new D3D12_GRAPHICS_PIPELINE_STATE_DESC
            {
                pRootSignature = _lightningRoot,
                VS = new D3D12_SHADER_BYTECODE { pShaderBytecode = vs, BytecodeLength = (nuint)vertexShader.Length },
                PS = new D3D12_SHADER_BYTECODE { pShaderBytecode = ps, BytecodeLength = (nuint)pixelShader.Length },
                SampleMask = uint.MaxValue,
                RasterizerState = new D3D12_RASTERIZER_DESC
                {
                    FillMode = D3D12_FILL_MODE.D3D12_FILL_MODE_SOLID,
                    CullMode = D3D12_CULL_MODE.D3D12_CULL_MODE_NONE,
                    DepthClipEnable = true,
                },
                PrimitiveTopologyType = D3D12_PRIMITIVE_TOPOLOGY_TYPE.D3D12_PRIMITIVE_TOPOLOGY_TYPE_TRIANGLE,
                NumRenderTargets = both ? 2u : 1,
                SampleDesc = new DXGI_SAMPLE_DESC { Count = 1 },
            };
            description.RTVFormats[0] = color;
            description.RTVFormats[1] = second;
            description.BlendState.RenderTarget[0] = new D3D12_RENDER_TARGET_BLEND_DESC
            {
                BlendEnable = true,
                SrcBlend = source,
                DestBlend = D3D12_BLEND.D3D12_BLEND_ONE,
                BlendOp = D3D12_BLEND_OP.D3D12_BLEND_OP_ADD,
                SrcBlendAlpha = D3D12_BLEND.D3D12_BLEND_ZERO,
                DestBlendAlpha = D3D12_BLEND.D3D12_BLEND_ONE,
                BlendOpAlpha = D3D12_BLEND_OP.D3D12_BLEND_OP_ADD,
                // Scene color alpha carries the point source mark of the sky.
                RenderTargetWriteMask = (byte)(D3D12_COLOR_WRITE_ENABLE.D3D12_COLOR_WRITE_ENABLE_RED |
                    D3D12_COLOR_WRITE_ENABLE.D3D12_COLOR_WRITE_ENABLE_GREEN | D3D12_COLOR_WRITE_ENABLE.D3D12_COLOR_WRITE_ENABLE_BLUE),
            };
            ID3D12PipelineState* pipeline = null;
            var created = CreateGraphicsState(&description, &pipeline, pixelName);
            if (created.Value < 0)
                Release(pipeline);
            Check(created, "Create lightning pipeline");
            return pipeline;
        }
    }

    private ID3D12RootSignature* CreateLightningRoot()
    {
        var range = new D3D12_DESCRIPTOR_RANGE
        {
            RangeType = D3D12_DESCRIPTOR_RANGE_TYPE.D3D12_DESCRIPTOR_RANGE_TYPE_SRV, NumDescriptors = 1, BaseShaderRegister = 1,
        };
        var parameters = stackalloc D3D12_ROOT_PARAMETER[4];
        parameters[0] = new() { ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_CBV };
        parameters[1] = new()
        {
            ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_32BIT_CONSTANTS,
            Constants = new() { ShaderRegister = 1, Num32BitValues = (uint)(sizeof(LightningDrawConstants) / sizeof(uint)) },
        };
        parameters[2] = new() { ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_SRV };
        parameters[3] = new()
        {
            ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_DESCRIPTOR_TABLE,
            DescriptorTable = new() { NumDescriptorRanges = 1, pDescriptorRanges = &range },
            ShaderVisibility = D3D12_SHADER_VISIBILITY.D3D12_SHADER_VISIBILITY_PIXEL,
        };
        return CreateOpticalRoot(new D3D12_ROOT_SIGNATURE_DESC { NumParameters = 4, pParameters = parameters });
    }

    private void ReleaseLightning()
    {
        if (_lightningMapped != null) _lightningConstants->Unmap(0, null);
        ReleaseObservedResource(_lightningConstants);
        Release(_glowPipeline);
        Release(_glowOpticalPipeline);
        Release(_glowBothPipeline);
        Release(_boltPipeline);
        Release(_lightningRoot);
        _lightningConstants = null;
        _lightningMapped = null;
        _glowPipeline = _glowOpticalPipeline = _glowBothPipeline = _boltPipeline = null;
        _lightningRoot = null;
    }
}
