using TerraFX.Interop.DirectX;
using static Groundwork.Rendering.D3D12.GpuNative;

namespace Groundwork.Rendering.D3D12;

/// <summary>Composites for <see cref="RenderSky.CloudLayers"/> at full resolution. Linear scene output only.</summary>
internal sealed unsafe partial class GpuDevice
{
    private ID3D12PipelineState* _layeredSkyPipeline;
    private ID3D12PipelineState* _layeredForegroundPipeline;

    private bool TryPrepareLayeredClouds(bool foreground)
    {
        try
        {
            if (foreground && _layeredForegroundPipeline == null) _layeredForegroundPipeline = Create();
            if (!foreground && _layeredSkyPipeline == null) _layeredSkyPipeline = Create();
            return true;
        }
        catch (GpuNativeException) when (!IsRemoved)
        {
            return false;
        }

        ID3D12PipelineState* Create() => CreateFramePipeline(_volumeOpticalRoot, sky: true, opticalComposite: true,
            volumeOpticalComposite: true, volumeCloudOpticalComposite: !foreground, volumeForegroundOpticalComposite: foreground,
            layeredClouds: true);
    }

    private void ReleaseLayeredCloudPipelines()
    {
        Release(_layeredSkyPipeline);
        Release(_layeredForegroundPipeline);
        _layeredSkyPipeline = null;
        _layeredForegroundPipeline = null;
    }
}
