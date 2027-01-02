using System.Numerics;
using System.Runtime.InteropServices;
using TerraFX.Interop.DirectX;
using static Groundwork.Rendering.D3D12.GpuNative;
using static TerraFX.Interop.Windows.Windows;

namespace Groundwork.Rendering.D3D12;

internal sealed unsafe partial class GpuDevice
{
    private const int RainConstantStride = 1536;
    private ID3D12RootSignature* _rainRoot;
    private ID3D12PipelineState* _rainPipeline;
    private ID3D12PipelineState* _snowPipeline;
    private ID3D12Resource* _rainConstants;
    private byte* _rainMapped;
    private bool _rainUnavailable;
    private bool _snowUnavailable;

    private readonly record struct RainDrawConstants(uint Volume, float Count);

    // The first frame with rain creates everything. Frames without rain never reach this.
    private bool PrepareRain(in RenderFrame frame) => PrepareRainStreaks(frame) &&
        (frame.Scene!.Value.Rain!.Value.Snow == 0 || PrepareSnow());

    // Snow shares the constants and the root of rain. Without it, its frames stay dry.
    private bool PrepareSnow()
    {
        if (_snowPipeline != null || _snowUnavailable)
            return !_snowUnavailable;
        try
        {
            _snowPipeline = AcquirePipeline(_session, _device, D3D12DeviceSession.AtlasPipelineSet.Snow);
            if (_snowPipeline == null)
            {
                _snowPipeline = CreateRainPipeline("Snow.vs.dxil", "Snow.ps.dxil");
                _session?.RetainAtlasPipelines(_device, D3D12DeviceSession.AtlasPipelineSet.Snow, [(nint)_snowPipeline]);
            }
            return true;
        }
        catch (GpuNativeException) when (!IsRemoved)
        {
            _snowUnavailable = true;
            return false;
        }
    }

    private bool PrepareRainStreaks(in RenderFrame frame)
    {
        if (_rainUnavailable || !UsesSceneColor || frame.Scene is not { Rain.Strength: > 0 })
            return false;
        if (_rainMapped != null)
            return true;
        try
        {
            if (!TryAcquirePipeline(_session, _device, D3D12DeviceSession.AtlasPipelineSet.Rain, ref _rainRoot, ref _rainPipeline))
            {
                _rainRoot = CreateRainRoot();
                _rainPipeline = CreateRainPipeline("Rain.vs.dxil", "Rain.ps.dxil");
                _session?.RetainAtlasPipelines(_device, D3D12DeviceSession.AtlasPipelineSet.Rain,
                    [(nint)_rainRoot, (nint)_rainPipeline]);
            }
            _rainConstants = CreateResource(_device, D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_UPLOAD,
                Buffer((ulong)(_frames.Length * RainConstantStride)), D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_GENERIC_READ);
            ObserveResource(_rainConstants, D3D12ResourceOwner.SceneColor);
            void* mapped = null;
            var unread = new D3D12_RANGE();
            Check(_rainConstants->Map(0, &unread, &mapped), "Map rain constants");
            _rainMapped = (byte*)mapped;
            return true;
        }
        catch (GpuNativeException) when (!IsRemoved)
        {
            // Rain is an ornament. The frame stays without it, and later frames do not try again.
            _rainUnavailable = true;
            ReleaseRain();
            return false;
        }
    }

    private void DrawRain(ID3D12GraphicsCommandList* commands, GpuTarget target, in RenderScene scene)
    {
        var rain = scene.Rain!.Value;
        rain = rain with { Light = Vector3.Min(rain.Light + LightningBolt.RainLight(scene.Lightning), new(RenderRain.MaximumRadiance)) };
        var projection = Matrix4x4.CreatePerspectiveFieldOfView(scene.VerticalFieldOfView,
            (float)target.Width / target.Height, scene.NearPlane, scene.FarPlane);
        var constants = RainStreaks.Prepare(rain, scene.View, projection, scene.VerticalFieldOfView, target.Height);
        var offset = _nextFrame * RainConstantStride;
        var mapped = new Span<byte>(_rainMapped + offset, RainConstantStride);
        MemoryMarshal.Write(mapped, in constants);
        MemoryMarshal.AsBytes(rain.Ground.Tops).CopyTo(mapped[sizeof(RainConstants)..]);
        if (rain.Snow > 0)
        {
            var snow = SnowFlakes.Prepare(rain);
            MemoryMarshal.Write(mapped[(sizeof(RainConstants) + RainStreaks.GroundBytes)..], in snow);
        }

        ObserveUse(target.Buffer);
        ObserveUse(_depth);
        ObserveUse(_rainConstants);
        // The pipeline tests the depth and never writes it, so the attachment keeps its state.
        BindFrameTargets(commands, target, target.Rtv, _depthHeap->GetCPUDescriptorHandleForHeapStart());
        commands->SetGraphicsRootSignature(_rainRoot);
        commands->SetGraphicsRootConstantBufferView(0, _rainConstants->GetGPUVirtualAddress() + (ulong)offset);
        // The far volume first, because the near one covers it.
        for (var volume = RainStreaks.Volumes - 1; volume >= 0; volume--)
        {
            DrawVolume(_rainPipeline, volume, 6, RainStreaks.Count(rain));
            DrawVolume(_snowPipeline, volume, SnowFlakes.VerticesPerFlake, SnowFlakes.Count(rain));
        }

        void DrawVolume(ID3D12PipelineState* pipeline, int volume, int vertices, float count)
        {
            if (!(count > 0))
                return;
            var draw = new RainDrawConstants((uint)volume, count);
            commands->SetPipelineState(pipeline);
            commands->SetGraphicsRoot32BitConstants(1, (uint)(sizeof(RainDrawConstants) / sizeof(uint)), &draw, 0);
            commands->DrawInstanced((uint)(vertices * (int)MathF.Ceiling(count)), 1, 0, 0);
        }
    }

    private ID3D12PipelineState* CreateRainPipeline(string vertexName, string pixelName)
    {
        var vertexShader = LoadShader(vertexName);
        var pixelShader = LoadShader(pixelName);
        fixed (byte* vs = vertexShader, ps = pixelShader)
        {
            var description = new D3D12_GRAPHICS_PIPELINE_STATE_DESC
            {
                pRootSignature = _rainRoot,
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
            var created = CreateGraphicsState(&description, &pipeline, pixelName);
            if (created.Value < 0)
                Release(pipeline);
            Check(created, "Create rain pipeline");
            return pipeline;
        }
    }

    private ID3D12RootSignature* CreateRainRoot()
    {
        D3D12_ROOT_PARAMETER* parameters = stackalloc D3D12_ROOT_PARAMETER[2];
        parameters[0] = new()
        {
            ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_CBV,
            ShaderVisibility = D3D12_SHADER_VISIBILITY.D3D12_SHADER_VISIBILITY_VERTEX,
        };
        parameters[1] = new()
        {
            ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_32BIT_CONSTANTS,
            Constants = new() { ShaderRegister = 1, Num32BitValues = (uint)(sizeof(RainDrawConstants) / sizeof(uint)) },
            ShaderVisibility = D3D12_SHADER_VISIBILITY.D3D12_SHADER_VISIBILITY_VERTEX,
        };
        var description = new D3D12_ROOT_SIGNATURE_DESC { NumParameters = 2, pParameters = parameters };
        ID3DBlob* blob = null;
        ID3DBlob* error = null;
        try
        {
            Check(SerializeRootSignature(&description, D3D_ROOT_SIGNATURE_VERSION.D3D_ROOT_SIGNATURE_VERSION_1,
                &blob, &error), "Serialize rain root");
            ID3D12RootSignature* root = null;
            var result = _device->CreateRootSignature(0, blob->GetBufferPointer(), blob->GetBufferSize(),
                __uuidof<ID3D12RootSignature>(), (void**)&root);
            if (result.Value < 0)
                Release(root);
            Check(result, "Create rain root");
            return root;
        }
        finally
        {
            Release(error);
            Release(blob);
        }
    }

    private void ReleaseRain()
    {
        if (_rainMapped != null) _rainConstants->Unmap(0, null);
        ReleaseObservedResource(_rainConstants);
        Release(_snowPipeline);
        Release(_rainPipeline);
        Release(_rainRoot);
        _rainConstants = null;
        _rainMapped = null;
        _rainPipeline = null;
        _snowPipeline = null;
        _rainRoot = null;
    }
}
