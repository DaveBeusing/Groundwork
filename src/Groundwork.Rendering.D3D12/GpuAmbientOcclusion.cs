using TerraFX.Interop.DirectX;
using static Groundwork.Rendering.D3D12.GpuNative;
using static TerraFX.Interop.Windows.Windows;

namespace Groundwork.Rendering.D3D12;

internal sealed unsafe partial class GpuDevice
{
    private const DXGI_FORMAT OcclusionFormat = DXGI_FORMAT.DXGI_FORMAT_R16G16_FLOAT;
    private ID3D12RootSignature* _occlusionRoot;
    private ID3D12PipelineState* _occlusionPipeline;
    private ID3D12PipelineState* _occlusionApplyPipeline;
    private ID3D12PipelineState* _occlusionOpticalPipeline;
    private ID3D12DescriptorHeap* _occlusionSrv;
    private ID3D12DescriptorHeap* _occlusionRtv;
    private ID3D12Resource* _occlusion;
    private bool _occlusionUnavailable;

    // The first frame with the effect creates everything, and a new extent a new target. Other frames never reach this.
    private bool PrepareAmbientOcclusion(in RenderFrame frame)
    {
        if (_occlusionUnavailable || !UsesSceneColor || frame.Scene is not { AmbientOcclusion: { Strength: > 0 } })
            return false;
        try
        {
            if (_occlusionApplyPipeline == null)
                PrepareOcclusionPipelines();
            // Clouds in front of terrain keep the world in a target of their own until the composite.
            if (_recordingVolumeForeground && _occlusionOpticalPipeline == null)
                _occlusionOpticalPipeline = AcquirePipeline(_session, _device, D3D12DeviceSession.AtlasPipelineSet.OcclusionOptical);
            if (_recordingVolumeForeground && _occlusionOpticalPipeline == null)
            {
                _occlusionOpticalPipeline = CreateOcclusionPipeline(_occlusionRoot, "AmbientOcclusionApply.ps.dxil", OpticalSceneFormat, multiplies: true);
                _session?.RetainAtlasPipelines(_device, D3D12DeviceSession.AtlasPipelineSet.OcclusionOptical,
                    [(nint)_occlusionOpticalPipeline]);
            }
            if (_occlusion == null)
                CreateOcclusionTarget();
            return true;
        }
        catch (GpuNativeException) when (!IsRemoved)
        {
            // The frame stays without the effect, and later frames do not try again. Earlier frames can still use what
            // exists, so only the device releases it.
            _occlusionUnavailable = true;
            return false;
        }
    }

    // A failure leaves what exists to the caller, which does not try again.
    private void PrepareOcclusionPipelines()
    {
        Span<nint> objects = stackalloc nint[3];
        if (_session?.TryAcquireAtlasPipelines(_device, D3D12DeviceSession.AtlasPipelineSet.Occlusion, objects) == true)
        {
            _occlusionRoot = (ID3D12RootSignature*)objects[0];
            _occlusionPipeline = (ID3D12PipelineState*)objects[1];
            _occlusionApplyPipeline = (ID3D12PipelineState*)objects[2];
            return;
        }
        _occlusionRoot = CreateOcclusionRoot();
        _occlusionPipeline = CreateOcclusionPipeline(_occlusionRoot, "AmbientOcclusion.ps.dxil", OcclusionFormat, multiplies: false);
        _occlusionApplyPipeline = CreateOcclusionPipeline(_occlusionRoot, "AmbientOcclusionApply.ps.dxil", SceneColorFormat, multiplies: true);
        _session?.RetainAtlasPipelines(_device, D3D12DeviceSession.AtlasPipelineSet.Occlusion,
            [(nint)_occlusionRoot, (nint)_occlusionPipeline, (nint)_occlusionApplyPipeline]);
    }

    // The extent changes only with an idle queue, which releases the old target together with the depth.
    private void CreateOcclusionTarget()
    {
        if (_occlusionRtv == null)
            _occlusionRtv = CreateHeap(_device, D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_RTV);
        if (_occlusionSrv == null)
        {
            var heapDescription = new D3D12_DESCRIPTOR_HEAP_DESC
            {
                Type = D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV,
                NumDescriptors = 2,
                Flags = D3D12_DESCRIPTOR_HEAP_FLAGS.D3D12_DESCRIPTOR_HEAP_FLAG_SHADER_VISIBLE,
            };
            ID3D12DescriptorHeap* heap = null;
            Check(_device->CreateDescriptorHeap(&heapDescription, __uuidof<ID3D12DescriptorHeap>(), (void**)&heap),
                "Create ambient occlusion descriptor heap");
            _occlusionSrv = heap;
        }
        // The pass writes every pixel, so the clear value is never used.
        var (width, height) = AmbientOcclusion.Reduced(_depthWidth, _depthHeight);
        var clear = new D3D12_CLEAR_VALUE { Format = OcclusionFormat };
        _occlusion = CreateResource(_device, D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_DEFAULT,
            Texture(width, height, OcclusionFormat, D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET),
            D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE, &clear);
        ObserveResource(_occlusion, D3D12ResourceOwner.SceneColor);
        _device->CreateRenderTargetView(_occlusion, null, _occlusionRtv->GetCPUDescriptorHandleForHeapStart());
        var view = _occlusionSrv->GetCPUDescriptorHandleForHeapStart();
        var depth = new D3D12_SHADER_RESOURCE_VIEW_DESC
        {
            Format = DXGI_FORMAT.DXGI_FORMAT_R32_FLOAT,
            ViewDimension = D3D12_SRV_DIMENSION.D3D12_SRV_DIMENSION_TEXTURE2D,
            Shader4ComponentMapping = 5768, // Identity component mapping.
        };
        depth.Texture2D.MipLevels = 1;
        _device->CreateShaderResourceView(_depth, &depth, view);
        view.ptr += _device->GetDescriptorHandleIncrementSize(D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV);
        _device->CreateShaderResourceView(_occlusion, null, view);
    }

    private void DrawAmbientOcclusion(ID3D12GraphicsCommandList* commands, GpuTarget target, in RenderScene scene)
    {
        ObserveUse(_occlusion);
        RecordTransition(commands, _occlusion, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE,
            D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_RENDER_TARGET);
        DrawOcclusion(commands, target, _occlusionRtv->GetCPUDescriptorHandleForHeapStart(), _occlusionPipeline, scene, filters: false);
        RecordTransition(commands, _occlusion, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_RENDER_TARGET,
            D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE);
    }

    private void ApplyAmbientOcclusion(ID3D12GraphicsCommandList* commands, GpuTarget target, D3D12_CPU_DESCRIPTOR_HANDLE rtv,
        in RenderScene scene, bool optical)
    {
        ObserveUse(_occlusion);
        ObserveUse(optical ? _opticalColor : target.Buffer);
        DrawOcclusion(commands, target, rtv, optical ? _occlusionOpticalPipeline : _occlusionApplyPipeline, scene, filters: true);
    }

    private void DrawOcclusion(ID3D12GraphicsCommandList* commands, GpuTarget target, D3D12_CPU_DESCRIPTOR_HANDLE rtv,
        ID3D12PipelineState* pipeline, in RenderScene scene, bool filters)
    {
        ObserveUse(_depth);
        BindFrameRaster(commands, target);
        if (!filters)
        {
            var (width, height) = AmbientOcclusion.Reduced(target.Width, target.Height);
            var viewport = new D3D12_VIEWPORT { Width = width, Height = height, MaxDepth = 1 };
            var scissor = new TerraFX.Interop.Windows.RECT { right = width, bottom = height };
            commands->RSSetViewports(1, &viewport);
            commands->RSSetScissorRects(1, &scissor);
        }
        commands->OMSetRenderTargets(1, &rtv, false, null);
        RecordTransition(commands, _depth, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_DEPTH_WRITE,
            D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE);
        var heap = _occlusionSrv;
        commands->SetDescriptorHeaps(1, &heap);
        commands->SetPipelineState(pipeline);
        commands->SetGraphicsRootSignature(_occlusionRoot);
        var constants = AmbientOcclusion.Prepare(scene.AmbientOcclusion!.Value, scene.View, scene.VerticalFieldOfView,
            target.Width, target.Height, scene.NearPlane, scene.FarPlane,
            scene.Sunlight is { } sun ? BelowClouds(sun, scene) : null, scene.Fog);
        commands->SetGraphicsRoot32BitConstants(0, (uint)(sizeof(AmbientOcclusionConstants) / sizeof(uint)), &constants, 0);
        var view = heap->GetGPUDescriptorHandleForHeapStart();
        commands->SetGraphicsRootDescriptorTable(1, view);
        if (filters)
        {
            view.ptr += _device->GetDescriptorHandleIncrementSize(D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV);
            commands->SetGraphicsRootDescriptorTable(2, view);
        }
        commands->DrawInstanced(3, 1, 0, 0);
        RecordTransition(commands, _depth, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE,
            D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_DEPTH_WRITE);
    }

    private ID3D12PipelineState* CreateOcclusionPipeline(ID3D12RootSignature* root, string shader, DXGI_FORMAT color, bool multiplies)
    {
        var vertexShader = LoadShader("AmbientOcclusion.vs.dxil");
        var pixelShader = LoadShader(shader);
        fixed (byte* vs = vertexShader, ps = pixelShader)
        {
            var description = new D3D12_GRAPHICS_PIPELINE_STATE_DESC
            {
                pRootSignature = root,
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
            description.RTVFormats[0] = color;
            description.BlendState.RenderTarget[0] = multiplies
                ? new D3D12_RENDER_TARGET_BLEND_DESC
                {
                    BlendEnable = true,
                    SrcBlend = D3D12_BLEND.D3D12_BLEND_ZERO,
                    DestBlend = D3D12_BLEND.D3D12_BLEND_SRC_COLOR,
                    BlendOp = D3D12_BLEND_OP.D3D12_BLEND_OP_ADD,
                    SrcBlendAlpha = D3D12_BLEND.D3D12_BLEND_ZERO,
                    DestBlendAlpha = D3D12_BLEND.D3D12_BLEND_ONE,
                    BlendOpAlpha = D3D12_BLEND_OP.D3D12_BLEND_OP_ADD,
                    RenderTargetWriteMask = (byte)(D3D12_COLOR_WRITE_ENABLE.D3D12_COLOR_WRITE_ENABLE_RED |
                        D3D12_COLOR_WRITE_ENABLE.D3D12_COLOR_WRITE_ENABLE_GREEN | D3D12_COLOR_WRITE_ENABLE.D3D12_COLOR_WRITE_ENABLE_BLUE),
                }
                : new D3D12_RENDER_TARGET_BLEND_DESC
                {
                    RenderTargetWriteMask = (byte)D3D12_COLOR_WRITE_ENABLE.D3D12_COLOR_WRITE_ENABLE_ALL,
                };
            ID3D12PipelineState* pipeline = null;
            var created = CreateGraphicsState(&description, &pipeline, shader);
            if (created.Value < 0)
                Release(pipeline);
            Check(created, "Create ambient occlusion pipeline");
            return pipeline;
        }
    }

    private ID3D12RootSignature* CreateOcclusionRoot()
    {
        // The first pass writes the texture that the second one reads, so each has a table of its own.
        D3D12_DESCRIPTOR_RANGE* ranges = stackalloc D3D12_DESCRIPTOR_RANGE[2];
        D3D12_ROOT_PARAMETER* parameters = stackalloc D3D12_ROOT_PARAMETER[3];
        parameters[0] = new()
        {
            ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_32BIT_CONSTANTS,
            Constants = new() { Num32BitValues = (uint)(sizeof(AmbientOcclusionConstants) / sizeof(uint)) },
            ShaderVisibility = D3D12_SHADER_VISIBILITY.D3D12_SHADER_VISIBILITY_PIXEL,
        };
        for (var index = 0; index < 2; index++)
        {
            ranges[index] = new()
            {
                RangeType = D3D12_DESCRIPTOR_RANGE_TYPE.D3D12_DESCRIPTOR_RANGE_TYPE_SRV,
                NumDescriptors = 1,
                BaseShaderRegister = (uint)index,
            };
            parameters[index + 1] = new()
            {
                ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_DESCRIPTOR_TABLE,
                DescriptorTable = new() { NumDescriptorRanges = 1, pDescriptorRanges = ranges + index },
                ShaderVisibility = D3D12_SHADER_VISIBILITY.D3D12_SHADER_VISIBILITY_PIXEL,
            };
        }
        var sampler = new D3D12_STATIC_SAMPLER_DESC
        {
            Filter = D3D12_FILTER.D3D12_FILTER_MIN_MAG_MIP_POINT,
            AddressU = D3D12_TEXTURE_ADDRESS_MODE.D3D12_TEXTURE_ADDRESS_MODE_CLAMP,
            AddressV = D3D12_TEXTURE_ADDRESS_MODE.D3D12_TEXTURE_ADDRESS_MODE_CLAMP,
            AddressW = D3D12_TEXTURE_ADDRESS_MODE.D3D12_TEXTURE_ADDRESS_MODE_CLAMP,
            ComparisonFunc = D3D12_COMPARISON_FUNC.D3D12_COMPARISON_FUNC_NEVER,
            ShaderVisibility = D3D12_SHADER_VISIBILITY.D3D12_SHADER_VISIBILITY_PIXEL,
        };
        var description = new D3D12_ROOT_SIGNATURE_DESC
        {
            NumParameters = 3,
            pParameters = parameters,
            NumStaticSamplers = 1,
            pStaticSamplers = &sampler,
        };
        ID3DBlob* blob = null;
        ID3DBlob* error = null;
        try
        {
            Check(SerializeRootSignature(&description, D3D_ROOT_SIGNATURE_VERSION.D3D_ROOT_SIGNATURE_VERSION_1,
                &blob, &error), "Serialize ambient occlusion root");
            ID3D12RootSignature* root = null;
            var result = _device->CreateRootSignature(0, blob->GetBufferPointer(), blob->GetBufferSize(),
                __uuidof<ID3D12RootSignature>(), (void**)&root);
            if (result.Value < 0)
                Release(root);
            Check(result, "Create ambient occlusion root");
            return root;
        }
        finally
        {
            Release(error);
            Release(blob);
        }
    }

    private void ReleaseOcclusionTarget()
    {
        ReleaseObservedResource(_occlusion);
        _occlusion = null;
    }

    private void ReleaseAmbientOcclusion()
    {
        ReleaseOcclusionTarget();
        Release(_occlusionSrv);
        Release(_occlusionRtv);
        Release(_occlusionOpticalPipeline);
        Release(_occlusionApplyPipeline);
        Release(_occlusionPipeline);
        Release(_occlusionRoot);
        _occlusionSrv = _occlusionRtv = null;
        _occlusionOpticalPipeline = _occlusionApplyPipeline = _occlusionPipeline = null;
        _occlusionRoot = null;
    }
}
