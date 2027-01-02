using TerraFX.Interop.DirectX;
using static Groundwork.Rendering.D3D12.GpuNative;

namespace Groundwork.Rendering.D3D12;

internal sealed unsafe partial class GpuDevice
{
    private readonly bool _volumeForegroundOpticalPreview;
    private bool _recordingVolumeForeground;
    private ID3D12PipelineState* _volumeForegroundOpticalPipeline;
    private bool _foregroundPreparationFailed;

    private bool TryReleaseForegroundColor()
    {
        if (_opticalColor == null) return true;
        if (!IsIdle) return false;
        ReleaseOpticalTarget();
        return true;
    }

    private bool TryPrepareVolumeForegroundTarget(GpuTarget target, in RenderSky sky)
    {
        _recordingReducedClouds = false;
        _recordingTemporalClouds = false;
        if (typeof(GpuDevice).Assembly.GetManifestResourceInfo(UsesSceneColor
                ? "SceneColor.VolumeForegroundOptical.ps.dxil" : "VolumeForegroundOptical.ps.dxil") is null)
            return false;
        // The two optional color profiles never coexist. Release only after retirement.
        if (_volumeOpticalColor != null)
        {
            if (!IsIdle) return false;
            ReleaseVolumeOpticalTarget();
        }
        if (!TryPrepareOpticalTarget(target.Width, target.Height, referenceBindings: false)) return false;
        try
        {
            if (!TryPrepareVolumeOpticalBindings()) return false;
            var layered = sky.CloudLayers.HasValue;
            _recordingReducedClouds = RequestsReducedClouds(sky) &&
                TryPrepareReducedClouds(target.Width, target.Height, foreground: true);
            _recordingTemporalClouds = RequestsTemporalClouds(sky) &&
                TryPrepareTemporalClouds(target.Width, target.Height, foreground: true, HasCloudDetail(sky));
            if (layered && !_recordingTemporalClouds && !TryPrepareLayeredClouds(foreground: true, HasCloudDetail(sky))) return false;
            if (!_recordingReducedClouds && !layered) PrepareForegroundPipeline();
            EnsureSkyPipeline();
            return _volumeOpticalMapped != null && _opticalPipelinesAvailable;
        }
        catch (GpuNativeException) when (!IsRemoved)
        {
            return false;
        }
    }

    // Session pipelines of the foreground target scene color, so that every renderer uses the same description.
    private D3D12DeviceSession? ForegroundSession => UsesSceneColor && _volumeForegroundOpticalPreview ? _session : null;

    // The pipelines for the sky, its composite and the scene output also depend on the sky preview.
    private D3D12DeviceSession? SceneColorSession => TwilightPreviewEnabledForTests ? ForegroundSession : null;

    /// <summary>Takes a root signature and its only pipeline from the last renderer of the session. A root that this renderer
    /// already owns has the same description and stays.</summary>
    private static bool TryAcquirePipeline(D3D12DeviceSession? session, ID3D12Device* device,
        D3D12DeviceSession.AtlasPipelineSet set, ref ID3D12RootSignature* root, ref ID3D12PipelineState* pipeline)
    {
        Span<nint> objects = stackalloc nint[2];
        if (session?.TryAcquireAtlasPipelines(device, set, objects) != true) return false;
        if (root == null) root = (ID3D12RootSignature*)objects[0];
        else Release((ID3D12RootSignature*)objects[0]);
        pipeline = (ID3D12PipelineState*)objects[1];
        return true;
    }

    /// <summary>Takes a pipeline without its root signature from the last renderer of the session. Null if there is none.</summary>
    private static ID3D12PipelineState* AcquirePipeline(D3D12DeviceSession? session, ID3D12Device* device,
        D3D12DeviceSession.AtlasPipelineSet set)
    {
        nint pipeline = 0;
        return session?.TryAcquireAtlasPipelines(device, set, new Span<nint>(ref pipeline)) == true
            ? (ID3D12PipelineState*)pipeline : null;
    }

    private void AcquireForegroundPipeline()
    {
        TryAcquirePipeline(ForegroundSession, _device, D3D12DeviceSession.AtlasPipelineSet.VolumeForeground,
            ref _volumeOpticalRoot, ref _volumeForegroundOpticalPipeline);
    }

    private void PrepareForegroundPipeline()
    {
        if (_volumeForegroundOpticalPipeline != null) return;
        _volumeForegroundOpticalPipeline = CreateFramePipeline(_volumeOpticalRoot, sky: true,
            opticalComposite: true, volumeOpticalComposite: true, volumeForegroundOpticalComposite: true);
        ForegroundSession?.RetainAtlasPipelines(_device, D3D12DeviceSession.AtlasPipelineSet.VolumeForeground,
            [(nint)_volumeOpticalRoot, (nint)_volumeForegroundOpticalPipeline]);
    }

    /// <summary>Compiles the foreground pipeline along with the one for sky pixels, while the world loads. Otherwise the
    /// next renderer of the session, such as the globe in a flight, would stop its first image for it.</summary>
    private void PrepareForegroundPipelineForSession()
    {
        if (ForegroundSession is null || _foregroundPreparationFailed) return;
        try
        {
            if (_volumeOpticalRoot == null) AcquireForegroundPipeline();
            if (_volumeOpticalRoot == null) _volumeOpticalRoot = CreateVolumeOpticalRoot();
            PrepareForegroundPipeline();
        }
        catch (GpuNativeException) when (!IsRemoved)
        {
            // This renderer does not need the pipeline. The next one tries again.
            _foregroundPreparationFailed = true;
        }
    }

    private bool TryAdmitForeground(GpuTarget target, in RenderFrame frame, D3D12Renderer? owner, out VolumeOpticalAdmission admission)
    {
        // Over the globe only rays outside every medium keep the plain sky, so its approximation does not matter.
        if (DrawsSessionGlobe(owner)) return TryAdmitSessionGlobe(target, frame, out admission);
        admission = default;
        return UsesVolumeLegacySkyProfile(target, frame) && TryAdmitVolumeOptical(target, frame, owner, out admission, foreground: true);
    }

    // True while no frame could draw a prop: the cells belong to another terrain publication, or the pipeline or the
    // meshes are not loaded. The frame then keeps its sky without props instead of losing both. Its prop pass still
    // initializes and uploads, so this state ends by itself.
    private bool PropsCannotDrawYet(D3D12PropCells stream)
    {
        if (_propUnavailable) return false;
        lock (stream.Gate)
            return PropTerrain is not { } terrain || !CanDrawProps(stream, terrain) ||
                _propPipeline == null || _propMeshes is null || _propMeshCursor != _propMeshes.Length;
    }

    private GpuFrameSubmitResult TryRenderVolumeForeground(GpuTarget target, in RenderFrame frame,
        RenderScene? subsequent, Readback? readback, D3D12Renderer? owner, bool damageReadbackForTests)
    {
        _missesPropMaterials = false;
        var result = TryRenderVolumeForegroundCore(target, frame, subsequent, readback, owner, damageReadbackForTests, retry: true);
        _missesPropMaterials = false;
        return result;
    }

    private GpuFrameSubmitResult TryRenderVolumeForegroundCore(GpuTarget target, in RenderFrame frame,
        RenderScene? subsequent, Readback? readback, D3D12Renderer? owner, bool damageReadbackForTests, bool retry)
    {
        _volumeOpticalOverlapModel = 0;
        _volumeOpticalOverlapObservation = default;
        _volumeOpticalRasterObservation = default;
        _volumeOpticalReason = D3D12VolumeOpticalAdmissionReason.UnsupportedProfile;
        if (!_volumeForegroundOpticalPreview || !_opticalEnabled || !TwilightPreviewEnabledForTests ||
            SkyLookupPrototypeEnabledForTests || SkySolarTableEnabledForTests || subsequent.HasValue ||
            damageReadbackForTests || !TryAdmitForeground(SceneTarget(target), frame, owner, out var admission))
        {
            PublishVolumeOpticalStatus(D3D12OpticalStatus.UnsupportedCoverage, _volumeOpticalReason);
            return TryRenderCore(target, frame, subsequent, readback, owner, damageReadbackForTests);
        }
        if (!TryPrepareVolumeForegroundTarget(SceneTarget(target), frame.Sky!.Value))
        {
            PublishVolumeOpticalStatus(D3D12OpticalStatus.LegacyFallback,
                D3D12VolumeOpticalAdmissionReason.OptionalResourcesUnavailable);
            return TryRenderCore(target, frame, subsequent, readback, owner, damageReadbackForTests);
        }
        _volumeOpticalAdmission = admission;
        _recordingVolumeOptical = true;
        _recordingVolumeForeground = true;
        _recordingForegroundReplay = true;
        SetOpticalPipelineMode(true);
        _volumeOpticalPreparationFailed = false;
        _opticalPreparationFailed = false;
        PublishVolumeOpticalStatus(D3D12OpticalStatus.ReadyRasterForeground,
            D3D12VolumeOpticalAdmissionReason.AdmittedRasterSamples);
        GpuFrameSubmitResult result;
        try { result = TryRenderCore(target, frame, subsequent, readback, owner, damageReadbackForTests); }
        finally
        {
            SetOpticalPipelineMode(false);
            _recordingForegroundReplay = false;
            _recordingVolumeForeground = false;
            _recordingReducedClouds = false;
            _recordingTemporalClouds = false;
            _recordingVolumeOptical = false;
            _volumeOpticalAdmission = default;
        }
        if (!_volumeOpticalPreparationFailed && !_opticalPreparationFailed) return result;
        // A new renderer loads the prop materials over several frames. Until then the frame draws no props and keeps
        // its sky. Nothing is recorded yet, so take a new admission without the bounds of the props.
        if (_missesPropMaterials && !admission.OmitsProps && _propMaterialLoadFrames > 0)
        {
            _propMaterialLoadFrames--;
            return TryRenderVolumeForegroundCore(target, frame, subsequent, readback, owner, damageReadbackForTests, retry);
        }
        // After the last such frame a retry must admit the props again.
        if (!admission.OmitsProps) _missesPropMaterials = false;
        // Props can change while the frame is recorded, above all while they load. Take the new cut once,
        // so that the sky does not switch for single frames.
        if (retry && (admission.OmitsProps || admission.Props is { } props && !props.Stream.MatchesOpticalSnapshot(props,
                admission.Coverage.Descriptor.WorldId, admission.Coverage.Terrain)))
            return TryRenderVolumeForegroundCore(target, frame, subsequent, readback, owner, damageReadbackForTests, retry: false);
        // Rejected paired lists were never executed. Fallback rebuilds the complete legacy frame.
        PublishVolumeOpticalStatus(D3D12OpticalStatus.LegacyFallback,
            D3D12VolumeOpticalAdmissionReason.OpaqueBindingsUnavailable);
        return TryRenderCore(target, frame, subsequent, readback, owner, damageReadbackForTests);
    }
}
