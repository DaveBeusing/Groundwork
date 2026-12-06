using System.Diagnostics;
using System.Reflection;

namespace Groundwork.Rendering.D3D12.Tests;

[TestClass]
public sealed class GpuVolumeUploadTraceTests
{
    [TestMethod]
    public void PreparationDetailsConserveStagesWithoutChangingReadyEndpoint()
    {
        var trace = new GpuVolumeUploadTrace();
        trace.Begin(1, 2, 100);
        Assert.IsTrue(trace.TryReadPreparation(out var partial));
        Assert.IsFalse(partial.Complete);
        FinishPreparation(trace, 1, 2, 100);
        Assert.IsTrue(trace.TryReadPreparation(out var detail));
        Assert.IsTrue(detail.Complete);
        Assert.IsFalse(detail.Empty);
        Assert.AreEqual(101L, detail.LayoutCompleted);
        Assert.AreEqual(109L, detail.UnmappingCompleted);
        Assert.AreEqual(1L, detail.AllocationQueryCompleted - detail.AllocationQueryStarted);
        Assert.AreEqual(1L, detail.ResourceCreationCompleted - detail.ResourceCreationStarted);
        Assert.AreEqual(1L, detail.MappingCompleted - detail.MappingStarted);
        Assert.IsTrue(trace.TryRead(out var original));
        Assert.IsFalse(original.Ready);
        trace.Record(GpuVolumeUploadTraceEvent.Prepared, 1, 2, 110);
        trace.Record(GpuVolumeUploadTraceEvent.ConfirmationRequested, 1, 2, 111);
        trace.Record(GpuVolumeUploadTraceEvent.ConfirmationEntered, 1, 2, 112);
        trace.Record(GpuVolumeUploadTraceEvent.NativeReadyWritten, 1, 2, 113);
        Assert.IsTrue(trace.TryRead(out original));
        Assert.IsTrue(original.Ready);
        Assert.IsFalse(original.Complete);
        trace.Record(GpuVolumeUploadTraceEvent.Completed, 1, 2, 114);
        Assert.IsTrue(trace.TryReadPreparation(out var after));
        Assert.AreEqual(detail, after);
    }

    [TestMethod]
    public void EmptyPreparationReportsNoNativeCallsAndBeginClearsSameGenerationDetails()
    {
        var trace = new GpuVolumeUploadTrace();
        trace.Begin(1, 2, 100);
        trace.RecordPreparation(GpuVolumePreparationEvent.LayoutCompleted, 1, 2, 101, empty: true);
        Assert.IsTrue(trace.TryReadPreparation(out var empty));
        Assert.IsTrue(empty.Empty && empty.Complete);
        Assert.AreEqual(0L, empty.AllocationQueryStarted);
        Assert.AreEqual(0L, empty.UnmappingCompleted);
        trace.Begin(1, 2, 200);
        Assert.IsTrue(trace.TryReadPreparation(out var replaced));
        Assert.AreEqual(200L, replaced.PreparationStarted);
        Assert.AreEqual(0L, replaced.LayoutCompleted);
        Assert.IsFalse(replaced.Empty || replaced.Complete);
        trace.Reject();
        Assert.IsFalse(trace.TryReadPreparation(out _));
    }

    [TestMethod]
    [DataRow((int)GpuVolumePreparationEvent.MappingStarted, 1UL, 2UL, 101L, false)]
    [DataRow((int)GpuVolumePreparationEvent.LayoutCompleted, 3UL, 2UL, 101L, false)]
    [DataRow((int)GpuVolumePreparationEvent.LayoutCompleted, 1UL, 3UL, 101L, false)]
    [DataRow((int)GpuVolumePreparationEvent.LayoutCompleted, 1UL, 2UL, 99L, false)]
    [DataRow(99, 1UL, 2UL, 101L, false)]
    public void InvalidPreparationEventsFailClosed(int point, ulong epoch, ulong generation, long timestamp, bool empty)
    {
        var trace = new GpuVolumeUploadTrace();
        trace.Begin(1, 2, 100);
        trace.RecordPreparation((GpuVolumePreparationEvent)point, epoch, generation, timestamp, empty);
        Assert.IsFalse(trace.TryReadPreparation(out _));
        FinishPreparation(trace, 1, 2, 100);
        Assert.IsFalse(trace.TryReadPreparation(out _));
    }

    [TestMethod]
    public void DuplicateOrLatePreparationCannotReplaceCompletedDetails()
    {
        var trace = new GpuVolumeUploadTrace();
        trace.Begin(1, 2, 100);
        FinishPreparation(trace, 1, 2, 100);
        trace.RecordPreparation(GpuVolumePreparationEvent.UnmappingCompleted, 1, 2, 110);
        Assert.IsFalse(trace.TryReadPreparation(out _));
        trace.Begin(1, 2, 200);
        trace.Record(GpuVolumeUploadTraceEvent.Prepared, 1, 2, 210);
        trace.RecordPreparation(GpuVolumePreparationEvent.LayoutCompleted, 1, 2, 211);
        Assert.IsFalse(trace.TryReadPreparation(out _));
    }

    [TestMethod]
    public void WarmedPreparationWriterAndReaderAllocateNoManagedMemory()
    {
        var trace = new GpuVolumeUploadTrace();
        for (var i = 0; i < 100; i++) { trace.Begin(1, 2, 100); FinishPreparation(trace, 1, 2, 100); }
        var before = GC.GetAllocatedBytesForCurrentThread();
        var valid = true;
        for (var i = 0; i < 1000; i++)
        {
            trace.Begin(1, 2, 100);
            FinishPreparation(trace, 1, 2, 100);
            valid &= trace.TryReadPreparation(out var detail) && detail.Complete;
        }
        var bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.IsTrue(valid);
        Assert.AreEqual(0L, bytes);
    }

    [TestMethod]
    public async Task PreparationConcurrentSnapshotsNeverMixGenerations()
    {
        var trace = new GpuVolumeUploadTrace();
        using var start = new ManualResetEventSlim();
        var writer = Task.Run(() =>
        {
            start.Wait();
            for (ulong generation = 1; generation <= 2000; generation++)
            {
                trace.Begin(1, generation, (long)generation * 100);
                FinishPreparation(trace, 1, generation, (long)generation * 100);
            }
        });
        start.Set();
        for (var attempt = 0; attempt < 10000; attempt++)
            if (trace.TryReadPreparation(out var snapshot))
            {
                Assert.AreEqual((long)snapshot.Generation * 100, snapshot.PreparationStarted);
                if (snapshot.LayoutCompleted != 0) Assert.AreEqual(snapshot.PreparationStarted + 1, snapshot.LayoutCompleted);
                if (snapshot.Complete) Assert.AreEqual(snapshot.PreparationStarted + 9, snapshot.UnmappingCompleted);
            }
        await writer.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.IsTrue(trace.TryReadPreparation(out var final));
        Assert.IsTrue(final.Complete);
        Assert.AreEqual(2000UL, final.Generation);
    }

    private static void FinishPreparation(GpuVolumeUploadTrace trace, ulong epoch, ulong generation, long started)
    {
        for (var point = GpuVolumePreparationEvent.LayoutCompleted; point <= GpuVolumePreparationEvent.UnmappingCompleted; point++)
            trace.RecordPreparation(point, epoch, generation, started + (int)point);
    }

    [TestMethod]
    public void EmptyPartialAndCompleteCapturesHaveDistinctReadiness()
    {
        var trace = new GpuVolumeUploadTrace();
        Assert.IsFalse(trace.TryRead(out _));
        trace.Begin(1, 2, 10);
        Assert.IsTrue(trace.TryRead(out var partial));
        Assert.IsTrue(partial.Valid);
        Assert.IsFalse(partial.Complete);
        Assert.IsFalse(partial.Ready);
        Assert.AreEqual(Stopwatch.Frequency, partial.Frequency);
        Finish(trace, 1, 2, 10);
        Assert.IsTrue(trace.TryRead(out var complete));
        Assert.IsTrue(complete.Valid);
        Assert.IsTrue(complete.Complete);
        Assert.IsTrue(complete.Ready);
        Assert.AreEqual(1UL, complete.RendererEpoch);
        Assert.AreEqual(2UL, complete.Generation);
        Assert.AreEqual(10L, complete.PreparationStarted);
        Assert.AreEqual(14L, complete.NativeReadyWritten);
        Assert.AreEqual(15L, complete.Completed);
    }

    [TestMethod]
    public void NativeReadyCanBeObservedBeforeOwnerCompletionAndBeginReplacesOldStage()
    {
        var trace = new GpuVolumeUploadTrace();
        trace.Begin(1, 2, 10);
        for (var point = GpuVolumeUploadTraceEvent.Prepared; point <= GpuVolumeUploadTraceEvent.NativeReadyWritten; point++)
            trace.Record(point, 1, 2, 10 + (int)point);
        Assert.IsTrue(trace.TryRead(out var partial));
        Assert.IsTrue(partial.Ready);
        Assert.IsFalse(partial.Complete);
        Assert.AreEqual(0L, partial.Completed);
        trace.Record(GpuVolumeUploadTraceEvent.Completed, 1, 2, 15);
        Assert.IsTrue(trace.TryRead(out var completed));
        Assert.IsTrue(completed.Ready);
        Assert.IsTrue(completed.Complete);
        trace.Begin(3, 4, 20);
        Assert.IsTrue(trace.TryRead(out var replacement));
        Assert.AreEqual(3UL, replacement.RendererEpoch);
        Assert.AreEqual(4UL, replacement.Generation);
        Assert.AreEqual(0L, replacement.NativeReadyWritten);
        Assert.AreEqual(0L, replacement.Completed);
        Assert.IsFalse(replacement.Ready);
    }

    [TestMethod]
    [DataRow(0UL, 2UL, 10L)]
    [DataRow(1UL, 0UL, 10L)]
    [DataRow(1UL, 2UL, 0L)]
    [DataRow(1UL, 2UL, -1L)]
    public void InvalidBeginFailsClosed(ulong epoch, ulong generation, long timestamp)
    {
        var trace = new GpuVolumeUploadTrace();
        trace.Begin(epoch, generation, timestamp);
        Assert.IsFalse(trace.TryRead(out var snapshot));
        Assert.IsFalse(snapshot.Valid);
        Assert.IsFalse(snapshot.Ready);
    }

    [TestMethod]
    [DataRow((int)GpuVolumeUploadTraceEvent.Prepared, 9UL, 2UL, 11L)]
    [DataRow((int)GpuVolumeUploadTraceEvent.Prepared, 1UL, 9UL, 11L)]
    [DataRow((int)GpuVolumeUploadTraceEvent.ConfirmationEntered, 1UL, 2UL, 11L)]
    [DataRow((int)GpuVolumeUploadTraceEvent.PreparationStarted, 1UL, 2UL, 11L)]
    [DataRow(99, 1UL, 2UL, 11L)]
    [DataRow((int)GpuVolumeUploadTraceEvent.Prepared, 1UL, 2UL, 9L)]
    public void ForeignMissingUnknownOrOutOfOrderEventsRemainInvalid(
        int point, ulong epoch, ulong generation, long timestamp)
    {
        var trace = new GpuVolumeUploadTrace();
        trace.Begin(1, 2, 10);
        trace.Record((GpuVolumeUploadTraceEvent)point, epoch, generation, timestamp);
        Finish(trace, 1, 2, 20);
        Assert.IsFalse(trace.TryRead(out var snapshot));
        Assert.IsFalse(snapshot.Valid);
        Assert.IsFalse(snapshot.Ready);
    }

    [TestMethod]
    public void RejectionAndDuplicateCompletionCannotReportReady()
    {
        var trace = new GpuVolumeUploadTrace();
        trace.Begin(1, 2, 10);
        trace.Reject();
        Assert.IsFalse(trace.TryRead(out var rejected));
        Assert.IsTrue(rejected.Complete);
        Assert.IsFalse(rejected.Ready);
        trace.Begin(1, 3, 10);
        Finish(trace, 1, 3, 10);
        trace.Record(GpuVolumeUploadTraceEvent.Completed, 1, 3, 16);
        Assert.IsFalse(trace.TryRead(out var duplicate));
        Assert.IsFalse(duplicate.Ready);
    }

    [TestMethod]
    public void UnchangedHookConstructorAndDisabledProbeHaveNoDiagnosticEffects()
    {
        var hooks = new GpuRetirementTestHooks();
        Assert.IsNull(hooks.VolumeUploadTrace);
        var constructor = typeof(GpuRetirementTestHooks).GetConstructors(BindingFlags.Public | BindingFlags.Instance).Single();
        Assert.IsTrue(constructor.GetParameters().All(parameter => parameter.HasDefaultValue && parameter.DefaultValue is null));
        var trace = new GpuVolumeUploadTrace();
        var attached = hooks with { VolumeUploadTrace = trace };
        Assert.AreSame(trace, attached.VolumeUploadTrace);
        Assert.IsFalse(trace.TryRead(out _));
    }

    [TestMethod]
    public void WarmedWriterAndReaderAllocateNoManagedMemory()
    {
        var trace = new GpuVolumeUploadTrace();
        for (var i = 0; i < 100; i++)
            Cycle(trace);
        var before = GC.GetAllocatedBytesForCurrentThread();
        var valid = true;
        for (var i = 0; i < 1000; i++)
        {
            Cycle(trace);
            valid &= trace.TryRead(out var snapshot) && snapshot.Ready;
        }
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.IsTrue(valid);
        Assert.AreEqual(0L, allocated);
    }

    [TestMethod]
    public async Task CompletionPublicationNeverMakesAnUnchangedReadyStageBusy()
    {
        var trace = new GpuVolumeUploadTrace();
        trace.Begin(1, 2, 10);
        for (var point = GpuVolumeUploadTraceEvent.Prepared; point <= GpuVolumeUploadTraceEvent.NativeReadyWritten; point++)
            trace.Record(point, 1, 2, 10 + (int)point);
        var sequence = typeof(GpuVolumeUploadTrace).GetField("_sequence", BindingFlags.NonPublic | BindingFlags.Instance)!;
        var readySequence = (int)sequence.GetValue(trace)!;
        using var phase = new Barrier(2);
        var writer = Task.Run(() =>
        {
            RequirePhase(phase);
            trace.Record(GpuVolumeUploadTraceEvent.Completed, 1, 2, 15);
            RequirePhase(phase);
            RequirePhase(phase);
        });
        RequirePhase(phase);
        var allReady = true;
        for (var attempt = 0; attempt < 4000; attempt++)
            allReady &= trace.TryRead(out var snapshot) && snapshot.Valid && snapshot.Ready;
        RequirePhase(phase);
        var completedRead = trace.TryRead(out var completed);
        var completedSequence = (int)sequence.GetValue(trace)!;
        RequirePhase(phase);
        await writer.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.IsTrue(allReady);
        Assert.IsTrue(completedRead);
        Assert.IsTrue(completed.Complete);
        Assert.AreEqual(15L, completed.Completed);
        Assert.AreEqual(readySequence, completedSequence);
    }

    [TestMethod]
    public async Task ConcurrentReaderSnapshotsNeverMixGenerations()
    {
        var trace = new GpuVolumeUploadTrace();
        using var phase = new Barrier(2);
        var writer = Task.Run(() =>
        {
            for (ulong generation = 1; generation <= 128; generation++)
            {
                var start = (long)generation * 10;
                trace.Begin(1, generation, start);
                RequirePhase(phase);
                Finish(trace, 1, generation, start);
                RequirePhase(phase);
                // Keep this generation stable until its guaranteed accepted read.
                RequirePhase(phase);
            }
        });
        var coherent = true;
        var acceptedWhileWriterActive = 0;
        for (ulong generation = 1; generation <= 128; generation++)
        {
            RequirePhase(phase);
            for (var attempt = 0; attempt < 32; attempt++)
            {
                if (trace.TryRead(out var snapshot))
                    coherent &= IsCoherent(snapshot);
            }
            RequirePhase(phase);
            if (trace.TryRead(out var stable))
            {
                acceptedWhileWriterActive++;
                coherent &= IsCoherent(stable) && stable.Generation == generation && stable.Ready && stable.Complete;
            }
            RequirePhase(phase);
        }
        await writer.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.IsTrue(coherent);
        Assert.AreEqual(128, acceptedWhileWriterActive);
    }

    private static bool IsCoherent(GpuVolumeUploadTraceSnapshot snapshot)
    {
        var start = (long)snapshot.Generation * 10;
        return snapshot.RendererEpoch == 1 && snapshot.PreparationStarted == start &&
            (snapshot.Prepared == 0 || snapshot.Prepared == start + 1) &&
            (snapshot.ConfirmationRequested == 0 || snapshot.ConfirmationRequested == start + 2) &&
            (snapshot.ConfirmationEntered == 0 || snapshot.ConfirmationEntered == start + 3) &&
            (snapshot.NativeReadyWritten == 0 || snapshot.NativeReadyWritten == start + 4) &&
            (snapshot.Completed == 0 || snapshot.Completed == start + 5) &&
            (!snapshot.Ready || snapshot.NativeReadyWritten == start + 4) &&
            (!snapshot.Complete || snapshot.Ready && snapshot.Completed == start + 5);
    }

    private static void RequirePhase(Barrier phase)
    {
        if (!phase.SignalAndWait(TimeSpan.FromSeconds(5)))
            throw new TimeoutException("Portable trace test synchronization failed.");
    }

    private static void Cycle(GpuVolumeUploadTrace trace)
    {
        trace.Begin(1, 2);
        for (var point = GpuVolumeUploadTraceEvent.Prepared; point <= GpuVolumeUploadTraceEvent.Completed; point++)
            trace.Record(point, 1, 2);
    }

    private static void Finish(GpuVolumeUploadTrace trace, ulong epoch, ulong generation, long start)
    {
        for (var point = GpuVolumeUploadTraceEvent.Prepared; point <= GpuVolumeUploadTraceEvent.Completed; point++)
            trace.Record(point, epoch, generation, start + (int)point);
    }
}
