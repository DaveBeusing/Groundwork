using System.Numerics;
using System.Runtime.InteropServices;
using TerraFX.Interop.DirectX;
using static Groundwork.Rendering.D3D12.GpuNative;
using static TerraFX.Interop.Windows.Windows;

namespace Groundwork.Rendering.D3D12;

internal sealed unsafe partial class GpuDevice
{
    // The head of the constant buffer and all clouds, rounded up to the alignment of a view.
    private const int SprayConstantStride = (96 + WaterSpray.Maximum * 32 + 255) & ~255;
    private readonly SprayPuff[] _sprayPuffs = new SprayPuff[WaterSpray.Maximum];
    private int _sprayCount;
    private SprayConstants _sprayHead;
    private ID3D12RootSignature* _sprayRoot;
    private ID3D12PipelineState* _sprayPipeline;
    private ID3D12Resource* _sprayConstants;
    private byte* _sprayMapped;
    private bool _sprayUnavailable;

    /// <summary>Head of the constant buffer in Spray.hlsl. The clouds follow it.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct SprayConstants(Matrix4x4 ToClip, Vector3 SkyLight, float PixelTangent, Vector4 Sunlight);

    // Most frames have no wave that breaks close to the camera. They need no pass.
    private bool PrepareSpray(in RenderFrame frame, GpuTarget target)
    {
        if (_sprayUnavailable || frame.Scene is not { Water: { } water } scene ||
            !WaterSpray.CanSpray(water, (float)(Math.Sqrt(water.Eye.LengthSquared) - water.RadiusMeters)))
            return false;
        var sea = WaterSurface.Prepare(water, scene.View, scene.VerticalFieldOfView, target.Width, target.Height,
            scene.NearPlane, scene.FarPlane, scene.Sunlight, scene.Fog);
        _sprayCount = WaterSpray.Fill(water, sea, _sprayPuffs);
        if (_sprayCount == 0)
            return false;
        var view = scene.View;
        view.Translation = Vector3.Zero;
        var (sky, sun) = WaterSpray.Light(sea);
        _sprayHead = new(view * Matrix4x4.CreatePerspectiveFieldOfView(scene.VerticalFieldOfView,
            (float)target.Width / target.Height, scene.NearPlane, scene.FarPlane), sky, sea.PixelAngle, new(sun, 0));
        if (_sprayMapped != null)
            return true;
        try
        {
            _sprayRoot = CreateSprayRoot();
            _sprayPipeline = CreateSprayPipeline();
            _sprayConstants = CreateResource(_device, D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_UPLOAD,
                Buffer((ulong)(_frames.Length * SprayConstantStride)), D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_GENERIC_READ);
            ObserveResource(_sprayConstants, D3D12ResourceOwner.SceneColor);
            void* mapped = null;
            var unread = new D3D12_RANGE();
            Check(_sprayConstants->Map(0, &unread, &mapped), "Map spray constants");
            _sprayMapped = (byte*)mapped;
            return true;
        }
        catch (GpuNativeException) when (!IsRemoved)
        {
            // Spray is an ornament. The sea stays without it, and later frames do not try again.
            _sprayUnavailable = true;
            ReleaseSpray();
            return false;
        }
    }

    private void DrawSpray(ID3D12GraphicsCommandList* commands, GpuTarget target)
    {
        var offset = _nextFrame * SprayConstantStride;
        var mapped = new Span<byte>(_sprayMapped + offset, SprayConstantStride);
        MemoryMarshal.Write(mapped, in _sprayHead);
        MemoryMarshal.AsBytes(_sprayPuffs.AsSpan(0, _sprayCount)).CopyTo(mapped[sizeof(SprayConstants)..]);
        ObserveUse(target.Buffer);
        ObserveUse(_depth);
        ObserveUse(_sprayConstants);
        // The pipeline tests the depth and never writes it, so the attachment keeps its state.
        BindFrameTargets(commands, target, target.Rtv, _depthHeap->GetCPUDescriptorHandleForHeapStart());
        commands->SetPipelineState(_sprayPipeline);
        commands->SetGraphicsRootSignature(_sprayRoot);
        commands->SetGraphicsRootConstantBufferView(0, _sprayConstants->GetGPUVirtualAddress() + (ulong)offset);
        var heap = _sceneColorSrv;
        commands->SetDescriptorHeaps(1, &heap);
        // Spray belongs to a surface in view, whose pass prepared the shade of this frame.
        BindWaterCloudShadow(commands, 1);
        commands->DrawInstanced((uint)(3 * _sprayCount), 1, 0, 0);
    }

    private ID3D12PipelineState* CreateSprayPipeline()
    {
        var vertexShader = LoadShader("Spray.vs.dxil");
        var pixelShader = LoadShader("Spray.ps.dxil");
        fixed (byte* vs = vertexShader, ps = pixelShader)
        {
            var description = new D3D12_GRAPHICS_PIPELINE_STATE_DESC
            {
                pRootSignature = _sprayRoot,
                VS = new D3D12_SHADER_BYTECODE { pShaderBytecode = vs, BytecodeLength = (nuint)vertexShader.Length },
                PS = new D3D12_SHADER_BYTECODE { pShaderBytecode = ps, BytecodeLength = (nuint)pixelShader.Length },
                SampleMask = uint.MaxValue,
                RasterizerState = new D3D12_RASTERIZER_DESC
                {
                    FillMode = D3D12_FILL_MODE.D3D12_FILL_MODE_SOLID,
                    CullMode = D3D12_CULL_MODE.D3D12_CULL_MODE_NONE,
                    DepthClipEnable = true,
                },
                DepthStencilState = new D3D12_DEPTH_STENCIL_DESC
                {
                    DepthEnable = true,
                    DepthWriteMask = D3D12_DEPTH_WRITE_MASK.D3D12_DEPTH_WRITE_MASK_ZERO,
                    DepthFunc = D3D12_COMPARISON_FUNC.D3D12_COMPARISON_FUNC_LESS,
                },
                PrimitiveTopologyType = D3D12_PRIMITIVE_TOPOLOGY_TYPE.D3D12_PRIMITIVE_TOPOLOGY_TYPE_TRIANGLE,
                NumRenderTargets = 1,
                DSVFormat = DXGI_FORMAT.DXGI_FORMAT_D32_FLOAT,
                SampleDesc = new DXGI_SAMPLE_DESC { Count = 1 },
            };
            description.RTVFormats[0] = SceneColorFormat;
            description.BlendState.RenderTarget[0] = new D3D12_RENDER_TARGET_BLEND_DESC
            {
                BlendEnable = true,
                SrcBlend = D3D12_BLEND.D3D12_BLEND_ONE,
                DestBlend = D3D12_BLEND.D3D12_BLEND_INV_SRC_ALPHA,
                BlendOp = D3D12_BLEND_OP.D3D12_BLEND_OP_ADD,
                SrcBlendAlpha = D3D12_BLEND.D3D12_BLEND_ZERO,
                DestBlendAlpha = D3D12_BLEND.D3D12_BLEND_ONE,
                BlendOpAlpha = D3D12_BLEND_OP.D3D12_BLEND_OP_ADD,
                // Scene color alpha carries the point source mark of the sky.
                RenderTargetWriteMask = (byte)(D3D12_COLOR_WRITE_ENABLE.D3D12_COLOR_WRITE_ENABLE_RED |
                    D3D12_COLOR_WRITE_ENABLE.D3D12_COLOR_WRITE_ENABLE_GREEN | D3D12_COLOR_WRITE_ENABLE.D3D12_COLOR_WRITE_ENABLE_BLUE),
            };
            ID3D12PipelineState* pipeline = null;
            var created = CreateGraphicsState(&description, &pipeline, "Spray.ps.dxil");
            if (created.Value < 0)
                Release(pipeline);
            Check(created, "Create spray pipeline");
            return pipeline;
        }
    }

    private ID3D12RootSignature* CreateSprayRoot()
    {
        var cloudShadow = new D3D12_DESCRIPTOR_RANGE
        {
            RangeType = D3D12_DESCRIPTOR_RANGE_TYPE.D3D12_DESCRIPTOR_RANGE_TYPE_SRV, NumDescriptors = 1, RegisterSpace = 2,
        };
        D3D12_ROOT_PARAMETER* parameters = stackalloc D3D12_ROOT_PARAMETER[3];
        parameters[0] = new()
        {
            ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_CBV,
            ShaderVisibility = D3D12_SHADER_VISIBILITY.D3D12_SHADER_VISIBILITY_VERTEX,
        };
        parameters[1] = new()
        {
            ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_CBV, Descriptor = new() { ShaderRegister = 3 },
            ShaderVisibility = D3D12_SHADER_VISIBILITY.D3D12_SHADER_VISIBILITY_VERTEX,
        };
        parameters[2] = new()
        {
            ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_DESCRIPTOR_TABLE,
            DescriptorTable = new() { NumDescriptorRanges = 1, pDescriptorRanges = &cloudShadow },
            ShaderVisibility = D3D12_SHADER_VISIBILITY.D3D12_SHADER_VISIBILITY_VERTEX,
        };
        var description = new D3D12_ROOT_SIGNATURE_DESC { NumParameters = 3, pParameters = parameters };
        ID3DBlob* blob = null;
        ID3DBlob* error = null;
        try
        {
            Check(SerializeRootSignature(&description, D3D_ROOT_SIGNATURE_VERSION.D3D_ROOT_SIGNATURE_VERSION_1,
                &blob, &error), "Serialize spray root");
            ID3D12RootSignature* root = null;
            var result = _device->CreateRootSignature(0, blob->GetBufferPointer(), blob->GetBufferSize(),
                __uuidof<ID3D12RootSignature>(), (void**)&root);
            if (result.Value < 0)
                Release(root);
            Check(result, "Create spray root");
            return root;
        }
        finally
        {
            Release(error);
            Release(blob);
        }
    }

    private void ReleaseSpray()
    {
        if (_sprayMapped != null) _sprayConstants->Unmap(0, null);
        ReleaseObservedResource(_sprayConstants);
        Release(_sprayPipeline);
        Release(_sprayRoot);
        _sprayConstants = null;
        _sprayMapped = null;
        _sprayPipeline = null;
        _sprayRoot = null;
    }
}
