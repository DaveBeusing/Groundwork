using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace Groundwork.Rendering.D3D12.Tests;

[TestClass]
public sealed class VolumeOpticalRasterObservationTests
{
    [TestMethod]
    public void RasterObservationIsPublishedOnlyWithItsActualDrawAndRetainedAcrossOtherSubmissions()
    {
        var observation = CreateNoTiles();
        Assert.IsTrue(observation.Available);
        Assert.IsTrue(observation.IsValidNoTiles);
        var diagnostics = new ResourceDiagnostics();
        diagnostics.SetOpticalStatus(D3D12OpticalStatus.UnsupportedCoverage);
        diagnostics.SetVolumeOpticalReason(D3D12VolumeOpticalAdmissionReason.NoCertifiedRasterTiles, 0, default, observation);
        diagnostics.BeginDraw(7, 11);
        Assert.IsTrue(diagnostics.TryRead(out var pending));
        Assert.IsFalse(pending.VolumeOpticalRasterObservation.Available);
        Assert.AreEqual(0UL, pending.FrameSequence);
        diagnostics.Signal(11, draw: true);
        AssertTuple(diagnostics, observation, 7, 11, D3D12VolumeOpticalAdmissionReason.NoCertifiedRasterTiles);

        // Pending state for another profile cannot relabel a previously submitted draw.
        diagnostics.SetOpticalStatus(D3D12OpticalStatus.Disabled);
        diagnostics.BeginTextureCopy(12, 0, 0);
        diagnostics.SignalTextureCopy(12);
        diagnostics.BeginPresent(13, 0);
        diagnostics.Signal(13, draw: false);
        diagnostics.Presented(13, 1234);
        diagnostics.Complete(13);
        AssertTuple(diagnostics, observation, 7, 11, D3D12VolumeOpticalAdmissionReason.NoCertifiedRasterTiles);
        diagnostics.BeginDraw(8, 14);
        AssertTuple(diagnostics, observation, 7, 11, D3D12VolumeOpticalAdmissionReason.NoCertifiedRasterTiles);
        diagnostics.Signal(14, draw: true);
        AssertTuple(diagnostics, default, 8, 14, D3D12VolumeOpticalAdmissionReason.Unspecified);
    }

    [TestMethod]
    public void OnlyNoTilesAcceptsDetailsAndLegacySettersAlwaysClearThem()
    {
        var observation = CreateNoTiles();
        var diagnostics = new ResourceDiagnostics();
        ulong sequence = 0;
        foreach (var reason in Enum.GetValues<D3D12VolumeOpticalAdmissionReason>())
        {
            diagnostics.SetVolumeOpticalReason(reason, 23, default, observation);
            diagnostics.BeginDraw(++sequence, sequence);
            diagnostics.Signal(sequence, draw: true);
            AssertTuple(diagnostics,
                reason == D3D12VolumeOpticalAdmissionReason.NoCertifiedRasterTiles ? observation : default,
                sequence, sequence, reason);
        }

        for (var legacy = 0; legacy < 4; legacy++)
        {
            diagnostics.SetVolumeOpticalReason(D3D12VolumeOpticalAdmissionReason.NoCertifiedRasterTiles, 0, default, observation);
            switch (legacy)
            {
                case 0: diagnostics.SetVolumeOpticalReason(D3D12VolumeOpticalAdmissionReason.NoCertifiedRasterTiles); break;
                case 1: diagnostics.SetVolumeOpticalReason(D3D12VolumeOpticalAdmissionReason.NoCertifiedRasterTiles, 23); break;
                case 2: diagnostics.SetVolumeOpticalReason(D3D12VolumeOpticalAdmissionReason.NoCertifiedRasterTiles, 23, default); break;
                default: diagnostics.SetVolumeOpticalReason(D3D12VolumeOpticalAdmissionReason.NoCertifiedRasterTiles, 23, default, default); break;
            }
            diagnostics.BeginDraw(++sequence, sequence);
            diagnostics.Signal(sequence, draw: true);
            AssertTuple(diagnostics, default, sequence, sequence, D3D12VolumeOpticalAdmissionReason.NoCertifiedRasterTiles);
        }
    }

    [TestMethod]
    public void InvalidOrAcceptedClassifiersCannotFabricateNoTilesDetails()
    {
        Assert.AreEqual(default, D3D12VolumeOpticalRasterObservation.Create(default, default, false, 0));
        var accepted = Trace(100);
        Assert.IsGreaterThan(0, accepted.Counts.Accepted);
        Assert.AreEqual(default, D3D12VolumeOpticalRasterObservation.Create(accepted, accepted, false, 0));
        var denied = Trace(.5f);
        Assert.AreEqual(default, D3D12VolumeOpticalRasterObservation.Create(default, denied, false, 0));
        Assert.AreEqual(default, D3D12VolumeOpticalRasterObservation.Create(denied, default, false, 0));
        // A corrupt available payload must still fail closed at the diagnostics boundary.
        // The public immutable API cannot construct this state.
        object boxed = CreateNoTiles();
        typeof(D3D12VolumeOpticalRasterObservation).GetField("_final", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(boxed, denied with { Counts = default });
        var invalid = (D3D12VolumeOpticalRasterObservation)boxed;
        Assert.IsTrue(invalid.Available);
        Assert.IsFalse(invalid.IsValidNoTiles);
        var diagnostics = new ResourceDiagnostics();
        diagnostics.SetVolumeOpticalReason(D3D12VolumeOpticalAdmissionReason.NoCertifiedRasterTiles, 0, default, invalid);
        diagnostics.BeginDraw(1, 1);
        diagnostics.Signal(1, draw: true);
        AssertTuple(diagnostics, default, 1, 1, D3D12VolumeOpticalAdmissionReason.NoCertifiedRasterTiles);
    }

    [TestMethod]
    public void RasterCaptureAndPublicationHaveFixedReferenceFreeStorageAndNoWarmedThreadAllocation()
    {
        Assert.IsFalse(RuntimeHelpers.IsReferenceOrContainsReferences<D3D12VolumeOpticalRasterObservation>());
        Assert.IsFalse(RuntimeHelpers.IsReferenceOrContainsReferences<D3D12ResourceSnapshot>());
        var observationBytes = Unsafe.SizeOf<D3D12VolumeOpticalRasterObservation>();
        var snapshotBytes = Unsafe.SizeOf<D3D12ResourceSnapshot>();
        const int baselineSnapshotBytes = 1032; // Verified base 81839c7 managed value layout.
        const int baselinePassSlots = 15;
        const int foregroundReplayPassSlots = 3;
        var passObservationBytes = Unsafe.SizeOf<D3D12PassObservation>();
        Assert.AreEqual(8, passObservationBytes);
        var actualPassSlots = Unsafe.SizeOf<D3D12ResourceSnapshot.PassObservations>() / passObservationBytes;
        Assert.AreEqual(18, actualPassSlots);
        Assert.AreEqual(D3D12ResourceSnapshot.PassObservations.Length, actualPassSlots);
        Assert.AreEqual(baselinePassSlots + foregroundReplayPassSlots, actualPassSlots);
        var foregroundReplaySnapshotBytes = foregroundReplayPassSlots * passObservationBytes;
        Assert.AreEqual(24, foregroundReplaySnapshotBytes);
        Assert.AreEqual(baselineSnapshotBytes + observationBytes + foregroundReplaySnapshotBytes, snapshotBytes);
        Assert.AreEqual(typeof(D3D12VolumeOpticalRasterObservation),
            typeof(GpuDevice).GetField("_volumeOpticalRasterObservation", BindingFlags.Instance | BindingFlags.NonPublic)!.FieldType);
        Assert.AreEqual(typeof(D3D12VolumeOpticalRasterObservation),
            typeof(ResourceDiagnostics).GetField("_volumeOpticalRasterObservation", BindingFlags.Instance | BindingFlags.NonPublic)!.FieldType);
        Console.WriteLine($"Raster observation managed value={observationBytes}B; snapshot={snapshotBytes}B; " +
            $"baseline snapshot={baselineSnapshotBytes}B; retained raster fixed payload delta={4 * observationBytes}B " +
            "(device pending + diagnostics pending + state + published); " +
            $"foreground replay={foregroundReplayPassSlots} extra inline pass slots * {passObservationBytes}B " +
            $"= {foregroundReplaySnapshotBytes}B per snapshot, {3 * foregroundReplaySnapshotBytes}B retained across " +
            "ResourceDiagnostics state/published/passes. Excludes caller value copies, object headers and containing-object padding.");

        var diagnostics = new ResourceDiagnostics();
        for (ulong i = 1; i <= 32; i++) CaptureAndPublish(diagnostics, i);
        var before = GC.GetAllocatedBytesForCurrentThread();
        var allAvailable = true;
        for (ulong i = 33; i <= 96; i++)
        {
            CaptureAndPublish(diagnostics, i);
            allAvailable &= diagnostics.TryRead(out var snapshot) && snapshot.VolumeOpticalRasterObservation.Available;
        }
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.IsTrue(allAvailable);
        Assert.AreEqual(0L, allocated, "Actual classifier/factory/setter/signal/read path must not allocate after warmup.");
    }

    private static void CaptureAndPublish(ResourceDiagnostics diagnostics, ulong sequence)
    {
        var observation = CreateNoTiles();
        diagnostics.SetOpticalStatus(D3D12OpticalStatus.UnsupportedCoverage);
        diagnostics.SetVolumeOpticalReason(D3D12VolumeOpticalAdmissionReason.NoCertifiedRasterTiles, 0, default, observation);
        diagnostics.BeginDraw(sequence, sequence);
        diagnostics.Signal(sequence, draw: true);
    }

    private static D3D12VolumeOpticalRasterObservation CreateNoTiles()
    {
        var first = Trace(.5f);
        var final = Trace(.5f);
        return D3D12VolumeOpticalRasterObservation.Create(first, final, false, 0);
    }

    private static D3D12VolumeOpticalRasterTrace Trace(float far)
    {
        Span<uint> words = stackalloc uint[GpuOpticalRasterCoverage.WordCount];
        var view = Matrix4x4.CreateLookAt(new Vector3(0, 0, 9), new Vector3(0, 0, 10), Vector3.UnitY);
        var projection = Matrix4x4.CreatePerspectiveFieldOfView(MathF.PI / 3, 16f / 9, .08f, far);
        if (!GpuOpticalRasterCoverage.TryCreate(view, projection, default, new(-64, -64, -64), new(64, 64, 64),
                10, 320, 180, words, out _, out var trace,
                vertexMinimum: new(-64, -64, -64), vertexMaximum: new(64, 64, 64)))
            throw new InvalidOperationException("The finite CPU classifier fixture must be supported.");
        return trace;
    }

    private static void AssertTuple(ResourceDiagnostics diagnostics, D3D12VolumeOpticalRasterObservation observation,
        ulong sequence, ulong fence, D3D12VolumeOpticalAdmissionReason reason)
    {
        Assert.IsTrue(diagnostics.TryRead(out var snapshot));
        Assert.AreEqual(sequence, snapshot.FrameSequence);
        Assert.AreEqual(fence, snapshot.DrawFence);
        Assert.AreEqual(reason, snapshot.VolumeOpticalReason);
        Assert.AreEqual(observation, snapshot.VolumeOpticalRasterObservation);
    }
}
