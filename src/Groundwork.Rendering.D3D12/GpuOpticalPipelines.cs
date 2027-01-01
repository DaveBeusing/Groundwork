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
        _opticalPipelinePeers.Add((nint)original, (nint)peer);
        _opticalPipelineOriginals.Add((nint)peer, (nint)original);
        // The registry owns both creation references. Owning fields receive a separate reference.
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
        SelectOpticalPipeline(ref _propVolumePipeline, enabled);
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
