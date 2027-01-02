using System.Numerics;
using System.Reflection;
using Groundwork.Rendering.Optics;
using Groundwork.Rendering.Textures;
using Groundwork.Voxels;

namespace Groundwork.Rendering.D3D12.Tests;

public sealed partial class PresentationSmokeTests
{
    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    public async Task WarpVolumeAuroraWorldForegroundUsesActualNorthTerrainFog()
    {
        await using var run = await StartGroundFogRun();
        run.CaptureOpticalTiles = true;
        var (camera, sky) = GroundFogView(run);
        var clear = await run.Draw(camera with { Sky = sky });
        Assert.AreEqual(D3D12OpticalStatus.ReadyRasterForeground, clear.Snapshot.OpticalStatus,
            $"North terrain foreground refused: {clear.Snapshot.VolumeOpticalReason}.");
        // Inspect the actual installed registration after its presentation completed.
        // Preparing its public geometry request creates metadata through the engine;
        // neither the fixture nor the request fabricates a validity mask.
        var gate = typeof(D3D12Renderer).GetField("_volumeGate", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(run.Renderer)!;
        ushort mask;
        lock (gate)
        {
            var installed = (VolumeFrameRegistration)typeof(D3D12Renderer).GetField("_volumeInstalled",
                BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(run.Renderer)!;
            Assert.IsTrue(run.Terrain.IsCurrentFrame(installed));
            var heights = new float[16];
            Assert.IsTrue(installed.TryCopyPreparedGroundFogCoverage(heights, out var actualFootprint, out mask));
            Assert.AreEqual(GroundFogFootprint, actualFootprint);
            Console.WriteLine($"NATIVE FOG actual mask={mask:X4}; heights={string.Join(',', heights)}; generation={run.Installed.Generation}");
            Assert.AreNotEqual((ushort)0, mask, "No real terrain-height cell was admitted; foreground fog acceptance remains missing.");
        }
        var fogSky = sky with { GroundFog = VisibleGroundFog };
        var fog = await run.Draw(camera with { Sky = fogSky });
        Assert.AreEqual(D3D12OpticalStatus.ReadyRasterForeground, fog.Snapshot.OpticalStatus);
        Assert.IsTrue(run.OpticalTileWords.TryGetValue(fog.Sequence, out var words));
        Assert.IsNotNull(words);
        Assert.IsTrue(words.All(word => word == 0), "The downward foreground must use its independent depth proof, not a sky tile.");
        int changedOpaqueRgb = 0;
        for (int y = 0; y < clear.Pixels.Height; y++)
        for (int x = 0; x < clear.Pixels.Width; x++)
        {
            Assert.AreEqual(clear.Pixels.DepthAt(x, y), fog.Pixels.DepthAt(x, y));
            int bit = y * GpuOpticalRasterCoverage.Rows / clear.Pixels.Height * GpuOpticalRasterCoverage.Columns +
                x * GpuOpticalRasterCoverage.Columns / clear.Pixels.Width;
            bool certified = (words[bit >> 5] & (1u << (bit & 31))) != 0;
            if (!certified && clear.Pixels.DepthAt(x, y) == 1)
                Assert.IsTrue(clear.Pixels.ColorAt(x, y).SequenceEqual(fog.Pixels.ColorAt(x, y)), "Fog changed an unproved pixel.");
            else if (clear.Pixels.DepthAt(x, y) < 1 &&
                !clear.Pixels.ColorAt(x, y)[..3].SequenceEqual(fog.Pixels.ColorAt(x, y)[..3])) changedOpaqueRgb++;
        }
        Assert.IsGreaterThan(0, changedOpaqueRgb, "Actual bounded north metadata must produce visible foreground RGB fog.");
        SaveVolumeSeamEvidence(clear.Pixels, fog.Pixels, "ground-fog");
    }

    private static readonly NorthGroundFogFootprint GroundFogFootprint = new(3d / 1024, 5d / 1024, 3d / 1024, 5d / 1024, 4096);

    private static readonly GroundFogProfile VisibleGroundFog = new(GroundFogShape.ValleyMist, 0, 128, 16, .8f,
        new Vector3(.02f), new Vector3(.1f, .15f, .2f));

    private static Task<VolumeAuroraNativeRun> StartGroundFogRun(D3D12SceneColorOutput? sceneColor = null,
        bool warp = true, bool measured = false, GroundTextureSet? groundTextures = null, bool bouncedLight = false) =>
        VolumeAuroraNativeRun.Start(warp, naturalProfile: true, foregroundPreview: true, naturalWidth: 4,
            naturalSelectionCenter: new(16, 4136.744680851064, 16), preparedGroundFog: GroundFogFootprint, sceneColor: sceneColor,
            measured: measured, groundTextures: groundTextures, bouncedLight: bouncedLight);

    private static (VolumeCamera Camera, RenderSky Sky) GroundFogView(VolumeAuroraNativeRun run)
    {
        var sky = run.NaturalSky() with { Aurora = null };
        // The reused sky fixture looks above the horizon. This foreground case
        // looks down onto the same authoritative spawn terrain, with the sky
        // basis changed coherently; it must exercise actual opaque pixels.
        var radial = Vector3.Normalize(sky.EyeMeters);
        var east = Vector3.Normalize(Vector3.UnitX - radial * Vector3.Dot(Vector3.UnitX, radial));
        var forward = Vector3.Normalize(east - radial);
        var up = Vector3.Normalize(Vector3.Cross(Vector3.Cross(forward, radial), forward));
        sky = sky with
        {
            Forward = forward,
            Up = up,
            Optical = sky.Optical!.Value with { VolumeForeground = true },
            Clouds = VolumeCloudSky().Clouds,
        };
        return (run.NaturalCamera() with { Forward = forward, Up = up }, sky);
    }

    private static RenderSky WorldForegroundSky()
    {
        var sky = VolumeCloudSky();
        return sky with { Optical = sky.Optical!.Value with { VolumeForeground = true } };
    }

    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    public async Task WarpVolumeAuroraWorldForegroundClearDepthCannotBorrowOpaqueAuthority()
    {
        await using var run = await VolumeAuroraNativeRun.Start(true, naturalProfile: true, foregroundPreview: true,
            naturalWidth: 4, naturalSelectionCenter: new(16, 4136.744680851064, 16));
        run.CaptureOpticalTiles = true;
        var sky = run.NaturalSky() with { Aurora = null, Clouds = VolumeCloudSky().Clouds };
        var radial = Vector3.Normalize(sky.EyeMeters);
        var east = Vector3.Normalize(Vector3.UnitX - radial * Vector3.Dot(Vector3.UnitX, radial));
        var forward = Vector3.Normalize(east - radial);
        var up = Vector3.Normalize(Vector3.Cross(Vector3.Cross(forward, radial), forward));
        // The real ground is roughly two metres away. Its exclusion by a very
        // short actual far plane produces genuine clear D32, not a forged depth.
        var camera = run.NaturalCamera() with { Forward = forward, Up = up, FarPlane = .2f };
        sky = sky with { Forward = forward, Up = up };
        var legacy = await run.Draw(camera with { Sky = sky with { Optical = null, Clouds = null } });
        var actual = await run.Draw(camera with { Sky = sky with {
            Optical = sky.Optical!.Value with { VolumeForeground = true } } });
        Assert.AreEqual(D3D12OpticalStatus.ReadyRasterForeground, actual.Snapshot.OpticalStatus,
            $"Far-clipped foreground refused: {actual.Snapshot.VolumeOpticalReason}.");
        Assert.IsTrue(run.OpticalTileWords.TryGetValue(actual.Sequence, out var words));
        Assert.IsNotNull(words);
        Assert.IsTrue(words.All(word => word == 0));
        for (int y = 0; y < actual.Pixels.Height; y++)
        for (int x = 0; x < actual.Pixels.Width; x++)
        {
            Assert.AreEqual(1f, actual.Pixels.DepthAt(x, y), "The far-clipped fixture must genuinely have no raster hit.");
            Assert.IsTrue(legacy.Pixels.ColorAt(x, y).SequenceEqual(actual.Pixels.ColorAt(x, y)),
                "A clear pixel with no sky proof borrowed the opaque fine-prefix authority.");
        }
    }

    // Ground to the horizon lies up to some kilometres away.
    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    [DataRow(false, 450)]
    [DataRow(true, 12_000)]
    public async Task WarpVolumeAuroraWorldForegroundCoversDistantTerrain(bool groundToHorizon, int farPlane)
    {
        await using var run = await VolumeAuroraNativeRun.Start(true, naturalProfile: true, foregroundPreview: true,
            naturalWidth: 4, naturalSelectionCenter: new(16, 4136.744680851064, 16), distantRange: 400, groundToHorizon: groundToHorizon);
        var camera = run.NaturalCamera(rise: .3f) with { FarPlane = farPlane };
        var sky = run.NaturalSky(rise: .3f);
        var baseline = (await run.Draw(camera)).Pixels;
        var actual = await run.Draw(camera with { Sky = sky with { Aurora = null, Clouds = VolumeCloudSky().Clouds,
            Optical = sky.Optical!.Value with { VolumeForeground = true } } });
        Assert.AreEqual(D3D12OpticalStatus.ReadyRasterForeground, actual.Snapshot.OpticalStatus,
            $"Foreground refused: {actual.Snapshot.VolumeOpticalReason}.");
        int distant = 0, covered = 0;
        for (var y = 0; y < baseline.Height; y++)
        for (var x = 0; x < baseline.Width; x++)
        {
            var depth = baseline.DepthAt(x, y);
            Assert.AreEqual(depth, actual.Pixels.DepthAt(x, y), "The composite must not change depth.");
            if (depth == 1 || run.HeightAboveLandformOutsideWindow(camera, baseline, x, y, depth) is null) continue;
            distant++;
            if (!baseline.ColorAt(x, y)[..3].SequenceEqual(actual.Pixels.ColorAt(x, y)[..3])) covered++;
        }
        Assert.IsGreaterThan(300, distant, "The view must show terrain outside the near window.");
        Assert.IsGreaterThan(distant * 95 / 100, covered, $"Only {covered} of {distant} distant pixels lie behind air.");
    }

    /// <summary>With ground to the horizon the composite covers every opaque pixel. A second world below it must not change the
    /// image at the horizon, at a shore, around stars, which the edge filter skips by their mark, or after a rejected recording.</summary>
    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    [DataRow("layers")]
    [DataRow("clouds")]
    [DataRow("aurora")]
    public async Task WarpVolumeAuroraSceneOutputGroundToHorizonIsDrawnOnce(string medium)
    {
        await using var run = await VolumeAuroraNativeRun.Start(true, attachProps: true, naturalProfile: true, foregroundPreview: true,
            naturalWidth: 4, naturalSelectionCenter: new(16, 4136.744680851064, 16), preparedGroundFog: GroundFogFootprint,
            sceneColor: new(1), distantRange: 400, groundToHorizon: true);
        var props = run.Props!;
        var eye = run.NaturalCamera().Position;
        Assert.AreEqual(PropCellResult.Accepted, props.TryRequest(default, 1, out var request));
        Assert.AreEqual(PropCellResult.Accepted, props.TryStage(request, new(eye.X, eye.Y, eye.Z),
            [new(0, 0, run.NaturalCamera(rise: .05f).Forward * 4, Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2), 1, uint.MaxValue)]));
        // Installs the prop.
        _ = await run.Draw(View(.3f, null).Camera);
        int ground = 0, sky = 0, sea = 0;
        foreach (var (rise, level) in new (float, double?)[] { (.3f, null), (.05f, .5), (-.15f, 3) })
        {
            var (camera, plain) = View(rise, level);
            run.Gpu.DrawsHiddenWorldForTests = true;
            var twice = await run.Draw(camera);
            AssertWorlds(twice.Snapshot, twice: true, level.HasValue, medium == "layers");
            Assert.AreEqual(2, props.ReadStatistics().Draws);
            run.Gpu.DrawsHiddenWorldForTests = false;
            var once = await run.Draw(camera);
            AssertWorlds(once.Snapshot, twice: false, level.HasValue, medium == "layers");
            Assert.AreEqual(1, props.ReadStatistics().Draws);
            AssertVolumeAuroraSame(twice.Pixels, once.Pixels);
            var dry = await run.Draw(plain with { Water = null });
            for (var y = 0; y < once.Pixels.Height; y++)
            for (var x = 0; x < once.Pixels.Width; x++)
            {
                var depth = once.Pixels.DepthAt(x, y);
                if (depth == 1) sky++;
                else if (depth < dry.Pixels.DepthAt(x, y)) sea++;
                else ground++;
            }
            if (medium == "aurora" && level == .5)
            {
                var unlit = await run.Draw(camera with { Sky = camera.Sky!.Value with { Celestial = new(Quaternion.Identity, 0, 0) } });
                var stars = 0;
                for (var y = 0; y < once.Pixels.Height; y++)
                for (var x = 0; x < once.Pixels.Width; x++)
                    if (once.Pixels.DepthAt(x, y) == 1 && !once.Pixels.ColorAt(x, y).SequenceEqual(unlit.Pixels.ColorAt(x, y))) stars++;
                Console.WriteLine($"WORLD ONCE stars={stars}");
                Assert.IsGreaterThan(0, stars, "Stars must stand above the sea.");
            }
            if (level != 3) continue;
            var fallback = await run.Draw(plain);
            run.RejectNextOpticalRecording = true;
            var rejected = await run.Draw(camera);
            Assert.IsFalse(run.RejectNextOpticalRecording, "The recording was not rejected.");
            Assert.AreEqual(1, run.Executions[rejected.Sequence]);
            Assert.IsFalse(rejected.Snapshot.TryGetPass(GpuPassPlan.ForegroundLegacySky, out _));
            AssertVolumeAuroraSame(fallback.Pixels, rejected.Pixels);
            AssertVolumeAuroraSame(once.Pixels, (await run.Draw(camera)).Pixels);
        }
        Console.WriteLine($"WORLD ONCE {medium}: ground={ground}; sky={sky}; sea={sea}");
        Assert.IsGreaterThan(1000, ground);
        Assert.IsGreaterThan(1000, sky);
        Assert.IsGreaterThan(1000, sea);

        // The second camera requests no medium, which is what a rejected recording falls back to.
        (VolumeCamera Camera, VolumeCamera Plain) View(float rise, double? level)
        {
            var camera = run.NaturalCamera(rise: rise) with { FarPlane = 12_000, Fog = new(new(.5f, .3f, .2f), 20, 400, .5f) };
            var natural = run.NaturalSky(rise: rise);
            var up = Vector3.Normalize(natural.EyeMeters);
            // Day with shadow maps, and a night with stars for the aurora.
            if (medium != "aurora")
            {
                natural = natural with { Aurora = null, SunDirection = Vector3.Normalize(up + camera.Forward) };
                camera = camera with { Sunlight = new(natural.SunDirection, new(.8f), new(.2f)), TerrainShadows = true };
            }
            else
                natural = natural with { Celestial = new(Quaternion.Identity, 4, 1) };
            if (medium == "layers") camera = camera with { AmbientOcclusion = new(8, 1) };
            if (level is { } altitude) camera = camera with { Water = NaturalWater(camera, altitude) };
            var optical = new RenderOpticalProfile(1, RenderOpticalQuality.FullResolution128) { VolumeSky = true, VolumeForeground = true };
            var sky = medium switch
            {
                "layers" => LayeredForegroundSky(natural),
                "clouds" => natural with { Clouds = VolumeCloudSky().Clouds, Optical = optical },
                _ => natural with { Optical = optical },
            };
            return (camera with { Sky = sky }, camera with { Sky = natural with { Aurora = null, Optical = null } });
        }

        static void AssertWorlds(D3D12ResourceSnapshot snapshot, bool twice, bool water, bool occlusion)
        {
            Assert.AreEqual(D3D12OpticalStatus.ReadyRasterForeground, snapshot.OpticalStatus, $"Refused: {snapshot.VolumeOpticalReason}.");
            Assert.IsTrue(snapshot.TryGetPass(GpuPassPlan.ForegroundLegacySky, out _));
            Assert.AreEqual(twice, snapshot.TryGetPass(GpuPassPlan.ForegroundLegacyTerrain, out _));
            Assert.AreEqual(water, snapshot.TryGetPass(GpuPassPlan.Water, out _));
            Assert.AreEqual(twice && water, snapshot.TryGetPass(GpuPassPlan.ForegroundWaterCopy, out _));
            Assert.AreEqual(occlusion, snapshot.TryGetPass(GpuPassPlan.AmbientOcclusionApply, out _));
            Assert.AreEqual(twice && occlusion, snapshot.TryGetPass(GpuPassPlan.ForegroundLegacyAmbientOcclusionApply, out _));
        }
    }

    // In a flight this is the first image of the ground after the globe. It must not lose clouds and aurora.
    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    [DataRow(true)]
    [DataRow(false)]
    public async Task WarpVolumeAuroraFirstTerrainFrameKeepsItsSky(bool foreground)
    {
        var sky = foreground ? WorldForegroundSky() : VolumeCloudSky();
        await using var run = await VolumeAuroraNativeRun.Start(true, foregroundPreview: foreground, firstSky: sky);
        Assert.AreEqual(foreground ? D3D12OpticalStatus.ReadyRasterForeground : D3D12OpticalStatus.ReadyRasterSky,
            run.Gpu.OpticalStatusForTests);
        var next = await run.Draw(run.Camera() with { Sky = sky });
        AssertVolumeAuroraSame(run.FirstPixels, next.Pixels);
    }

    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    public async Task WarpVolumeAuroraWorldForegroundClipsOpaqueAndPreservesUnprovedPixels()
    {
        await using var run = await VolumeAuroraNativeRun.Start(true, foregroundPreview: true);
        run.CaptureOpticalTiles = true;
        var baseline = run.FirstPixels;
        var camera = run.Camera();
        var sky = WorldForegroundSky();
        var actual = await run.Draw(camera with { Sky = sky });
        Assert.AreEqual(D3D12OpticalStatus.ReadyRasterForeground, actual.Snapshot.OpticalStatus,
            $"Foreground refused: {actual.Snapshot.VolumeOpticalReason}.");
        Assert.IsTrue(actual.Snapshot.TryGetPass(GpuPassPlan.OpticalComposite, out _));
        Assert.IsTrue(run.OpticalTileWords.TryGetValue(actual.Sequence, out var words));
        Assert.IsNotNull(words);
        int changedOpaqueRgb = 0, changedSkyRgb = 0, unproved = 0;
        for (int y = 0; y < baseline.Height; y++)
        for (int x = 0; x < baseline.Width; x++)
        {
            Assert.AreEqual(baseline.DepthAt(x, y), actual.Pixels.DepthAt(x, y), "Replay changed raster depth.");
            int bit = y * GpuOpticalRasterCoverage.Rows / baseline.Height * GpuOpticalRasterCoverage.Columns +
                x * GpuOpticalRasterCoverage.Columns / baseline.Width;
            bool certified = (words[bit >> 5] & (1u << (bit & 31))) != 0;
            bool rgbChanged = !baseline.ColorAt(x, y)[..3].SequenceEqual(actual.Pixels.ColorAt(x, y)[..3]);
            if (!certified && baseline.DepthAt(x, y) == 1)
            {
                unproved++;
                Assert.IsTrue(baseline.ColorAt(x, y).SequenceEqual(actual.Pixels.ColorAt(x, y)),
                    $"Unproved fallback changed RGBA at ({x},{y}).");
            }
            else if (rgbChanged)
            {
                if (baseline.DepthAt(x, y) < 1) changedOpaqueRgb++;
                else changedSkyRgb++;
            }
        }
        Assert.IsGreaterThan(0, unproved);
        Assert.IsGreaterThan(0, changedOpaqueRgb, "Require actual foreground RGB transport, not sky-only or alpha-only success.");
        Assert.IsGreaterThan(0, changedSkyRgb);
        SaveVolumeSeamEvidence(baseline, actual.Pixels, "world-foreground");
        var paused = await run.Draw(camera with { Sky = sky });
        AssertVolumeAuroraSame(actual.Pixels, paused.Pixels);
        Assert.AreEqual(1, run.Executions[actual.Sequence]);
        run.RejectNextOpticalRecording = true;
        var rejected = await run.Draw(camera with { Sky = sky });
        Assert.IsFalse(run.RejectNextOpticalRecording, "Reject hook did not reach actual foreground recording.");
        AssertVolumeAuroraSame(baseline, rejected.Pixels);
        Assert.AreEqual(1, run.Executions[rejected.Sequence], "Rejected optical list must never execute beside legacy fallback.");
        Assert.IsTrue(camera.View.Frame.TryRebase(new PlanetVector(32, 0, 0), out var shifted));
        var next = run.Terrain.ChangeView(shifted, camera.View.RendererEpoch);
        var sequence = checked(rejected.Sequence + 1);
        Assert.AreEqual(RenderSubmissionResult.InvalidFrame,
            run.Renderer.TrySubmitVolumeCamera(run.Installed.Generation, sequence, camera with { Sky = sky }),
            "An old foreground request must not reuse coverage after a real view cut.");
        Assert.AreEqual(RenderSubmissionResult.Accepted, run.Renderer.TrySubmitVolumeMask(next, sequence, Vector4.Zero));
        await AwaitStatus(run.Renderer, state => state.LastPresentedSequence == sequence, run.Token);
    }

    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    public async Task WarpVolumeAuroraWorldForegroundRequiresTypedStartupOptIn()
    {
        await using var run = await VolumeAuroraNativeRun.Start(true);
        var actual = await run.Draw(run.Camera() with { Sky = WorldForegroundSky() });
        Assert.AreNotEqual(D3D12OpticalStatus.ReadyRasterForeground, actual.Snapshot.OpticalStatus);
        AssertVolumeAuroraSame(run.FirstPixels, actual.Pixels);
    }

    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    public async Task WarpVolumeAuroraWorldForegroundMissingHeightAddsNoInventedFog()
    {
        await using var run = await VolumeAuroraNativeRun.Start(true, foregroundPreview: true);
        var noFog = await run.Draw(run.Camera() with { Sky = WorldForegroundSky() });
        Assert.AreEqual(D3D12OpticalStatus.ReadyRasterForeground, noFog.Snapshot.OpticalStatus);
        var sky = WorldForegroundSky() with {
            GroundFog = new(GroundFogShape.ValleyMist, -8, 32, 16, .5f, new Vector3(.01f), new Vector3(.02f))
        };
        var actual = await run.Draw(run.Camera() with { Sky = sky });
        Assert.AreEqual(D3D12OpticalStatus.ReadyRasterForeground, actual.Snapshot.OpticalStatus);
        AssertVolumeAuroraSame(noFog.Pixels, actual.Pixels);
    }
}
