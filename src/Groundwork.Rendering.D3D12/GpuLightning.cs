using System.Numerics;
using System.Runtime.InteropServices;
using TerraFX.Interop.DirectX;
using static Groundwork.Rendering.D3D12.GpuNative;
using static TerraFX.Interop.Windows.Windows;

namespace Groundwork.Rendering.D3D12;

/// <summary>Bolts, and the light of their flashes on the ground.</summary>
internal sealed unsafe partial class GpuDevice
{
    private static readonly int s_cloudFlashOffset = (sizeof(LightningFrameConstants) + RenderLightning.Maximum * sizeof(LightningGlow) + 255) & ~255;
    private static readonly int s_lightningPointOffset = (s_cloudFlashOffset + RenderLightning.Maximum * sizeof(CloudFlash) + 255) & ~255;
    private static readonly int s_lightningStride = (s_lightningPointOffset + RenderLightning.Maximum * LightningBolt.Points * sizeof(LightningPoint) + 255) & ~255;
    private ID3D12RootSignature* _lightningRoot;
    private ID3D12PipelineState* _boltPipeline;
    private ID3D12PipelineState* _glowPipeline;
    private ID3D12Resource* _lightningConstants;
    private byte* _lightningMapped;
    private bool _lightningUnavailable;
    private uint _cloudFlashes;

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
        if (_lightningMapped != null)
            return true;
        try
        {
            _lightningRoot = CreateLightningRoot();
            _boltPipeline = CreateLightningPipeline("LightningBolt", D3D12_BLEND.D3D12_BLEND_ONE);
            // The image is the light that the ground sent before. So its own color takes up the flash.
            _glowPipeline = CreateLightningPipeline("LightningGlow", D3D12_BLEND.D3D12_BLEND_DEST_COLOR);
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
            // The frame stays without lightning, and later frames do not try again.
            _lightningUnavailable = true;
            ReleaseLightning();
            return false;
        }
    }

    /// <summary>Returns the number of flashes that light the layers of this frame.</summary>
    private uint WriteCloudFlashes(in RenderFrame frame)
    {
        if (_lightningMapped == null || frame.Scene is not { Lightning: { Visible: true } lightning } scene)
            return 0;
        return (uint)LightningBolt.InClouds(lightning, scene.View, frame.Sky!.Value,
            new Span<CloudFlash>(_lightningMapped + _nextFrame * s_lightningStride + s_cloudFlashOffset, RenderLightning.Maximum));
    }

    /// <summary>Every root argument needs an address. Without a flash no shader reads it.</summary>
    private void BindCloudFlashes(ID3D12GraphicsCommandList* commands, uint parameter, ulong unread)
    {
        if (_cloudFlashes != 0) ObserveUse(_lightningConstants);
        commands->SetGraphicsRootConstantBufferView(parameter, _cloudFlashes == 0 ? unread
            : _lightningConstants->GetGPUVirtualAddress() + (ulong)(_nextFrame * s_lightningStride + s_cloudFlashOffset));
    }

    private void DrawLightning(ID3D12GraphicsCommandList* commands, GpuTarget target, in RenderScene scene)
    {
        var lightning = scene.Lightning!;
        var offset = _nextFrame * s_lightningStride;
        var mapped = new Span<byte>(_lightningMapped + offset, s_lightningStride);
        Span<LightningGlow> glows = stackalloc LightningGlow[RenderLightning.Maximum];
        var glowCount = LightningBolt.Glows(lightning, glows);
        WriteLightningConstants(mapped, target, scene, glows[..glowCount]);

        ObserveUse(target.Buffer);
        ObserveUse(_depth);
        ObserveUse(_lightningConstants);
        BindFrameRaster(commands, target);
        var rtv = target.Rtv;
        commands->OMSetRenderTargets(1, &rtv, false, null);
        RecordTransition(commands, _depth, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_DEPTH_WRITE,
            D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE);
        var heap = _sceneColorSrv;
        commands->SetDescriptorHeaps(1, &heap);
        commands->SetGraphicsRootSignature(_lightningRoot);
        var constants = _lightningConstants->GetGPUVirtualAddress() + (ulong)offset;
        commands->SetGraphicsRootConstantBufferView(0, constants);
        commands->SetGraphicsRootShaderResourceView(2, constants + (ulong)s_lightningPointOffset);
        // Water reads the same view of the depth.
        var depth = heap->GetGPUDescriptorHandleForHeapStart();
        depth.ptr += _device->GetDescriptorHandleIncrementSize(D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV);
        commands->SetGraphicsRootDescriptorTable(3, depth);
        if (glowCount > 0)
        {
            commands->SetPipelineState(_glowPipeline);
            commands->DrawInstanced(3, 1, 0, 0);
        }
        commands->IASetPrimitiveTopology(D3D_PRIMITIVE_TOPOLOGY.D3D_PRIMITIVE_TOPOLOGY_TRIANGLESTRIP);
        commands->SetPipelineState(_boltPipeline);
        var points = MemoryMarshal.Cast<byte, LightningPoint>(mapped[s_lightningPointOffset..]);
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
        RecordTransition(commands, _depth, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE,
            D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_DEPTH_WRITE);
    }

    private static void WriteLightningConstants(Span<byte> mapped, GpuTarget target, in RenderScene scene, ReadOnlySpan<LightningGlow> glows)
    {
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
            2 * tangent / target.Height, (uint)glows.Length, sun.Direction, MathF.ScaleB(1, -24) / scene.NearPlane,
            sun.Direct, fogStart, sun.Ambient, fogScale, scene.Lightning!.Up, fogOpacity);
        MemoryMarshal.Write(mapped, in frame);
        MemoryMarshal.AsBytes(glows).CopyTo(mapped[sizeof(LightningFrameConstants)..]);
    }

    /// <summary>The light that the ground had before the flash. A head lamp is left out, because it fades with the distance.</summary>
    internal static RenderSunlight LightningSun(in RenderScene scene) => scene.Sunlight switch
    {
        null => new(Vector3.UnitY, Vector3.Zero, Vector3.One),
        { EyeRangeMeters: > 0 } lamp => lamp with { Direct = Vector3.Zero, Ambient = lamp.Ambient + lamp.Direct },
        { } sun => sun,
    };

    private ID3D12PipelineState* CreateLightningPipeline(string name, D3D12_BLEND source)
    {
        var vertexShader = LoadShader(name + ".vs.dxil");
        var pixelShader = LoadShader(name + ".ps.dxil");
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
                NumRenderTargets = 1,
                SampleDesc = new DXGI_SAMPLE_DESC { Count = 1 },
            };
            description.RTVFormats[0] = SceneColorFormat;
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
            var created = CreateGraphicsState(&description, &pipeline, name + ".ps.dxil");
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
        Release(_boltPipeline);
        Release(_lightningRoot);
        _lightningConstants = null;
        _lightningMapped = null;
        _glowPipeline = _boltPipeline = null;
        _lightningRoot = null;
    }
}
