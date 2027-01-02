using TerraFX.Interop.DirectX;
using static Groundwork.Rendering.D3D12.GpuNative;
using static TerraFX.Interop.Windows.Windows;

namespace Groundwork.Rendering.D3D12;

internal sealed unsafe partial class GpuDevice
{
    private const int OpticalPipelineLimit = 32;
    private readonly Dictionary<nint, nint> _opticalPipelinePeers = new(OpticalPipelineLimit);
    private readonly Dictionary<nint, nint> _opticalPipelineOriginals = new(OpticalPipelineLimit);
    private bool _recordingOptical;
    internal Func<int?>? OpticalPipelineCreationFailureForTests;
    private bool _opticalPipelinesAvailable = true;

    private ID3D12PipelineState* PrepareOpticalPipelinePeer(ID3D12PipelineState* original,
        D3D12_GRAPHICS_PIPELINE_STATE_DESC description, string pixelShader)
    {
        if (!_opticalEnabled || _volumeOpticalOnly || description.NumRenderTargets != 1)
            return original;
        if (_opticalPipelinePeers.Count >= OpticalPipelineLimit)
        {
            _opticalPipelinesAvailable = false;
            return original;
        }
        description.RTVFormats[0] = DXGI_FORMAT.DXGI_FORMAT_R32G32B32A32_FLOAT;
        ID3D12PipelineState* peer = null;
        var injected = OpticalPipelineCreationFailureForTests?.Invoke();
        var result = injected is { } failure ? new TerraFX.Interop.Windows.HRESULT(failure) :
            CreateGraphicsState(&description, &peer, pixelShader);
        if (result.Value < 0)
        {
            Release(peer);
            _opticalPipelinesAvailable = false;
            return original;
        }
        return RegisterOpticalPeer(original, peer);
    }

    // Session pipelines with an optical peer. Both formats of the pair follow from these options.
    private D3D12DeviceSession? PeerSession => _opticalEnabled && !_volumeOpticalOnly ? SceneColorSession : null;

    /// <summary>Takes root signatures, and then pairs of a pipeline and its optical peer, from the last renderer of the session.
    /// The registry owns each pair, and the destination gets the pipeline of the current mode.</summary>
    private bool TryAcquirePeers(D3D12DeviceSession.AtlasPipelineSet set, Span<nint> roots, Span<nint> pipelines)
    {
        if (_opticalPipelinePeers.Count + pipelines.Length > OpticalPipelineLimit)
            return false;
        Span<nint> objects = stackalloc nint[roots.Length + 2 * pipelines.Length];
        if (PeerSession?.TryAcquireAtlasPipelines(_device, set, objects) != true)
            return false;
        objects[..roots.Length].CopyTo(roots);
        for (var index = 0; index < pipelines.Length; index++)
            pipelines[index] = (nint)RegisterOpticalPeer((ID3D12PipelineState*)objects[roots.Length + 2 * index],
                (ID3D12PipelineState*)objects[roots.Length + 2 * index + 1]);
        return true;
    }

    /// <summary>Leaves the same objects to the session. A pipeline without a peer keeps the whole set with this renderer.</summary>
    private void RetainPeers(D3D12DeviceSession.AtlasPipelineSet set, ReadOnlySpan<nint> roots, ReadOnlySpan<nint> pipelines)
    {
        if (PeerSession is not { } session)
            return;
        Span<nint> objects = stackalloc nint[roots.Length + 2 * pipelines.Length];
        roots.CopyTo(objects);
        for (var index = 0; index < pipelines.Length; index++)
        {
            var original = _opticalPipelineOriginals.GetValueOrDefault(pipelines[index], pipelines[index]);
            if (!_opticalPipelinePeers.TryGetValue(original, out var peer))
                return;
            objects[roots.Length + 2 * index] = original;
            objects[roots.Length + 2 * index + 1] = peer;
        }
        session.RetainAtlasPipelines(_device, set, objects);
    }

    // The registry owns both references of the caller. Owning fields receive a separate reference.
    private ID3D12PipelineState* RegisterOpticalPeer(ID3D12PipelineState* original, ID3D12PipelineState* peer)
    {
        if (_opticalPipelinePeers.TryAdd((nint)original, (nint)peer))
            _opticalPipelineOriginals.Add((nint)peer, (nint)original);
        else
        {
            // This renderer took the same session pair before, and the registry still owns it.
            Release(original);
            Release(peer);
        }
        var selected = _recordingOptical && (!_recordingVolumeOptical || _recordingVolumeForeground) ? peer : original;
        selected->AddRef();
        return selected;
    }

    private void SelectOpticalPipeline(ref ID3D12PipelineState* pipeline, bool enabled)
    {
        if (pipeline == null) return;
        var peers = enabled ? _opticalPipelinePeers : _opticalPipelineOriginals;
        if (peers.TryGetValue((nint)pipeline, out var selected))
        {
            var next = (ID3D12PipelineState*)selected;
            next->AddRef();
            Release(pipeline);
            pipeline = next;
        }
    }

    private void SetOpticalPipelineMode(bool enabled)
    {
        if (_recordingOptical == enabled) return;
        SelectOpticalPipeline(ref _pipeline, enabled);
        SelectOpticalPipeline(ref _normalPipeline, enabled);
        SelectOpticalPipeline(ref _pbrPipeline, enabled);
        SelectOpticalPipeline(ref _pbrShadowPipeline, enabled);
        SelectOpticalPipeline(ref _terrainAppearancePipeline, enabled);
        SelectOpticalPipeline(ref _terrainAppearanceShadowPipeline, enabled);
        SelectOpticalPipeline(ref _terrainSingleAxisPipeline, enabled);
        SelectOpticalPipeline(ref _texturePipeline, enabled);
        SelectOpticalPipeline(ref _textureNormalPipeline, enabled);
        SelectOpticalPipeline(ref _textureShadowPipeline, enabled);
        SelectOpticalPipeline(ref _textureShadowNormalPipeline, enabled);
        SelectOpticalPipeline(ref _propPipeline, enabled);
        SelectOpticalPipeline(ref _propWindPipeline, enabled);
        SelectOpticalPipeline(ref _propWindFadePipeline, enabled);
        SelectOpticalPipeline(ref _propWindReceiverPipeline, enabled);
        SelectOpticalPipeline(ref _propWindReceiverFadePipeline, enabled);
        SelectOpticalPipeline(ref _transparentPropPipeline, enabled);
        SelectOpticalPipeline(ref _propMaterialPipeline, enabled);
        SelectOpticalPipeline(ref _propFadePipeline, enabled);
        SelectOpticalPipeline(ref _propReceiverPipeline, enabled);
        SelectOpticalPipeline(ref _propReceiverFadePipeline, enabled);
        SelectOpticalPipeline(ref _propSurfacePipeline, enabled);
        SelectOpticalPipeline(ref _propSurfaceFadePipeline, enabled);
        SelectOpticalPipeline(ref _propReceiverSurfacePipeline, enabled);
        SelectOpticalPipeline(ref _propReceiverSurfaceFadePipeline, enabled);
        SelectOpticalPipeline(ref _propLeafPipeline, enabled);
        SelectOpticalPipeline(ref _propLeafFadePipeline, enabled);
        SelectOpticalPipeline(ref _propReceiverLeafPipeline, enabled);
        SelectOpticalPipeline(ref _propReceiverLeafFadePipeline, enabled);
        SelectOpticalPipeline(ref _propMaterialFadePipeline, enabled);
        SelectOpticalPipeline(ref _shadowColorPipeline, enabled);
        SelectOpticalPipeline(ref _shadowNormalPipeline, enabled);
        _recordingOptical = enabled;
    }

    private void ReleaseOpticalPipelinePeers()
    {
        foreach (var pair in _opticalPipelinePeers)
        {
            Release((ID3D12PipelineState*)pair.Key);
            Release((ID3D12PipelineState*)pair.Value);
        }
        _opticalPipelinePeers.Clear();
        _opticalPipelineOriginals.Clear();
    }
}
