using TerraFX.Interop.DirectX;
using static Groundwork.Rendering.D3D12.GpuNative;

namespace Groundwork.Rendering.D3D12;

/// <summary>Composites for <see cref="RenderSky.CloudLayers"/> at full resolution. Linear scene output only.</summary>
internal sealed unsafe partial class GpuDevice
{
    private ID3D12RootSignature* _layeredCloudRoot;
    private ID3D12PipelineState* _layeredSkyPipeline;
    private ID3D12PipelineState* _layeredForegroundPipeline;
    private ID3D12PipelineState* _layeredDetailSkyPipeline;
    private ID3D12PipelineState* _layeredDetailForegroundPipeline;

    // The shaders of CloudLayers.Detail are copies of their own, so that layers without it cost nothing more.
    private static bool HasCloudDetail(in RenderSky sky) => sky.CloudLayers is { Detail: > 0 };

    private ref ID3D12PipelineState* LayeredPipeline(bool foreground, bool detail)
    {
        if (foreground) return ref detail ? ref _layeredDetailForegroundPipeline : ref _layeredForegroundPipeline;
        return ref detail ? ref _layeredDetailSkyPipeline : ref _layeredSkyPipeline;
    }

    private bool TryPrepareLayeredClouds(bool foreground, bool detail)
    {
        try
        {
            PrepareCloudNoise();
            if (_layeredCloudRoot == null) _layeredCloudRoot = CreateVolumeOpticalRoot(cloudNoise: true);
            ref var pipeline = ref LayeredPipeline(foreground, detail);
            if (pipeline == null) pipeline = CreateFramePipeline(_layeredCloudRoot, sky: true, opticalComposite: true,
                volumeOpticalComposite: true, volumeCloudOpticalComposite: !foreground, volumeForegroundOpticalComposite: foreground,
                layeredClouds: true, cloudDetail: detail);
            return true;
        }
        catch (GpuNativeException) when (!IsRemoved)
        {
            return false;
        }
    }

    private void ReleaseLayeredCloudPipelines()
    {
        Release(_layeredSkyPipeline);
        Release(_layeredForegroundPipeline);
        Release(_layeredDetailSkyPipeline);
        Release(_layeredDetailForegroundPipeline);
        Release(_layeredCloudRoot);
        _layeredSkyPipeline = null;
        _layeredForegroundPipeline = null;
        _layeredDetailSkyPipeline = null;
        _layeredDetailForegroundPipeline = null;
        _layeredCloudRoot = null;
    }
}
