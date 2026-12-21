using System.Numerics;
using Groundwork.Core;
using Groundwork.Platform.Windows;

namespace Groundwork.Rendering.D3D12.Tests;

public sealed partial class PresentationSmokeTests
{
    private const string OrbitalBindingA = "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
    private const string OrbitalBindingB = "BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB";

    [TestMethod]
    [TestCategory("WindowsDesktopSmoke")]
    [DataRow(false)]
    [DataRow(true)]
    public void WarpNativeOrbitalCaptureBindsActualDrawsAndSuppression(bool fused) => VerifyNativeOrbitalCapture(true, fused);

    [TestMethod]
    [TestCategory("WindowsDesktopSmoke")]
    [DataRow(false)]
    [DataRow(true)]
    public void NvidiaNativeOrbitalCaptureBindsActualDrawsAndSuppression(bool fused) => VerifyNativeOrbitalCapture(false, fused);

    private static void VerifyNativeOrbitalCapture(bool warp, bool fused)
    {
        var tiles = ClosedCubeTiles();
        var marker = new RenderMeshInstance(RenderMesh.Create(
            [new(20, 0, -1.05f), new(20.1f, 0, -1.05f), new(20, .1f, -1.05f)], [0, 1, 2, 2, 1, 0]), Vector3.Zero);
        var region = RenderMeshRegion.CreateFixedOrbital(tiles, marker, true, true, .9);
        var trace = new GpuOrbitalCaptureTrace(16);
        var scene = new RenderScene(Matrix4x4.Identity, Vector4.One,
            Matrix4x4.CreateLookAt(new(0, 0, 4), Vector3.Zero, Vector3.UnitY), 1, .1f, 20);
        var frame = new RenderFrame(1, new(.15f, .25f, .35f, 1), scene)
            { Sky = fused ? SkyFixture() : null, OrbitalCaptureBinding = OrbitalBindingA };
        var reject = false;
        var executes = 0;
        var hooks = new GpuRetirementTestHooks(RejectRecordedPlan: _ => reject, BeforeExecute: _ => executes++);
        using (var gpu = new GpuDevice(warp, enableDebugLayer: true, enableDred: true, region: region,
            retirementHooks: hooks, twilightPreview: fused, skyLookupPrototype: false, skySolarTable: fused, fuseTerrainSky: fused,
            flatFusedSky: fused, sessionOrbitalMeshes: true, orbitalCapture: trace))
        {
            AssertPlanetAdapter(gpu.Adapter, warp);
            var measureFrameScope = warp && !fused;
            if (measureFrameScope) gpu.EnablePropMeasurements(1, frameMeasurements: true);
            _ = GpuDevice.RenderOffscreen(gpu, 128, 96, frame with { OrbitalCaptureBinding = null });
            Assert.IsFalse(trace.TryRead(out _), "Null metadata means orbital capture was not requested.");
            if (measureFrameScope)
            {
                Assert.IsTrue(gpu.TryCollectMeasurements(out _, out var unboundTiming));
                Assert.IsFalse(unboundTiming.OrbitalCaptureBound);
            }
            var before = GpuDevice.RenderOffscreen(gpu, 128, 96, frame);
            Assert.IsTrue(trace.TryRead(out var first));
            Assert.IsTrue(first.Complete); Assert.IsTrue(first.HorizonAdmitted);
            if (measureFrameScope)
            {
                Assert.IsTrue(gpu.TryCollectMeasurements(out _, out var boundTiming));
                Assert.IsTrue(boundTiming.OrbitalCaptureBound);
                Assert.AreEqual(first.OwnerLifetime, boundTiming.OwnerLifetime);
                Assert.AreEqual(first.Sequence, boundTiming.Sequence);
                Assert.AreEqual(first.QueueFence, boundTiming.DrawFence);
            }
            Assert.AreEqual(frame, first.Frame); Assert.AreEqual(97, first.GroupCount); Assert.AreEqual(96, first.MarkerIndex);
            Assert.AreEqual(OrbitalCaptureIdentity.ComputeGeometrySha256(region.Instances), first.GeometrySha256);
            Assert.AreEqual(OrbitalCaptureIdentity.ComputePositionIndexSha256(region.Instances), first.PositionsSha256);
            Assert.AreEqual(OrbitalCaptureIdentity.ComputeTrianglePositionsSha256(region.Instances), first.TrianglePositionsSha256);
            Assert.AreEqual(.9, first.HorizonInnerRadius!.Value);
            Assert.IsGreaterThan(0, Count(first.HorizonRejected));
            Assert.IsFalse(first.HorizonRejected.Contains(96));
            Assert.IsGreaterThan(0UL, first.QueueFence); Assert.IsGreaterThan(0L, first.SubmittedQpc - first.RecordingStartedQpc);
            Assert.AreEqual(fused ? 1UL : 0UL, first.FusedSkyTriangles);
            VerifyCapturedGroups(first, region.Instances);
            frame = frame with { Sequence = 2, Scene = scene with { SuppressOrbitalHorizon = true } };
            _ = GpuDevice.RenderOffscreen(gpu, 128, 96, frame);
            Assert.IsTrue(trace.TryRead(out var suppressed)); Assert.IsTrue(suppressed.Complete);
            Assert.IsFalse(suppressed.HorizonAdmitted); Assert.AreEqual(0, Count(suppressed.HorizonRejected));
            for (var index = 0; index < 97; index++)
                if (first.HorizonRejected.Contains(index)) Assert.IsTrue(suppressed.TerrainSubmitted.Contains(index));
            // Capture metadata never becomes rendering/opacity authority, nor changes the pixels.
            frame = frame with { Sequence = 3, Scene = scene, OrbitalCaptureBinding = "invalid" };
            var invalid = GpuDevice.RenderOffscreen(gpu, 128, 96, frame);
            Assert.IsTrue(trace.TryRead(out var unbound)); Assert.IsFalse(unbound.Complete); Assert.IsFalse(unbound.BindingValid);
            Assert.IsNull(unbound.Frame.OrbitalCaptureBinding);
            for (var y = 0; y < 96; y++) for (var x = 0; x < 128; x++)
            {
                Assert.IsTrue(before.ColorAt(x, y).SequenceEqual(invalid.ColorAt(x, y)));
                Assert.AreEqual(before.DepthAt(x, y), invalid.DepthAt(x, y));
            }
            var priorExecutes = executes;
            reject = true;
            var rejected = frame with { Sequence = 4, OrbitalCaptureBinding = OrbitalBindingA };
            Assert.ThrowsExactly<InvalidOperationException>(() => GpuDevice.RenderOffscreen(gpu, 128, 96, rejected));
            Assert.AreEqual(priorExecutes, executes);
            Assert.IsFalse(trace.TryRead(out _), "Rejected recordings must not masquerade as executed work.");
            reject = false;
            _ = GpuDevice.RenderOffscreen(gpu, 128, 96, rejected with { Sequence = 5 });
            Assert.IsTrue(trace.TryRead(out var afterRejection));
            Assert.AreEqual(5UL, afterRejection.Sequence); Assert.IsTrue(afterRejection.Complete);
            Assert.AreEqual(first.HorizonRejected, afterRejection.HorizonRejected);
            Assert.IsNull(gpu.CaptureDred()); gpu.Dispose();
            AssertCleanDiagnostics(new(gpu.Adapter, gpu.DebugLayerEnabled, gpu.DredEnabled, gpu.FinalDebugSummary, null), true);
        }
        // B is the actual uncullable policy and uses the same source geometry.
        var unculled = RenderMeshRegion.CreateFixedOrbital(tiles, marker, false, false);
        using (var gpu = new GpuDevice(warp, enableDebugLayer: true, enableDred: true, region: unculled,
            twilightPreview: false, orbitalCapture: trace))
        {
            frame = new RenderFrame(4, Vector4.One, scene) { OrbitalCaptureBinding = OrbitalBindingB };
            _ = GpuDevice.RenderOffscreen(gpu, 128, 96, frame);
            Assert.IsTrue(trace.TryRead(out var b)); Assert.IsTrue(b.Complete);
            Assert.IsFalse(b.FrustumEnabled); Assert.IsFalse(b.HorizonAdmitted);
            Assert.AreEqual(97, Count(b.TerrainSubmitted));
            Assert.AreEqual(49_154UL, b.SubmittedTerrainTriangles);
            Assert.AreEqual(0, Count(b.FrustumRejected)); Assert.AreEqual(0, Count(b.HorizonRejected));
            gpu.Dispose(); AssertCleanDiagnostics(new(gpu.Adapter, gpu.DebugLayerEnabled, gpu.DredEnabled, gpu.FinalDebugSummary, null), true);
        }
        Assert.AreEqual(0L, trace.DroppedCount); Assert.AreEqual(0L, trace.AttachmentFailures);
    }

    [TestMethod]
    [TestCategory("WindowsDesktopSmoke")]
    public Task WarpNativeOrbitalCapturePreservesColorLineageWithoutChangingCacheIdentity() => VerifyNativeOrbitalCaptureColorLineage(true);

    [TestMethod]
    [TestCategory("WindowsDesktopSmoke")]
    public Task NvidiaNativeOrbitalCapturePreservesColorLineageWithoutChangingCacheIdentity() => VerifyNativeOrbitalCaptureColorLineage(false);

    private static async Task VerifyNativeOrbitalCaptureColorLineage(bool warp)
    {
        if (Environment.GetEnvironmentVariable("GROUNDWORK_SKY_REUSE_BACKGROUND") != "1" ||
            Environment.GetEnvironmentVariable("GROUNDWORK_TWILIGHT_PREVIEW") != "1" ||
            Environment.GetEnvironmentVariable("GROUNDWORK_SKY_SCATTERING_ATLAS") != "1" ||
            Environment.GetEnvironmentVariable("GROUNDWORK_SKY_FUSE_TERRAIN") != "1" ||
            Environment.GetEnvironmentVariable("GROUNDWORK_SKY_FUSED_FLAT") != "1")
            Assert.Inconclusive("The native retained-color fixture requires the explicit portable flat Atlas/fusion preview flags.");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(40));
        var token = timeout.Token;
        var timing = new RuntimeTimingLimits(TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5));
        var runtime = CreateRuntime(timing);
        var context = new EngineModuleContext(TimeProvider.System, timing, runtime.Reporter, runtime.StopControl);
        var mesh = RenderMesh.CreateWithTerrainNormals(
            [new(-.65f, -.7f, -3), new(.8f, -.7f, -3), new(.1f, .65f, -3)], [0, 1, 2], [], [0, 0, 0]);
        var pair = new RenderMeshPair(new(mesh, Vector3.Zero), new(RenderMesh.Create([], []), Vector3.Zero));
        var trace = new GpuOrbitalCaptureTrace(128);
        var presents = new D3D12NativePresentTrace(128);
        var title = $"Groundwork native capture {Guid.NewGuid():N}";
        await using var window = new WindowsHostModule(new WindowsHostOptions(title, 320, 180, 32), runtime.UiWake, runtime.RuntimeOwnership);
        await using var renderer = D3D12Renderer.CreateWithMeshes(window, runtime.RuntimeOwnership, pair,
            QualificationDiagnostics with { OrbitalCapture = trace, NativePresentTrace = presents }, useWarp: warp,
            startupTimeout: TimeSpan.FromSeconds(10), operationTimeout: TimeSpan.FromSeconds(5));
        var records = new Dictionary<ulong, D3D12OrbitalFrameRecord>();
        var preserved = 0;
        try
        {
            await window.InitializeAsync(context, token); await window.StartAsync(token);
            await renderer.InitializeAsync(context, token); await renderer.StartAsync(token);
            AssertPlanetAdapter(renderer.ReadDiagnostics().Adapter, warp);
            var scene = new RenderScene(Matrix4x4.Identity, Vector4.One, Matrix4x4.Identity, 1, .1f, 20);
            var sky = SkyFixture() with { EyeMeters = new(0, 4097, 0), AtmosphereRadiusMeters = 4208,
                RayleighHeightMeters = 40, AerosolHeightMeters = 14, SunDirection = Vector3.Normalize(new(0, -.02f, -1)) };
            for (ulong sequence = 1; sequence <= 12; sequence++)
            {
                var frame = new RenderFrame(sequence, Vector4.Zero, scene) { Sky = sky,
                    OrbitalCaptureBinding = (sequence & 1) == 0 ? OrbitalBindingA : OrbitalBindingB };
                Assert.AreEqual(RenderSubmissionResult.Accepted, renderer.TrySubmit(frame));
                Assert.AreEqual(sequence, (await renderer.WaitForPresentedAsync(sequence, token)).LastPresentedSequence);
                while (trace.TryRead(out var record))
                {
                    Assert.AreEqual(frame.Scene, record.Frame.Scene);
                    if (record.PreservedColor)
                    {
                        preserved++; Assert.IsTrue(record.ColorLineageAvailable); Assert.IsFalse(record.Complete);
                        Assert.IsFalse(record.MatrixAvailable); Assert.IsFalse(record.HorizonEvaluated);
                        Assert.AreEqual(0UL, record.SubmittedTerrainTriangles); Assert.AreEqual(0UL, record.TerrainColorDrawCalls);
                        Assert.IsTrue(records.TryGetValue(record.ColorSourceFence, out var source));
                        Assert.AreEqual(record.ColorSourceSequence, source.Sequence);
                        Assert.AreEqual(record.GeometrySha256, source.GeometrySha256);
                        Assert.AreEqual(source.Frame.Scene, record.Frame.Scene);
                        Assert.IsGreaterThan(record.ColorSourceFence, record.QueueFence);
                        Assert.IsGreaterThan(0, Count(record.Unknown), "Fresh group rejection is deliberately unavailable on retained color.");
                    }
                    records.Add(record.QueueFence, record);
                }
            }
            Assert.IsGreaterThan(0, preserved, "Changing only the diagnostic digest must not invalidate color reuse.");
            Assert.AreEqual(0L, trace.DroppedCount); Assert.AreEqual(0L, trace.AttachmentFailures);
            await renderer.StopAsync(token); await window.StopAsync(token);
            while (trace.TryRead(out var finalRecord)) records.Add(finalRecord.QueueFence, finalRecord);
            var markers = presents.Read(out var presentDrops);
            Assert.AreEqual(0L, presentDrops);
            var joined = 0;
            foreach (var present in markers)
            {
                if (present.RenderQueueFence == 0) continue;
                Assert.IsTrue(records.TryGetValue(present.RenderQueueFence, out var rendered));
                Assert.AreEqual(rendered.OwnerLifetime, present.RenderOwnerLifetime);
                Assert.AreEqual(rendered.Sequence, present.RenderFrameSequence);
                Assert.AreEqual(rendered.SwapChainLifetime, present.SwapChainLifetime);
                Assert.AreEqual(rendered.ProcessId, present.ProcessId);
                Assert.AreEqual(rendered.NativeThreadId, present.NativeThreadId);
                Assert.IsGreaterThanOrEqualTo(rendered.SubmittedQpc, present.BeforeQpc);
                Assert.IsGreaterThan(rendered.QueueFence, present.QueueFence, "Present owns a distinct later signal; no +1 mapping is assumed.");
                joined++;
            }
            Assert.IsGreaterThanOrEqualTo(12, joined);

            AssertCleanDiagnostics(renderer.ReadDiagnostics(), true);
        }
        finally { runtime.StopControl.RequestStop(HostStopReason.ExternalCancellation); }
    }

    private static int Count(D3D12OrbitalGroupMask mask) => BitOperations.PopCount(mask.Low) + BitOperations.PopCount(mask.High);

    private static void VerifyCapturedGroups(in D3D12OrbitalFrameRecord record, ReadOnlySpan<RenderMeshInstance> instances)
    {
        Assert.IsTrue(record.MatrixAvailable); Assert.AreEqual(0, Count(record.Unknown));
        ulong triangles = 0;
        Matrix4x4.Invert(record.Frame.Scene!.Value.View, out var inverse);
        var eye = inverse.Translation; var radius = record.HorizonInnerRadius!.Value;
        for (var index = 0; index < instances.Length; index++)
        {
            var classifications = (record.FrustumRejected.Contains(index) ? 1 : 0) + (record.HorizonRejected.Contains(index) ? 1 : 0) +
                (record.DamageRejected.Contains(index) ? 1 : 0) + (record.TerrainSubmitted.Contains(index) ? 1 : 0);
            Assert.AreEqual(1, classifications, $"Actual group {index} must have one final decision.");
            ref readonly var instance = ref instances[index];
            if (record.TerrainSubmitted.Contains(index)) triangles += (ulong)instance.Mesh.Indices.Length / 3;
            if (!record.HorizonRejected.Contains(index)) continue;
            foreach (var vertex in instance.Mesh.Positions)
            {
                var point = vertex + instance.Translation;
                var dx = (double)point.X - eye.X; var dy = (double)point.Y - eye.Y; var dz = (double)point.Z - eye.Z;
                var lengthSquared = dx * dx + dy * dy + dz * dz;
                var projection = -((double)eye.X * dx + (double)eye.Y * dy + (double)eye.Z * dz);
                var discriminant = projection * projection - lengthSquared * ((double)eye.LengthSquared() - radius * radius);
                Assert.IsGreaterThan(0d, discriminant);
                var entry = (projection - Math.Sqrt(discriminant)) / lengthSquared;
                Assert.IsTrue(entry is > 0 and < 1, "A horizon-rejected vertex must lie behind the actual inner sphere.");
            }
        }
        Assert.AreEqual(triangles, record.SubmittedTerrainTriangles);
    }
}
