using System.Numerics;
using TerraFX.Interop.DirectX;
using static Groundwork.Rendering.D3D12.GpuNative;
using static TerraFX.Interop.Windows.Windows;

namespace Groundwork.Rendering.D3D12;

/// <summary>Anti-aliasing over several frames for the linear scene color. TemporalAntialiasing explains the steps.</summary>
internal sealed unsafe partial class GpuDevice
{
    private const uint TemporalImages = 2;
    // For each image: scene color, depth and the other image.
    private const uint TemporalViews = 3;
    private ID3D12RootSignature* _temporalRoot;
    private ID3D12PipelineState* _temporalPipeline;
    private ID3D12DescriptorHeap* _temporalSrv;
    private ID3D12DescriptorHeap* _temporalRtv;
    private ID3D12Resource* _temporalImage0;
    private ID3D12Resource* _temporalImage1;
    private bool _temporalUnavailable;
    // One image holds the last submitted frame while the other one is written.
    private uint _temporalTarget;
    private uint _temporalFrame;
    private TemporalCamera? _temporalLast;
    private TemporalCamera? _temporalRecorded;
    private TemporalResolveConstants _temporalConstants;
    // Zero in every frame without the effect, so those frames keep the whole-pixel viewport.
    private Vector2 _temporalOffset;
    // A second filter would only make the mean of many samples softer. The first frame still needs it.
    private bool TemporalSmoothsEdges => _temporalRecorded is not null && _temporalConstants.UsesHistory != 0;
    // The same choice for the last submitted image, which an interface can show again without its scene. The image of an
    // orbital predecessor brings its own.
    private bool _keptImageSmoothed;
    internal bool TemporalAntialiasingEnabledForTests { get; set; }
    internal bool TemporalHistoryUsedForTests { get; private set; }
    internal bool DropsTemporalHistoryForTests { get; set; }
    internal Func<int>? TemporalAntialiasingFailureForTests { get; set; }

    private ID3D12Resource* TemporalImage(uint index) => index == 0 ? _temporalImage0 : _temporalImage1;

    // The first frame with the effect creates everything, and a new extent new images. Other frames never reach this.
    private bool PrepareTemporalAntialiasing(GpuTarget target, in RenderFrame frame, bool followOn)
    {
        _temporalRecorded = null;
        _temporalOffset = default;
        if (!TemporalAntialiasingEnabledForTests || _temporalUnavailable || !UsesSceneColor || followOn || frame.Scene is not { } scene)
            return false;
        // The proof of a clear sky holds for the centres of the pixels. Moved samples need the statement of the caller instead.
        if (_recordingOptical && frame.Sky is not { Optical: { VolumeForeground: true, ClearDepthIsSky: true } })
            return false;
        try
        {
            Check(TemporalAntialiasingFailureForTests?.Invoke() ?? 0, "Prepare temporal anti-aliasing");
            if (_temporalRoot == null)
                _temporalRoot = CreateTemporalRoot();
            if (_temporalPipeline == null)
                _temporalPipeline = CreateTemporalPipeline();
            if (_temporalImage1 == null)
                CreateTemporalImages();
        }
        catch (GpuNativeException) when (!IsRemoved)
        {
            // The frame stays without the effect, and later frames do not try again. Earlier frames can still use what
            // exists, so only the device releases it.
            _temporalUnavailable = true;
            return false;
        }
        var camera = TemporalCamera.Create(scene, target.Width, target.Height);
        var exposure = _sceneColorOutput!.Exposure;
        if (DropsTemporalHistoryForTests || _temporalLast is not { } last || !camera.TryContinue(last, exposure, out _temporalConstants))
            _temporalConstants = camera.WithoutHistory(exposure);
        _temporalOffset = TemporalAntialiasing.Offset(_temporalFrame);
        _temporalRecorded = camera;
        return true;
    }

    // The extent changes only with an idle queue, which releases the old images together with the depth.
    private void CreateTemporalImages()
    {
        ReleaseTemporalImages();
        if (_temporalRtv == null)
            _temporalRtv = CreateTemporalHeap(D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_RTV, TemporalImages,
                D3D12_DESCRIPTOR_HEAP_FLAGS.D3D12_DESCRIPTOR_HEAP_FLAG_NONE);
        if (_temporalSrv == null)
            _temporalSrv = CreateTemporalHeap(D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV, TemporalImages * TemporalViews,
                D3D12_DESCRIPTOR_HEAP_FLAGS.D3D12_DESCRIPTOR_HEAP_FLAG_SHADER_VISIBLE);
        _temporalImage0 = CreateImage(0);
        _temporalImage1 = CreateImage(1);
        var increment = _device->GetDescriptorHandleIncrementSize(D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV);
        var view = _temporalSrv->GetCPUDescriptorHandleForHeapStart();
        var depth = new D3D12_SHADER_RESOURCE_VIEW_DESC
        {
            Format = DXGI_FORMAT.DXGI_FORMAT_R32_FLOAT,
            ViewDimension = D3D12_SRV_DIMENSION.D3D12_SRV_DIMENSION_TEXTURE2D,
            Shader4ComponentMapping = 5768, // Identity component mapping.
        };
        depth.Texture2D.MipLevels = 1;
        for (uint index = 0; index < TemporalImages; index++)
        {
            _device->CreateShaderResourceView(_sceneColorTarget!.Buffer, null, view);
            view.ptr += increment;
            _device->CreateShaderResourceView(_depth, &depth, view);
            view.ptr += increment;
            _device->CreateShaderResourceView(TemporalImage(1 - index), null, view);
            view.ptr += increment;
        }

        ID3D12Resource* CreateImage(uint index)
        {
            // The pass writes every pixel, so the clear value is never used.
            var clear = new D3D12_CLEAR_VALUE { Format = SceneColorFormat };
            var image = CreateResource(_device, D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_DEFAULT,
                Texture(_depthWidth, _depthHeight, SceneColorFormat, D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET),
                D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE, &clear);
            ObserveResource(image, D3D12ResourceOwner.SceneColor);
            _device->CreateRenderTargetView(image, null, TemporalImageView(index));
            return image;
        }

        ID3D12DescriptorHeap* CreateTemporalHeap(D3D12_DESCRIPTOR_HEAP_TYPE type, uint count, D3D12_DESCRIPTOR_HEAP_FLAGS flags)
        {
            var description = new D3D12_DESCRIPTOR_HEAP_DESC { Type = type, NumDescriptors = count, Flags = flags };
            ID3D12DescriptorHeap* heap = null;
            Check(_device->CreateDescriptorHeap(&description, __uuidof<ID3D12DescriptorHeap>(), (void**)&heap),
                "Create temporal anti-aliasing descriptor heap");
            return heap;
        }
    }

    private D3D12_CPU_DESCRIPTOR_HANDLE TemporalImageView(uint index)
    {
        var view = _temporalRtv->GetCPUDescriptorHandleForHeapStart();
        view.ptr += index * _device->GetDescriptorHandleIncrementSize(D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_RTV);
        return view;
    }

    /// <summary>Moves the samples of the bound pass inside their pixels. Only passes that draw terrain, objects and water
    /// call this. The rasterizer clips at the viewport, but less than half a pixel never uncovers a sample at the border.</summary>
    private void BindTemporalOffset(ID3D12GraphicsCommandList* commands, GpuTarget target)
    {
        if (_temporalOffset == default)
            return;
        var viewport = new D3D12_VIEWPORT
        {
            TopLeftX = _temporalOffset.X, TopLeftY = _temporalOffset.Y, Width = target.Width, Height = target.Height, MaxDepth = 1,
        };
        commands->RSSetViewports(1, &viewport);
    }

    private void DrawTemporalResolve(ID3D12GraphicsCommandList* commands, GpuTarget target)
    {
        var image = TemporalImage(_temporalTarget);
        ObserveUse(target.Buffer);
        ObserveUse(_depth);
        ObserveUse(_temporalImage0);
        ObserveUse(_temporalImage1);
        commands->OMSetRenderTargets(0, null, false, null);
        RecordTransition(commands, target.Buffer, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_RENDER_TARGET,
            D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE);
        RecordTransition(commands, _depth, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_DEPTH_WRITE,
            D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE);
        RecordTransition(commands, image, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE,
            D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_RENDER_TARGET);
        BindFrameRaster(commands, target);
        var rtv = TemporalImageView(_temporalTarget);
        commands->OMSetRenderTargets(1, &rtv, false, null);
        var heap = _temporalSrv;
        commands->SetDescriptorHeaps(1, &heap);
        commands->SetPipelineState(_temporalPipeline);
        commands->SetGraphicsRootSignature(_temporalRoot);
        fixed (TemporalResolveConstants* constants = &_temporalConstants)
            commands->SetGraphicsRoot32BitConstants(0, (uint)(sizeof(TemporalResolveConstants) / sizeof(uint)), constants, 0);
        var view = heap->GetGPUDescriptorHandleForHeapStart();
        view.ptr += _temporalTarget * TemporalViews *
            _device->GetDescriptorHandleIncrementSize(D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV);
        commands->SetGraphicsRootDescriptorTable(1, view);
        commands->DrawInstanced(3, 1, 0, 0);
        commands->OMSetRenderTargets(0, null, false, null);
        RecordTransition(commands, _depth, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE,
            D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_DEPTH_WRITE);
    }

    // Rain and the output pass go on with the scene color. Rain then never enters the history, which would wipe it out.
    private void CopyTemporalImage(ID3D12GraphicsCommandList* commands, GpuTarget target)
    {
        var image = TemporalImage(_temporalTarget);
        RecordTransition(commands, image, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_RENDER_TARGET,
            D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COPY_SOURCE);
        RecordTransition(commands, target.Buffer, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE,
            D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COPY_DEST);
        commands->CopyResource(target.Buffer, image);
        RecordTransition(commands, image, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COPY_SOURCE,
            D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE);
        RecordTransition(commands, target.Buffer, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COPY_DEST,
            D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_RENDER_TARGET);
    }

    /// <summary>Runs after every accepted submission. A rejected list never ran, so it must not become the last image. A frame
    /// without the effect ends the history.</summary>
    private void PublishTemporalAntialiasing()
    {
        TemporalHistoryUsedForTests = _keptImageSmoothed = TemporalSmoothsEdges;
        _temporalLast = _temporalRecorded;
        _temporalRecorded = null;
        if (_temporalLast is null)
            return;
        _temporalTarget = 1 - _temporalTarget;
        _temporalFrame++;
    }

    private ID3D12PipelineState* CreateTemporalPipeline()
    {
        var vertexShader = LoadShader("TemporalResolve.vs.dxil");
        var pixelShader = LoadShader("TemporalResolve.ps.dxil");
        fixed (byte* vs = vertexShader, ps = pixelShader)
        {
            var description = new D3D12_GRAPHICS_PIPELINE_STATE_DESC
            {
                pRootSignature = _temporalRoot,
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
            description.BlendState.RenderTarget[0].RenderTargetWriteMask = (byte)D3D12_COLOR_WRITE_ENABLE.D3D12_COLOR_WRITE_ENABLE_ALL;
            ID3D12PipelineState* pipeline = null;
            var created = CreateGraphicsState(&description, &pipeline, "TemporalResolve.ps.dxil");
            if (created.Value < 0)
                Release(pipeline);
            Check(created, "Create temporal anti-aliasing pipeline");
            return pipeline;
        }
    }

    private ID3D12RootSignature* CreateTemporalRoot()
    {
        var range = new D3D12_DESCRIPTOR_RANGE
        {
            RangeType = D3D12_DESCRIPTOR_RANGE_TYPE.D3D12_DESCRIPTOR_RANGE_TYPE_SRV,
            NumDescriptors = TemporalViews,
        };
        D3D12_ROOT_PARAMETER* parameters = stackalloc D3D12_ROOT_PARAMETER[2];
        parameters[0] = new()
        {
            ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_32BIT_CONSTANTS,
            Constants = new() { Num32BitValues = (uint)(sizeof(TemporalResolveConstants) / sizeof(uint)) },
            ShaderVisibility = D3D12_SHADER_VISIBILITY.D3D12_SHADER_VISIBILITY_PIXEL,
        };
        parameters[1] = new()
        {
            ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_DESCRIPTOR_TABLE,
            DescriptorTable = new() { NumDescriptorRanges = 1, pDescriptorRanges = &range },
            ShaderVisibility = D3D12_SHADER_VISIBILITY.D3D12_SHADER_VISIBILITY_PIXEL,
        };
        var sampler = new D3D12_STATIC_SAMPLER_DESC
        {
            Filter = D3D12_FILTER.D3D12_FILTER_MIN_MAG_LINEAR_MIP_POINT,
            AddressU = D3D12_TEXTURE_ADDRESS_MODE.D3D12_TEXTURE_ADDRESS_MODE_CLAMP,
            AddressV = D3D12_TEXTURE_ADDRESS_MODE.D3D12_TEXTURE_ADDRESS_MODE_CLAMP,
            AddressW = D3D12_TEXTURE_ADDRESS_MODE.D3D12_TEXTURE_ADDRESS_MODE_CLAMP,
            ComparisonFunc = D3D12_COMPARISON_FUNC.D3D12_COMPARISON_FUNC_NEVER,
            ShaderVisibility = D3D12_SHADER_VISIBILITY.D3D12_SHADER_VISIBILITY_PIXEL,
        };
        // CreateOpticalRoot only serializes the description and creates the root.
        return CreateOpticalRoot(new D3D12_ROOT_SIGNATURE_DESC
        {
            NumParameters = 2, pParameters = parameters, NumStaticSamplers = 1, pStaticSamplers = &sampler,
        });
    }

    private void ReleaseTemporalImages()
    {
        ReleaseObservedResource(_temporalImage0);
        ReleaseObservedResource(_temporalImage1);
        _temporalImage0 = _temporalImage1 = null;
        _temporalLast = _temporalRecorded = null;
    }

    private void ReleaseTemporalAntialiasing()
    {
        ReleaseTemporalImages();
        Release(_temporalSrv);
        Release(_temporalRtv);
        Release(_temporalPipeline);
        Release(_temporalRoot);
        _temporalSrv = _temporalRtv = null;
        _temporalPipeline = null;
        _temporalRoot = null;
    }
}
