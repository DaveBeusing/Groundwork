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
    // Models whose leaves have an outline. Only they pay for the test that it needs.
    private ID3D12PipelineState* _propLeafPipeline;
    private ID3D12PipelineState* _propLeafFadePipeline;
    private ID3D12PipelineState* _propReceiverLeafPipeline;
    private ID3D12PipelineState* _propReceiverLeafFadePipeline;
    private bool _propSurfacesUnavailable;
    // Set while opaque props are recorded with textures.
    private bool _propsShowSurfaces;

    private ID3D12PipelineState* PropSurfacePipeline(bool leaves) => leaves
        ? _propsReceive ? _propReceiverLeafPipeline : _propLeafPipeline
        : _propsReceive ? _propReceiverSurfacePipeline : _propSurfacePipeline;
    private ID3D12PipelineState* PropSurfaceFadePipeline(bool leaves) => leaves
        ? _propsReceive ? _propReceiverLeafFadePipeline : _propLeafFadePipeline
        : _propsReceive ? _propReceiverSurfaceFadePipeline : _propSurfaceFadePipeline;

    // Follows SelectPropReceiver, which decides the root signature.
    private void SelectPropSurfaces(D3D12PropCells stream, in RenderScene scene)
    {
        _propsShowSurfaces = stream.HasSurfaceAssets && scene is { PropSurfaces: true, PropSunlight: true, Sunlight: not null } &&
            _groundLayers != null && TryPreparePropSurfaces(stream.HasLeafAssets && _groundCutouts != 0);
        if (!_propsShowSurfaces) return;
        ObserveUse(_groundLayers);
        ObserveUse(_groundConstants);
    }

    private bool ShowsPropSurface(in D3D12PropAsset asset) => _propsShowSurfaces &&
        (asset.Surface < _groundTextureCount || HasLeafTexture(asset));

    private bool HasLeafTexture(in D3D12PropAsset asset) => asset.LeafSurface is { } leaves && (_groundCutouts >> leaves & 1) != 0;

    private bool TryPreparePropSurfaces(bool leaves)
    {
        if (_propSurfacesUnavailable) return false;
        if (PropSurfacePipeline(false) != null && (!leaves || PropSurfacePipeline(true) != null)) return true;
        try
        {
            Prepare(ref _propsReceive ? ref _propReceiverSurfacePipeline : ref _propSurfacePipeline,
                ref _propsReceive ? ref _propReceiverSurfaceFadePipeline : ref _propSurfaceFadePipeline, false);
            if (leaves)
                Prepare(ref _propsReceive ? ref _propReceiverLeafPipeline : ref _propLeafPipeline,
                    ref _propsReceive ? ref _propReceiverLeafFadePipeline : ref _propLeafFadePipeline, true);
            return true;
        }
        catch (GpuNativeException) when (!IsRemoved)
        {
            // Props stay plain as without the option, and later frames do not try again.
            ReleasePropSurfaces();
            _propSurfacesUnavailable = true;
            return false;
        }

        void Prepare(ref ID3D12PipelineState* ordinary, ref ID3D12PipelineState* fading, bool cut)
        {
            if (_propFadePipeline != null && fading == null)
                fading = Share(_propsReceive ? _propReceiverRoot : _propFadeRoot, cut, fade: true);
            if (ordinary == null)
                ordinary = Share(_propsReceive ? _propReceiverRoot : _propRoot, cut, fade: false);
        }

        // Each pipeline has its own set, because a renderer can need one without the others.
        ID3D12PipelineState* Share(ID3D12RootSignature* root, bool cut, bool fade)
        {
            var set = (cut, _propsReceive) switch
            {
                (false, false) => fade ? D3D12DeviceSession.AtlasPipelineSet.PropSurfaceFade : D3D12DeviceSession.AtlasPipelineSet.PropSurface,
                (false, true) => fade ? D3D12DeviceSession.AtlasPipelineSet.PropReceiverSurfaceFade : D3D12DeviceSession.AtlasPipelineSet.PropReceiverSurface,
                (true, false) => fade ? D3D12DeviceSession.AtlasPipelineSet.PropLeavesFade : D3D12DeviceSession.AtlasPipelineSet.PropLeaves,
                (true, true) => fade ? D3D12DeviceSession.AtlasPipelineSet.PropReceiverLeavesFade : D3D12DeviceSession.AtlasPipelineSet.PropReceiverLeaves,
            };
            nint shared = 0;
            if (TryAcquirePeers(set, [], new(ref shared)))
                return (ID3D12PipelineState*)shared;
            var pipeline = CreateFramePipeline(root, sky: false, shadow: _propsReceive, props: true, propFade: fade, propSurface: true, propLeaves: cut);
            RetainPeers(set, [], [(nint)pipeline]);
            return pipeline;
        }
    }

    private void ReleasePropSurfaces()
    {
        Release(_propReceiverLeafFadePipeline);
        Release(_propReceiverLeafPipeline);
        Release(_propLeafFadePipeline);
        Release(_propLeafPipeline);
        _propReceiverLeafFadePipeline = _propReceiverLeafPipeline = _propLeafFadePipeline = _propLeafPipeline = null;
        Release(_propReceiverSurfaceFadePipeline);
        Release(_propReceiverSurfacePipeline);
        Release(_propSurfaceFadePipeline);
        Release(_propSurfacePipeline);
        _propReceiverSurfaceFadePipeline = _propReceiverSurfacePipeline = _propSurfaceFadePipeline = _propSurfacePipeline = null;
        _propsShowSurfaces = false;
    }
}
