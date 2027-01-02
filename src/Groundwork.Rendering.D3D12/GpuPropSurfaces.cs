using Groundwork.Rendering.Textures;
using TerraFX.Interop.DirectX;
using static Groundwork.Rendering.D3D12.GpuNative;

namespace Groundwork.Rendering.D3D12;

// Opt-in textures on opaque props without a material (#609). They use the ground textures, the vertex shader of props with a
// material and the root signatures of untextured props. Only the pixel shader is new, and the vertex shader of plants in the wind.
internal sealed unsafe partial class GpuDevice
{
    [Flags]
    private enum PropSurfaceVariant
    {
        // Models whose leaves have an outline. Only they pay for the test that it needs.
        Leaves = 1,
        Receiver = 2,
        Fade = 4,
        // The session keeps the variants before this one.
        Wind = 8,
        Count = 16,
    }

    private readonly ID3D12PipelineState*[] _propSurfacePipelines = new ID3D12PipelineState*[(int)PropSurfaceVariant.Count];
    private bool _propSurfacesUnavailable;
    // Set while opaque props are recorded with textures.
    private bool _propsShowSurfaces;

    private PropSurfaceVariant SurfaceVariant(bool leaves, bool wind, bool fade) =>
        (leaves ? PropSurfaceVariant.Leaves : 0) | ((wind ? WindPropsReceive : _propsReceive) ? PropSurfaceVariant.Receiver : 0) |
        (fade ? PropSurfaceVariant.Fade : 0) | (wind ? PropSurfaceVariant.Wind : 0);

    private ID3D12PipelineState* PropSurfacePipeline(bool leaves, bool wind, bool fade = false) =>
        _propSurfacePipelines[(int)SurfaceVariant(leaves, wind, fade)];

    private static bool ShowsPropSurfaces(in RenderScene scene) => scene is { PropSurfaces: true, PropSunlight: true, Sunlight: not null };

    // Follows SelectPropReceiver, which decides the root signature.
    private void SelectPropSurfaces(D3D12PropCells stream, in RenderScene scene)
    {
        _propsShowSurfaces = stream.HasSurfaceAssets && ShowsPropSurfaces(scene) &&
            _groundLayers != null && TryPreparePropSurfaces(stream);
        if (!_propsShowSurfaces) return;
        ObserveUse(_groundLayers);
        ObserveUse(_groundConstants);
    }

    private bool ShowsPropSurface(in D3D12PropAsset asset) => _propsShowSurfaces && HasPropTexture(asset);

    private bool HasPropTexture(in D3D12PropAsset asset) => asset.Surface < _groundTextureCount || HasLeafTexture(asset);

    private bool HasLeafTexture(in D3D12PropAsset asset) => asset.LeafSurface is { } leaves && (_groundCutouts >> leaves & 1) != 0;

    private bool TryPreparePropSurfaces(D3D12PropCells stream)
    {
        if (_propSurfacesUnavailable) return false;
        try
        {
            Prepare(leaves: false, wind: false);
            if (stream.HasLeafAssets && _groundCutouts != 0)
                Prepare(leaves: true, wind: false);
            if (_propWindFrame.Moving)
                for (var asset = 0; asset < stream.Assets.Length; asset++)
                    if (MovesInWind(asset) && HasPropTexture(stream.Assets[asset]))
                        Prepare(HasLeafTexture(stream.Assets[asset]), wind: true);
            return true;
        }
        catch (GpuNativeException) when (!IsRemoved)
        {
            // Props stay plain as without the option, and later frames do not try again.
            ReleasePropSurfaces();
            _propSurfacesUnavailable = true;
            return false;
        }

        void Prepare(bool leaves, bool wind)
        {
            if (PropSurfacePipeline(leaves, wind) != null) return;
            if ((wind ? _propWindFadePipeline : _propFadePipeline) != null)
                Create(SurfaceVariant(leaves, wind, fade: true));
            Create(SurfaceVariant(leaves, wind, fade: false));
        }

        void Create(PropSurfaceVariant variant)
        {
            ref var pipeline = ref _propSurfacePipelines[(int)variant];
            if (pipeline != null) return;
            bool receives = variant.HasFlag(PropSurfaceVariant.Receiver), fade = variant.HasFlag(PropSurfaceVariant.Fade),
                wind = variant.HasFlag(PropSurfaceVariant.Wind);
            // Each variant has its own set, because a renderer can need one without the others.
            var set = D3D12DeviceSession.AtlasPipelineSet.PropSurface + (int)variant;
            nint shared = 0;
            if (!wind && TryAcquirePeers(set, [], new(ref shared)))
            {
                pipeline = (ID3D12PipelineState*)shared;
                return;
            }
            var root = wind ? receives ? _propWindReceiverRoot : _propWindRoot : receives ? _propReceiverRoot : fade ? _propFadeRoot : _propRoot;
            pipeline = CreateFramePipeline(root, sky: false, shadow: receives, props: true, propFade: fade, propWind: wind, propSurface: true,
                propLeaves: variant.HasFlag(PropSurfaceVariant.Leaves));
            if (!wind) RetainPeers(set, [], [(nint)pipeline]);
        }
    }

    private void ReleasePropSurfaces()
    {
        for (var variant = 0; variant < _propSurfacePipelines.Length; variant++)
        {
            Release(_propSurfacePipelines[variant]);
            _propSurfacePipelines[variant] = null;
        }
        _propsShowSurfaces = false;
    }
}
