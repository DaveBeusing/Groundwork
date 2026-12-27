using System.Diagnostics;
using System.Text.Json;
using Groundwork.Voxels;

namespace Groundwork.Rendering.D3D12.Tests;

public sealed partial class PresentationSmokeTests
{
    [TestMethod]
    [TestCategory("WindowsDesktopSmoke")]
    public async Task Tex03MixedHealthyQueuePhaseTrace()
    {
        if (Environment.GetEnvironmentVariable("GROUNDWORK_TEX03_MIXED_PHASE_TRACE") != "Warp-One-Sample")
            Assert.Inconclusive("Explicitly select Warp-One-Sample for one unqualified normal-copy phase diagnostic.");
        var trace = new HealthyQueuePhaseTrace();
        // Infrastructure initialization only; no edit workload or edit-path JIT warm-up.
        _ = JsonSerializer.SerializeToElement(new { diagnosticOnly = true }, JsonSerializerOptions.Web);
        await RunHealthyQueuePhaseTrace(
            () => RunVisualEditPressure(warp: true, sample: 1, diagnosticsRequested: false, phaseTrace: trace),
            trace, record => Console.WriteLine("TEX03-MIXED-PHASE-TRACE " + record));
    }

    private static async Task RunHealthyQueuePhaseTrace(Func<Task> fixture, HealthyQueuePhaseTrace trace,
        Action<string> emit)
    {
        Exception? primary = null;
        try
        {
            await fixture(); // Includes the helper's finally and all async/native disposal.
        }
        catch (Exception exception)
        {
            primary = exception;
            throw;
        }
        finally
        {
            try { emit(trace.Serialize(primary)); }
            catch when (primary is not null)
            {
                // Diagnostic emission cannot replace the original fixture failure/cancellation.
            }
        }
    }

    internal sealed class HealthyQueuePhaseTrace
    {
        // Nullable scalars are preallocated with this object. Protected-path writes do not
        // allocate, log, read resource snapshots, or invoke additional observer callbacks.
        public long? BeforeStartHealthyEdit, StartHealthyEditEntered;
        public long? BeforeCopyIssuedAwait, AfterCopyIssuedAwait;
        public long? ProtectedRequestAt, BeforeCutFloor, CutFloorEntered;
        public long? BeforeBeginHeldTick, AfterBeginHeldTickAcquisition, AfterBeginHeldTickAwait;
        public bool? BeginHeldTickWasCompleted;
        public long? BeforeTerrainBeginTick, AfterTerrainBeginTick;
        public long? BeforeSealEditTick, AfterSealEditTick;
        public VolumeAdmission? SealEditResult;
        public long? BeforeTryRebase, AfterTryRebase;
        public bool? RebaseResult;
        public long? BeforeChangeView, AfterChangeView;
        public long? BeforeMaskApi, AfterMaskApi;
        public RenderSubmissionResult? MaskResult;
        public long? MaskAdmissionObservedAt, CopyExecutedAt, CopyCompletionObservedAt;
        public long? ProducerArmedAt, CopyStartedAt, TerrainWorkAdmissionObservedAt, RendererStageAdmissionObservedAt;
        public long? MaskPlanObservedAt, NativeTerrainUploadAt, PublicationObservedAt;
        public JsonElement? Observation, BaselineIdentity;

        internal static double? Milliseconds(long? start, long? end) =>
            start is { } a && a > 0 && end is { } b && b > 0 && b >= a ? (b - a) * 1000d / Stopwatch.Frequency : null;

        internal bool HasOrderedMaskReturn()
        {
            long?[] ordered = [BeforeStartHealthyEdit, StartHealthyEditEntered, BeforeCopyIssuedAwait,
                AfterCopyIssuedAwait, ProtectedRequestAt, BeforeCutFloor, CutFloorEntered, BeforeBeginHeldTick,
                AfterBeginHeldTickAcquisition, AfterBeginHeldTickAwait, BeforeTerrainBeginTick, AfterTerrainBeginTick,
                BeforeSealEditTick, AfterSealEditTick, BeforeTryRebase, AfterTryRebase, BeforeChangeView,
                AfterChangeView, BeforeMaskApi, AfterMaskApi, MaskAdmissionObservedAt];
            return ordered.All(value => value is > 0) &&
                ordered.Zip(ordered.Skip(1), (a, b) => a <= b).All(value => value);
        }

        internal string Serialize(Exception? primary)
        {
            // Construct stage labels and JSON only after the native fixture has fully unwound.
            (string Name, long? Entered, long? Completed)[] stages =
            [
                ("StartHealthyEditCallEntry", BeforeStartHealthyEdit, StartHealthyEditEntered),
                ("CopyIssuedAwait", BeforeCopyIssuedAwait, AfterCopyIssuedAwait),
                ("CutFloorCallEntry", BeforeCutFloor, CutFloorEntered),
                ("BeginHeldTick", BeforeBeginHeldTick, AfterBeginHeldTickAwait),
                ("Terrain.BeginTick", BeforeTerrainBeginTick, AfterTerrainBeginTick),
                ("SealEditTick", BeforeSealEditTick, AfterSealEditTick),
                ("TryRebase", BeforeTryRebase, AfterTryRebase),
                ("Terrain.ChangeView", BeforeChangeView, AfterChangeView),
                ("TrySubmitVolumeMask", BeforeMaskApi, AfterMaskApi),
            ];
            return JsonSerializer.Serialize(new
            {
                schema = 1,
                diagnosticOnly = true,
                qualified = false,
                performanceQualification = false,
                fixture = "tex03-wp11-edited-volume-wp16-props-v1",
                sample = 1,
                adapterSelection = "Warp",
                diagnosticsRequested = false,
                normalCopy = true,
                injectedHoldDuringMeasurement = false,
                qpcFrequency = Stopwatch.Frequency,
                baselineIdentity = BaselineIdentity,
                maskApiReturnedBeforeHostObservedCopyCompletion = AfterMaskApi is { } mask &&
                    CopyCompletionObservedAt is { } completion ? (bool?)(mask < completion) : null,
                complete = primary is null && Observation.HasValue && HasOrderedMaskReturn() &&
                    MaskResult == RenderSubmissionResult.Accepted && SealEditResult == VolumeAdmission.Accepted && RebaseResult == true,
                primaryException = primary is null ? null : new { type = primary.GetType().FullName, primary.Message },
                lastEnteredStage = stages.LastOrDefault(stage => stage.Entered.HasValue).Name,
                lastCompletedStage = stages.LastOrDefault(stage => stage.Completed.HasValue).Name,
                qpc = new
                {
                    ProducerArmedAt, CopyStartedAt, TerrainWorkAdmissionObservedAt, RendererStageAdmissionObservedAt,
                    MaskPlanObservedAt, NativeTerrainUploadAt, PublicationObservedAt,
                    BeforeStartHealthyEdit, StartHealthyEditEntered, BeforeCopyIssuedAwait, AfterCopyIssuedAwait,
                    ProtectedRequestAt, BeforeCutFloor, CutFloorEntered, BeforeBeginHeldTick,
                    AfterBeginHeldTickAcquisition, BeginHeldTickWasCompleted, AfterBeginHeldTickAwait,
                    BeforeTerrainBeginTick, AfterTerrainBeginTick, BeforeSealEditTick, AfterSealEditTick, SealEditResult,
                    BeforeTryRebase, AfterTryRebase, RebaseResult, BeforeChangeView, AfterChangeView,
                    BeforeMaskApi, AfterMaskApi, MaskResult, MaskAdmissionObservedAt, CopyExecutedAt, CopyCompletionObservedAt,
                },
                intervalsMs = new
                {
                    requestToMaskApiReturn = Milliseconds(ProtectedRequestAt, AfterMaskApi),
                    requestToOriginalMaskObserver = Milliseconds(ProtectedRequestAt, MaskAdmissionObservedAt),
                    beginHeldTickAcquisition = Milliseconds(BeforeBeginHeldTick, AfterBeginHeldTickAcquisition),
                    beginHeldTickAwaitContinuation = Milliseconds(AfterBeginHeldTickAcquisition, AfterBeginHeldTickAwait),
                    terrainBeginTick = Milliseconds(BeforeTerrainBeginTick, AfterTerrainBeginTick),
                    sealEditTick = Milliseconds(BeforeSealEditTick, AfterSealEditTick),
                    tryRebase = Milliseconds(BeforeTryRebase, AfterTryRebase),
                    changeView = Milliseconds(BeforeChangeView, AfterChangeView),
                    maskApiCall = Milliseconds(BeforeMaskApi, AfterMaskApi),
                },
                originalObservationFrozenBeforeCleanup = Observation,
                limitations = "Unqualified instrumented diagnostic; QPC writes, cold edit-path JIT and host scheduling can perturb intervals. " +
                    "Copy completion is host-observed, not a physical GPU completion instant. API linearization is bounded only by entry/return. " +
                    "Task acquisition and await continuation are distinct; zero await duration is allowed. " +
                    "Only trace/JSON infrastructure initialization occurs before the workload; no real-edit warm-up. Missing milestones are null.",
            }, JsonSerializerOptions.Web);
        }
    }

    [TestMethod]
    public void HealthyQueuePhaseTraceAcceptsNondecreasingMilestonesAndZeroAwait()
    {
        var trace = CompletePhaseTrace();
        Assert.IsTrue(trace.HasOrderedMaskReturn());
        Assert.AreEqual(0d, HealthyQueuePhaseTrace.Milliseconds(trace.AfterBeginHeldTickAcquisition, trace.AfterBeginHeldTickAwait));
        using var json = JsonDocument.Parse(trace.Serialize(null));
        Assert.IsTrue(json.RootElement.GetProperty("complete").GetBoolean());
        foreach (var invalid in new long[] { -1, 0 })
        {
            trace = CompletePhaseTrace();
            trace.BeforeStartHealthyEdit = invalid; // Still nondecreasing: positivity is independently required.
            Assert.IsFalse(trace.HasOrderedMaskReturn());
            using var invalidJson = JsonDocument.Parse(trace.Serialize(null));
            Assert.IsFalse(invalidJson.RootElement.GetProperty("complete").GetBoolean());
            Assert.IsNull(HealthyQueuePhaseTrace.Milliseconds(invalid, 10));
            Assert.IsNull(HealthyQueuePhaseTrace.Milliseconds(invalid, invalid));
            Assert.IsNull(HealthyQueuePhaseTrace.Milliseconds(1, invalid));
        }
        trace = CompletePhaseTrace();
        trace.BeforeMaskApi = 0;
        Assert.IsFalse(trace.HasOrderedMaskReturn());
    }

    [TestMethod]
    public void HealthyQueuePhaseTracePartialFailureCancellationAndRejectedMaskRemainIncomplete()
    {
        var trace = new HealthyQueuePhaseTrace { ProtectedRequestAt = 42, BeforeMaskApi = 43 };
        Assert.IsNull(HealthyQueuePhaseTrace.Milliseconds(trace.ProtectedRequestAt, trace.AfterMaskApi));
        foreach (var primary in new Exception[] { new InvalidOperationException("failed"), new OperationCanceledException("cancelled") })
        {
            using var json = JsonDocument.Parse(trace.Serialize(primary));
            Assert.IsFalse(json.RootElement.GetProperty("complete").GetBoolean());
            Assert.AreEqual(JsonValueKind.Null, json.RootElement.GetProperty("qpc").GetProperty("maskResult").ValueKind);
            Assert.AreEqual(JsonValueKind.Null, json.RootElement.GetProperty("intervalsMs").GetProperty("requestToMaskApiReturn").ValueKind);
        }
        trace = CompletePhaseTrace();
        trace.MaskResult = null; // API threw before returning: never represented as Accepted.
        using var thrown = JsonDocument.Parse(trace.Serialize(null));
        Assert.IsFalse(thrown.RootElement.GetProperty("complete").GetBoolean());
        trace.MaskResult = RenderSubmissionResult.NotRunning; // An actual non-Accepted result remains a rejection.
        using var rejected = JsonDocument.Parse(trace.Serialize(null));
        Assert.IsFalse(rejected.RootElement.GetProperty("complete").GetBoolean());
    }

    [TestMethod]
    public async Task HealthyQueuePhaseTraceEmissionFailurePreservesPrimaryAndOtherwiseFails()
    {
        var primary = new InvalidOperationException("original fixture failure");
        var emission = new IOException("emission failed");
        var actual = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            RunHealthyQueuePhaseTrace(() => Task.FromException(primary), new(), _ => throw emission));
        Assert.AreSame(primary, actual);
        var cancellation = new OperationCanceledException("original cancellation");
        var actualCancellation = await Assert.ThrowsExactlyAsync<OperationCanceledException>(() =>
            RunHealthyQueuePhaseTrace(() => Task.FromException(cancellation), new(), _ => throw emission));
        Assert.AreSame(cancellation, actualCancellation);
        var actualEmission = await Assert.ThrowsExactlyAsync<IOException>(() =>
            RunHealthyQueuePhaseTrace(() => Task.CompletedTask, new(), _ => throw emission));
        Assert.AreSame(emission, actualEmission);
    }

    private static HealthyQueuePhaseTrace CompletePhaseTrace() => new()
    {
        BeforeStartHealthyEdit = 1, StartHealthyEditEntered = 2, BeforeCopyIssuedAwait = 3, AfterCopyIssuedAwait = 4,
        ProtectedRequestAt = 5, BeforeCutFloor = 6, CutFloorEntered = 7, BeforeBeginHeldTick = 8,
        AfterBeginHeldTickAcquisition = 9, AfterBeginHeldTickAwait = 9, BeginHeldTickWasCompleted = true,
        BeforeTerrainBeginTick = 10, AfterTerrainBeginTick = 11, BeforeSealEditTick = 12, AfterSealEditTick = 13,
        SealEditResult = VolumeAdmission.Accepted, BeforeTryRebase = 14, AfterTryRebase = 15, RebaseResult = true,
        BeforeChangeView = 16, AfterChangeView = 17, BeforeMaskApi = 18, AfterMaskApi = 19,
        MaskResult = RenderSubmissionResult.Accepted, MaskAdmissionObservedAt = 20,
        Observation = JsonSerializer.SerializeToElement(new { frozen = true }),
    };
}
