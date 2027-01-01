using Groundwork.Rendering.Textures;
using TerraFX.Interop.DirectX;
using static Groundwork.Rendering.D3D12.GpuNative;

namespace Groundwork.Rendering.D3D12;

// Opt-in textures on opaque props without a material (#609). They use the ground textures, the vertex shader of props with a
// material and the root signatures of untextured props. Only the pixel shader is new.
internal sealed unsafe partial class GpuDevice
{
    private ID3D12PipelineState* _propSurfacePipeline;
    private ID3D12PipelineState* _propSurfaceFadePipeline;
    private ID3D12PipelineState* _propReceiverSurfacePipeline;
    private ID3D12PipelineState* _propReceiverSurfaceFadePipeline;
    private bool _propSurfacesUnavailable;
    // Set while opaque props are recorded with textures.
    private bool _propsShowSurfaces;

    private ID3D12PipelineState* OpaquePropSurfacePipeline => _propsReceive ? _propReceiverSurfacePipeline : _propSurfacePipeline;
    private ID3D12PipelineState* OpaquePropSurfaceFadePipeline => _propsReceive ? _propReceiverSurfaceFadePipeline : _propSurfaceFadePipeline;

    // Follows SelectPropReceiver, which decides the root signature.
    private void SelectPropSurfaces(D3D12PropCells stream, in RenderScene scene)
    {
        _propsShowSurfaces = stream.HasSurfaceAssets && scene is { PropSurfaces: true, PropSunlight: true, Sunlight: not null } &&
            _groundLayers != null && TryPreparePropSurfaces();
        if (!_propsShowSurfaces) return;
        ObserveUse(_groundLayers);
        ObserveUse(_groundConstants);
    }

    private bool ShowsPropSurface(in D3D12PropAsset asset) => _propsShowSurfaces && asset.Surface < _groundTextureCount;

    private bool TryPreparePropSurfaces()
    {
        if (_propSurfacesUnavailable) return false;
        if (OpaquePropSurfacePipeline != null) return true;
        try
        {
            ref var ordinary = ref _propsReceive ? ref _propReceiverSurfacePipeline : ref _propSurfacePipeline;
            ref var fading = ref _propsReceive ? ref _propReceiverSurfaceFadePipeline : ref _propSurfaceFadePipeline;
            if (_propFadePipeline != null && fading == null)
                fading = CreateFramePipeline(_propsReceive ? _propReceiverRoot : _propFadeRoot, sky: false, shadow: _propsReceive, props: true,
                    propFade: true, propSurface: true);
            ordinary = CreateFramePipeline(_propsReceive ? _propReceiverRoot : _propRoot, sky: false, shadow: _propsReceive, props: true,
                propSurface: true);
            return true;
        }
        catch (GpuNativeException) when (!IsRemoved)
        {
            // Props stay plain as without the option, and later frames do not try again.
            ReleasePropSurfaces();
            _propSurfacesUnavailable = true;
            return false;
        }
    }

    private void ReleasePropSurfaces()
    {
        Release(_propReceiverSurfaceFadePipeline);
        Release(_propReceiverSurfacePipeline);
        Release(_propSurfaceFadePipeline);
        Release(_propSurfacePipeline);
        _propReceiverSurfaceFadePipeline = _propReceiverSurfacePipeline = _propSurfaceFadePipeline = _propSurfacePipeline = null;
        _propsShowSurfaces = false;
    }
}
