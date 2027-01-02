using TerraFX.Interop.DirectX;
using static Groundwork.Rendering.D3D12.GpuNative;
using static TerraFX.Interop.Windows.Windows;

namespace Groundwork.Rendering.D3D12;

internal sealed unsafe partial class GpuDevice
{
    /// <summary>Frames in which the haze covered the image, without those where the composite hides it.</summary>
    internal int HazeDrawsForTests { get; private set; }

    private ID3D12RootSignature* _hazeRoot;
    private ID3D12PipelineState* _hazePipeline;
    private bool _hazeUnavailable;

    private readonly record struct HazeConstants(float DepthScale, float DepthOffset, float Clear);

    // The first frame with haze creates both objects. Frames without it never reach this.
    private bool PrepareHaze(in RenderFrame frame)
    {
        if (_hazeUnavailable || !UsesSceneColor || frame.Scene is null || frame.Sky is not { Haze: not null })
            return false;
        if (_hazePipeline != null)
            return true;
        try
        {
            _hazeRoot = CreateHazeRoot();
            if (_retirementHooks?.HazePipelineCreationFailure?.Invoke() is { } failure)
                Check(failure, "Injected haze pipeline creation");
            _hazePipeline = CreateHazePipeline();
            return true;
        }
        catch (GpuNativeException) when (!IsRemoved)
        {
            // Terrain stays as clear as without haze, and later frames do not try again.
            _hazeUnavailable = true;
            ReleaseHaze();
            return false;
        }
    }

    private void DrawHaze(ID3D12GraphicsCommandList* commands, GpuTarget target, in RenderFrame frame)
    {
        // The plan is made before the coverage of the ground is known.
        if (_recordingVolumeForeground && _foregroundCoversWholeGround)
            return;
        HazeDrawsForTests++;
        var sky = frame.Sky!.Value;
        var scene = frame.Scene!.Value;
        PrepareSkyConstants(target, sky, out var atmosphere);
        // A perspective depth is far / (far - near) * (1 - near / distance). One minus it stays exact for distant surfaces.
        double near = scene.NearPlane, far = scene.FarPlane, radius = sky.PlanetRadiusMeters;
        var haze = new HazeConstants((float)(near * far / (far - near) / radius), (float)(near / (far - near)),
            sky.Haze!.Value.ClearMeters / sky.PlanetRadiusMeters);

        ObserveUse(target.Buffer);
        ObserveUse(_depth);
        BindFrameRaster(commands, target);
        var rtv = target.Rtv;
        commands->OMSetRenderTargets(1, &rtv, false, null);
        RecordTransition(commands, _depth, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_DEPTH_WRITE,
            D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE);
        var heap = _sceneColorSrv;
        commands->SetDescriptorHeaps(1, &heap);
        commands->SetPipelineState(_hazePipeline);
        commands->SetGraphicsRootSignature(_hazeRoot);
        commands->SetGraphicsRoot32BitConstants(0, SkyConstantCount, &atmosphere, 0);
        commands->SetGraphicsRoot32BitConstants(1, (uint)(sizeof(HazeConstants) / sizeof(uint)), &haze, 0);
        var depth = heap->GetGPUDescriptorHandleForHeapStart();
        depth.ptr += _device->GetDescriptorHandleIncrementSize(D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV);
        commands->SetGraphicsRootDescriptorTable(2, depth);
        commands->DrawInstanced(3, 1, 0, 0);
        RecordTransition(commands, _depth, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE,
            D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_DEPTH_WRITE);
    }

    private ID3D12PipelineState* CreateHazePipeline()
    {
        // The vertex shader and the constants are those of the sky, so both follow the same rays.
        var prefix = TwilightPreviewEnabledForTests ? "Preview." : "";
        var vertexShader = LoadShader(prefix + "Sky.vs.dxil");
        var pixelName = prefix + "SkyHaze.ps.dxil";
        var pixelShader = LoadShader(pixelName);
        fixed (byte* vs = vertexShader, ps = pixelShader)
        {
            var description = new D3D12_GRAPHICS_PIPELINE_STATE_DESC
            {
                pRootSignature = _hazeRoot,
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
            // The second output of the shader is the part of the surface color that stays, for each color.
            description.BlendState.RenderTarget[0] = new D3D12_RENDER_TARGET_BLEND_DESC
            {
                BlendEnable = true,
                SrcBlend = D3D12_BLEND.D3D12_BLEND_ONE,
                DestBlend = D3D12_BLEND.D3D12_BLEND_SRC1_COLOR,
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
            Check(created, "Create haze pipeline");
            return pipeline;
        }
    }

    private ID3D12RootSignature* CreateHazeRoot()
    {
        var range = new D3D12_DESCRIPTOR_RANGE
        {
            RangeType = D3D12_DESCRIPTOR_RANGE_TYPE.D3D12_DESCRIPTOR_RANGE_TYPE_SRV,
            NumDescriptors = 1,
        };
        // 60 and 3 constants and one table fill the 64 DWORDs of a root signature.
        D3D12_ROOT_PARAMETER* parameters = stackalloc D3D12_ROOT_PARAMETER[3];
        parameters[0] = new()
        {
            ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_32BIT_CONSTANTS,
            Constants = new() { Num32BitValues = SkyConstantCount },
            ShaderVisibility = D3D12_SHADER_VISIBILITY.D3D12_SHADER_VISIBILITY_PIXEL,
        };
        parameters[1] = new()
        {
            ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_32BIT_CONSTANTS,
            Constants = new() { ShaderRegister = 1, Num32BitValues = (uint)(sizeof(HazeConstants) / sizeof(uint)) },
            ShaderVisibility = D3D12_SHADER_VISIBILITY.D3D12_SHADER_VISIBILITY_PIXEL,
        };
        parameters[2] = new()
        {
            ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_DESCRIPTOR_TABLE,
            DescriptorTable = new() { NumDescriptorRanges = 1, pDescriptorRanges = &range },
            ShaderVisibility = D3D12_SHADER_VISIBILITY.D3D12_SHADER_VISIBILITY_PIXEL,
        };
        var description = new D3D12_ROOT_SIGNATURE_DESC { NumParameters = 3, pParameters = parameters };
        ID3DBlob* blob = null;
        ID3DBlob* error = null;
        try
        {
            Check(SerializeRootSignature(&description, D3D_ROOT_SIGNATURE_VERSION.D3D_ROOT_SIGNATURE_VERSION_1,
                &blob, &error), "Serialize haze root");
            ID3D12RootSignature* root = null;
            var result = _device->CreateRootSignature(0, blob->GetBufferPointer(), blob->GetBufferSize(),
                __uuidof<ID3D12RootSignature>(), (void**)&root);
            if (result.Value < 0)
                Release(root);
            Check(result, "Create haze root");
            return root;
        }
        finally
        {
            Release(error);
            Release(blob);
        }
    }

    private void ReleaseHaze()
    {
        Release(_hazePipeline);
        Release(_hazeRoot);
        _hazePipeline = null;
        _hazeRoot = null;
    }
}
