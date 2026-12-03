using System.Numerics;
using Groundwork.Core;
using Groundwork.Platform.Windows;

namespace Groundwork.Rendering.D3D12.Tests;

public sealed partial class PresentationSmokeTests
{
    [TestMethod]
    [TestCategory("WindowsDesktopSmoke")]
    [DataRow(true, false, false)]
    [DataRow(false, false, false)]
    [DataRow(false, true, true)]
    [DataRow(true, true, false)]
    [DataRow(true, true, true)]
    public void NvidiaAtlasTerrainDamageMatchesFullRedraw(bool skyEnabled, bool flat, bool flatTerrainClear)
    {
        if (Environment.GetEnvironmentVariable("GROUNDWORK_SKY_REUSE_BACKGROUND") != "1")
            Assert.Inconclusive("The preserved Atlas swapchain is an opt-in prototype.");

        // The flat draw also works on extents that cannot use the Atlas VRS grid.
        var (width, height) = flat ? (321, 181) : (320, 180);
        ReadOnlySpan<byte> flatColor = [255, 0, 255, 255];
        var staticMesh = RenderMesh.CreateWithTerrainNormals(
            [new(-1.35f, .25f, -4), new(-.55f, .25f, -4), new(-.95f, .99f, -4)],
            [0, 1, 2], [], [0, 0, 0]);
        var distant = new RenderMeshInstance(RenderMesh.CreateWithTerrainNormals(
            [new(-.7f, -1.2f, -3), new(.7f, -1.2f, -3), new(0, -.7f, -3)], [0, 1, 2], [], [0, 0, 0]), Vector3.Zero);
        var edit = RenderMesh.CreateWithTerrainNormals(
            [new(-.22f, .18f, -2), new(.22f, .18f, -2), new(0, .53f, -2)], [0, 1, 2],
            [0xff207afe, 0xff207afe, 0xff207afe], [0, 0, 0]);
        var original = new RenderMeshRegion([new(staticMesh, Vector3.Zero), new(edit, new(-.48f, 0, 0)), distant]);
        var moved = new RenderMeshRegion([new(staticMesh, Vector3.Zero), new(edit, new(.46f, 0, 0)), distant]);
        var standaloneSkyDraws = 0;
        var skyPreparations = 0;
        var hooks = new GpuRetirementTestHooks(SkyDrawRecorded: () => standaloneSkyDraws++)
        { AfterSkyConstantsPrepared = () => skyPreparations++ };
        using var gpu = new GpuDevice(warp: false, enableDebugLayer: true, enableDred: true, region: original,
            twilightPreview: true, skySolarTable: true, fuseTerrainSky: true, skyAtlasPrefilter: true, flatFusedSky: flat,
            retirementHooks: hooks);
        var sky = SkyFixture() with
        {
            EyeMeters = new(0, 4097, 0), AtmosphereRadiusMeters = 4208, RayleighHeightMeters = 40,
            AerosolHeightMeters = 14, SunDirection = Vector3.Normalize(new(0, -.02f, -1)),
        };
        var scene = new RenderScene(Matrix4x4.Identity, Vector4.One, Matrix4x4.Identity, 1, .1f, 20);
        var frame = new RenderFrame(1, new(.17f, .07f, .11f, 1), scene) { Sky = skyEnabled ? sky : null };
        for (var i = 0; i < 12; i++)
            GpuDevice.RenderOffscreen(gpu, width, height, frame);

        using (var target = gpu.CreateSkyTimingTargetForTests(width, height, preservesColor: true))
        {
            var before = gpu.RenderDamageReadbackForTests(target, frame, out var initial);
            Assert.IsNull(initial);
            var old = gpu.ActiveMeshGeometry;
            gpu.ActiveMeshGeometry = gpu.PrepareMeshGeometry(moved);
            old!.Dispose();
            frame = frame with { Sequence = 2 };
            var outputPasses = gpu.SkyFusedOutputPassesForTests;
            var culled = gpu.DamageTerrainBatchesSkippedForTests;
            var culledVertices = gpu.DamageTerrainVerticesSkippedForTests;
            var preparedBeforeDamage = skyPreparations;
            var partial = gpu.RenderDamageReadbackForTests(target, frame, out var recorded, flatTerrainClear);
            if (skyEnabled && !flat)
                Assert.AreEqual(preparedBeforeDamage + 1, skyPreparations,
                    "Damage admission and the following sky draw must share one preparation.");
            Assert.AreEqual(culled + 1, gpu.DamageTerrainBatchesSkippedForTests);
            Assert.AreEqual(culledVertices + 3, gpu.DamageTerrainVerticesSkippedForTests);
            Assert.AreEqual(0UL, gpu.DamageSkyTailOnlyForTests);
            Assert.AreEqual(flatTerrainClear && skyEnabled ? 1UL : 0UL, gpu.DamageFlatTerrainClearForTests);
            if (flat)
                Assert.AreEqual(outputPasses, gpu.SkyFusedOutputPassesForTests);
            Assert.IsNotNull(recorded);
            var damage = recorded.Value;
            Assert.IsLessThan((long)width * height / 2, damage.PixelCount);
            var full = GpuDevice.RenderOffscreen(gpu, width, height, frame);
            var revealedTerrain = 0;
            var revealedBackground = 0;
            var preservedTerrainDepth = 0;
            for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                Assert.IsTrue(full.ColorAt(x, y).SequenceEqual(partial.ColorAt(x, y)), $"RGBA at {x},{y}.");
                if (x >= damage.Left && x < damage.Right && y >= damage.Top && y < damage.Bottom)
                {
                    var expectedDepth = flatTerrainClear && skyEnabled && full.ColorAt(x, y).SequenceEqual(flatColor)
                        ? 1f : full.DepthAt(x, y);
                    Assert.AreEqual(expectedDepth, partial.DepthAt(x, y), $"Depth at {x},{y}.");
                }
                else
                {
                    Assert.IsTrue(before.ColorAt(x, y).SequenceEqual(partial.ColorAt(x, y)), $"Preserved RGBA at {x},{y}.");
                    Assert.AreEqual(before.DepthAt(x, y), partial.DepthAt(x, y), $"Preserved depth at {x},{y}.");
                    if (before.DepthAt(x, y) < MathF.BitDecrement(1))
                        preservedTerrainDepth++;
                }
                var depth = full.DepthAt(x, y);
                if (before.DepthAt(x, y) < depth)
                {
                    if (depth < MathF.BitDecrement(1))
                        revealedTerrain++;
                    else
                    {
                        if (flat && skyEnabled)
                        {
                            Assert.AreEqual(MathF.BitDecrement(1), depth);
                            Assert.IsTrue(partial.ColorAt(x, y).SequenceEqual(flatColor));
                        }
                        revealedBackground++;
                    }
                }
            }
            Assert.IsGreaterThan(0, revealedTerrain);
            Assert.IsGreaterThan(0, revealedBackground);
            Assert.IsGreaterThan(0, preservedTerrainDepth);

            if (skyEnabled)
            {
                var empty = new RenderMeshInstance(RenderMesh.Create([], []), Vector3.Zero);
                old = gpu.ActiveMeshGeometry;
                gpu.ActiveMeshGeometry = gpu.PrepareMeshGeometry(new RenderMeshRegion([empty, empty, distant]));
                old!.Dispose();
                frame = frame with { Sequence = 3 };
                var fusedDraws = gpu.SkyFusedTerrainDrawsForTests;
                var fullyRevealed = gpu.RenderDamageReadbackForTests(target, frame, out var reveal, flatTerrainClear);
                Assert.IsNotNull(reveal);
                Assert.AreEqual(flat ? 0UL : 1UL, gpu.DamageSkyTailOnlyForTests);
                Assert.AreEqual(flat ? 1UL : 0UL, gpu.DamageFlatClearOnlyForTests);
                Assert.AreEqual(flatTerrainClear ? 1UL : 0UL, gpu.DamageEmptyClearForTests);
                Assert.AreEqual(fusedDraws + (flat ? 0UL : 1UL), gpu.SkyFusedTerrainDrawsForTests);
                Assert.AreEqual(culled + 2, gpu.DamageTerrainBatchesSkippedForTests);
                Assert.AreEqual(culledVertices + 6, gpu.DamageTerrainVerticesSkippedForTests);
                var expected = flatTerrainClear ? null : GpuDevice.RenderOffscreen(gpu, width, height, frame);
                for (var y = 0; y < height; y++)
                for (var x = 0; x < width; x++)
                {
                    var inDamage = x >= reveal.Value.Left && x < reveal.Value.Right &&
                        y >= reveal.Value.Top && y < reveal.Value.Bottom;
                    var expectedColor = expected is not null ? expected.ColorAt(x, y) :
                        inDamage ? flatColor : partial.ColorAt(x, y);
                    Assert.IsTrue(expectedColor.SequenceEqual(fullyRevealed.ColorAt(x, y)));
                    var expectedDepth = inDamage ? expected?.DepthAt(x, y) ?? 1f :
                        (expected is null ? full : partial).DepthAt(x, y);
                    Assert.AreEqual(expectedDepth, fullyRevealed.DepthAt(x, y));
                }

                if (flatTerrainClear)
                {
                    // Reinsert the mesh after the present-only clears and
                    // check that the terrain draw still matches a full redraw.
                    old = gpu.ActiveMeshGeometry;
                    gpu.ActiveMeshGeometry = gpu.PrepareMeshGeometry(moved);
                    old!.Dispose();
                    frame = frame with { Sequence = 4 };
                    var restored = gpu.RenderDamageReadbackForTests(target, frame, out var restoredDamage, flatTerrainClear);
                    Assert.IsNotNull(restoredDamage);
                    Assert.AreEqual(2UL, gpu.DamageFlatTerrainClearForTests);
                    for (var y = 0; y < height; y++)
                    for (var x = 0; x < width; x++)
                    {
                        var color = full.ColorAt(x, y);
                        Assert.IsTrue(color.SequenceEqual(restored.ColorAt(x, y)));
                        if (!color.SequenceEqual(flatColor))
                            Assert.AreEqual(full.DepthAt(x, y), restored.DepthAt(x, y));
                    }

                    // The indexed batch is last and cannot host a full flat
                    // draw. The cached magenta background must be invalidated.
                    var indexed = RenderMesh.CreateWithTerrainNormals(
                        [new(.2f, .2f, -2), new(.55f, .2f, -2), new(.55f, .45f, -2), new(.2f, .45f, -2)],
                        [0, 1, 2, 0, 2, 3], [], [0, 0, 0, 0]);
                    old = gpu.ActiveMeshGeometry;
                    gpu.ActiveMeshGeometry = gpu.PrepareMeshGeometry(
                        new RenderMeshRegion([empty, empty, distant, new(indexed, Vector3.Zero)]));
                    old!.Dispose();
                    frame = frame with { Sequence = 5 };
                    var standaloneBefore = standaloneSkyDraws;
                    Assert.AreEqual(0, standaloneBefore);
                    var switched = gpu.RenderDamageReadbackForTests(target, frame, out var invalidated, flatTerrainClear);
                    Assert.IsNull(invalidated);
                    Assert.AreEqual(2UL, gpu.DamageFlatTerrainClearForTests);
                    Assert.IsGreaterThan(standaloneBefore, standaloneSkyDraws);
                    var reference = GpuDevice.RenderOffscreen(gpu, width, height, frame);
                    for (var y = 0; y < height; y++)
                    for (var x = 0; x < width; x++)
                        Assert.IsTrue(reference.ColorAt(x, y).SequenceEqual(switched.ColorAt(x, y)));
                }
            }
            else if (flatTerrainClear)
            {
                var empty = new RenderMeshInstance(RenderMesh.Create([], []), Vector3.Zero);
                old = gpu.ActiveMeshGeometry;
                gpu.ActiveMeshGeometry = gpu.PrepareMeshGeometry(new RenderMeshRegion([empty, empty, distant]));
                old!.Dispose();
                frame = frame with { Sequence = 3 };
                var cleared = gpu.RenderDamageReadbackForTests(target, frame, out var reveal, flatTerrainClear);
                Assert.IsNotNull(reveal);
                Assert.AreEqual(1UL, gpu.DamageEmptyClearForTests);
                Assert.AreEqual(0UL, gpu.DamageFlatClearOnlyForTests);
                var reference = GpuDevice.RenderOffscreen(gpu, width, height, frame);
                for (var y = 0; y < height; y++)
                for (var x = 0; x < width; x++)
                {
                    Assert.IsTrue(reference.ColorAt(x, y).SequenceEqual(cleared.ColorAt(x, y)));
                    var inDamage = x >= reveal.Value.Left && x < reveal.Value.Right &&
                        y >= reveal.Value.Top && y < reveal.Value.Bottom;
                    Assert.AreEqual(inDamage ? 1f : partial.DepthAt(x, y), cleared.DepthAt(x, y));
                }
            }
        }
        if (flat && skyEnabled)
        {
            Assert.IsGreaterThan(0UL, gpu.SkyFusedTerrainDrawsForTests);
            if (!flatTerrainClear)
                Assert.AreEqual(0, standaloneSkyDraws);
            Assert.AreEqual(0UL, gpu.SkySolarTableDrawsForTests);
            Assert.AreEqual(0UL, gpu.SkyPrefilterDispatchesForTests);
            Assert.AreEqual(0UL, gpu.SkyPrefilterReusesForTests);
        }
        Assert.IsNull(gpu.CaptureDred());
        gpu.Dispose();
        AssertCleanDiagnostics(new(gpu.Adapter, gpu.DebugLayerEnabled, gpu.DredEnabled, gpu.FinalDebugSummary, null), true);
    }

    [TestMethod]
    [TestCategory("WindowsDesktopSmoke")]
    public void NvidiaRestoresExactAtlasPixelsFromTheDamageCache()
    {
        if (Environment.GetEnvironmentVariable("GROUNDWORK_SKY_REUSE_BACKGROUND") != "1")
            Assert.Inconclusive("The preserved Atlas swapchain is an opt-in prototype.");

        const int width = 320, height = 180;
        var edited = RenderMesh.CreateWithTerrainNormals(
            [new(-.25f, .15f, -2), new(.25f, .15f, -2), new(0, .53f, -2)], [0, 1, 2], [], [0, 0, 0]);
        var distant = RenderMesh.CreateWithTerrainNormals(
            [new(-.7f, -1.2f, -3), new(.7f, -1.2f, -3), new(0, -.7f, -3)], [0, 1, 2], [], [0, 0, 0]);
        var original = new RenderMeshRegion([new(edited, Vector3.Zero), new(distant, Vector3.Zero)]);
        var emptyBatch = new RenderMeshInstance(RenderMesh.Create([], []), Vector3.Zero);
        var empty = new RenderMeshRegion([emptyBatch, new(distant, Vector3.Zero)]);
        var sky = SkyFixture() with
        {
            EyeMeters = new(0, 4097, 0), AtmosphereRadiusMeters = 4208, RayleighHeightMeters = 40,
            AerosolHeightMeters = 14, SunDirection = Vector3.Normalize(new(0, -.02f, -1)),
        };
        var frame = new RenderFrame(1, Vector4.Zero,
            new RenderScene(Matrix4x4.Identity, Vector4.One, Matrix4x4.Identity, 1, .1f, 20)) { Sky = sky };
        var standbyDraws = 0;
        var hooks = new GpuRetirementTestHooks(SkyDrawRecorded: () => standbyDraws++);
        using var gpu = new GpuDevice(warp: false, enableDebugLayer: true, enableDred: true, region: original,
            twilightPreview: true, skySolarTable: true, fuseTerrainSky: true, skyAtlasPrefilter: true, flatFusedSky: false,
            retirementHooks: hooks);
        for (var i = 0; i < 12; i++)
            GpuDevice.RenderOffscreen(gpu, width, height, frame);
        var beforeDraws = standbyDraws;
        using (var target = gpu.CreateSkyTimingTargetForTests(width, height, preservesColor: true))
        {
            var fullTerrain = gpu.RenderDamageReadbackForTests(target, frame, out _);
            Replace(empty);
            var seed = Update(out var captured);
            Assert.IsNotNull(captured);
            Assert.AreEqual(1UL, gpu.AtlasRectCapturesForTests);
            Assert.IsGreaterThan(0UL, gpu.AtlasRectBytesForTests);
            var fullSky = GpuDevice.RenderOffscreen(gpu, width, height, frame);
            CompareColor(fullSky, seed);

            var fusedBefore = gpu.SkyFusedTerrainDrawsForTests;
            Replace(original);
            var terrain = Update(out var terrainDamage);
            Assert.AreEqual(captured, terrainDamage);
            Assert.AreEqual(0UL, gpu.AtlasRectRestoresForTests);
            Assert.AreEqual(1UL, gpu.AtlasTerrainOverPreservedColorForTests);
            CompareColor(fullTerrain, terrain);

            Replace(empty);
            var restored = Update(out var restoredDamage);
            Assert.AreEqual(captured, restoredDamage);
            Assert.AreEqual(1UL, gpu.AtlasRectRestoresForTests);
            Assert.AreEqual(1UL, gpu.AtlasRectCapturesForTests);
            Assert.AreEqual(fusedBefore, gpu.SkyFusedTerrainDrawsForTests);
            CompareColor(fullSky, restored);
            for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
                Assert.AreEqual(terrain.DepthAt(x, y), restored.DepthAt(x, y), $"Preserved depth at {x},{y}.");

            frame = frame with { Sequence = frame.Sequence + 1, Sky = sky with { SunDirection = Vector3.UnitY } };
            var changedSky = gpu.RenderDamageReadbackForTests(target, frame, out var changedDamage, allowFlatTerrainClear: true);
            Assert.IsNull(changedDamage);
            Assert.AreEqual(1UL, gpu.AtlasRectRestoresForTests);
            CompareColor(GpuDevice.RenderOffscreen(gpu, width, height, frame), changedSky);
            Replace(original);
            var changedTerrain = Update(out var changedTerrainDamage);
            Assert.AreEqual(captured, changedTerrainDamage);
            Assert.AreEqual(1UL, gpu.AtlasRectRestoresForTests);
            CompareColor(GpuDevice.RenderOffscreen(gpu, width, height, frame), changedTerrain);

            Replace(empty);
            var changedSeed = Update(out var changedSeedDamage);
            Assert.AreEqual(captured, changedSeedDamage);
            Assert.AreEqual(1UL, gpu.AtlasRectRestoresForTests);
            Assert.AreEqual(2UL, gpu.AtlasRectCapturesForTests);
            CompareColor(GpuDevice.RenderOffscreen(gpu, width, height, frame), changedSeed);
            Assert.AreEqual(beforeDraws, standbyDraws);

            var indexed = RenderMesh.CreateWithTerrainNormals(
                [new(-.18f, .25f, -2), new(.18f, .25f, -2), new(.18f, .44f, -2), new(-.18f, .44f, -2)],
                [0, 1, 2, 0, 2, 3], [], [0, 0, 0, 0]);
            Replace(new RenderMeshRegion([emptyBatch, new(distant, Vector3.Zero), new(indexed, Vector3.Zero)]));
            var fallback = Update(out var indexedDamage);
            Assert.IsNull(indexedDamage);
            Assert.AreEqual(1UL, gpu.AtlasRectRestoresForTests);
            Assert.IsGreaterThan(beforeDraws, standbyDraws);
            CompareColor(GpuDevice.RenderOffscreen(gpu, width, height, frame), fallback);

            OffscreenFrame Update(out GpuDevice.ScreenDamage? damage)
            {
                frame = frame with { Sequence = frame.Sequence + 1 };
                return gpu.RenderDamageReadbackForTests(target, frame, out damage, allowFlatTerrainClear: true);
            }
        }
        Assert.IsNull(gpu.CaptureDred());
        gpu.Dispose();
        AssertCleanDiagnostics(new(gpu.Adapter, gpu.DebugLayerEnabled, gpu.DredEnabled, gpu.FinalDebugSummary, null), true);

        void Replace(RenderMeshRegion region)
        {
            var old = gpu.ActiveMeshGeometry;
            gpu.ActiveMeshGeometry = gpu.PrepareMeshGeometry(region);
            old!.Dispose();
        }

        static void CompareColor(OffscreenFrame expected, OffscreenFrame actual)
        {
            for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
                Assert.IsTrue(expected.ColorAt(x, y).SequenceEqual(actual.ColorAt(x, y)), $"RGBA at {x},{y}.");
        }
    }

    [TestMethod]
    [TestCategory("WindowsDesktopSmoke")]
    public async Task NvidiaReusesOnlyMatchingAtlasBackBuffers()
    {
        if (Environment.GetEnvironmentVariable("GROUNDWORK_SKY_REUSE_BACKGROUND") != "1")
            Assert.Inconclusive("The preserved Atlas swapchain is an opt-in prototype.");

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var token = timeout.Token;
        var timing = new RuntimeTimingLimits(TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5));
        var runtime = CreateRuntime(timing);
        var context = new EngineModuleContext(TimeProvider.System, timing, runtime.Reporter, runtime.StopControl);
        var mesh = RenderMesh.CreateWithTerrainNormals(
            [new(-.65f, -.7f, -3), new(.8f, -.7f, -3), new(.1f, .65f, -3)], [0, 1, 2], [], [0, 0, 0]);
        var empty = new RenderMeshInstance(RenderMesh.Create([], []), Vector3.Zero);
        var pair = new RenderMeshPair(new(mesh, Vector3.Zero), empty);
        var sky = SkyFixture() with
        {
            EyeMeters = new(0, 4097, 0), AtmosphereRadiusMeters = 4208, RayleighHeightMeters = 40,
            AerosolHeightMeters = 14, SunDirection = Vector3.Normalize(new(0, -.02f, -1)),
        };
        var scene = new RenderScene(Matrix4x4.Identity, Vector4.One, Matrix4x4.Identity, 1, .1f, 20);
        var frame = new RenderFrame(1, Vector4.Zero, scene) { Sky = sky };
        GpuDevice? gpu = null;
        var nativePresents = 0;
        ulong reusedAtlas = 0;
        ulong reusedClear = 0;
        var hooks = new GpuRetirementTestHooks(AfterDeviceInitialize: initialized => gpu = initialized,
            AfterSuccessfulPresent: (_, _) =>
            {
                Volatile.Write(ref reusedAtlas, gpu!.SkyReusedAtlasFramesForTests);
                Volatile.Write(ref reusedClear, gpu.SkyReusedClearFramesForTests);
                Interlocked.Increment(ref nativePresents);
            });
        var title = $"Groundwork preserved Atlas {Guid.NewGuid():N}";
        await using var window = new WindowsHostModule(
            new WindowsHostOptions(title, 320, 180, 32),
            runtime.UiWake, runtime.RuntimeOwnership);
        await using var renderer = D3D12Renderer.CreateWithMeshReplacement(window, runtime.RuntimeOwnership, pair,
            _ => { }, QualificationDiagnostics, startupTimeout: TimeSpan.FromSeconds(10), operationTimeout: TimeSpan.FromSeconds(5),
            retirementHooks: hooks);
        ulong sequence = 0;
        try
        {
            await window.InitializeAsync(context, token);
            await window.StartAsync(token);
            await ResizeClient(320, 180);
            await renderer.InitializeAsync(context, token);
            await renderer.StartAsync(token);
            AssertPlanetAdapter(renderer.ReadDiagnostics().Adapter, false);
            for (var warmup = 0; warmup < 24; warmup++)
                await Present(frame);

            var before = Volatile.Read(ref reusedAtlas);
            Assert.IsGreaterThan(0UL, before);
            await Present(frame);
            Assert.AreEqual(before + 1, Volatile.Read(ref reusedAtlas));

            var movedSun = frame with { Sky = sky with { SunDirection = Vector3.Normalize(new(.05f, -.02f, -1)) } };
            before = Volatile.Read(ref reusedAtlas);
            await Present(movedSun);
            await Present(movedSun);
            Assert.AreEqual(before, Volatile.Read(ref reusedAtlas));
            await Present(movedSun);
            Assert.AreEqual(before + 1, Volatile.Read(ref reusedAtlas));

            var off = movedSun with { Sky = null };
            var clearBefore = Volatile.Read(ref reusedClear);
            await Present(off);
            await Present(off);
            Assert.AreEqual(clearBefore, Volatile.Read(ref reusedClear));
            await Present(off);
            Assert.AreEqual(clearBefore + 1, Volatile.Read(ref reusedClear));
            before = Volatile.Read(ref reusedAtlas);
            await Present(movedSun);
            Assert.AreEqual(before, Volatile.Read(ref reusedAtlas), "Sky-Off overwrote the preserved Atlas pixels.");
            await Present(movedSun);
            await Present(movedSun);
            Assert.AreEqual(before + 1, Volatile.Read(ref reusedAtlas));

            before = Volatile.Read(ref reusedAtlas);
            var presentsBeforeResize = Volatile.Read(ref nativePresents);
            await ResizeClient(336, 192);
            await Present(movedSun);
            await Present(movedSun);
            await Present(movedSun);
            var presentsSinceResize = Volatile.Read(ref nativePresents) - presentsBeforeResize;
            Assert.AreEqual((ulong)(presentsSinceResize - 2), Volatile.Read(ref reusedAtlas) - before,
                "Resize must seed each new physical back buffer before it can be reused.");

            await renderer.StopAsync(token);
            await window.StopAsync(token);
            AssertCleanDiagnostics(renderer.ReadDiagnostics(), diagnosticsRequested: true);
        }
        finally
        {
            runtime.StopControl.RequestStop(HostStopReason.ExternalCancellation);
        }

        async Task Present(RenderFrame content)
        {
            var previous = Volatile.Read(ref nativePresents);
            var current = content with { Sequence = ++sequence };
            Assert.AreEqual(RenderSubmissionResult.Accepted, renderer.TrySubmit(current));
            Assert.AreEqual(current.Sequence, (await renderer.WaitForPresentedAsync(current.Sequence, token)).LastPresentedSequence);
            Assert.IsGreaterThan(previous, Volatile.Read(ref nativePresents));
        }

        async Task ResizeClient(int width, int height)
        {
            SizeInt01Client(window, title, width, height);
            var size = window.Read();
            while (size.ClientWidth != width || size.ClientHeight != height)
            {
                await Task.Delay(10, token);
                size = window.Read();
            }
        }
    }
}
