using TerraFX.Interop.DirectX;
using static Groundwork.Rendering.D3D12.GpuNative;
using static TerraFX.Interop.Windows.Windows;

namespace Groundwork.Rendering.D3D12;

/// <summary>The scene before its water, as levels of nearest depth and of color. Water that reflects the scene reads both.
/// SceneReflection explains the steps. Other frames never reach this.</summary>
internal sealed unsafe partial class GpuDevice
{
    private const int MirrorLevels = SceneReflectionImage.ColorLevels;
    private const DXGI_FORMAT MirrorDepthFormat = DXGI_FORMAT.DXGI_FORMAT_R32_FLOAT;
    // Depth and color of the scene, once for each target that can hold it, and the levels to write.
    private const uint MirrorSceneViews = 0, MirrorOpticalViews = 2, MirrorDepthWrites = 4, MirrorColorWrites = MirrorDepthWrites + MirrorLevels,
        MirrorViews = MirrorColorWrites + MirrorLevels;
    // Behind the views of water in the heap of the scene color: both finished textures.
    private const int WaterMirror = 4;
    private const D3D12_RESOURCE_STATES MirrorIdle = D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE;
    private ID3D12RootSignature* _mirrorRoot;
    private ID3D12PipelineState* _mirrorDepthPipeline;
    private ID3D12PipelineState* _mirrorColorPipeline;
    private ID3D12PipelineState* _mirrorWaterPipeline;
    private ID3D12PipelineState* _mirrorWaterOpticalPipeline;
    private ID3D12DescriptorHeap* _mirrorHeap;
    private ID3D12Resource* _mirrorDepth;
    private ID3D12Resource* _mirrorColor;
    private ID3D12Resource* _mirrorOptical;
    private bool _mirrorUnavailable;
    private bool _recordingMirror;
    internal Func<int>? MirrorFailureForTests { get; set; }

    // The first frame with reflections creates everything, and a new extent new textures. After a failure the water keeps the computed sky.
    private bool PrepareMirror(GpuTarget target, in RenderFrame frame)
    {
        if (_mirrorUnavailable || frame.Scene is not { Water: { Reflections: true, Simple: false } })
            return false;
        try
        {
            Check(MirrorFailureForTests?.Invoke() ?? 0, "Prepare reflections");
            if (_mirrorColorPipeline == null)
                PrepareMirrorPipelines();
            if (_mirrorWaterPipeline == null)
                _mirrorWaterPipeline = ShareWaterPipeline(D3D12DeviceSession.AtlasPipelineSet.MirrorWaterColor, "WaterMirror.ps.dxil", SceneColorFormat);
            if (_recordingVolumeForeground && _mirrorWaterOpticalPipeline == null)
                _mirrorWaterOpticalPipeline = ShareWaterPipeline(D3D12DeviceSession.AtlasPipelineSet.MirrorWaterOptical, "WaterMirror.ps.dxil", OpticalSceneFormat);
            if (_mirrorHeap == null)
                _mirrorHeap = CreateImageHeap(D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV, MirrorViews,
                    D3D12_DESCRIPTOR_HEAP_FLAGS.D3D12_DESCRIPTOR_HEAP_FLAG_SHADER_VISIBLE);
            if (_mirrorColor == null)
                CreateMirrorTextures(target);
            if (_recordingVolumeForeground && _mirrorOptical != _opticalColor)
            {
                WriteMirrorScene(_opticalColor, MirrorOpticalViews);
                _mirrorOptical = _opticalColor;
            }
            return true;
        }
        catch (GpuNativeException) when (!IsRemoved)
        {
            // Later frames do not try again. Earlier frames can still use what exists, so only the device releases it.
            _mirrorUnavailable = true;
            return false;
        }
    }

    private void PrepareMirrorPipelines()
    {
        Span<nint> objects = stackalloc nint[3];
        if (_session?.TryAcquireAtlasPipelines(_device, D3D12DeviceSession.AtlasPipelineSet.Mirror, objects) == true)
        {
            _mirrorRoot = (ID3D12RootSignature*)objects[0];
            _mirrorDepthPipeline = (ID3D12PipelineState*)objects[1];
            _mirrorColorPipeline = (ID3D12PipelineState*)objects[2];
            return;
        }
        _mirrorRoot = CreateMirrorRoot();
        _mirrorDepthPipeline = CreateCloudNoisePipeline("MirrorDepth.cs.dxil", _mirrorRoot);
        _mirrorColorPipeline = CreateCloudNoisePipeline("MirrorColor.cs.dxil", _mirrorRoot);
        _session?.RetainAtlasPipelines(_device, D3D12DeviceSession.AtlasPipelineSet.Mirror,
            [(nint)_mirrorRoot, (nint)_mirrorDepthPipeline, (nint)_mirrorColorPipeline]);
    }

    // The extent changes only with an idle queue, which releases the old textures together with the depth.
    private void CreateMirrorTextures(GpuTarget target)
    {
        var (width, height) = SceneReflectionImage.Extent(_depthWidth, _depthHeight, 0);
        _mirrorDepth = Create(MirrorDepthFormat, MirrorDepthWrites, 0);
        _mirrorColor = Create(SceneColorFormat, MirrorColorWrites, 1);
        WriteMirrorScene(target.Buffer, MirrorSceneViews);

        ID3D12Resource* Create(DXGI_FORMAT format, uint writes, int read)
        {
            var description = Texture(width, height, format, D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_ALLOW_UNORDERED_ACCESS);
            description.MipLevels = MirrorLevels;
            var resource = CreateResource(_device, D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_DEFAULT, description, MirrorIdle);
            ObserveResource(resource, D3D12ResourceOwner.SceneColor);
            _device->CreateShaderResourceView(resource, null, SceneColorDescriptor(WaterMirror + read));
            for (uint level = 0; level < MirrorLevels; level++)
            {
                var view = new D3D12_UNORDERED_ACCESS_VIEW_DESC { Format = format, ViewDimension = D3D12_UAV_DIMENSION.D3D12_UAV_DIMENSION_TEXTURE2D };
                view.Texture2D.MipSlice = level;
                _device->CreateUnorderedAccessView(resource, null, &view, ImageView(_mirrorHeap, writes + level));
            }
            return resource;
        }
    }

    private void WriteMirrorScene(ID3D12Resource* color, uint index)
    {
        var depth = new D3D12_SHADER_RESOURCE_VIEW_DESC
        {
            Format = DXGI_FORMAT.DXGI_FORMAT_R32_FLOAT,
            ViewDimension = D3D12_SRV_DIMENSION.D3D12_SRV_DIMENSION_TEXTURE2D,
            Shader4ComponentMapping = 5768, // Identity component mapping.
        };
        depth.Texture2D.MipLevels = 1;
        _device->CreateShaderResourceView(_depth, &depth, ImageView(_mirrorHeap, index));
        _device->CreateShaderResourceView(color, null, ImageView(_mirrorHeap, index + 1));
    }

    /// <param name="optical">The world lies in the optical target instead of the scene color target.</param>
    private void WriteMirror(ID3D12GraphicsCommandList* commands, GpuTarget target, bool optical)
    {
        const D3D12_RESOURCE_STATES read = D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE,
            write = D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_UNORDERED_ACCESS;
        var color = optical ? _opticalColor : target.Buffer;
        ObserveUse(color);
        ObserveUse(_depth);
        ObserveUse(_mirrorDepth);
        ObserveUse(_mirrorColor);
        // The render target of the pass before must be unbound while this one reads it.
        commands->OMSetRenderTargets(0, null, false, null);
        RecordTransition(commands, color, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_RENDER_TARGET, read);
        RecordTransition(commands, _depth, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_DEPTH_WRITE, read);
        RecordTransition(commands, _mirrorDepth, MirrorIdle, write);
        RecordTransition(commands, _mirrorColor, MirrorIdle, write);
        var heap = _mirrorHeap;
        commands->SetDescriptorHeaps(1, &heap);
        commands->SetComputeRootSignature(_mirrorRoot);
        var size = stackalloc int[2] { target.Width, target.Height };
        commands->SetComputeRoot32BitConstants(0, 2, size, 0);
        commands->SetComputeRootDescriptorTable(1, View(optical ? MirrorOpticalViews : MirrorSceneViews));
        var (width, height) = SceneReflectionImage.Extent(target.Width, target.Height, 0);
        // One group writes all levels of its square, and neither pass waits for the other one.
        const int group = SceneReflectionImage.Tile / 2;
        commands->SetPipelineState(_mirrorDepthPipeline);
        commands->SetComputeRootDescriptorTable(2, View(MirrorDepthWrites));
        commands->Dispatch((uint)(width / group), (uint)(height / group), 1);
        commands->SetPipelineState(_mirrorColorPipeline);
        commands->SetComputeRootDescriptorTable(2, View(MirrorColorWrites));
        commands->Dispatch((uint)(width / group), (uint)(height / group), 1);
        RecordTransition(commands, _mirrorColor, write, MirrorIdle);
        RecordTransition(commands, _mirrorDepth, write, MirrorIdle);
        RecordTransition(commands, _depth, read, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_DEPTH_WRITE);
        RecordTransition(commands, color, read, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_RENDER_TARGET);

        D3D12_GPU_DESCRIPTOR_HANDLE View(uint index)
        {
            var handle = _mirrorHeap->GetGPUDescriptorHandleForHeapStart();
            handle.ptr += index * _device->GetDescriptorHandleIncrementSize(D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV);
            return handle;
        }
    }

    private ID3D12RootSignature* CreateMirrorRoot()
    {
        var ranges = stackalloc D3D12_DESCRIPTOR_RANGE[2];
        ranges[0] = new() { RangeType = D3D12_DESCRIPTOR_RANGE_TYPE.D3D12_DESCRIPTOR_RANGE_TYPE_SRV, NumDescriptors = 2 };
        ranges[1] = new() { RangeType = D3D12_DESCRIPTOR_RANGE_TYPE.D3D12_DESCRIPTOR_RANGE_TYPE_UAV, NumDescriptors = MirrorLevels };
        var parameters = stackalloc D3D12_ROOT_PARAMETER[3];
        parameters[0] = new()
        {
            ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_32BIT_CONSTANTS, Constants = new() { Num32BitValues = 2 },
        };
        for (var index = 0; index < 2; index++)
            parameters[index + 1] = new()
            {
                ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_DESCRIPTOR_TABLE,
                DescriptorTable = new() { NumDescriptorRanges = 1, pDescriptorRanges = ranges + index },
            };
        // CreateOpticalRoot only serializes the description and creates the root.
        return CreateOpticalRoot(new D3D12_ROOT_SIGNATURE_DESC { NumParameters = 3, pParameters = parameters });
    }

    // The scene target leaves together with these. ReleaseOpticalTarget forgets its own, because a new one can get the same address.
    private void ReleaseMirrorTextures()
    {
        ReleaseObservedResource(_mirrorDepth);
        ReleaseObservedResource(_mirrorColor);
        _mirrorDepth = _mirrorColor = null;
    }

    private void ReleaseMirror()
    {
        ReleaseMirrorTextures();
        Release(_mirrorHeap);
        Release(_mirrorWaterOpticalPipeline);
        Release(_mirrorWaterPipeline);
        Release(_mirrorColorPipeline);
        Release(_mirrorDepthPipeline);
        Release(_mirrorRoot);
        _mirrorHeap = null;
        _mirrorWaterOpticalPipeline = _mirrorWaterPipeline = _mirrorColorPipeline = _mirrorDepthPipeline = null;
        _mirrorRoot = null;
        _mirrorOptical = null;
    }
}
