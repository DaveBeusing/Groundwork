using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace Groundwork.Rendering.D3D12.Tests;

[TestClass]
public sealed class VolumeOpticalRasterObservationTests
{
    [TestMethod]
    [DataRow(0)] // Empty-mask refusal.
    [DataRow(1)] // Admitted sky tiles.
    [DataRow(2)] // Foreground admission may have zero sky tiles.
    public void RasterObservationIsPublishedOnlyWithItsActualDrawAndRetainedAcrossOtherSubmissions(int shape)
    {
        bool admitted = shape != 0;
        var observation = shape == 1 ? CreateAccepted() : CreateNoTiles();
        var reason = admitted ? D3D12VolumeOpticalAdmissionReason.AdmittedRasterSamples : D3D12VolumeOpticalAdmissionReason.NoCertifiedRasterTiles;
        Assert.IsTrue(observation.Available);
        Assert.IsTrue(observation.IsValid);
        Assert.AreEqual(shape != 1, observation.IsValidNoTiles);
        var diagnostics = new ResourceDiagnostics();
        diagnostics.SetOpticalStatus(admitted ? D3D12OpticalStatus.ReadyRasterForeground : D3D12OpticalStatus.UnsupportedCoverage);
        diagnostics.SetVolumeOpticalReason(reason, 0, default, observation);
        diagnostics.BeginDraw(7, 11);
        Assert.IsTrue(diagnostics.TryRead(out var pending));
        Assert.IsFalse(pending.VolumeOpticalRasterObservation.Available);
        Assert.AreEqual(0UL, pending.FrameSequence);
        diagnostics.Signal(11, draw: true);
        AssertTuple(diagnostics, observation, 7, 11, reason);

        // Pending state for another profile cannot relabel a previously submitted draw.
        diagnostics.SetOpticalStatus(D3D12OpticalStatus.Disabled);
        diagnostics.BeginTextureCopy(12, 0, 0);
        diagnostics.SignalTextureCopy(12);
        diagnostics.BeginPresent(13, 0);
        diagnostics.Signal(13, draw: false);
        diagnostics.Presented(13, 1234);
        diagnostics.Complete(13);
        AssertTuple(diagnostics, observation, 7, 11, reason);
        diagnostics.BeginDraw(8, 14);
        AssertTuple(diagnostics, observation, 7, 11, reason);
        diagnostics.Signal(14, draw: true);
        AssertTuple(diagnostics, default, 8, 14, D3D12VolumeOpticalAdmissionReason.Unspecified);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void OnlyCompatibleReasonsAcceptDetailsAndLegacySettersAlwaysClearThem(bool accepted)
    {
        var observation = accepted ? CreateAccepted() : CreateNoTiles();
        var diagnostics = new ResourceDiagnostics();
        ulong sequence = 0;
        foreach (var reason in Enum.GetValues<D3D12VolumeOpticalAdmissionReason>())
        {
            diagnostics.SetVolumeOpticalReason(reason, 23, default, observation);
            diagnostics.BeginDraw(++sequence, sequence);
            diagnostics.Signal(sequence, draw: true);
            AssertTuple(diagnostics,
                reason == D3D12VolumeOpticalAdmissionReason.AdmittedRasterSamples ||
                    (reason == D3D12VolumeOpticalAdmissionReason.NoCertifiedRasterTiles && !accepted) ? observation : default,
                sequence, sequence, reason);
        }

        var legacyReason = accepted ? D3D12VolumeOpticalAdmissionReason.AdmittedRasterSamples :
            D3D12VolumeOpticalAdmissionReason.NoCertifiedRasterTiles;
        for (var legacy = 0; legacy < 4; legacy++)
        {
            diagnostics.SetVolumeOpticalReason(legacyReason, 0, default, observation);
            switch (legacy)
            {
                case 0: diagnostics.SetVolumeOpticalReason(legacyReason); break;
                case 1: diagnostics.SetVolumeOpticalReason(legacyReason, 23); break;
                case 2: diagnostics.SetVolumeOpticalReason(legacyReason, 23, default); break;
                default: diagnostics.SetVolumeOpticalReason(legacyReason, 23, default, default); break;
            }
            diagnostics.BeginDraw(++sequence, sequence);
            diagnostics.Signal(sequence, draw: true);
            AssertTuple(diagnostics, default, sequence, sequence, legacyReason);
        }
    }

    [TestMethod]
    public void InvalidClassifiersAndMismatchedNoTilesReasonCannotFabricateDetails()
    {
        Assert.AreEqual(default, D3D12VolumeOpticalRasterObservation.Create(default, default, false, 0));
        var accepted = Trace(100);
        Assert.IsGreaterThan(0, accepted.Counts.Accepted);
        var acceptedObservation = D3D12VolumeOpticalRasterObservation.Create(accepted, accepted, false, 0);
        Assert.IsTrue(acceptedObservation.IsValid);
        Assert.IsFalse(acceptedObservation.IsValidNoTiles);
        var mismatch = new ResourceDiagnostics();
        mismatch.SetVolumeOpticalReason(D3D12VolumeOpticalAdmissionReason.NoCertifiedRasterTiles, 0, default, acceptedObservation);
        mismatch.BeginDraw(1, 1);
        mismatch.Signal(1, draw: true);
        AssertTuple(mismatch, default, 1, 1, D3D12VolumeOpticalAdmissionReason.NoCertifiedRasterTiles);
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
        foreach (var reason in new[] { D3D12VolumeOpticalAdmissionReason.NoCertifiedRasterTiles, D3D12VolumeOpticalAdmissionReason.AdmittedRasterSamples })
        {
            diagnostics.SetVolumeOpticalReason(reason, 0, default, invalid);
            diagnostics.BeginDraw(1, 1);
            diagnostics.Signal(1, draw: true);
            AssertTuple(diagnostics, default, 1, 1, reason);
        }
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
        const int sceneOutputPassSlots = 1;
        const int rainPassSlots = 1;
        const int waterPassSlots = 7;
        const int imagePassSlots = 2;
        const int occlusionPassSlots = 3;
        const int temporalPassSlots = 2;
        const int interfacePassSlots = 1;
        const int lightningPassSlots = 2;
        const int smokePassSlots = 1;
        const int particlePassSlots = 1;
        const int plumePassSlots = 1;
        const int lampPassSlots = 1;
        const int hazePassSlots = 1;
        var passObservationBytes = Unsafe.SizeOf<D3D12PassObservation>();
        Assert.AreEqual(8, passObservationBytes);
        var actualPassSlots = Unsafe.SizeOf<D3D12ResourceSnapshot.PassObservations>() / passObservationBytes;
        Assert.AreEqual(42, actualPassSlots);
        Assert.AreEqual(D3D12ResourceSnapshot.PassObservations.Length, actualPassSlots);
        Assert.AreEqual(baselinePassSlots + foregroundReplayPassSlots + sceneOutputPassSlots + rainPassSlots + waterPassSlots + occlusionPassSlots + temporalPassSlots + interfacePassSlots + lightningPassSlots + smokePassSlots + imagePassSlots + particlePassSlots + plumePassSlots + lampPassSlots + hazePassSlots, actualPassSlots);
        var foregroundReplaySnapshotBytes = foregroundReplayPassSlots * passObservationBytes;
        Assert.AreEqual(24, foregroundReplaySnapshotBytes);
        // The optional scene output owns one pass slot and one resource owner balance.
        var sceneOutputSnapshotBytes = sceneOutputPassSlots * passObservationBytes + Unsafe.SizeOf<D3D12ResourceBalance>();
        Assert.AreEqual(56, sceneOutputSnapshotBytes);
        // Rain keeps its small buffer in the balance of the scene output.
        var rainSnapshotBytes = rainPassSlots * passObservationBytes;
        Assert.AreEqual(8, rainSnapshotBytes);
        // Water does the same, with color, depth, the copy for the foreground route, what it reflects, wet ground that reflects too, one pass for a camera below it and one for spray.
        var waterSnapshotBytes = waterPassSlots * passObservationBytes;
        Assert.AreEqual(56, waterSnapshotBytes);
        // Ambient occlusion has one pass for the result and one for each scene color that takes it.
        var occlusionSnapshotBytes = occlusionPassSlots * passObservationBytes;
        Assert.AreEqual(24, occlusionSnapshotBytes);
        // Temporal anti-aliasing has one pass for the result and one for the copy.
        var temporalSnapshotBytes = temporalPassSlots * passObservationBytes;
        Assert.AreEqual(16, temporalSnapshotBytes);
        // The exposure and the glow also keep their resources in the balance of the scene output.
        var imageSnapshotBytes = imagePassSlots * passObservationBytes;
        Assert.AreEqual(16, imageSnapshotBytes);
        // The user interface owns one pass slot and one resource owner balance.
        var interfaceSnapshotBytes = interfacePassSlots * passObservationBytes + Unsafe.SizeOf<D3D12ResourceBalance>();
        Assert.AreEqual(56, interfaceSnapshotBytes);
        // Haze owns no resource.
        const int hazeSnapshotBytes = 8;
        Assert.AreEqual(hazeSnapshotBytes, hazePassSlots * passObservationBytes);
        // Lightning keeps its small buffer in the balance of the scene output.
        var lightningSnapshotBytes = lightningPassSlots * passObservationBytes;
        Assert.AreEqual(16, lightningSnapshotBytes);
        // Smoke keeps its buffers and textures in the balance of the scene output.
        var smokeSnapshotBytes = smokePassSlots * passObservationBytes;
        Assert.AreEqual(8, smokeSnapshotBytes);
        // Particles keep their buffers in the balance of the scene output.
        var particleSnapshotBytes = particlePassSlots * passObservationBytes;
        Assert.AreEqual(8, particleSnapshotBytes);
        // Plumes keep their small buffer in the balance of the scene output.
        var plumeSnapshotBytes = plumePassSlots * passObservationBytes;
        Assert.AreEqual(8, plumeSnapshotBytes);
        // The shown and the dropped lamps of the frame, and the pass of their shadows.
        var lampSnapshotBytes = 2 * sizeof(int) + lampPassSlots * passObservationBytes;
        var meshUploadBytes = Unsafe.SizeOf<D3D12MeshUploadObservation>();
        Assert.AreEqual(32, meshUploadBytes);
        Assert.IsFalse(RuntimeHelpers.IsReferenceOrContainsReferences<D3D12MeshUploadObservation>());
        const int meshUploadSnapshotCopies = 2; // ResourceDiagnostics state and published values.
        Assert.AreEqual(64, meshUploadSnapshotCopies * meshUploadBytes);
        Assert.AreEqual(baselineSnapshotBytes + observationBytes + foregroundReplaySnapshotBytes + sceneOutputSnapshotBytes + rainSnapshotBytes + waterSnapshotBytes + occlusionSnapshotBytes + temporalSnapshotBytes + interfaceSnapshotBytes + lightningSnapshotBytes + smokeSnapshotBytes + imageSnapshotBytes + particleSnapshotBytes + plumeSnapshotBytes + lampSnapshotBytes + hazeSnapshotBytes + meshUploadBytes,
            snapshotBytes);
        Assert.AreEqual(typeof(D3D12VolumeOpticalRasterObservation),
            typeof(GpuDevice).GetField("_volumeOpticalRasterObservation", BindingFlags.Instance | BindingFlags.NonPublic)!.FieldType);
        Assert.AreEqual(typeof(D3D12VolumeOpticalRasterObservation),
            typeof(ResourceDiagnostics).GetField("_volumeOpticalRasterObservation", BindingFlags.Instance | BindingFlags.NonPublic)!.FieldType);
        Console.WriteLine($"Raster observation managed value={observationBytes}B; snapshot={snapshotBytes}B; " +
            $"baseline snapshot={baselineSnapshotBytes}B; retained raster fixed payload delta={4 * observationBytes}B " +
            "(device pending + diagnostics pending + state + published); " +
            $"foreground replay={foregroundReplayPassSlots} extra inline pass slots * {passObservationBytes}B " +
            $"= {foregroundReplaySnapshotBytes}B per snapshot, {3 * foregroundReplaySnapshotBytes}B retained across " +
            $"ResourceDiagnostics state/published/passes; scene output adds {sceneOutputSnapshotBytes}B and rain {rainSnapshotBytes}B per snapshot. " +
            $"Mesh uploads add {meshUploadBytes}B per snapshot, {meshUploadSnapshotCopies * meshUploadBytes}B retained host values. " +
            "Excludes caller value copies, object headers and containing-object padding.");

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
        bool admitted = sequence % 2 == 0;
        var observation = admitted ? CreateAccepted() : CreateNoTiles();
        diagnostics.SetOpticalStatus(admitted ? D3D12OpticalStatus.ReadyRasterForeground : D3D12OpticalStatus.UnsupportedCoverage);
        diagnostics.SetVolumeOpticalReason(admitted ? D3D12VolumeOpticalAdmissionReason.AdmittedRasterSamples :
            D3D12VolumeOpticalAdmissionReason.NoCertifiedRasterTiles, 0, default, observation);
        diagnostics.BeginDraw(sequence, sequence);
        diagnostics.Signal(sequence, draw: true);
    }

    private static D3D12VolumeOpticalRasterObservation CreateAccepted()
    {
        var trace = Trace(100);
        return D3D12VolumeOpticalRasterObservation.Create(trace, trace, false, 0);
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
