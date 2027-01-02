using System.Diagnostics;
using Groundwork.Core;
using Groundwork.Platform.Windows;
using Groundwork.Voxels;

namespace Groundwork.Rendering.D3D12;

public sealed partial class D3D12Renderer
{
    // Tests opt in before startup. The callback observes the exact retired back buffer
    // submitted to DXGI, together with the sequence and installed volume generation.
    internal Action<ulong, ulong, OffscreenFrame>? VolumePresentReadbackForTests { private get; init; }
    internal Action<ulong, ulong, ulong, OffscreenFrame>? AppearancePresentReadbackForTests { private get; init; }
    internal Action<ulong, ulong, ulong, OffscreenFrame>? PlanetAppearanceReadbackForTests { private get; init; }
    internal Action<D3D12Renderer>? BeforeRetrySelectionForTests { private get; init; }
    internal Action<bool, EventWaitHandle>? OwnerRetirementWaitForTests { private get; init; }
    internal bool? TwilightPreviewForTests { private get; init; }
    internal Func<long>? FirstContentTimestampForTests { private get; init; }

    private D3D12PropCells? _props;
    // The render owner sets this only during the synchronous submit attempt for that registration.
    private FirstContentRetry? _submittingFirstContentRetry;
    private RecordedAppearance? _recordedAppearance;
    private RecordedPlanetAppearance? _recordedPlanetAppearance;
    private ulong _nextAppearanceSubmission;

    private readonly record struct AppearanceSubmission(ulong Identity, AcknowledgedVolumeView View, ulong LatestTakenSequence);
    private readonly record struct RecordedAppearance(AppearanceSubmission Submission, D3D12TextureView TextureView,
        D3D12TextureTicket? TextureTicket, GpuTerrainMaterialSet? Materials);
    private readonly record struct PlanetAppearanceSubmission(ulong Identity, RenderFrame Frame, D3D12TextureView View);
    private readonly record struct RecordedPlanetAppearance(PlanetAppearanceSubmission Submission,
        D3D12TextureTicket? TextureTicket, GpuTerrainMaterialSet? Materials);

    private long FirstContentTimestamp() => FirstContentTimestampForTests?.Invoke() ?? Stopwatch.GetTimestamp();

    /// <summary>Bind a dedicated prop stream before starting a volume renderer.</summary>
    public void AttachPropCells(D3D12PropCells stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        lock (_lifecycle)
        lock (stream.Gate)
        {
            if (_volume is null || _threadStarted || Stopping || _props is not null || stream.Attached || stream.Closed)
                throw new InvalidOperationException("Attach a fresh prop stream before starting a volume renderer.");
            stream.BindWorld(_volume.WorldIdentity);
            stream.Attached = true;
            _props = stream;
        }
    }

    // An ultrawide display has 5120 pixels per row. A window beyond the limit suspends the surface.
    private const int MaximumExtent = 8192;
    private const int ProgressPollMilliseconds = 10;
    private static readonly TimeSpan OcclusionInterval = TimeSpan.FromMilliseconds(100);

    private enum OptionalVisualWork { None, FirstUseTexture, TextureRefinement, Props }

    private struct OptionalVisualArbitration
    {
        private bool _propsDue;
        private int _firstUseTurns;
        private D3D12TextureView? _yieldedRefinement;
        private const int FirstUseWeight = 2;

        internal OptionalVisualWork Select(D3D12TextureView view, bool firstUse, bool refinement, bool props)
        {
            if (!refinement || _yieldedRefinement != view)
                _yieldedRefinement = null;

            if (props && (_propsDue || (!firstUse && !refinement)))
                return OptionalVisualWork.Props;
            if (firstUse && (!refinement || _firstUseTurns < FirstUseWeight))
                return OptionalVisualWork.FirstUseTexture;
            return refinement ? OptionalVisualWork.TextureRefinement : OptionalVisualWork.None;
        }

        internal readonly bool RefinementNeedsYield(D3D12TextureView view) => _yieldedRefinement != view;

        internal void RecordRefinementYield(D3D12TextureView view) => _yieldedRefinement = view;

        internal void Consume(OptionalVisualWork work, bool propsEligible)
        {
            if (work == OptionalVisualWork.TextureRefinement)
                _yieldedRefinement = null;
            if (work == OptionalVisualWork.Props)
            {
                _propsDue = false;
                return;
            }

            // Texture-only or suspended turns cannot erase a prop's next compatible turn.
            _propsDue |= propsEligible;
            _firstUseTurns = work == OptionalVisualWork.FirstUseTexture
                ? Math.Min(_firstUseTurns + 1, FirstUseWeight) : 0;
        }
    }

    private void RunOwner(RendererWatchdog watchdog)
    {
        IRuntimeWorkLease? lifetime = null;
        WindowsPresentationTargetLease? target = null;
        GpuDevice? gpu = null;
        WindowsSwapChain? chain = null;
        var stage = RendererStage.Startup;
        ulong? frameSequence = null;

        try
        {
            if (Stopping)
                return;

            lifetime = _ownership.TryTrack(this)
                ?? throw new InvalidOperationException("The runtime denied the renderer's lifetime lease.");
            target = _window.TryAcquirePresentationTarget()
                ?? throw new InvalidOperationException("An open and unattached Windows presentation target is required.");
            if (ShouldStop(target) || !watchdog.TryAdvance(stage))
                return;

            gpu = new GpuDevice(_useWarp, _diagnosticsOptions.EnableDebugLayer, _diagnosticsOptions.EnableDred,
                retirementHooks: _retirementHooks, region: Interlocked.Exchange(ref _initialGeometry, null),
                session: _deviceSession, resourceDiagnostics: _resourceDiagnostics,
                twilightPreview: RequiresCurrentWorldOpticalCoverage && (_diagnosticsOptions.VolumeAuroraPreview || _diagnosticsOptions.VolumeForegroundOpticalPreview)
                    ? true : TwilightPreviewForTests,
                deferVolumeTerrainPipeline: _volume is not null, sessionOrbitalMeshes: _sessionOrbitalMeshes,
                orbitalCapture: _diagnosticsOptions.OrbitalCapture,
                opticalPreview: RequiresCurrentWorldOpticalCoverage ? (_diagnosticsOptions.VolumeAuroraPreview || _diagnosticsOptions.VolumeForegroundOpticalPreview) : null,
                volumeOpticalOnly: RequiresCurrentWorldOpticalCoverage && !_diagnosticsOptions.VolumeForegroundOpticalPreview,
                propMipTailPreview: _diagnosticsOptions.PropMipTailPreview,
                terrainMipTailPreview: _diagnosticsOptions.TerrainMipTailPreview,
                sceneColorOutput: _diagnosticsOptions.SceneColorOutput, pipelineTrace: _diagnosticsOptions.PipelineTrace,
                groundTextures: _diagnosticsOptions.GroundTextures,
                volumeForegroundOpticalPreview: RequiresCurrentWorldOpticalCoverage && _diagnosticsOptions.VolumeForegroundOpticalPreview);
            if (_diagnosticsOptions.EnablePropMeasurements || _diagnosticsOptions.FrameMeasurements is not null)
                gpu.EnablePropMeasurements(_volumeEpoch == 0 ? 1UL : _volumeEpoch, _diagnosticsOptions.FrameMeasurements is not null);
            Volatile.Write(ref _observedGpu, gpu);
            gpu.PropStream = _props;
            if (_fixedTextureQualificationView.IsValid &&
                !(gpu.DebugLayerEnabled && gpu.DredEnabled && gpu.HasResourceDiagnostics))
                throw new InvalidOperationException("The native qualification requires active Debug Layer, DRED and resource snapshots.");
            if (_textures is { } textures)
                _textureOwner = new(textures, gpu);
            Volatile.Write(ref _diagnostics, new D3D12DiagnosticsSnapshot(gpu.Adapter, gpu.DebugLayerEnabled,
                gpu.DredEnabled, null, null));
            var snapshot = target.Read();
            if (IsDrawable(snapshot) && ApplySurface(gpu, target, watchdog, stage, ref chain) == SurfaceApplication.Denied && !ShouldStop(target))
                throw new InvalidOperationException("The runtime denied initial swap-chain admission.");

            if (!watchdog.Complete() || ShouldStop(target))
                return;
            lock (_lifecycle)
            {
                if (Stopping || target.Revoked.IsCompleted)
                    return;

                _admission.TrySetSurface(chain is null ? RenderSurfaceState.Suspended : RenderSurfaceState.Drawable,
                    chain?.Width ?? 0, chain?.Height ?? 0);
                _admission.MarkRunning();
                Volatile.Write(ref _startupSucceeded, true);
                _ready.TrySetResult();
            }

            RunFrames(gpu, target, watchdog, ref chain, ref stage, ref frameSequence);
        }
        catch (Exception error)
        {
            // A revoked HWND can invalidate an operation between the grant and handle access.
            var destroyed = target?.Revoked.IsCompletedSuccessfully == true &&
                target.Revoked.Result == PresentationTargetRevocation.NativeDestroyed;
            var removed = gpu?.RemovedReason;
            ObserveTerminalGpuCustody(gpu, removed);
            if ((!Stopping && _meshRuntimeFence is not { IsOpen: false }) || destroyed)
            {
                Fail(stage, error, removed < 0 ? removed : null, frameSequence);
            }
            else
            {
                _admission.RecordCleanupFault(new RenderFaultSummary((uint)RendererStage.Cleanup,
                    error.HResult, null, frameSequence), incomplete: false);
            }
        }
        finally
        {
            _initialGeometry = null;
            _props?.Close();
            CloseAdmission();
            _textures?.Close();
            _ready.TrySetResult();
            SettleOwner(gpu, chain, target, lifetime, watchdog);
        }
    }

    private void RunFrames(GpuDevice gpu, WindowsPresentationTargetLease target, RendererWatchdog watchdog,
        ref WindowsSwapChain? chain, ref RendererStage stage, ref ulong? frameSequence)
    {
        Task? targetChange = null;
        RenderFrame? current = null;
        var redraw = false;
        var appearancePending = false;
        var pendingRetirement = false;
        RenderFrame? volumePresented = null;
        (ulong Identity, ulong Sequence, ulong Generation)? planetPresented = null;
        AppearanceSubmission? appearancePresented = null;
        FirstContentRetry? retry = null;
        var executedFirst = 0UL;
        var occluded = false;
        var lastProbe = 0L;
        var visualArbitration = new OptionalVisualArbitration();
        var servicedTextureBeforeFrame = false;
        var awaitingReturnMask = _volume is not null && gpu.UseNeutralAtlasReturnMask &&
            _deviceSession?.FollowsRetiredOrbitalPresent() == true;
        var neutralReturnMaskSequence = 0UL;
        var interfaces = new InterfaceSchedule();
        int? rejectedWakes = null;

        while (!ShouldStop(target))
        {
            CollectPropMeasurements(gpu);
            var snapshot = target.Read();
            ObserveTargetChanges(target, snapshot.Revision, ref targetChange);

            if (pendingRetirement)
            {
                stage = RendererStage.Retire;
                if (gpu.IsRemoved)
                    throw new InvalidOperationException("The Direct3D 12 device was removed before frame retirement.");
                if (!gpu.IsIdle)
                {
                    // A superseding mask can be in flight while an old retry expires.
                    // Its deadline cannot bypass retirement or make the fence poll spin.
                    _wake!.WaitOne(ProgressPollMilliseconds);
                    continue;
                }

                // Collect after the idle observation too: the fence may have completed
                // since the loop's first poll, and no further frame need arrive.
                CollectPropMeasurements(gpu);
                if (!watchdog.Complete())
                    break;
                pendingRetirement = false;
                if (ShouldStop(target))
                    break;
                if (_materialReadbackSequence is not 0)
                {
                    var captured = _materialReadbackSequence;
                    _materialReadbackSequence = 0;
                    D3D12ResourceSnapshot evidence = default;
                    if (_resourceDiagnostics?.TryRead(out evidence) != true || chain is null)
                        throw new InvalidOperationException("Material retirement evidence is unavailable.");
                    // A declined Present still retires its draw, but cannot produce a successful capture.
                    var targetRevision = target.Read().Revision;
                    if (ValidateMaterialRetirement(captured, _materialReadbackChain, _materialReadbackTargetRevision,
                        chain.TraceLifetime, targetRevision, evidence))
                        _materialReadback!.Complete(captured, gpu.ReadRetiredPresent(), chain.TraceLifetime,
                            targetRevision, evidence.DrawFence, evidence.PresentFence);
                }
                if (volumePresented is { } retired)
                {
                    var acknowledgedMask = RecordRetiredVolumeFrame(retired);
                    if (awaitingReturnMask && acknowledgedMask)
                    {
                        awaitingReturnMask = false;
                        neutralReturnMaskSequence = retired.Sequence;
                    }
                    // A held orbital image replaces the return mask. Later masks keep their sky.
                    awaitingReturnMask &= !retired.Scene.HasValue;
                    if (retired.Scene.HasValue && VolumePresentReadbackForTests is { } capture)
                        capture(retired.Sequence, _volumeInstalled!.Info.Generation, gpu.ReadRetiredPresent());
                    volumePresented = null;
                }
                if (appearancePresented is { } painted)
                {
                    if (AppearancePresentReadbackForTests is not null || VolumePresentReadbackForTests is not null)
                    {
                        var pixels = gpu.ReadRetiredPresent();
                        var sequence = painted.View.Frame.Sequence;
                        var generation = painted.View.Registration.Info.Generation;
                        AppearancePresentReadbackForTests?.Invoke(painted.Identity, sequence, generation, pixels);
                        VolumePresentReadbackForTests?.Invoke(sequence, generation, pixels);
                    }
                    appearancePresented = null;
                }
                if (planetPresented is { } orbit)
                {
                    PlanetAppearanceReadbackForTests?.Invoke(orbit.Identity, orbit.Sequence, orbit.Generation, gpu.ReadRetiredPresent());
                    planetPresented = null;
                }
            }

            if (_textureOwner is { HasSubmittedCopy: true } textures)
            {
                stage = RendererStage.TextureUpload;
                if (!textures.TryRetire(CurrentTextureView()))
                {
                    // Texture copies have their own progress deadline and retire
                    // independently of camera, simulation and surface events.
                    _wake!.WaitOne(ProgressPollMilliseconds);
                    continue;
                }
                PublishTextureDiagnostics(gpu);
                if (!watchdog.Complete())
                    break;
            }

            if (retry is { } waiting && (!CanRetryFirstContent(waiting.Frame) ||
                waiting.IsExpired(FirstContentTimestamp(), _operationTimeout)))
            {
                SettleRejectedRegistration(gpu, waiting.Frame);
                if (current?.Sequence == waiting.Frame.Frame)
                {
                    current = null;
                    redraw = false;
                }
                retry = null;
            }

            if (!ServiceVolumeStage(gpu, watchdog, ref stage))
                break;

            if (!IsDrawable(snapshot))
            {
                SetSurface(RenderSurfaceState.Suspended, chain);
                redraw |= current.HasValue;
                NoticeTextureChanges();
                var work = SelectOptionalVisualWork(ref visualArbitration, gpu, target, retry, null, out _, out _);
                if (!ServiceOptionalTextures(gpu, target, watchdog, retry, ref stage, work, out var spentTurn))
                    break;
                if (spentTurn)
                    visualArbitration.Consume(work, propsEligible: false);
                WaitForFrame(_textureOwner is { HasSubmittedCopy: true }
                    ? ProgressPollMilliseconds : Timeout.Infinite);
                continue;
            }

            if (chain is null || !Matches(snapshot, chain))
            {
                stage = RendererStage.Resize;
                if (!watchdog.Begin(stage, null, _operationTimeout))
                    break;
                var applied = ApplySurface(gpu, target, watchdog, stage, ref chain);
                if (!watchdog.Complete())
                    break;
                if (applied != SurfaceApplication.Applied)
                {
                    WaitForFrame(ProgressPollMilliseconds);
                    continue;
                }

                occluded = false;
                redraw |= current.HasValue;
                rejectedWakes = null;
            }

            if (ShouldStop(target))
                break;

            if (occluded)
            {
                SetSurface(RenderSurfaceState.Suspended, chain);
                if (Stopwatch.GetElapsedTime(lastProbe) < OcclusionInterval)
                {
                    WaitForFrame(ProgressPollMilliseconds);
                    continue;
                }

                lastProbe = Stopwatch.GetTimestamp();
                stage = RendererStage.Visibility;
                if (!watchdog.Begin(stage, null, _operationTimeout))
                    break;
                occluded = TryPresent(target, chain!, watchdog, testOnly: true) != PresentResult.Presented;
                if (!watchdog.Complete())
                    break;
                if (occluded)
                    continue;
                redraw |= current.HasValue;
                rejectedWakes = null;
            }

            SetSurface(RenderSurfaceState.Drawable, chain);
            var ownerFrameBegin = _diagnosticsOptions.FrameMeasurements is not null ? Stopwatch.GetTimestamp() : 0;
            if (retry.HasValue)
                BeforeRetrySelectionForTests?.Invoke(this);
            if (_admission.TryTakeLatest(out var latest))
            {
                current = latest;
                redraw = true;
            }

            NoticeTextureChanges();

            if (_admission.MeshRegionReplacement is { } meshes && meshes.TryTake(out var candidate))
            {
                stage = RendererStage.MeshReplacement;
                frameSequence = current?.Sequence;
                if (!watchdog.Begin(stage, frameSequence, _operationTimeout))
                    break;
                var installed = TryInstallMesh(gpu, target, chain!, watchdog, meshes, candidate);
                if (!watchdog.Complete() || ShouldStop(target))
                    break;
                if (installed && candidate.Frame is { } pairedFrame)
                    current = pairedFrame;
                redraw |= installed;

                // Frames can arrive while the upload is in progress, including
                // a clear-only frame. Preserve the normal latest-only order.
                if (_admission.TryTakeLatest(out latest))
                {
                    current = latest;
                    redraw = true;
                }
                if (!redraw)
                {
                    WaitForFrame(ProgressPollMilliseconds);
                    continue;
                }
            }

            // With this hold the image of the orbital renderer is the one in the window, as if this renderer had drawn it.
            if (Volatile.Read(ref _holdsOrbitalImage) && gpu.KeepInheritedSceneImage())
                interfaces.Inherit();

            // Only a wake for the scene can change the answer to a rejected frame. The interface wakes the owner as well.
            var sceneRejected = retry.HasValue && rejectedWakes == Volatile.Read(ref _wakes);
            // No scene can follow now, so a changed interface gets a frame of its own. It repeats the image in the window.
            // Sequences, confirmations and a hold see nothing of it. A scene that can be drawn always goes first, because
            // on a slow display an interface that changes all the time would take every frame.
            if ((!redraw || sceneRejected) && gpu.HasPresentedSceneImage && !gpu.InterfaceUnavailable &&
                Volatile.Read(ref _userInterfaceSet) && Volatile.Read(ref _userInterface) is var changed && interfaces.IsDue(changed, Stopwatch.GetTimestamp()))
            {
                if (!chain!.CanBeginFrame())
                {
                    WaitForFrame(ProgressPollMilliseconds, chain);
                    continue;
                }
                stage = RendererStage.Submit;
                frameSequence = null;
                if (!watchdog.Begin(stage, null, _operationTimeout))
                    break;
                var drawn = TrySubmitInterface(gpu, target, chain, watchdog, changed);
                if (drawn != GpuFrameSubmitResult.Submitted)
                {
                    if (!watchdog.Complete())
                        break;
                    if (drawn == GpuFrameSubmitResult.Rejected)
                        interfaces.Show(changed); // The next scene or the next change brings it.
                    else
                        WaitForFrame(ProgressPollMilliseconds);
                    continue;
                }
                pendingRetirement = true;
                stage = RendererStage.Present;
                var shown = TryPresent(target, chain, watchdog, testOnly: false);
                if (!watchdog.TryAdvance(RendererStage.Retire))
                    break;
                gpu.WakeOnQueueRetirement(_wake!);
                if (shown == PresentResult.Presented)
                    interfaces.Show(changed);
                else if (shown == PresentResult.Occluded)
                {
                    occluded = true;
                    lastProbe = Stopwatch.GetTimestamp();
                }
                continue;
            }

            if (sceneRejected)
            {
                WaitForFrame(InterfaceWait());
                continue;
            }
            rejectedWakes = null;

            var normalFrame = redraw ? current : null;
            var latestTakenSequence = current?.Sequence ?? 0;
            var appearanceView = normalFrame is null && appearancePending && !retry.HasValue
                ? CurrentAcknowledgedAppearanceView(latestTakenSequence) : null;
            var planetCut = normalFrame is null && appearancePending &&
                (_planetTerrain || _sessionOrbitTextureView.IsValid) && current is { Scene: not null } &&
                CanRedrawPlanetAppearance(latestTakenSequence) ? CurrentPlanetTextureView() : default;
            if ((normalFrame ?? appearanceView?.Frame ?? (planetCut.IsValid ? current : null)) is not { } frame)
            {
                servicedTextureBeforeFrame = false;
                var work = SelectOptionalVisualWork(ref visualArbitration, gpu, target, retry, null, out _, out _);
                if (!ServiceOptionalTextures(gpu, target, watchdog, retry, ref stage, work, out var spentTurn))
                    break;
                if (spentTurn)
                    visualArbitration.Consume(work, propsEligible: false);
                WaitForFrame(_textureOwner is { HasSubmittedCopy: true }
                    ? ProgressPollMilliseconds : InterfaceWait());
                continue;
            }

            if (!appearanceView.HasValue && !CanDrawVolume(frame))
            {
                if (GetUnpresentedRegistration(frame) is { } revoked)
                {
                    SettleRejectedRegistration(gpu, revoked);
                    ClearRetry(revoked);
                }
                redraw = false;
                servicedTextureBeforeFrame = false;
                continue;
            }

            if (!chain!.CanBeginFrame())
            {
                // The existing slot signal can become ready before the progress poll.
                // Owner work still wins and the normal loop revalidates the target.
                WaitForFrame(ProgressPollMilliseconds, chain);
                continue;
            }

            var visualWork = OptionalVisualWork.None;
            D3D12TextureView? refinementYield = null;
            if (!servicedTextureBeforeFrame && frame.Scene is { } scene)
            {
                visualWork = SelectOptionalVisualWork(ref visualArbitration, gpu, target, retry, scene,
                    out var propsEligible, out var textureView);
                if (gpu.TwilightPreviewEnabledForTests && visualWork == OptionalVisualWork.TextureRefinement && normalFrame.HasValue &&
                    visualArbitration.RefinementNeedsYield(textureView))
                {
                    // Draw the queued frame with its resident mip before replacing that mip.
                    refinementYield = textureView;
                    visualWork = propsEligible ? OptionalVisualWork.Props : OptionalVisualWork.None;
                }
                else if (visualWork is OptionalVisualWork.FirstUseTexture or OptionalVisualWork.TextureRefinement)
                {
                    if (!ServiceOptionalTextures(gpu, target, watchdog, retry, ref stage, visualWork, out var spentTurn))
                        break;
                    if (spentTurn)
                    {
                        visualArbitration.Consume(visualWork, propsEligible);
                        servicedTextureBeforeFrame = true;
                        // Retirement, terrain staging, and newest-frame selection all run
                        // again before recording the draw that follows this copy.
                        continue;
                    }
                    visualWork = propsEligible ? OptionalVisualWork.Props : OptionalVisualWork.None;
                }
            }

            AppearanceSubmission? appearance = appearanceView is { } acknowledged
                ? new(checked(++_nextAppearanceSubmission), acknowledged, latestTakenSequence) : null;
            PlanetAppearanceSubmission? planetAppearance = planetCut.IsValid
                ? new(checked(++_nextAppearanceSubmission), frame, planetCut) : null;
            var appearanceOnly = appearance.HasValue || planetAppearance.HasValue;
            frameSequence = appearanceOnly ? null : frame.Sequence;
            stage = RendererStage.Submit;
            if (!watchdog.Begin(stage, frameSequence, _operationTimeout))
                break;

            var firstContent = appearanceOnly ? null : GetUnpresentedRegistration(frame);
            var selectedRetry = retry is { } pending && ReferenceEquals(pending.Frame, firstContent) ? pending : (FirstContentRetry?)null;
            var allowPropUploads = !servicedTextureBeforeFrame || retry.HasValue || HasProtectedTextureCompetition();
            // Admission already validated the original sky. The movement-held return mask
            // uses its submitted clear color through the first acknowledgement and any redraw.
            if (frame.Scene is null && (awaitingReturnMask || frame.Sequence == neutralReturnMaskSequence))
                frame = frame with { Sky = null };
            var wakes = Volatile.Read(ref _wakes);
            GpuFrameSubmitResult submission;
            if (_diagnosticsOptions.FrameMeasurements is not null)
            {
                gpu.BeginOwnerFrameMeasurement(ownerFrameBegin);
                try { submission = TrySubmitFrame(gpu, target, chain, watchdog, frame, selectedRetry, appearance, planetAppearance, allowPropUploads); }
                finally { gpu.CompleteOwnerFrameMeasurement(frame.Sequence, Stopwatch.GetTimestamp()); }
            }
            else submission = TrySubmitFrame(gpu, target, chain, watchdog, frame, selectedRetry, appearance, planetAppearance, allowPropUploads);
            if (submission != GpuFrameSubmitResult.Submitted)
            {
                if (!watchdog.Complete())
                    break;
                if (appearanceOnly)
                {
                    // Keep one coalesced invalidation. A native busy result polls
                    // for GPU availability; a rejected cut waits for producer work.
                    WaitForFrame(submission == GpuFrameSubmitResult.Busy
                        ? ProgressPollMilliseconds : InterfaceWait());
                    continue;
                }
                _admission.RecordSkipped();
                if (submission == GpuFrameSubmitResult.Rejected)
                {
                    if (firstContent is not null && executedFirst != frame.Sequence && CanRetryFirstContent(firstContent))
                    {
                        if (retry is { } previous && !ReferenceEquals(previous.Frame, firstContent))
                            SettleRejectedRegistration(gpu, previous.Frame);
                        retry = selectedRetry?.RejectAgain() ?? new FirstContentRetry(firstContent, FirstContentTimestamp(), 1);
                        if (retry.Value.IsExpired(FirstContentTimestamp(), _operationTimeout))
                            continue;
                        // Retry on a real owner wake or settle on the monotonic deadline. Avoid
                        // a normal progress poll that would run the rejected plan repeatedly.
                        rejectedWakes = wakes;
                        WaitForFrame(InterfaceWait());
                    }
                    else
                    {
                        if (firstContent is not null)
                        {
                            SettleRejectedRegistration(gpu, firstContent);
                            ClearRetry(firstContent);
                        }
                        redraw = false;
                    }
                }
                else
                    WaitForFrame(ProgressPollMilliseconds);
                continue;
            }

            servicedTextureBeforeFrame = false;
            if (visualWork == OptionalVisualWork.Props)
                visualArbitration.Consume(visualWork, propsEligible: true);

            if (firstContent is not null)
            {
                executedFirst = frame.Sequence;
                ClearRetry(firstContent);
            }
            pendingRetirement = true;
            stage = RendererStage.Present;
            var result = TryPresent(target, chain, watchdog, testOnly: false);
            if (!watchdog.TryAdvance(RendererStage.Retire))
                break;
            // Present can be declined after a draw. In that case the draw fence is last.
            gpu.WakeOnQueueRetirement(_wake!);
            if (result == PresentResult.Presented)
            {
                gpu.KeepPresentedSceneImage();
                interfaces.Show(gpu.CurrentInterface);
                _presentedSessionOrbitalScene |= frame.Scene.HasValue && (_sessionOrbitalMeshes || _sessionOrbitTextureView.IsValid);
                gpu.ConfirmPropPresentation(frame.Sequence);
                if (refinementYield is { } yieldedView)
                    visualArbitration.RecordRefinementYield(yieldedView);
                if (appearance is { } presented)
                    appearancePresented = presented;
                else if (planetAppearance is { } planet)
                {
                    if (PlanetAppearanceReadbackForTests is not null)
                        planetPresented = (planet.Identity, frame.Sequence, planet.View.CoverageGeneration);
                }
                else if (_volume is not null)
                    volumePresented = frame;
                else if (frame.Scene.HasValue && _admission.MeshRegionReplacement is { } meshAdmission)
                {
                    var generation = meshAdmission.ReadMeshReplacement().InstalledGeneration;
                    meshAdmission.RecordPresented(frame.Sequence, generation);
                    if (PlanetAppearanceReadbackForTests is not null)
                        planetPresented = (0, frame.Sequence, generation);
                }
                else
                {
                    _admission.RecordPresented(frame.Sequence);
                    RecordSessionOrbitPresent(frame);
                    if (_fixedTextureQualificationView.IsValid && frame.Scene.HasValue)
                        _fixedTextureQualificationPresented = true;
                }
                if (frame.Scene.HasValue)
                    appearancePending = false;
                redraw = false;
            }
            else
            {
                if (!appearanceOnly)
                    _admission.RecordSkipped();
                occluded = result == PresentResult.Occluded;
                if (occluded)
                    lastProbe = Stopwatch.GetTimestamp();
            }

        }

        void NoticeTextureChanges()
        {
            appearancePending |= RefreshTextures(gpu);
        }

        void WaitForFrame(int maximum = Timeout.Infinite, WindowsSwapChain? waitingChain = null)
        {
            var timeout = retry?.WaitMilliseconds(FirstContentTimestamp(), _operationTimeout) ?? maximum;
            if (maximum != Timeout.Infinite)
                timeout = Math.Min(maximum, timeout);
            if (waitingChain is null)
                _wake!.WaitOne(timeout);
            else
                waitingChain.WaitForFrameSlot(timeout);
        }

        // The time until a changed interface is due, where the owner could draw it.
        int InterfaceWait() => gpu.HasPresentedSceneImage && !gpu.InterfaceUnavailable &&
            Volatile.Read(ref _userInterfaceSet) && interfaces.Remaining(Volatile.Read(ref _userInterface), Stopwatch.GetTimestamp()) is { } remaining
            ? (int)Math.Ceiling(remaining.TotalMilliseconds) : Timeout.Infinite;

        // A newer neutral mask may submit while the old registration still holds its
        // native mesh and reader. Keep that retry until its registration settles at idle.
        void ClearRetry(VolumeFrameRegistration registration)
        {
            if (retry is { } pending && ReferenceEquals(pending.Frame, registration))
                retry = null;
        }
    }

    private bool TryInstallMesh(GpuDevice gpu, WindowsPresentationTargetLease target, WindowsSwapChain chain,
        RendererWatchdog watchdog, RendererFrameAdmission.MeshRegionAdmission meshes,
        RendererFrameAdmission.MeshRegionAdmission.Candidate candidate)
    {
        GpuDevice.MeshGeometry? prepared = null;
        var retry = false;
        var installed = false;
        try
        {
            if (!CanInstallVolume(candidate.Generation))
                return false;
            using var operation = TryBegin(target);
            if (operation is null || !Matches(operation.Snapshot, chain) ||
                !CanCommitMesh(target, operation.Snapshot, watchdog))
            {
                retry = true;
                return false;
            }

            if (gpu.IsRemoved)
                throw new InvalidOperationException("The Direct3D 12 device was removed before mesh replacement.");
            if (!gpu.IsIdle)
                throw new InvalidOperationException("Cannot replace geometry before GPU retirement.");

            prepared = _volume is null ? gpu.PrepareMeshGeometry(candidate.Region) : GetVolumeNativeCandidate(candidate.Generation);
            if (prepared is null)
                return false;
            _beforeMeshInstallation?.Invoke(gpu);
            installed = meshes.TryInstall<GpuDevice.MeshGeometry?>(candidate, ref gpu.ActiveMeshGeometry, ref prepared,
                () => CanCommitMesh(target, operation.Snapshot, watchdog) && CanInstallVolume(candidate.Generation));
            if (installed)
                _afterMeshInstallation?.Invoke();
            retry = !installed && CanInstallVolume(candidate.Generation);
            return installed;
        }
        finally
        {
            // On success this is the retired old handle. Otherwise this is
            // private, unsubmitted geometry. Neither needs a new queue signal.
            if (_volume is null || installed)
                prepared?.Dispose();
            meshes.ReleaseCandidate(candidate, retry);
            SettleVolumeCandidate(candidate.Generation, installed, retry);
        }
    }

    private bool CanCommitMesh(WindowsPresentationTargetLease target, HostWindowSnapshot admitted,
        RendererWatchdog watchdog)
    {
        // The window publishes revisions monotonically. If the subsequent
        // terminal fence and deadline checks pass, they were also open at
        // this snapshot read, which is the commit point. All reads are
        // nonblocking and the portable gate serializes local stop and intent.
        var snapshot = _window.Read();
        return snapshot.Revision == admitted.Revision && IsDrawable(snapshot) && !target.Revoked.IsCompleted &&
            _meshRuntimeFence!.IsOpen && watchdog.IsWithinDeadline;
    }

    private void ObserveTargetChanges(WindowsPresentationTargetLease target, ulong revision, ref Task? notification)
    {
        if (notification is { IsCompleted: false })
            return;

        notification = target.WaitForChangeAsync(revision).AsTask();
        _ = notification.ContinueWith(static (_, state) => ((D3D12Renderer)state!).Wake(), this,
            CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    private void SettleOwner(GpuDevice? gpu, WindowsSwapChain? chain, WindowsPresentationTargetLease? target,
        IRuntimeWorkLease? lifetime, RendererWatchdog watchdog)
    {
        ulong parkedSkyLookup = 0;
        long traceLifetime = chain?.TraceLifetime ?? 0;
        long started = Timestamp();
        try
        {
            // Signaling already-submitted work occurs in GpuDevice before it returns.
            // An unretirable submission stays owned until device removal proves quiescence.
            var retirementWakeRequested = false;
            while (gpu is not null && !gpu.IsRemoved && !gpu.IsIdle)
            {
                var wake = _wake!;
                // Admission is closed and the submitted fence cannot advance.
                // Request at most one event, with the bounded poll as fallback.
                if (gpu.TwilightPreviewEnabledForTests && !retirementWakeRequested &&
                    gpu.ReadObservedCustody() == D3D12CustodyStatus.None)
                {
                    retirementWakeRequested = true;
                    OwnerRetirementWaitForTests?.Invoke(false, wake);
                    if (gpu.IsRemoved || gpu.IsIdle)
                        break;
                    if (gpu.ReadObservedCustody() == D3D12CustodyStatus.None && gpu.WakeOnQueueRetirement(wake))
                        OwnerRetirementWaitForTests?.Invoke(true, wake);
                }
                if (!gpu.IsRemoved && !gpu.IsIdle)
                    wake.WaitOne(ProgressPollMilliseconds);
            }

            if (gpu is not null && !gpu.IsRemoved)
                CollectPropMeasurements(gpu);
            if (gpu is not null && _diagnosticsOptions.FrameMeasurements is { } terminalFrames)
                for (var i = 0; i < 9 && gpu.TryCollectUnsettledFrameMeasurement(out var unavailable); i++)
                    terminalFrames.Record(unavailable);
            long queueSettled = Timestamp();
            // Stop has already closed admission. Keep the device and lifetime lease during diagnostics.
            if (gpu?.CaptureDred() is { } removal)
            {
                ObserveTerminalGpuCustody(gpu, removal.Reason);
                Volatile.Write(ref _diagnostics, _diagnostics with { DeviceRemoval = removal });
            }

            watchdog.Dispose();
            long watchdogStopped = Timestamp();
            chain?.Dispose();
            long swapChainReleased = Timestamp();
            target?.Dispose();
            long targetReleased = Timestamp();
            ReleasePrivateVolumeCustody();
            ulong retiredOrbitalPresent = 0;
            if (_presentedSessionOrbitalScene && gpu is { IsRemoved: false, IsIdle: true } &&
                Read() is { FirstFault: null, FirstCleanupFault: null, IncompleteCleanup: false })
            {
                retiredOrbitalPresent = _deviceSession?.CurrentAttachmentStamp ?? 0;
                gpu.ParkOrbitalSceneImage();
            }
            if (gpu?.SkyLookupResourceReuseEnabledForTests == true && _startupSucceeded &&
                Read() is { FirstFault: null, FirstCleanupFault: null, IncompleteCleanup: false })
                parkedSkyLookup = gpu.DisposeAfterHealthyStop();
            else
                gpu?.Dispose();
            long gpuReleased = Timestamp();
            _textureOwner?.SettleAfterDeviceDisposal();
            if (_textureOwner is not null && gpu is not null)
                PublishTextureDiagnostics(gpu);
            _textureOwner = null;
            ReleaseVolumeCustody();
            Volatile.Write(ref _observedGpu, null);
            if (gpu?.FinalDebugSummary is { } debugMessages)
                Volatile.Write(ref _diagnostics, _diagnostics with { DebugMessages = debugMessages });
            lifetime?.Dispose();
            if (traceLifetime != 0)
                _diagnosticsOptions.NativePresentTrace!.RecordTeardown(new(traceLifetime, started, queueSettled,
                    watchdogStopped, swapChainReleased, targetReleased, gpuReleased, Timestamp()));
            Finish(parkedSkyLookup, retiredOrbitalPresent);
        }
        catch (Exception cleanup)
        {
            if (parkedSkyLookup != 0)
                _deviceSession?.DiscardParkedSkyLookup(parkedSkyLookup);
            _custody = new RenderCustody(gpu, chain, target, lifetime, watchdog);
            RecordIncomplete(cleanup);
        }

        long Timestamp() => traceLifetime != 0 ? Stopwatch.GetTimestamp() : 0;
    }

    private SurfaceApplication ApplySurface(GpuDevice gpu, WindowsPresentationTargetLease target,
        RendererWatchdog watchdog, RendererStage stage, ref WindowsSwapChain? chain)
    {
        using var operation = TryBegin(target);
        if (operation is null)
            return SurfaceApplication.Denied;
        if (!IsDrawable(operation.Snapshot) || !watchdog.TryAdvance(stage))
            return SurfaceApplication.Suspended;

        var snapshot = operation.Snapshot;
        if (chain is null)
            chain = new WindowsSwapChain(gpu, operation, snapshot.ClientWidth, snapshot.ClientHeight,
                _wake, _diagnosticsOptions.NativePresentTrace);
        else if (!Matches(snapshot, chain))
        {
            if (_resize is { } resize)
                resize(chain, snapshot.ClientWidth, snapshot.ClientHeight);
            else
                chain.Resize(snapshot.ClientWidth, snapshot.ClientHeight);
        }
        gpu.OrbitalCaptureSwapChainLifetime = chain.TraceLifetime;
        return SurfaceApplication.Applied;
    }

    private enum SurfaceApplication { Denied, Suspended, Applied }

    private OptionalVisualWork SelectOptionalVisualWork(ref OptionalVisualArbitration arbitration, GpuDevice gpu,
        WindowsPresentationTargetLease target, FirstContentRetry? retry, RenderScene? scene,
        out bool propsEligible, out D3D12TextureView textureView)
    {
        propsEligible = false;
        textureView = default;
        if (!CanServiceOptionalTextures(gpu, target, retry) || _textureOwner is not { } textures)
            return OptionalVisualWork.None;

        textureView = CurrentTextureView();
        var firstUse = textures.HasReady(textureView, firstUse: true);
        var refinement = textures.HasReady(textureView, firstUse: false);
        propsEligible = scene is { } drawable && _volumeInstalled is { } installed &&
            gpu.HasReadyPropUploads(drawable, installed.Info);
        return arbitration.Select(textureView, firstUse, refinement, propsEligible);
    }

    private GpuFrameSubmitResult TrySubmitFrame(GpuDevice gpu, WindowsPresentationTargetLease target, WindowsSwapChain chain,
        RendererWatchdog watchdog, in RenderFrame frame, FirstContentRetry? retry, AppearanceSubmission? appearance,
        PlanetAppearanceSubmission? planetAppearance, bool allowPropUploads)
    {
        using var operation = TryBegin(target);
        if (operation is null || !Matches(operation.Snapshot, chain) || !watchdog.TryAdvance(RendererStage.Submit))
            return GpuFrameSubmitResult.Busy;
        if (appearance is { } redraw)
        {
            lock (_textures!.Gate)
            lock (_volumeGate)
            {
                if (CurrentAcknowledgedAppearanceView(redraw.LatestTakenSequence) != redraw.View)
                    return GpuFrameSubmitResult.Rejected;
                var view = CurrentTextureView();
                if (!view.IsValid)
                    return GpuFrameSubmitResult.Rejected;
                CaptureFrameTexture(gpu, frame);
                _recordedAppearance = new(redraw, view, _textureFrameTicket, _textureFrameMaterials);
            }
        }
        else if (planetAppearance is { } planet)
        {
            lock (_textures!.Gate)
            {
                if (!CanRedrawPlanetAppearance(frame.Sequence) || CurrentPlanetTextureView() != planet.View)
                    return GpuFrameSubmitResult.Rejected;
                CaptureFrameTexture(gpu, frame);
                _recordedPlanetAppearance = new(planet, _textureFrameTicket, _textureFrameMaterials);
            }
        }
        else
        {
            if (!CanDrawVolume(frame))
                return GpuFrameSubmitResult.Rejected;
            CaptureFrameTexture(gpu, frame);
        }
        gpu.PropTerrain = frame.Scene.HasValue ? _volumeInstalled?.Info : null;
        _submittingFirstContentRetry = retry;
        var hasTerrainMaterials = _textureFrameMaterials is not null;
        var previousTextureStatistics = hasTerrainMaterials ? gpu.TextureStatistics : default;
        gpu.AllowPropUploads = allowPropUploads;
        try
        {
            var materialCapture = frame.Scene.HasValue && _materialReadback?.Requests(frame.Sequence, chain.Width, chain.Height) == true;
            gpu.CurrentInterface = materialCapture && !_materialReadback!.IncludesUserInterface ? null : Volatile.Read(ref _userInterface);
            var materialTargetRevision = materialCapture ? target.Read().Revision : 0;
            var submission = frame.Scene.HasValue && (materialCapture || VolumePresentReadbackForTests is not null ||
                appearance.HasValue && AppearancePresentReadbackForTests is not null || PlanetAppearanceReadbackForTests is not null)
                ? gpu.TryRenderWithPresentReadback(chain.CurrentBuffer, frame, this)
                : gpu.TryRender(chain.CurrentBuffer, frame, this);
            if (gpu.InterfaceUnavailable)
                Volatile.Write(ref _userInterfaceUnavailable, true);
            if (materialCapture && submission == GpuFrameSubmitResult.Submitted)
            {
                _materialReadback!.Submitted();
                _materialReadbackSequence = frame.Sequence;
                _materialReadbackTargetRevision = materialTargetRevision;
                _materialReadbackChain = chain.TraceLifetime;
            }
            return submission;
        }
        finally
        {
            gpu.AllowPropUploads = true;
            if (hasTerrainMaterials && gpu.TextureStatistics != previousTextureStatistics)
                PublishTextureDiagnostics(gpu);
            _submittingFirstContentRetry = null;
            _recordedAppearance = null;
            _recordedPlanetAppearance = null;
            ClearFrameTexture(gpu);
        }
    }

    private bool CanRedrawPlanetAppearance(ulong sequence)
    {
        var status = Read();
        return Volatile.Read(ref _orbitTextureCopyObservation) is null && sequence != 0 &&
            status.LastAcceptedSequence == sequence && status.LastPresentedSequence == sequence;
    }

    private bool AuthorizeRecordedPlanetAppearance(in RenderFrame frame, in RecordedPlanetAppearance appearance)
    {
        lock (_textures!.Gate)
            return frame == appearance.Submission.Frame && CanRedrawPlanetAppearance(frame.Sequence) &&
                CurrentPlanetTextureView() == appearance.Submission.View && _textureFrameTicket == appearance.TextureTicket &&
                ReferenceEquals(_textureFrameMaterials, appearance.Materials) && RecordedTextureIsCurrent();
    }

    private PresentResult TryPresent(WindowsPresentationTargetLease target, WindowsSwapChain chain,
        RendererWatchdog watchdog, bool testOnly)
    {
        using var operation = TryBegin(target);
        return operation is not null && Matches(operation.Snapshot, chain) &&
            watchdog.TryAdvance(testOnly ? RendererStage.Visibility : RendererStage.Present)
            ? chain.Present(testOnly) : PresentResult.Busy;
    }

    private WindowsPresentationOperation? TryBegin(WindowsPresentationTargetLease target)
    {
        if (Stopping)
            return null;

        var operation = target.TryBeginOperation();
        if (operation is not null && _meshRuntimeFence is { } fence && (Stopping || !fence.IsOpen))
        {
            // The window permit was acquired first. Both renderer fences must
            // still be open to use it, even when a test isolates the authorities.
            operation.Dispose();
            return null;
        }

        return operation;
    }

    private bool ShouldStop(WindowsPresentationTargetLease target)
    {
        if (target.Revoked.IsCompletedSuccessfully && target.Revoked.Result == PresentationTargetRevocation.NativeDestroyed)
            Fail(RendererStage.Present, new InvalidOperationException("The native presentation window was destroyed."), null, null);
        return Stopping || target.Revoked.IsCompleted || _meshRuntimeFence is { IsOpen: false };
    }

    private bool Stopping => _admission.Read().Lifecycle is RendererLifecycle.Stopping or RendererLifecycle.Stopped;

    private void SetSurface(RenderSurfaceState state, WindowsSwapChain? chain) =>
        _admission.TrySetSurface(state, chain?.Width ?? 0, chain?.Height ?? 0);

    internal static bool IsDrawable(HostWindowSnapshot snapshot) => snapshot.Phase == HostWindowPhase.Open &&
        snapshot.ClientWidth is > 0 and <= MaximumExtent && snapshot.ClientHeight is > 0 and <= MaximumExtent;

    private static bool Matches(HostWindowSnapshot snapshot, WindowsSwapChain chain) =>
        IsDrawable(snapshot) && snapshot.ClientWidth == chain.Width && snapshot.ClientHeight == chain.Height;

    // The lifetime credit retains these references if teardown itself faults.
    private sealed record RenderCustody(GpuDevice? Gpu, WindowsSwapChain? Chain, WindowsPresentationTargetLease? Target,
        IRuntimeWorkLease? Lifetime, RendererWatchdog Watchdog);
}
