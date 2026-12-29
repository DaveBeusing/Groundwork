using TerraFX.Interop.DirectX;
using static Groundwork.Rendering.D3D12.GpuNative;
using static TerraFX.Interop.Windows.Windows;

namespace Groundwork.Rendering.D3D12;

/// <summary>Clouds and air at a quarter of the width and height, for the Volume routes with linear scene output.</summary>
internal sealed unsafe partial class GpuDevice
{
    internal const int ReducedCloudScale = 4;
    // Both targets together. They need about 2 MiB at the largest admitted extent.
    internal const ulong ReducedCloudMaximumAlignedBytes = 4 * 1024 * 1024;
    private const DXGI_FORMAT ReducedCloudFormat = DXGI_FORMAT.DXGI_FORMAT_R16G16B16A16_FLOAT;
    private ID3D12Resource* _reducedCloudRadiance;
    private ID3D12Resource* _reducedCloudTransmission;
    private ID3D12DescriptorHeap* _reducedCloudRtv;
    private ID3D12RootSignature* _reducedCloudRoot;
    private ID3D12PipelineState* _reducedCloudPipeline;
    private ID3D12PipelineState* _reducedCloudSkyPipeline;
    private ID3D12PipelineState* _reducedCloudForegroundPipeline;
    private int _reducedCloudWidth, _reducedCloudHeight;
    private bool _recordingReducedClouds;
    internal Func<int?>? ReducedCloudFailureForTests;

    // CloudLayers always render at full resolution. Their dense edges do not survive the interpolation.
    private bool RequestsReducedClouds(in RenderSky sky) => UsesSceneColor &&
        sky is { Clouds: not null, Optical: { Quality: RenderOpticalQuality.ReducedClouds } };

    /// <summary>Prepares every resource of the reduced route. On failure the caller keeps the full-resolution route.</summary>
    private bool TryPrepareReducedClouds(int targetWidth, int targetHeight, bool foreground)
    {
        var width = (targetWidth + ReducedCloudScale - 1) / ReducedCloudScale;
        var height = (targetHeight + ReducedCloudScale - 1) / ReducedCloudScale;
        try
        {
            Check(ReducedCloudFailureForTests?.Invoke() ?? 0, "Prepare reduced clouds");
            if (_reducedCloudWidth != width || _reducedCloudHeight != height)
            {
                if (_reducedCloudRadiance != null && !IsIdle) return false;
                ReleaseReducedCloudTargets();
                if (!TryCreateReducedCloudTargets(width, height)) return false;
            }
            if (_reducedCloudRoot == null) _reducedCloudRoot = CreateVolumeOpticalRoot(reducedClouds: true);
            if (_reducedCloudPipeline == null) _reducedCloudPipeline = CreateCloudPassPipeline(
                "SceneColor.ReducedCloud.ps.dxil", _volumeOpticalRoot, [ReducedCloudFormat, ReducedCloudFormat]);
            if (foreground && _reducedCloudForegroundPipeline == null)
                _reducedCloudForegroundPipeline = CreateFramePipeline(_reducedCloudRoot, sky: true, opticalComposite: true,
                    volumeOpticalComposite: true, volumeForegroundOpticalComposite: true, reducedClouds: true);
            if (!foreground && _reducedCloudSkyPipeline == null)
                _reducedCloudSkyPipeline = CreateFramePipeline(_reducedCloudRoot, sky: true, opticalComposite: true,
                    volumeOpticalComposite: true, volumeCloudOpticalComposite: true, reducedClouds: true);
            return true;
        }
        catch (GpuNativeException) when (!IsRemoved)
        {
            // Targets without a published extent were never recorded.
            if (_reducedCloudWidth == 0) ReleaseReducedCloudTargets();
            return false;
        }
    }

    private bool TryCreateReducedCloudTargets(int width, int height)
    {
        var description = Texture(width, height, ReducedCloudFormat, D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET);
        var allocation = _device->GetResourceAllocationInfo(1, 1, &description).SizeInBytes;
        if (allocation == 0 || allocation > ReducedCloudMaximumAlignedBytes / 2) return false;
        var heapDescription = new D3D12_DESCRIPTOR_HEAP_DESC
        {
            Type = D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_RTV, NumDescriptors = 2,
        };
        ID3D12DescriptorHeap* heap = null;
        Check(_device->CreateDescriptorHeap(&heapDescription, __uuidof<ID3D12DescriptorHeap>(), (void**)&heap),
            "Create reduced cloud target heap");
        _reducedCloudRtv = heap;
        EnsureFrameSrv();
        _reducedCloudRadiance = CreateReducedCloudTarget(description, allocation, 0);
        _reducedCloudTransmission = CreateReducedCloudTarget(description, allocation, 1);
        _reducedCloudWidth = width;
        _reducedCloudHeight = height;
        return true;
    }

    private ID3D12Resource* CreateReducedCloudTarget(D3D12_RESOURCE_DESC description, ulong allocation, uint index)
    {
        var clear = new D3D12_CLEAR_VALUE { Format = ReducedCloudFormat };
        var resource = CreateResource(_device, D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_DEFAULT, description,
            D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE, &clear);
        ObserveResource(resource, D3D12ResourceOwner.Optical, allocation);
        _device->CreateRenderTargetView(resource, null, ReducedCloudTargetView(index));
        WriteTextureSrv(resource, ReducedCloudFormat, OpticalFirstDescriptor + 3 + index);
        return resource;
    }

    private D3D12_CPU_DESCRIPTOR_HANDLE ReducedCloudTargetView(uint index)
    {
        var handle = _reducedCloudRtv->GetCPUDescriptorHandleForHeapStart();
        handle.ptr += index * _device->GetDescriptorHandleIncrementSize(D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_RTV);
        return handle;
    }

    private ID3D12PipelineState* CreateCloudPassPipeline(string pixelShaderName, ID3D12RootSignature* root,
        ReadOnlySpan<DXGI_FORMAT> formats)
    {
        var vertexShader = LoadShader("Preview.Sky.vs.dxil");
        var pixelShader = LoadShader(pixelShaderName);
        fixed (byte* vs = vertexShader, ps = pixelShader)
        {
            var description = new D3D12_GRAPHICS_PIPELINE_STATE_DESC
            {
                pRootSignature = root,
                VS = new() { pShaderBytecode = vs, BytecodeLength = (nuint)vertexShader.Length },
                PS = new() { pShaderBytecode = ps, BytecodeLength = (nuint)pixelShader.Length },
                SampleMask = uint.MaxValue,
                RasterizerState = new()
                {
                    FillMode = D3D12_FILL_MODE.D3D12_FILL_MODE_SOLID,
                    CullMode = D3D12_CULL_MODE.D3D12_CULL_MODE_NONE,
                    DepthClipEnable = true,
                },
                PrimitiveTopologyType = D3D12_PRIMITIVE_TOPOLOGY_TYPE.D3D12_PRIMITIVE_TOPOLOGY_TYPE_TRIANGLE,
                NumRenderTargets = (uint)formats.Length,
                SampleDesc = new() { Count = 1 },
            };
            for (var index = 0; index < formats.Length; index++)
            {
                description.RTVFormats[index] = formats[index];
                description.BlendState.RenderTarget[index].RenderTargetWriteMask =
                    (byte)D3D12_COLOR_WRITE_ENABLE.D3D12_COLOR_WRITE_ENABLE_ALL;
            }
            ID3D12PipelineState* pipeline = null;
            var result = _device->CreateGraphicsPipelineState(&description, __uuidof<ID3D12PipelineState>(), (void**)&pipeline);
            if (result.Value < 0) Release(pipeline);
            Check(result, "Create cloud pass pipeline");
            return pipeline;
        }
    }

    /// <summary>Records inside the optical composite. Depth is readable and the frame constants are written.</summary>
    private void DrawReducedClouds(ID3D12GraphicsCommandList* commands, ulong constants, D3D12_GPU_DESCRIPTOR_HANDLE depth)
    {
        ObserveUse(_reducedCloudRadiance);
        ObserveUse(_reducedCloudTransmission);
        TransitionReducedClouds(commands, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE,
            D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_RENDER_TARGET);
        var viewport = new D3D12_VIEWPORT { Width = _reducedCloudWidth, Height = _reducedCloudHeight, MaxDepth = 1 };
        var scissor = new TerraFX.Interop.Windows.RECT { right = _reducedCloudWidth, bottom = _reducedCloudHeight };
        commands->RSSetViewports(1, &viewport);
        commands->RSSetScissorRects(1, &scissor);
        // The heap holds exactly the two consecutive views.
        var views = ReducedCloudTargetView(0);
        commands->OMSetRenderTargets(2, &views, true, null);
        commands->SetPipelineState(_reducedCloudPipeline);
        commands->SetGraphicsRootSignature(_volumeOpticalRoot);
        commands->SetGraphicsRootConstantBufferView(0, constants);
        // This pass reads no color. Its depth view keeps the shared root complete.
        commands->SetGraphicsRootDescriptorTable(1, depth);
        commands->SetGraphicsRootDescriptorTable(2, depth);
        commands->IASetPrimitiveTopology(D3D_PRIMITIVE_TOPOLOGY.D3D_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
        RecordSkyDraw(commands, 1);
        commands->OMSetRenderTargets(0, null, false, null);
        TransitionReducedClouds(commands, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_RENDER_TARGET,
            D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE);
    }

    private void TransitionReducedClouds(ID3D12GraphicsCommandList* commands, D3D12_RESOURCE_STATES before, D3D12_RESOURCE_STATES after)
    {
        RecordTransition(commands, _reducedCloudRadiance, before, after);
        RecordTransition(commands, _reducedCloudTransmission, before, after);
    }

    private void ReleaseReducedCloudTargets()
    {
        ReleaseObservedResource(_reducedCloudRadiance);
        ReleaseObservedResource(_reducedCloudTransmission);
        Release(_reducedCloudRtv);
        _reducedCloudRadiance = null;
        _reducedCloudTransmission = null;
        _reducedCloudRtv = null;
        _reducedCloudWidth = _reducedCloudHeight = 0;
    }

    private void ReleaseReducedCloudPipelines()
    {
        Release(_reducedCloudPipeline);
        Release(_reducedCloudSkyPipeline);
        Release(_reducedCloudForegroundPipeline);
        Release(_reducedCloudRoot);
        _reducedCloudPipeline = null;
        _reducedCloudSkyPipeline = null;
        _reducedCloudForegroundPipeline = null;
        _reducedCloudRoot = null;
    }
}
