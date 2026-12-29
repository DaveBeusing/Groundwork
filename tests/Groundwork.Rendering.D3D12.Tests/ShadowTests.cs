using System.Numerics;
using Groundwork.Core;
using Groundwork.Platform.Windows;
using Groundwork.Voxels;

namespace Groundwork.Rendering.D3D12.Tests;

public sealed partial class PresentationSmokeTests
{
    [TestMethod]
    public void WarpShadowReadbackCoversDirectionSplitRebaseAndReplacement() => VerifyShadows(true, false);

    [TestMethod]
    [TestCategory("WindowsDesktopSmoke")]
    [DataRow(true)]
    [DataRow(false)]
    public void ShadowReadbackWithDebugLayerAndDred(bool warp) => VerifyShadows(warp, true);

    private static void VerifyShadows(bool warp, bool debug)
    {
        var origin = PlanetLocalFrame.Create(default);
        var depthPreparations = 0;
        var rejectRecording = false;
        var gpu = new GpuDevice(warp, enableDebugLayer: true, enableDred: true, region: Region(origin, true),
            retirementHooks: new(RejectRecordedPlan: _ => rejectRecording)
            { ShadowDepthPrepared = () => depthPreparations++ });
        using (gpu)
        {
            AssertPlanetAdapter(gpu.Adapter, warp);
            Assert.IsTrue(gpu.DredEnabled);
            if (debug)
                Assert.IsTrue(gpu.DebugLayerEnabled);
            var positive = Vector3.Normalize(new Vector3(1, 0, 1));
            var negative = Vector3.Normalize(new Vector3(-1, 0, 1));
            var left = Read(origin, positive, 0);
            var firstPasses = gpu.RecordedShadowPasses;
            Assert.AreEqual(2UL, firstPasses);
            Assert.AreEqual(1, depthPreparations);
            var reused = Read(origin, positive, 0);
            Assert.AreEqual(firstPasses, gpu.RecordedShadowPasses);
            Assert.AreEqual(1, depthPreparations, "Published unchanged cascades must reuse their depth range.");
            Assert.IsTrue(left.ColorAt(65, 48).SequenceEqual(reused.ColorAt(65, 48)));
            var right = Read(origin, negative, 0);
            Assert.AreEqual(firstPasses + 2, gpu.RecordedShadowPasses);
            Assert.AreEqual(2, depthPreparations, "A changed light basis must recompute depth.");
            Assert.IsGreaterThan(left.ColorAt(65, 48)[0] + 80, left.ColorAt(95, 48)[0]);
            Assert.IsGreaterThan(right.ColorAt(95, 48)[0] + 80, right.ColorAt(65, 48)[0]);

            var fogged = Read(origin, positive, 0, fog: true);
            Assert.IsGreaterThan((byte)40, fogged.ColorAt(65, 48)[2]);
            Assert.IsGreaterThan(left.ColorAt(95, 48)[2], fogged.ColorAt(95, 48)[2]);

            // Move the same receiver through 22, 24 and 26 m of positive view depth.
            foreach (var depth in new[] { 21.9, 22.1, 24.0, 25.9, 26.1 })
            {
                var image = Read(origin, positive, depth - 24);
                Assert.IsGreaterThan(image.ColorAt(65, 48)[0] + 80, image.ColorAt(95, 48)[0], $"Depth {depth}");
            }

            Assert.IsTrue(origin.TryRebase(new PlanetVector(32, -16, 8), out var shifted));
            Replace(Region(shifted, true));
            var rebased = Read(shifted, positive, 0);
            for (var x = 60; x <= 100; x++)
                Assert.AreEqual((float)left.ColorAt(x, 48)[0], rebased.ColorAt(x, 48)[0], 1f, $"x={x}");

            // Only the replacement's buffers are available to either depth pass.
            Replace(Region(shifted, false));
            var beforeReplacement = gpu.RecordedShadowPasses;
            var edited = Read(shifted, positive, 0);
            Assert.AreEqual(beforeReplacement + 2, gpu.RecordedShadowPasses);
            var lowSun = Vector3.Normalize(new Vector3(1, 0, 0.10f));
            var lowLit = Read(shifted, lowSun, 0, shadows: false);
            var lowShadowed = Read(shifted, lowSun, 0);
            for (var x = 55; x <= 105; x++)
                Assert.AreEqual((float)lowLit.ColorAt(x, 48)[0], lowShadowed.ColorAt(x, 48)[0], 1f, $"Low sun x={x}");
            Assert.IsGreaterThan(left.ColorAt(65, 48)[0] + 80, edited.ColorAt(65, 48)[0]);

            var stable = Read(shifted, positive, 0);
            var beforeRejected = depthPreparations;
            var passesBeforeRejected = gpu.RecordedShadowPasses;
            rejectRecording = true;
            Assert.ThrowsExactly<InvalidOperationException>(() => Read(shifted, positive, 0));
            Assert.AreEqual(beforeRejected, depthPreparations,
                "A cached recording uses only the submitted depth pair.");
            Assert.AreEqual(passesBeforeRejected, gpu.RecordedShadowPasses);
            rejectRecording = false;
            var recovered = Read(shifted, positive, 0);
            Assert.AreEqual(beforeRejected + 1, depthPreparations,
                "Rejected recording invalidates the published pair before retry.");
            Assert.AreEqual(passesBeforeRejected + 2, gpu.RecordedShadowPasses);
            for (var y = 0; y < 96; y++)
            for (var x = 0; x < 160; x++)
            {
                Assert.IsTrue(stable.ColorAt(x, y).SequenceEqual(recovered.ColorAt(x, y)));
                Assert.AreEqual(stable.DepthAt(x, y), recovered.DepthAt(x, y));
            }
            var beforeClippedCascades = depthPreparations;
            Read(shifted, positive, 0, nearPlane: 28);
            Read(shifted, positive, 0, nearPlane: 28);
            Read(shifted, positive, 0, farPlane: 20);
            Read(shifted, positive, 0, farPlane: 20);
            Assert.AreEqual(beforeClippedCascades + 4, depthPreparations,
                "A missing cascade must retain the full depth preparation path.");
            Assert.IsNull(gpu.CaptureDred());
        }
        Assert.AreEqual(0, gpu.LiveMeshBuffers);
        AssertCleanDiagnostics(new(gpu.Adapter, gpu.DebugLayerEnabled, gpu.DredEnabled, gpu.FinalDebugSummary, null), true);

        void Replace(RenderMeshRegion region)
        {
            var old = gpu.ActiveMeshGeometry;
            gpu.ActiveMeshGeometry = gpu.PrepareMeshGeometry(region);
            old?.Dispose();
        }

        OffscreenFrame Read(PlanetLocalFrame local, Vector3 sun, double eyeZ, bool fog = false, bool shadows = true,
            float nearPlane = .1f, float farPlane = 100)
        {
            var camera = new VolumeCamera(new(1, 1, local), new(0, 0, eyeZ), -Vector3.UnitZ, Vector3.UnitY,
                0.65f, nearPlane, farPlane, Vector4.One, Vector4.Zero)
            {
                Sunlight = new(sun, new(0.85f), new(0.12f)), TerrainShadows = shadows,
                Fog = fog ? new(Vector3.UnitZ, 0, 64, 1) : null,
            };
            Assert.IsTrue(D3D12Renderer.TryCreateVolumeFrame(camera, 1, out var frame));
            return GpuDevice.RenderOffscreen(gpu, 160, 96, frame);
        }

        static RenderMeshRegion Region(PlanetLocalFrame local, bool caster)
        {
            var translation = local.ToLocal(default);
            var floor = new RenderMeshInstance(Quad(8, 5, -24), translation);
            return new(caster ? [floor, new(Quad(1, 1, -21.5f), translation)] : [floor]);
        }

        static RenderMesh Quad(float x, float y, float z)
        {
            var normal = PackedTerrainNormal.Encode(Vector3.UnitZ);
            return RenderMesh.CreateWithTerrainNormals([new(-x, -y, z), new(x, -y, z), new(x, y, z), new(-x, y, z)],
                [0, 1, 2, 0, 2, 3], [], [normal, normal, normal, normal]);
        }
    }

    [TestMethod]
    [TestCategory("WindowsDesktopSmoke")]
    [DataRow(true)]
    [DataRow(false)]
    public async Task TerrainEditFirstPresentContainsNewShadowWithDebugLayerAndDred(bool warp)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var token = timeout.Token;
        using var run = new VolumeRun(editable: true, openFloor: true);
        var runtime = run.Fixture.Runtime;
        var timing = new RuntimeTimingLimits(TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(10));
        var context = new EngineModuleContext(run.Fixture.Clock, timing, runtime.Reporter, runtime.StopControl);
        await using var window = new WindowsHostModule(new WindowsHostOptions($"Groundwork shadow edit {Guid.NewGuid():N}",
            TerrainWidth, TerrainHeight, 32), runtime.UiWake, runtime.RuntimeOwnership);
        var frames = Enumerable.Range(0, 7)
            .Select(_ => new TaskCompletionSource<(ulong Generation, OffscreenFrame Pixels)>(
                TaskCreationOptions.RunContinuationsAsynchronously)).ToArray();
        await using var renderer = new D3D12Renderer(window, runtime.RuntimeOwnership, run.Terrain, 1,
            QualificationDiagnostics, warp, TimeSpan.FromSeconds(15), null, null)
        {
            VolumePresentReadbackForTests = (sequence, generation, pixels) =>
                frames[checked((int)sequence)].TrySetResult((generation, pixels)),
        };
        try
        {
            await window.InitializeAsync(context, token);
            await window.StartAsync(token);
            await renderer.InitializeAsync(context, token);
            await renderer.StartAsync(token);

            var view = run.Terrain.View;
            Assert.AreEqual(RenderSubmissionResult.Accepted, renderer.TrySubmitVolumeMask(view, 1, Vector4.Zero));
            await AwaitStatus(renderer, state => state.LastPresentedSequence == 1, token);
            await run.Publish(1, cut: false, renderer);
            using var previous = run.Terrain.TryRead();
            Assert.IsNotNull(previous);
            var beforeCamera = Camera(view);
            Assert.AreEqual(MeshReplacementSubmissionResult.Accepted,
                renderer.TrySubmitVolumeTerrain(previous.Info.Generation, 2, beforeCamera));
            var before = await Read(2, previous.Info.Generation);
            Assert.AreEqual(RenderSubmissionResult.Accepted,
                renderer.TrySubmitVolumeCamera(previous.Info.Generation, 3, beforeCamera with { TerrainShadows = false }));
            var beforeLit = await Read(3, previous.Info.Generation);

            var next = await run.CutFloor(renderer, token,
                new VolumeBrushIntent(1, 1, 1, new(32, 30, -1), new(35, 34, 2), VolumeBrushOperation.Add, 1),
                maskSequence: 4);
            using var edited = run.Terrain.TryRead();
            Assert.IsNotNull(edited);
            Assert.AreEqual(previous.Info.TerrainRevision + 1, edited.Info.TerrainRevision);
            Assert.AreNotEqual(previous.Info.Generation, edited.Info.Generation);
            var afterCamera = Camera(next);
            Assert.AreEqual(MeshReplacementSubmissionResult.Accepted,
                renderer.TrySubmitVolumeTerrain(edited.Info.Generation, 5, afterCamera));
            var after = await Read(5, edited.Info.Generation);
            Assert.AreEqual(RenderSubmissionResult.Accepted,
                renderer.TrySubmitVolumeCamera(edited.Info.Generation, 6, afterCamera with { TerrainShadows = false }));
            var afterLit = await Read(6, edited.Info.Generation);

            var newlyShadowed = 0;
            var status = renderer.Read();
            for (var y = 0; y < status.AppliedHeight; y++)
            for (var x = 0; x < status.AppliedWidth; x++)
            {
                if (before.DepthAt(x, y) < 1 &&
                    Math.Abs(before.DepthAt(x, y) - after.DepthAt(x, y)) <= 0.000001f &&
                    beforeLit.ColorAt(x, y).SequenceEqual(afterLit.ColorAt(x, y)) &&
                    Math.Abs(beforeLit.ColorAt(x, y)[0] - before.ColorAt(x, y)[0]) <= 1 &&
                    before.ColorAt(x, y)[0] - after.ColorAt(x, y)[0] > 4)
                    newlyShadowed++;
            }
            Assert.IsGreaterThan(0, newlyShadowed, "The first presented edit frame must darken unchanged receivers.");
            await renderer.StopAsync(token);
            var diagnostics = renderer.ReadDiagnostics();
            AssertPlanetAdapter(diagnostics.Adapter, warp);
            AssertCleanDiagnostics(diagnostics, diagnosticsRequested: true);
        }
        finally
        {
            runtime.StopControl.RequestStop(HostStopReason.ExternalCancellation);
        }

        static VolumeCamera Camera(VolumeViewIdentity identity) => VolumeCameraAt(identity, 32, 7) with
        {
            Sunlight = new(Vector3.Normalize(new Vector3(1, 0.25f, 0.6f)), Vector3.One, new(0.12f)),
            TerrainShadows = true,
        };

        async Task<OffscreenFrame> Read(ulong sequence, ulong generation)
        {
            var capture = await frames[checked((int)sequence)].Task.WaitAsync(token);
            Assert.AreEqual(sequence, renderer.Read().LastPresentedSequence);
            Assert.AreEqual(generation, capture.Generation);
            return capture.Pixels;
        }
    }

    [TestMethod]
    public void WarpShadowsLeaveCurvedSunlitTerrainClean() => VerifyCurvedTerrain(true);

    [TestMethod]
    [TestCategory("WindowsDesktopSmoke")]
    public void NvidiaShadowsLeaveCurvedSunlitTerrainClean() => VerifyCurvedTerrain(false);

    [TestMethod]
    public void WarpShadowsLeaveCoarseSunlitDomeClean() => VerifyCoarseDome(true);

    [TestMethod]
    [TestCategory("WindowsDesktopSmoke")]
    public void NvidiaShadowsLeaveCoarseSunlitDomeClean() => VerifyCoarseDome(false);

    // Every slope is flatter than the sun is high, so no point of this terrain lies in shadow.
    private static void VerifyCurvedTerrain(bool warp)
    {
        const int cells = 60;
        const float depth = -40;
        var positions = new Vector3[(cells + 1) * (cells + 1)];
        var normals = new uint[positions.Length];
        var indices = new List<uint>(cells * cells * 6);
        for (var row = 0; row <= cells; row++)
        for (var column = 0; column <= cells; column++)
        {
            float x = column - cells / 2, y = row - cells / 2;
            var (broad, broadSlope) = MathF.SinCos(0.7f * x + 0.3f * y);
            var (fine, fineSlope) = MathF.SinCos(2.1f * y - 1.3f * x);
            var index = row * (cells + 1) + column;
            positions[index] = new(x, y, depth + 0.5f * broad + 0.1f * fine);
            normals[index] = PackedTerrainNormal.Encode(new(-0.35f * broadSlope + 0.13f * fineSlope,
                -0.15f * broadSlope - 0.21f * fineSlope, 1));
            if (row == cells || column == cells)
                continue;
            var corner = (uint)index;
            const uint next = cells + 1;
            indices.AddRange([corner, corner + 1, corner + next + 1, corner, corner + next + 1, corner + next]);
        }

        VerifySunlit(RenderMesh.CreateWithTerrainNormals(positions, [.. indices], [], normals), 40, warp);
    }

    // A convex dome of twelve steep segments, like a small stone. Its normals bend by 30 degrees from ring to ring.
    // Every triangle faces the sun, so no point lies in shadow.
    private static void VerifyCoarseDome(bool warp)
    {
        const int segments = 12;
        const float radius = 13;
        var center = new Vector3(0, 0, -53);
        var directions = new List<Vector3> { Vector3.UnitZ };
        foreach (var angle in new[] { 30f, 60f })
        for (var segment = 0; segment < segments; segment++)
        {
            var (across, up) = MathF.SinCos(angle * MathF.PI / 180);
            var (y, x) = MathF.SinCos(2 * MathF.PI * segment / segments);
            directions.Add(new(across * x, across * y, up));
        }
        var indices = new List<uint>(segments * 9);
        for (uint segment = 0; segment < segments; segment++)
        {
            uint inner = 1 + segment, innerNext = 1 + (segment + 1) % segments;
            uint outer = inner + segments, outerNext = innerNext + segments;
            indices.AddRange([0, inner, innerNext, inner, outer, outerNext, inner, outerNext, innerNext]);
        }
        VerifySunlit(RenderMesh.CreateWithTerrainNormals([.. directions.Select(direction => center + radius * direction)],
            [.. indices], [], [.. directions.Select(PackedTerrainNormal.Encode)]), 60, warp);
    }

    private static void VerifySunlit(RenderMesh mesh, float sunDegrees, bool warp)
    {
        var origin = PlanetLocalFrame.Create(default);
        using var gpu = new GpuDevice(warp, region: new RenderMeshRegion([new(mesh, origin.ToLocal(default))]));
        AssertPlanetAdapter(gpu.Adapter, warp);
        foreach (var azimuth in new[] { 0f, 0.6f, 2f, 4f })
        {
            var (height, across) = MathF.SinCos(sunDegrees * MathF.PI / 180);
            var sun = new Vector3(across * MathF.Cos(azimuth), across * MathF.Sin(azimuth), height);
            var lit = Read(sun, shadows: false);
            var shadowed = Read(sun, shadows: true);
            var darkened = 0;
            for (var y = 0; y < 96; y++)
            for (var x = 0; x < 160; x++)
                if (lit.ColorAt(x, y)[0] > shadowed.ColorAt(x, y)[0] + 8)
                    darkened++;
            Assert.IsGreaterThan((byte)60, lit.ColorAt(80, 48)[0], "The terrain must be visible and sunlit.");
            Assert.IsLessThanOrEqualTo(160 * 96 / 500, darkened, $"Sun azimuth {azimuth}: false shadow pixels.");
        }
        Assert.AreEqual(8UL, gpu.RecordedShadowPasses, "Both cascades must be drawn for every sun direction.");

        OffscreenFrame Read(Vector3 sun, bool shadows)
        {
            var camera = new VolumeCamera(new(1, 1, origin), default, -Vector3.UnitZ, Vector3.UnitY,
                0.65f, 0.1f, 100, Vector4.One, Vector4.Zero)
            {
                Sunlight = new(sun, new(0.85f), new(0.12f)), TerrainShadows = shadows,
            };
            Assert.IsTrue(D3D12Renderer.TryCreateVolumeFrame(camera, 1, out var frame));
            return GpuDevice.RenderOffscreen(gpu, 160, 96, frame);
        }
    }

    [TestMethod]
    public void WarpShadowRecordingAllocatesNothingAfterWarmup()
    {
        const int warmup = 32;
        var measured = new (ulong Sequence, double Microseconds, long Allocated)[warmup + 32];
        var count = 0;
        var hooks = new GpuRetirementTestHooks
        {
            AfterShadowRecordMeasured = (sequence, microseconds, allocated) =>
                measured[count++] = (sequence, microseconds, allocated),
        };
        using var gpu = new GpuDevice(warp: true, retirementHooks: hooks, region: CreateWp15Region());
        var target = CreateWp15Target(gpu);
        try
        {
            for (var index = 0; index < measured.Length; index++)
            {
                // Each step moves the sun, so both cascades are fitted and drawn again.
                var frame = CreateWp15Frame("midday", index % Wp15RouteSteps, (ulong)index + 1, shadows: true);
                Assert.AreEqual(GpuFrameSubmitResult.Submitted, gpu.TryRenderWithPresentReadback(target, frame, owner: null!));
                ObserveWp15Retirement(gpu);
            }
            Assert.AreEqual((ulong)measured.Length * 2, gpu.RecordedShadowPasses);
        }
        finally
        {
            if (gpu.IsIdle || gpu.IsRemoved)
                target.Dispose();
        }

        Assert.AreEqual(measured.Length, count);
        for (var index = warmup; index < measured.Length; index++)
        {
            Assert.AreEqual((ulong)index + 1, measured[index].Sequence);
            Assert.IsGreaterThan(0d, measured[index].Microseconds);
            Assert.AreEqual(0L, measured[index].Allocated, $"Frame {index + 1}");
        }
    }

    [TestMethod]
    public void ShadowCascadeFittingHandlesClippedBandsAndCameraTurns()
    {
        var scene = new RenderScene(Matrix4x4.Identity, Vector4.One, Matrix4x4.Identity, 0.7f, 28, 100)
            { ShadowOrigin = new(-4096, 512, -16) };
        var basis = ShadowBasis.Create(Vector3.Normalize(new(0.02f, 1, 0.03f)));
        var clipped = basis.FitCascades(scene, 16f / 9);
        Assert.IsFalse(clipped.Near.Valid);
        var straight = clipped.Far;
        var turned = basis.FitCascades(scene with { View = Matrix4x4.CreateRotationY(1.4f) }, 16f / 9).Far;
        Assert.IsTrue(straight.Valid && turned.Valid);
        Assert.AreEqual(straight.Area.Z, turned.Area.Z);
        Assert.IsFalse(basis.FitCascades(scene with { FarPlane = 20, NearPlane = 0.1f }, 1).Far.Valid);
        var outside = basis.FitCascades(scene with { NearPlane = 80, FarPlane = 100, ShadowOrigin = null }, 1);
        Assert.IsFalse(outside.Near.Valid || outside.Far.Valid);
    }
}
