using System.Numerics;
using Groundwork.Rendering.Optics;

namespace Groundwork.Rendering.D3D12.Tests;

public sealed partial class PresentationSmokeTests
{
    private static readonly CloudLayers ClosedDeck = new(42, Vector3.UnitX, new(64, 32, 1, 512, 24, 0, 0, 0), default, default);
    private static readonly CloudLayers BrokenLayers = new(42, Vector3.UnitX, new(64, 16, .4f, 20, 24, 1, 0, 0),
        new(84, 4, .4f, 4, 20, 0, 0, 0), new(100, 8, .5f, .5f, 24, 0, 1, 0));

    private static RenderSky WithCloudDetail(RenderSky sky) => sky with { CloudLayers = sky.CloudLayers!.Value with { Detail = 1 } };

    private static RenderSky WithCloudLayers(RenderSky sky, CloudLayers layers) => sky with { Clouds = null, CloudLayers = layers };

    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    public async Task WarpVolumeAuroraSceneOutputCloudLayersDrawBehindCurrentDepth()
    {
        await using var run = await VolumeAuroraNativeRun.Start(true, sceneColor: PlainSceneOutput);
        run.CaptureOpticalTiles = true;
        var baseline = (await run.Draw(run.Camera())).Pixels;
        var plain = VolumeCloudSky() with { Optical = new(1, RenderOpticalQuality.FullResolution128) { VolumeSky = true } };
        foreach (var layers in new[] { BrokenLayers, ClosedDeck })
        {
            var sky = WithCloudLayers(plain, layers);
            var actual = await run.Draw(run.Camera() with { Sky = sky });
            Assert.AreEqual(D3D12OpticalStatus.ReadyRasterSky, actual.Snapshot.OpticalStatus, $"Refused: {actual.Snapshot.VolumeOpticalReason}.");
            Assert.IsTrue(actual.Snapshot.TryGetPass(GpuPassPlan.OpticalComposite, out _));
            Assert.AreEqual(1, run.Executions[actual.Sequence]);
            SaveVolumeSeamEvidence(baseline, actual.Pixels, layers == ClosedDeck ? "cloud-deck" : "cloud-layers");
            var words = run.OpticalTileWords[actual.Sequence];
            int kept = 0, changed = 0;
            for (var y = 0; y < baseline.Height; y++)
            for (var x = 0; x < baseline.Width; x++)
            {
                Assert.AreEqual(baseline.DepthAt(x, y), actual.Pixels.DepthAt(x, y));
                var same = baseline.ColorAt(x, y).SequenceEqual(actual.Pixels.ColorAt(x, y));
                if (baseline.DepthAt(x, y) < 1 || VolumeSeamWeight(words, baseline.Width, baseline.Height, x, y) == 0)
                {
                    kept++;
                    Assert.IsTrue(same, $"Cloud layers changed a pixel without authority at {x},{y}.");
                }
                else if (!same) changed++;
            }
            Assert.IsGreaterThan(0, kept);
            Assert.IsGreaterThan(0, changed);
            AssertVolumeAuroraSame(actual.Pixels, (await run.Draw(run.Camera() with { Sky = sky })).Pixels);

            // The reduced level serves the single cloud profile only. Layers keep the full resolution and its memory.
            var reduced = await run.Draw(run.Camera() with { Sky = WithReducedClouds(sky) });
            AssertVolumeAuroraSame(actual.Pixels, reduced.Pixels);
            Assert.AreEqual(actual.Snapshot.GetBalance(D3D12ResourceOwner.Optical).LiveBytes,
                reduced.Snapshot.GetBalance(D3D12ResourceOwner.Optical).LiveBytes);
        }
    }

    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    public async Task WarpVolumeAuroraSceneOutputCloudDetailShapesTheCloudsOnly()
    {
        await using var run = await VolumeAuroraNativeRun.Start(true, sceneColor: PlainSceneOutput);
        var sky = WithCloudLayers(VolumeCloudSky() with { Optical = new(1, RenderOpticalQuality.FullResolution128) { VolumeSky = true } },
            BrokenLayers);
        var smooth = await run.Draw(run.Camera() with { Sky = sky });
        var detailed = await run.Draw(run.Camera() with { Sky = WithCloudDetail(sky) });
        Assert.AreEqual(D3D12OpticalStatus.ReadyRasterSky, detailed.Snapshot.OpticalStatus, $"Refused: {detailed.Snapshot.VolumeOpticalReason}.");
        SaveVolumeSeamEvidence(smooth.Pixels, detailed.Pixels, "cloud-detail");
        int changed = 0, pixels = 0;
        long before = 0, after = 0;
        for (var y = 0; y < smooth.Pixels.Height; y++)
        for (var x = 0; x < smooth.Pixels.Width; x++)
        {
            Assert.AreEqual(smooth.Pixels.DepthAt(x, y), detailed.Pixels.DepthAt(x, y));
            var a = smooth.Pixels.ColorAt(x, y);
            var b = detailed.Pixels.ColorAt(x, y);
            if (smooth.Pixels.DepthAt(x, y) < 1)
            {
                Assert.IsTrue(a.SequenceEqual(b), $"Cloud detail changed the ground at {x},{y}.");
                continue;
            }
            pixels++;
            before += a[1];
            after += b[1];
            if (!a.SequenceEqual(b)) changed++;
        }
        Console.WriteLine($"CLOUD DETAIL IMAGE changed {changed} of {pixels}; mean green {before / (double)pixels:0.0} to {after / (double)pixels:0.0}");
        Assert.IsGreaterThan(pixels / 20, changed);
        // Structure moves light around. It must not turn the whole sky brighter or darker.
        Assert.AreEqual(before / (double)pixels, after / (double)pixels, 16);
        AssertVolumeAuroraSame(detailed.Pixels, (await run.Draw(run.Camera() with { Sky = WithCloudDetail(sky) })).Pixels);
    }

    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    public async Task WarpVolumeAuroraSceneOutputCloudDetailDarkensABaseWithoutSunlight()
    {
        // The sun is up, but the clouds receive sky light only. The cloud above must still hide the sky.
        await using var run = await VolumeAuroraNativeRun.Start(true, sceneColor: PlainSceneOutput);
        var plain = VolumeCloudSky();
        var sun = Vector3.Normalize(plain.EyeMeters);
        var sky = WithCloudLayers(plain with
        {
            SunDirection = sun, CloudLighting = plain.CloudLighting!.Value with { SunDirection = sun },
            Optical = new(1, RenderOpticalQuality.FullResolution128) { VolumeSky = true },
        }, ClosedDeck);
        var smooth = await run.Draw(run.Camera() with { Sky = sky });
        var detailed = await run.Draw(run.Camera() with { Sky = WithCloudDetail(sky) });
        Assert.AreEqual(D3D12OpticalStatus.ReadyRasterSky, detailed.Snapshot.OpticalStatus, $"Refused: {detailed.Snapshot.VolumeOpticalReason}.");
        SaveVolumeSeamEvidence(smooth.Pixels, detailed.Pixels, "cloud-detail-sky-light");
        long before = 0, after = 0;
        for (var y = 0; y < smooth.Pixels.Height; y++)
        for (var x = 0; x < smooth.Pixels.Width; x++)
        {
            if (smooth.Pixels.DepthAt(x, y) < 1) continue;
            before += smooth.Pixels.ColorAt(x, y)[1];
            after += detailed.Pixels.ColorAt(x, y)[1];
        }
        Console.WriteLine($"CLOUD DETAIL SKY LIGHT green {before} to {after}");
        Assert.IsGreaterThan(0L, before);
        Assert.IsLessThan(before, after);
    }

    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    public async Task WarpVolumeAuroraSceneOutputClosedDeckHidesTheAuroraAbove()
    {
        await using var run = await VolumeAuroraNativeRun.Start(true, sceneColor: PlainSceneOutput);
        var aurora = VolumeAuroraNativeRun.Sky().Aurora!.Value with { BaseAltitudeMeters = 100, ThicknessMeters = 24 };
        var clear = VolumeCloudSky();
        Assert.AreEqual(0, await LargestChange(ClosedDeck, 3));
        Assert.IsGreaterThan(0, await LargestChange(BrokenLayers with { Middle = default, High = default }, 3),
            "Gaps must show the aurora.");

        async Task<int> LargestChange(CloudLayers layers, int tolerance)
        {
            var sky = WithCloudLayers(clear, layers);
            var without = await run.Draw(run.Camera() with { Sky = sky });
            var with = await run.Draw(run.Camera() with { Sky = sky with { Aurora = aurora } });
            Assert.AreEqual(D3D12OpticalStatus.ReadyRasterSky, without.Snapshot.OpticalStatus, $"{without.Snapshot.VolumeOpticalReason}");
            Assert.AreEqual(D3D12OpticalStatus.ReadyRasterSky, with.Snapshot.OpticalStatus, $"{with.Snapshot.VolumeOpticalReason}");
            var visible = 0;
            for (var y = 0; y < with.Pixels.Height; y++)
            for (var x = 0; x < with.Pixels.Width; x++)
            for (var channel = 0; channel < 3; channel++)
                if (Math.Abs(with.Pixels.ColorAt(x, y)[channel] - without.Pixels.ColorAt(x, y)[channel]) > tolerance) visible++;
            return visible;
        }
    }

    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    public async Task WarpVolumeAuroraSceneOutputThinLayerLeavesStepsForTheCloudsAround()
    {
        await using var run = await StartGroundFogRun(PlainSceneOutput);
        var natural = run.NaturalSky(rise: 0);
        var altitude = natural.EyeMeters.Length() - natural.PlanetRadiusMeters;
        var heaps = new CloudLayers(42, Vector3.UnitX, new(MathF.Max(0, altitude - 25), 57, .4f, 20, 55, 1, 0, 0), default, default);
        var sky = LayeredForegroundSky(natural) with { GroundFog = null, Aurora = null, CloudLayers = heaps };
        // The camera is inside a thin layer that nobody can see. It asks for short steps, which all layers share.
        var thin = new CloudLayer(MathF.Max(0, altitude - 1.9f), 3.8f, 1, .001f, 60, 0, 0, 0);
        var alone = await run.Draw(run.NaturalCamera(rise: 0) with { Sky = sky });
        var both = await run.Draw(run.NaturalCamera(rise: 0) with { Sky = sky with { CloudLayers = heaps with { Middle = thin } } });
        foreach (var frame in new[] { alone, both })
            Assert.AreEqual(D3D12OpticalStatus.ReadyRasterForeground, frame.Snapshot.OpticalStatus, $"Refused: {frame.Snapshot.VolumeOpticalReason}.");
        SaveVolumeSeamEvidence(alone.Pixels, both.Pixels, "cloud-layers-thin");
        var change = CompareTemporalClouds("thin layer", alone.Pixels, both.Pixels);
        Assert.IsLessThanOrEqualTo(.7, change.Mean, "The thin layer took the steps of the clouds around it.");
    }

    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    public async Task WarpVolumeAuroraSceneOutputCloudLayersComposeForegroundAndFog()
    {
        await using var run = await StartGroundFogRun(PlainSceneOutput);
        var camera = run.NaturalCamera(rise: .1f);
        var natural = run.NaturalSky(rise: .1f);
        var sky = natural with
        {
            CloudLayers = BrokenLayers, GroundFog = null,
            CloudLighting = new CloudIllumination(natural.SunDirection, Vector3.Zero, new(.2f, .3f, .4f), .9f, 64, 4),
            Optical = new(1, RenderOpticalQuality.FullResolution128) { VolumeSky = true, VolumeForeground = true },
        };
        var bare = await run.Draw(camera with { Sky = sky with { CloudLayers = null, CloudLighting = null } });
        var clouds = await run.Draw(camera with { Sky = sky });
        var fog = await run.Draw(camera with { Sky = sky with { GroundFog = VisibleGroundFog } });
        foreach (var frame in new[] { clouds, fog })
            Assert.AreEqual(D3D12OpticalStatus.ReadyRasterForeground, frame.Snapshot.OpticalStatus, $"Refused: {frame.Snapshot.VolumeOpticalReason}.");
        SaveVolumeSeamEvidence(clouds.Pixels, fog.Pixels, "cloud-layers-foreground");
        int skyChanged = 0, opaqueFog = 0;
        for (var y = 0; y < clouds.Pixels.Height; y++)
        for (var x = 0; x < clouds.Pixels.Width; x++)
        {
            Assert.AreEqual(bare.Pixels.DepthAt(x, y), clouds.Pixels.DepthAt(x, y));
            Assert.AreEqual(bare.Pixels.DepthAt(x, y), fog.Pixels.DepthAt(x, y));
            if (clouds.Pixels.DepthAt(x, y) == 1)
            {
                if (!bare.Pixels.ColorAt(x, y).SequenceEqual(clouds.Pixels.ColorAt(x, y))) skyChanged++;
            }
            else if (!clouds.Pixels.ColorAt(x, y).SequenceEqual(fog.Pixels.ColorAt(x, y))) opaqueFog++;
        }
        Assert.IsGreaterThan(0, skyChanged);
        Assert.IsGreaterThan(0, opaqueFog);
    }

    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    public async Task WarpVolumeAuroraSceneOutputDeclaredSkyCoversClearPixelsAboveTheHorizon()
    {
        await using var run = await StartGroundFogRun(PlainSceneOutput);
        run.CaptureOpticalTiles = true;
        // The raised eye sees over the top of the fine terrain, so most of the sky has no proof.
        var natural = run.NaturalSky(rise: .1f);
        var lift = Vector3.Normalize(natural.EyeMeters) * 24;
        var eye = natural.EyeMeters + lift;
        var source = run.NaturalCamera(rise: .1f);
        var camera = source with
        {
            Position = new(source.Position.X + lift.X, source.Position.Y + lift.Y, source.Position.Z + lift.Z),
        };
        var sky = LayeredForegroundSky(natural) with { EyeMeters = eye, Aurora = null, GroundFog = null, CloudLayers = ClosedDeck };
        var declared = sky with { Optical = sky.Optical!.Value with { ClearDepthIsSky = true } };
        var bare = await run.Draw(camera with { Sky = sky with { CloudLayers = null, CloudLighting = null, Optical = null } });
        var proved = await run.Draw(camera with { Sky = sky });
        var covered = await run.Draw(camera with { Sky = declared });
        foreach (var frame in new[] { proved, covered })
            Assert.AreEqual(D3D12OpticalStatus.ReadyRasterForeground, frame.Snapshot.OpticalStatus, $"Refused: {frame.Snapshot.VolumeOpticalReason}.");
        SaveVolumeSeamEvidence(proved.Pixels, covered.Pixels, "cloud-layers-declared-sky");
        CollectionAssert.AreEqual(run.OpticalTileWords[proved.Sequence], run.OpticalTileWords[covered.Sequence],
            "The declaration must not change the proof.");

        var radius = eye.Length();
        var horizon = -MathF.Sqrt(1 - MathF.Pow(natural.PlanetRadiusMeters / radius, 2));
        var right = Vector3.Normalize(Vector3.Cross(natural.Forward, natural.Up));
        var vertical = MathF.Tan(natural.VerticalFieldOfView / 2);
        int width = bare.Pixels.Width, height = bare.Pixels.Height, unproved = 0, missing = 0, below = 0;
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        {
            Assert.AreEqual(bare.Pixels.DepthAt(x, y), covered.Pixels.DepthAt(x, y));
            var ray = Vector3.Normalize(natural.Forward + right * (((x + .5f) / width * 2 - 1) * vertical * width / height) +
                natural.Up * ((1 - (y + .5f) / height * 2) * vertical));
            var above = Vector3.Dot(eye, ray) / radius - horizon;
            var same = proved.Pixels.ColorAt(x, y).SequenceEqual(covered.Pixels.ColorAt(x, y));
            if (covered.Pixels.DepthAt(x, y) < 1 || above < -.001f)
            {
                if (covered.Pixels.DepthAt(x, y) == 1) below++;
                Assert.IsTrue(same, $"The declaration changed a surface or a ray below the horizon at {x},{y}.");
            }
            else if (above > .031f && bare.Pixels.ColorAt(x, y).SequenceEqual(proved.Pixels.ColorAt(x, y)))
            {
                unproved++;
                if (same) missing++;
            }
        }
        Console.WriteLine($"DECLARED SKY unproved={unproved}; missing={missing}; clear below the horizon={below}");
        Assert.IsGreaterThan(width * height / 20, unproved, "The view must contain sky without a proof.");
        Assert.AreEqual(0, missing, "Every clear pixel above the horizon must show the closed deck.");
    }

    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    public async Task WarpVolumeAuroraSceneOutputLayersKeepTheWholeAurora()
    {
        await using var run = await StartGroundFogRun(PlainSceneOutput);
        // The magnetic pole lies in the west. The oval stands about 45 degrees high there and is out of view in the east.
        var camera = run.NaturalCamera(west: true);
        var natural = run.NaturalSky(west: true) with
        {
            GroundFog = VisibleGroundFog with { Density = 0 },
            Optical = new(1, RenderOpticalQuality.FullResolution128) { VolumeSky = true, VolumeForeground = true },
        };
        // Layers without clouds leave air and aurora. This route skips the empty part of the aurora shell, the other one does not.
        var layered = natural with
        {
            CloudLayers = new CloudLayers(42, Vector3.UnitX, new(64, 16, 0, 20, 24, 1, 0, 0), default, default),
            CloudLighting = new CloudIllumination(natural.SunDirection, Vector3.Zero, new(.02f), .95f, 40, 4),
        };
        var expected = await run.Draw(camera with { Sky = natural });
        var actual = await run.Draw(camera with { Sky = layered });
        var dark = await run.Draw(camera with { Sky = layered with { Aurora = null } });
        foreach (var frame in new[] { expected, actual, dark })
            Assert.AreEqual(D3D12OpticalStatus.ReadyRasterForeground, frame.Snapshot.OpticalStatus, $"Refused: {frame.Snapshot.VolumeOpticalReason}.");
        SaveVolumeSeamEvidence(expected.Pixels, actual.Pixels, "cloud-layers-aurora");
        int sky = 0, visible = 0, wrong = 0;
        for (var y = 0; y < expected.Pixels.Height; y++)
        for (var x = 0; x < expected.Pixels.Width; x++)
        {
            if (expected.Pixels.DepthAt(x, y) < 1) continue;
            sky++;
            if (Largest(actual.Pixels, dark.Pixels, x, y) > 20) visible++;
            if (Largest(expected.Pixels, actual.Pixels, x, y) > 3) wrong++;
        }
        Console.WriteLine($"LAYERED AURORA sky={sky}; visible={visible}; wrong={wrong}");
        Assert.IsGreaterThan(sky / 20, visible);
        Assert.IsLessThanOrEqualTo(sky / 100, wrong, "A skipped part of the shell must not hold aurora.");

        static int Largest(OffscreenFrame a, OffscreenFrame b, int x, int y)
        {
            var first = a.ColorAt(x, y);
            var second = b.ColorAt(x, y);
            return Math.Max(Math.Abs(first[0] - second[0]), Math.Max(Math.Abs(first[1] - second[1]), Math.Abs(first[2] - second[2])));
        }
    }

    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    public async Task WarpVolumeAuroraCloudLayersWithoutSceneOutputKeepThePlainSky()
    {
        await using var run = await VolumeAuroraNativeRun.Start(true);
        var refused = await run.Draw(run.Camera() with { Sky = WithCloudLayers(VolumeCloudSky(), ClosedDeck) });
        Assert.AreEqual(D3D12OpticalStatus.UnsupportedCoverage, refused.Snapshot.OpticalStatus);
        Assert.AreEqual(D3D12VolumeOpticalAdmissionReason.UnsupportedProfile, refused.Snapshot.VolumeOpticalReason);
        AssertVolumeAuroraSame(run.FirstPixels, refused.Pixels);
    }
}
