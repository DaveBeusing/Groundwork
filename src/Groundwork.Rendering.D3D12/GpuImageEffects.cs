using TerraFX.Interop.DirectX;
using static Groundwork.Rendering.D3D12.GpuNative;
using static TerraFX.Interop.Windows.Windows;

namespace Groundwork.Rendering.D3D12;

/// <summary>Exposure that follows the image, glow and noise for the output pass. ImageEffects explains the steps. Frames that
/// ask for none of them never reach this and keep the plain output pipeline.</summary>
internal sealed unsafe partial class GpuDevice
{
    // Stops, exposure, brightness and the histogram.
    internal const int ImageExposureBytes = 16 + ImageEffects.Bins * sizeof(uint);
    // Scene color and the levels of the glow. Two more slots show the scene color without glow, so frames in flight never see
    // a view change when the glow starts later.
    private const uint ImagePlainView = ImageEffects.MaximumGlowLevels + 1;
    private const uint ImageViews = ImagePlainView + 2;
    private const D3D12_RESOURCE_STATES ImageRead = D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE;
    private const D3D12_RESOURCE_STATES ImageReadAnywhere = ImageRead | D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE;

    private readonly record struct ImageOutputConstants(SceneOutputConstants Plain, float GlowShare, float DitherScale, uint Adapts);
    private readonly record struct ImageGlowConstants(float InverseSourceWidth, float InverseSourceHeight, float InverseWidth,
        float InverseHeight, float FixedExposure, uint Adapts);

    private ID3D12RootSignature* _imageRoot;
    private ID3D12RootSignature* _imageComputeRoot;
    private ID3D12PipelineState* _imageOutputPipeline;
    private ID3D12PipelineState* _imageHistogramPipeline;
    private ID3D12PipelineState* _imageExposurePipeline;
    private ID3D12PipelineState* _imageGlowFirstPipeline;
    private ID3D12PipelineState* _imageGlowDownPipeline;
    private ID3D12PipelineState* _imageGlowUpPipeline;
    private ID3D12DescriptorHeap* _imageSrv;
    private ID3D12DescriptorHeap* _imageRtv;
    private ID3D12Resource* _imageExposure;
    private ID3D12Resource* _imageGlow;
    private bool _imagePlainViewReady;
    private bool _imageUnavailable;
    private RenderImage? _imageRecorded;
    private ImageExposureConstants _imageExposureConstants;
    // The buffer holds the exposure that belongs to these settings of the last submitted frame.
    private RenderAutoExposure? _imageExposureLast;
    // The effects in the last submitted image. The interface repeats that image with them.
    private RenderImage? _imageSubmitted;
    internal Func<int>? ImageEffectsFailureForTests { get; set; }

    private bool RecordsImageExposure => _imageRecorded is { AutoExposure: not null };
    private bool RecordsImageGlow => _imageRecorded is { Glow: > 0 };

    // The first frame with an effect creates what it needs. The extent changes only with an idle queue.
    private void PrepareImageEffects(GpuTarget target, in RenderFrame frame)
    {
        _imageRecorded = null;
        if (_imageUnavailable || !UsesSceneColor || frame.Image is not { IsEmpty: false } image)
            return;
        try
        {
            Check(ImageEffectsFailureForTests?.Invoke() ?? 0, "Prepare image effects");
            if (_imageRoot == null) _imageRoot = CreateImageRoot(compute: false);
            if (_imageOutputPipeline == null)
                _imageOutputPipeline = CreateImagePipeline("SceneOutput.Image.ps.dxil", DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_UNORM, blends: false);
            if (_imageSrv == null)
                _imageSrv = CreateImageHeap(D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV, ImageViews,
                    D3D12_DESCRIPTOR_HEAP_FLAGS.D3D12_DESCRIPTOR_HEAP_FLAG_SHADER_VISIBLE);
            // The output and the glow name the buffer in their root, also while nothing writes it.
            if (_imageExposure == null)
            {
                _imageExposure = CreateResource(_device, D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_DEFAULT,
                    Buffer(ImageExposureBytes) with { Flags = D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_ALLOW_UNORDERED_ACCESS },
                    D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COMMON);
                ObserveResource(_imageExposure, D3D12ResourceOwner.SceneColor);
            }
            if (!_imagePlainViewReady)
            {
                _device->CreateShaderResourceView(target.Buffer, null, ImageView(_imageSrv, ImagePlainView));
                WriteImageLevelView(null, 0, ImagePlainView + 1);
                _imagePlainViewReady = true;
            }
            if (image.AutoExposure.HasValue)
            {
                if (_imageComputeRoot == null) _imageComputeRoot = CreateImageRoot(compute: true);
                if (_imageHistogramPipeline == null)
                    _imageHistogramPipeline = CreateCloudNoisePipeline("ImageHistogram.cs.dxil", _imageComputeRoot);
                if (_imageExposurePipeline == null)
                    _imageExposurePipeline = CreateCloudNoisePipeline("ImageExposure.cs.dxil", _imageComputeRoot);
            }
            if (image.Glow > 0)
            {
                if (_imageGlowFirstPipeline == null)
                    _imageGlowFirstPipeline = CreateImagePipeline("ImageGlowFirst.ps.dxil", SceneColorFormat, blends: false);
                if (_imageGlowDownPipeline == null)
                    _imageGlowDownPipeline = CreateImagePipeline("ImageGlowDown.ps.dxil", SceneColorFormat, blends: false);
                if (_imageGlowUpPipeline == null)
                    _imageGlowUpPipeline = CreateImagePipeline("ImageGlowUp.ps.dxil", SceneColorFormat, blends: true);
                if (_imageGlow == null) CreateImageGlow(target);
            }
        }
        catch (GpuNativeException) when (!IsRemoved)
        {
            // The frame keeps the fixed exposure, and later frames do not try again. Earlier frames can still use what
            // exists, so only the device releases it.
            _imageUnavailable = true;
            return;
        }
        _imageRecorded = image;
        if (image.AutoExposure is { } exposure)
            _imageExposureConstants = ImageExposureConstants.Create(target.Width, target.Height, _sceneColorOutput!.Exposure, exposure,
                _imageExposureLast);
    }

    /// <summary>Runs after every accepted submission. A rejected frame never ran, so the next one still counts from the frame
    /// before it. A frame without the exposure ends its history.</summary>
    private void PublishImageEffects()
    {
        _imageSubmitted = _imageRecorded;
        _imageExposureLast = _imageRecorded?.AutoExposure;
    }

    /// <summary>Prepares the output pass for the image that the scene color target still holds. Its exposure and its glow are
    /// still there, so nothing adapts and nothing spreads again. A frame that was rejected meanwhile does not count.</summary>
    private void RepeatImageEffects() => _imageRecorded = _imageSubmitted;

    private void CreateImageGlow(GpuTarget target)
    {
        if (_imageRtv == null)
            _imageRtv = CreateImageHeap(D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_RTV, ImageEffects.MaximumGlowLevels,
                D3D12_DESCRIPTOR_HEAP_FLAGS.D3D12_DESCRIPTOR_HEAP_FLAG_NONE);
        var (width, height, levels) = ImageEffects.GlowExtent(target.Width, target.Height);
        var description = Texture(width, height, SceneColorFormat, D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET);
        description.MipLevels = (ushort)levels;
        // Every pass writes its whole level, so there is nothing to clear.
        _imageGlow = CreateResource(_device, D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_DEFAULT, description, ImageRead);
        ObserveResource(_imageGlow, D3D12ResourceOwner.SceneColor);
        _device->CreateShaderResourceView(target.Buffer, null, ImageView(_imageSrv, 0));
        for (uint level = 0; level < levels; level++)
        {
            WriteImageLevelView(_imageGlow, level, level + 1);
            var view = new D3D12_RENDER_TARGET_VIEW_DESC
            {
                Format = SceneColorFormat, ViewDimension = D3D12_RTV_DIMENSION.D3D12_RTV_DIMENSION_TEXTURE2D,
            };
            view.Texture2D.MipSlice = level;
            _device->CreateRenderTargetView(_imageGlow, &view, ImageView(_imageRtv, level));
        }
    }

    // Each view shows one level, because the others are written meanwhile. Without a texture it reads as zero.
    private void WriteImageLevelView(ID3D12Resource* texture, uint level, uint slot)
    {
        var view = new D3D12_SHADER_RESOURCE_VIEW_DESC
        {
            Format = SceneColorFormat, ViewDimension = D3D12_SRV_DIMENSION.D3D12_SRV_DIMENSION_TEXTURE2D,
            Shader4ComponentMapping = 5768, // Identity component mapping.
        };
        view.Texture2D.MostDetailedMip = level;
        view.Texture2D.MipLevels = 1;
        _device->CreateShaderResourceView(texture, &view, ImageView(_imageSrv, slot));
    }

    private D3D12_CPU_DESCRIPTOR_HANDLE ImageView(ID3D12DescriptorHeap* heap, uint slot)
    {
        var view = heap->GetCPUDescriptorHandleForHeapStart();
        view.ptr += slot * _device->GetDescriptorHandleIncrementSize(heap == _imageRtv
            ? D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_RTV : D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV);
        return view;
    }

    private D3D12_GPU_DESCRIPTOR_HANDLE ImageTable(uint slot)
    {
        var table = _imageSrv->GetGPUDescriptorHandleForHeapStart();
        table.ptr += slot * _device->GetDescriptorHandleIncrementSize(D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV);
        return table;
    }

    // The first pass that reads the scene color makes it readable for all of them.
    private void ReadImageSource(ID3D12GraphicsCommandList* commands, GpuTarget source)
    {
        ObserveUse(source.Buffer);
        commands->OMSetRenderTargets(0, null, false, null);
        RecordTransition(commands, source.Buffer, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_RENDER_TARGET, ImageReadAnywhere);
    }

    private void RecordImageExposure(ID3D12GraphicsCommandList* commands, GpuTarget source)
    {
        ReadImageSource(commands, source);
        // The buffer starts every list in the common state and becomes writable with its first use.
        ObserveUse(_imageExposure);
        var heap = _imageSrv;
        commands->SetDescriptorHeaps(1, &heap);
        commands->SetComputeRootSignature(_imageComputeRoot);
        fixed (ImageExposureConstants* constants = &_imageExposureConstants)
            commands->SetComputeRoot32BitConstants(0, (uint)(sizeof(ImageExposureConstants) / sizeof(uint)), constants, 0);
        commands->SetComputeRootDescriptorTable(1, ImageTable(ImagePlainView));
        commands->SetComputeRootUnorderedAccessView(2, _imageExposure->GetGPUVirtualAddress());
        commands->SetPipelineState(_imageHistogramPipeline);
        commands->Dispatch((_imageExposureConstants.SamplesX + 15) / 16, (_imageExposureConstants.SamplesY + 15) / 16, 1);
        var written = new D3D12_RESOURCE_BARRIER { Type = D3D12_RESOURCE_BARRIER_TYPE.D3D12_RESOURCE_BARRIER_TYPE_UAV };
        written.UAV.pResource = _imageExposure;
        commands->ResourceBarrier(1, &written);
        _resourceDiagnostics?.Barrier();
        commands->SetPipelineState(_imageExposurePipeline);
        commands->Dispatch(1, 1, 1);
        RecordTransition(commands, _imageExposure, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_UNORDERED_ACCESS, ImageRead);
    }

    private void RecordImageGlow(ID3D12GraphicsCommandList* commands, GpuTarget source)
    {
        if (!RecordsImageExposure) ReadImageSource(commands, source);
        ObserveUse(_imageExposure);
        ObserveUse(_imageGlow);
        BindImageRoot(commands);
        var (width, height, levels) = ImageEffects.GlowExtent(source.Width, source.Height);
        commands->SetPipelineState(_imageGlowFirstPipeline);
        for (var level = 0; level < levels; level++)
        {
            if (level == 1) commands->SetPipelineState(_imageGlowDownPipeline);
            var (sourceWidth, sourceHeight) = level == 0 ? (source.Width, source.Height) : Extent(level - 1);
            // Slot zero shows the scene, and every level stands one behind its number.
            Draw(level, (uint)level, sourceWidth, sourceHeight);
        }
        commands->SetPipelineState(_imageGlowUpPipeline);
        var factors = stackalloc float[4];
        for (var level = levels - 2; level >= 0; level--)
        {
            factors[0] = factors[1] = factors[2] = factors[3] = ImageEffects.GlowUpShare(level, levels);
            commands->OMSetBlendFactor(factors);
            var (sourceWidth, sourceHeight) = Extent(level + 1);
            Draw(level, (uint)level + 2, sourceWidth, sourceHeight);
        }

        (int Width, int Height) Extent(int level) => (Math.Max(1, width >> level), Math.Max(1, height >> level));

        void Draw(int level, uint view, int sourceWidth, int sourceHeight)
        {
            var (targetWidth, targetHeight) = Extent(level);
            TransitionLevel(level, ImageRead, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_RENDER_TARGET);
            var viewport = new D3D12_VIEWPORT { Width = targetWidth, Height = targetHeight, MaxDepth = 1 };
            var scissor = new TerraFX.Interop.Windows.RECT { right = targetWidth, bottom = targetHeight };
            commands->RSSetViewports(1, &viewport);
            commands->RSSetScissorRects(1, &scissor);
            var rtv = ImageView(_imageRtv, (uint)level);
            commands->OMSetRenderTargets(1, &rtv, false, null);
            var constants = new ImageGlowConstants(1f / sourceWidth, 1f / sourceHeight, 1f / targetWidth, 1f / targetHeight,
                _sceneColorOutput!.Exposure, RecordsImageExposure ? 1u : 0u);
            commands->SetGraphicsRoot32BitConstants(0, (uint)(sizeof(ImageGlowConstants) / sizeof(uint)), &constants, 0);
            commands->SetGraphicsRootDescriptorTable(1, ImageTable(view));
            commands->DrawInstanced(3, 1, 0, 0);
            commands->OMSetRenderTargets(0, null, false, null);
            TransitionLevel(level, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_RENDER_TARGET, ImageRead);
        }

        void TransitionLevel(int level, D3D12_RESOURCE_STATES before, D3D12_RESOURCE_STATES after)
        {
            var barrier = new D3D12_RESOURCE_BARRIER { Type = D3D12_RESOURCE_BARRIER_TYPE.D3D12_RESOURCE_BARRIER_TYPE_TRANSITION };
            barrier.Transition = new() { pResource = _imageGlow, Subresource = (uint)level, StateBefore = before, StateAfter = after };
            commands->ResourceBarrier(1, &barrier);
            _resourceDiagnostics?.Barrier();
        }
    }

    private void BindImageRoot(ID3D12GraphicsCommandList* commands)
    {
        var heap = _imageSrv;
        commands->SetDescriptorHeaps(1, &heap);
        commands->SetGraphicsRootSignature(_imageRoot);
        commands->SetGraphicsRootShaderResourceView(2, _imageExposure->GetGPUVirtualAddress());
        commands->IASetPrimitiveTopology(D3D_PRIMITIVE_TOPOLOGY.D3D_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
    }

    /// <summary>Binds the output pass with the effects of the frame in place of the plain one.</summary>
    private void BindImageOutput(ID3D12GraphicsCommandList* commands, in RenderImage image, in SceneOutputConstants plain)
    {
        ObserveUse(_imageExposure);
        if (image.Glow > 0) ObserveUse(_imageGlow);
        BindImageRoot(commands);
        commands->SetPipelineState(_imageOutputPipeline);
        // A little below a whole step, so a value on a step never rounds to the next one.
        var constants = new ImageOutputConstants(plain, image.Glow, image.Dither ? 0.998f / 255 : 0, RecordsImageExposure ? 1u : 0u);
        commands->SetGraphicsRoot32BitConstants(0, (uint)(sizeof(ImageOutputConstants) / sizeof(uint)), &constants, 0);
        commands->SetGraphicsRootDescriptorTable(1, ImageTable(image.Glow > 0 ? 0 : ImagePlainView));
    }

    private ID3D12DescriptorHeap* CreateImageHeap(D3D12_DESCRIPTOR_HEAP_TYPE type, uint count, D3D12_DESCRIPTOR_HEAP_FLAGS flags)
    {
        var description = new D3D12_DESCRIPTOR_HEAP_DESC { Type = type, NumDescriptors = count, Flags = flags };
        ID3D12DescriptorHeap* heap = null;
        Check(_device->CreateDescriptorHeap(&description, __uuidof<ID3D12DescriptorHeap>(), (void**)&heap), "Create image effect descriptor heap");
        return heap;
    }

    private ID3D12PipelineState* CreateImagePipeline(string shaderName, DXGI_FORMAT format, bool blends)
    {
        var vertexShader = LoadShader("SceneOutput.vs.dxil");
        var pixelShader = LoadShader(shaderName);
        fixed (byte* vs = vertexShader, ps = pixelShader)
        {
            var description = new D3D12_GRAPHICS_PIPELINE_STATE_DESC
            {
                pRootSignature = _imageRoot,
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
            description.RTVFormats[0] = format;
            description.BlendState.RenderTarget[0] = new()
            {
                BlendEnable = blends,
                SrcBlend = D3D12_BLEND.D3D12_BLEND_BLEND_FACTOR,
                DestBlend = D3D12_BLEND.D3D12_BLEND_INV_BLEND_FACTOR,
                BlendOp = D3D12_BLEND_OP.D3D12_BLEND_OP_ADD,
                SrcBlendAlpha = D3D12_BLEND.D3D12_BLEND_ONE,
                DestBlendAlpha = D3D12_BLEND.D3D12_BLEND_ZERO,
                BlendOpAlpha = D3D12_BLEND_OP.D3D12_BLEND_OP_ADD,
                RenderTargetWriteMask = (byte)D3D12_COLOR_WRITE_ENABLE.D3D12_COLOR_WRITE_ENABLE_ALL,
            };
            ID3D12PipelineState* pipeline = null;
            var created = CreateGraphicsState(&description, &pipeline, shaderName);
            if (created.Value < 0) Release(pipeline);
            Check(created, "Create image effect pipeline");
            return pipeline;
        }
    }

    private ID3D12RootSignature* CreateImageRoot(bool compute)
    {
        var visibility = compute ? D3D12_SHADER_VISIBILITY.D3D12_SHADER_VISIBILITY_ALL : D3D12_SHADER_VISIBILITY.D3D12_SHADER_VISIBILITY_PIXEL;
        var range = new D3D12_DESCRIPTOR_RANGE
        {
            RangeType = D3D12_DESCRIPTOR_RANGE_TYPE.D3D12_DESCRIPTOR_RANGE_TYPE_SRV, NumDescriptors = compute ? 1u : 2u,
        };
        D3D12_ROOT_PARAMETER* parameters = stackalloc D3D12_ROOT_PARAMETER[3];
        parameters[0] = new()
        {
            ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_32BIT_CONSTANTS,
            Constants = new() { Num32BitValues = (uint)((compute ? sizeof(ImageExposureConstants) : sizeof(ImageOutputConstants)) / sizeof(uint)) },
            ShaderVisibility = visibility,
        };
        parameters[1] = new()
        {
            ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_DESCRIPTOR_TABLE,
            DescriptorTable = new() { NumDescriptorRanges = 1, pDescriptorRanges = &range },
            ShaderVisibility = visibility,
        };
        parameters[2] = new()
        {
            ParameterType = compute ? D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_UAV : D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_SRV,
            Descriptor = new() { ShaderRegister = compute ? 0u : 2u },
            ShaderVisibility = visibility,
        };
        var sampler = new D3D12_STATIC_SAMPLER_DESC
        {
            Filter = D3D12_FILTER.D3D12_FILTER_MIN_MAG_LINEAR_MIP_POINT,
            AddressU = D3D12_TEXTURE_ADDRESS_MODE.D3D12_TEXTURE_ADDRESS_MODE_CLAMP,
            AddressV = D3D12_TEXTURE_ADDRESS_MODE.D3D12_TEXTURE_ADDRESS_MODE_CLAMP,
            AddressW = D3D12_TEXTURE_ADDRESS_MODE.D3D12_TEXTURE_ADDRESS_MODE_CLAMP,
            ComparisonFunc = D3D12_COMPARISON_FUNC.D3D12_COMPARISON_FUNC_NEVER,
            ShaderVisibility = visibility,
        };
        // CreateOpticalRoot only serializes the description and creates the root.
        return CreateOpticalRoot(new D3D12_ROOT_SIGNATURE_DESC
        {
            NumParameters = 3, pParameters = parameters, NumStaticSamplers = 1, pStaticSamplers = &sampler,
        });
    }

    // Both show the scene color of one extent. The exposure does not, so it stays when the window changes.
    private void ReleaseImageTargets()
    {
        ReleaseObservedResource(_imageGlow);
        _imageGlow = null;
        _imagePlainViewReady = false;
    }

    private void ReleaseImageEffects()
    {
        ReleaseImageTargets();
        ReleaseObservedResource(_imageExposure);
        Release(_imageSrv);
        Release(_imageRtv);
        Release(_imageGlowUpPipeline);
        Release(_imageGlowDownPipeline);
        Release(_imageGlowFirstPipeline);
        Release(_imageExposurePipeline);
        Release(_imageHistogramPipeline);
        Release(_imageOutputPipeline);
        Release(_imageComputeRoot);
        Release(_imageRoot);
        _imageExposure = null;
        _imageSrv = _imageRtv = null;
        _imageGlowUpPipeline = _imageGlowDownPipeline = _imageGlowFirstPipeline = null;
        _imageExposurePipeline = _imageHistogramPipeline = _imageOutputPipeline = null;
        _imageComputeRoot = _imageRoot = null;
        _imageRecorded = _imageSubmitted = null;
        _imageExposureLast = null;
    }
}
