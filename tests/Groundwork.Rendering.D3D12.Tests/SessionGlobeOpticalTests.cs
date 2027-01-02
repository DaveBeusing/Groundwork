using System.Numerics;
using Groundwork.Rendering.Optics;

namespace Groundwork.Rendering.D3D12.Tests;

[TestClass]
public sealed class SessionGlobeOpticalTests
{
    [TestMethod]
    public void FarthestTerrainCoversTheHorizonAndFitsTheOrbitFarPlane()
    {
        const double radius = 4096, highest = 4178;
        foreach (var altitude in new[] { 72f, 300, 1250, 4000 })
        {
            var eye = radius + altitude;
            var horizon = Math.Sqrt(eye * eye - radius * radius) + Math.Sqrt(highest * highest - radius * radius);
            var bound = GpuDevice.FarthestSessionTerrain(new(0, (float)eye, 0), radius, highest);
            Assert.IsGreaterThan(horizon, bound);
            Assert.IsLessThan(10_000d, bound);
        }
        Assert.IsGreaterThan(10_000d, GpuDevice.FarthestSessionTerrain(new(0, 9000, 0), radius, highest));
    }
}

public sealed partial class PresentationSmokeTests
{
    private const float GlobeRadius = 4096;
    private static readonly CloudLayers GlobeDeck = new(42, Vector3.UnitX, new(82, 12, 1, 80, 70, 0, 0, 0), default, default);
    private static readonly CloudLayers GlobeLayers = new(42, Vector3.Normalize(new(1, 0, .35f)),
        new(82, 24, .4f, 20, 45, 1, 0, 0), default, new(138, 8, .45f, .5f, 60, 0, 1, 0));

    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    [DataRow(26f, .15f, "below")]
    [DataRow(88f, -.2f, "inside")]
    [DataRow(125f, -.3f, "above")]
    [DataRow(300f, -.7f, "orbit")]
    public void WarpVolumeAuroraSceneOutputSessionGlobeFliesThroughCloudLayers(float altitude, float slope, string name)
    {
        using var gpu = SessionGlobeDevice();
        var frame = SessionGlobeFrame(altitude, slope);
        var plain = RenderSessionGlobe(gpu, frame, null, D3D12OpticalStatus.UnsupportedCoverage);
        var broken = RenderSessionGlobe(gpu, frame, GlobeLayers, D3D12OpticalStatus.ReadyRasterForeground);
        var deck = RenderSessionGlobe(gpu, frame, GlobeDeck, D3D12OpticalStatus.ReadyRasterForeground);
        SaveVolumeSeamEvidence(broken, deck, "session-globe-" + name);
        int ground = 0, sky = 0, visibleGround = 0, brokenHidden = 0, deckVisible = 0, skyChanged = 0;
        for (var y = 0; y < plain.Height; y++)
        for (var x = 0; x < plain.Width; x++)
        {
            Assert.AreEqual(plain.DepthAt(x, y), broken.DepthAt(x, y));
            Assert.AreEqual(plain.DepthAt(x, y), deck.DepthAt(x, y));
            if (plain.DepthAt(x, y) < 1)
            {
                ground++;
                if (IsGround(broken.ColorAt(x, y))) visibleGround++;
                else brokenHidden++;
                if (IsGround(deck.ColorAt(x, y))) deckVisible++;
            }
            else
            {
                sky++;
                if (!plain.ColorAt(x, y).SequenceEqual(deck.ColorAt(x, y))) skyChanged++;
            }
        }
        Console.WriteLine($"SESSION GLOBE {name}: ground={ground}; sky={sky}; brokenGround={visibleGround}; " +
            $"brokenHidden={brokenHidden}; deckGround={deckVisible}; skyChanged={skyChanged}");
        Assert.IsGreaterThan(0, ground);
        Assert.IsGreaterThan(0, sky);
        Assert.IsGreaterThan(0, skyChanged);
        Assert.IsGreaterThan(0, visibleGround, "Gaps must show the ground.");
        if (altitude > 82)
        {
            Assert.IsGreaterThan(0, brokenHidden, "Clouds must cover ground that lies behind them.");
            Assert.IsLessThanOrEqualTo(ground / 50, deckVisible, "A closed deck must hide the ground.");
        }
        CloseFilteringDevice(gpu);

        // The mesh is saturated green. Clouds and air are close to grey or blue.
        static bool IsGround(ReadOnlySpan<byte> color) => color[1] > color[0] + 12 && color[1] > color[2] + 12;
    }

    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    [DataRow(26f, .15f)]
    [DataRow(100f, -.2f)]
    [DataRow(300f, -.7f)]
    public void WarpVolumeAuroraSceneOutputSessionGlobeDrawsTheSingleCloudLayer(float altitude, float slope)
    {
        using var gpu = SessionGlobeDevice();
        var frame = SessionGlobeFrame(altitude, slope);
        var plain = RenderSessionGlobe(gpu, frame, null, D3D12OpticalStatus.UnsupportedCoverage);
        var clouds = RenderSessionGlobe(gpu, WithGlobeClouds(frame), D3D12OpticalStatus.ReadyRasterForeground);
        int ground = 0, groundChanged = 0, skyChanged = 0;
        for (var y = 0; y < plain.Height; y++)
        for (var x = 0; x < plain.Width; x++)
        {
            Assert.AreEqual(plain.DepthAt(x, y), clouds.DepthAt(x, y));
            var changed = ColorDistance(plain.ColorAt(x, y), clouds.ColorAt(x, y)) > 12;
            if (plain.DepthAt(x, y) == 1)
                skyChanged += changed ? 1 : 0;
            else
            {
                ground++;
                groundChanged += changed ? 1 : 0;
            }
        }
        Console.WriteLine($"SESSION GLOBE CLOUDS {altitude}: ground={ground}; groundChanged={groundChanged}; skyChanged={skyChanged}");
        Assert.IsGreaterThan(0, skyChanged, "The layer must stay visible at the horizon.");
        if (altitude > 122)
            Assert.IsGreaterThan(ground / 2, groundChanged, "The layer must cover the ground behind it.");
        AssertVolumeAuroraSame(clouds,
            RenderSessionGlobe(gpu, WithGlobeClouds(frame), D3D12OpticalStatus.ReadyRasterForeground));
        CloseFilteringDevice(gpu);
    }

    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    [DataRow(26f, .3f)]
    [DataRow(300f, -.35f)]
    public void WarpVolumeAuroraSceneOutputSessionGlobeDrawsAuroraWithoutClouds(float altitude, float slope)
    {
        using var gpu = SessionGlobeDevice();
        var frame = SessionGlobeFrame(altitude, slope);
        var quiet = RenderSessionGlobe(gpu, WithGlobeAurora(frame, 0), D3D12OpticalStatus.ReadyRasterForeground);
        var active = RenderSessionGlobe(gpu, WithGlobeAurora(frame, 1), D3D12OpticalStatus.ReadyRasterForeground);
        var brighter = 0;
        for (var y = 0; y < quiet.Height; y++)
        for (var x = 0; x < quiet.Width; x++)
        {
            Assert.AreEqual(quiet.DepthAt(x, y), active.DepthAt(x, y));
            if (quiet.DepthAt(x, y) == 1 && active.ColorAt(x, y)[1] > quiet.ColorAt(x, y)[1] + 4) brighter++;
        }
        Console.WriteLine($"SESSION GLOBE AURORA {altitude}: brighter={brighter}");
        Assert.IsGreaterThan(0, brighter, "The aurora must stay visible over the globe.");
        CloseFilteringDevice(gpu);
    }

    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    public void WarpVolumeAuroraSceneOutputSessionGlobeKeepsSpaceOutsideTheAtmosphere()
    {
        using var gpu = SessionGlobeDevice();
        var frame = SessionGlobeFrame(1250, -.9f);
        var plain = RenderSessionGlobe(gpu, frame, null, D3D12OpticalStatus.UnsupportedCoverage);
        var deck = RenderSessionGlobe(gpu, frame, GlobeDeck, D3D12OpticalStatus.ReadyRasterForeground);
        Assert.AreEqual(1f, plain.DepthAt(0, 0));
        for (var x = 0; x < plain.Width; x++)
            Assert.IsTrue(plain.ColorAt(x, 0).SequenceEqual(deck.ColorAt(x, 0)), "Rays above the atmosphere meet no medium.");
        var repeated = RenderSessionGlobe(gpu, frame, GlobeDeck, D3D12OpticalStatus.ReadyRasterForeground);
        AssertVolumeAuroraSame(deck, repeated);
        CloseFilteringDevice(gpu);
    }

    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    public void WarpVolumeAuroraSceneOutputSessionGlobeRefusesWhatItCannotProve()
    {
        var frame = SessionGlobeFrame(300, -.7f);
        var scene = frame.Scene!.Value;
        var sky = frame.Sky!.Value;
        using (var gpu = SessionGlobeDevice())
        {
            RenderFrame[] refused =
            [
                frame with { Scene = scene with { FarPlane = 3000 } },
                frame with { Sky = sky with { EyeMeters = sky.EyeMeters * 1.01f } },
                frame with { Scene = scene with { World = Matrix4x4.CreateTranslation(1, 0, 0) } },
                frame with { Sky = sky with { Optical = sky.Optical!.Value with { SceneOrigin = new(100, 0, 0) } } },
            ];
            foreach (var request in refused)
            {
                var plain = RenderSessionGlobe(gpu, request, null, D3D12OpticalStatus.UnsupportedCoverage);
                AssertVolumeAuroraSame(plain, RenderSessionGlobe(gpu, request, GlobeDeck, D3D12OpticalStatus.UnsupportedCoverage));
            }
            CloseFilteringDevice(gpu);
        }
        // Any other mesh set may be a part of the world only.
        using var partial = SessionGlobeDevice(session: false);
        RenderSessionGlobe(partial, frame, GlobeDeck, D3D12OpticalStatus.UnsupportedCoverage);
        CloseFilteringDevice(partial);
    }

    [TestMethod]
    [DataRow(26f, .15f)]
    [DataRow(88f, -.2f)]
    [DataRow(125f, -.3f)]
    [DataRow(300f, -.7f)]
    [DataRow(1250f, -.9f)]
    public void OpticalSessionGlobeFixtureIsAValidRequest(float altitude, float slope)
    {
        Assert.HasCount(2, SessionGlobeRegion().Instances.ToArray());
        foreach (var layers in new CloudLayers?[] { null, GlobeLayers, GlobeDeck })
            Assert.IsTrue(WithGlobeLayers(SessionGlobeFrame(altitude, slope), layers).IsValid);
        Assert.IsTrue(WithGlobeClouds(SessionGlobeFrame(altitude, slope)).IsValid);
        Assert.IsTrue(WithGlobeAurora(SessionGlobeFrame(altitude, slope), 1).IsValid);
    }

    private static int ColorDistance(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b) =>
        Math.Max(Math.Abs(a[0] - b[0]), Math.Max(Math.Abs(a[1] - b[1]), Math.Abs(a[2] - b[2])));

    private static RenderFrame WithGlobeClouds(RenderFrame frame) => frame with
    {
        Sky = frame.Sky!.Value with
        {
            Clouds = new(CloudShape.Stratus, 42, 0, 82, 40, 74, Vector3.Zero, 1, new(.2f), Vector3.Zero),
        },
    };

    // Night, with the magnetic pole beside the camera, so that the auroral oval lies in the view.
    private static RenderFrame WithGlobeAurora(RenderFrame frame, float activity)
    {
        var sky = frame.Sky!.Value;
        var up = Vector3.Normalize(sky.EyeMeters);
        var east = Vector3.Normalize(Vector3.Cross(up, Vector3.UnitZ));
        var pole = Vector3.Normalize(.72f * up + .694f * east);
        var rotation = Quaternion.CreateFromAxisAngle(Vector3.Normalize(Vector3.Cross(Vector3.UnitY, pole)),
            MathF.Acos(pole.Y));
        return frame with
        {
            Sky = sky with
            {
                SunDirection = -up, CloudLighting = null,
                Aurora = new(rotation, 0, 7, activity, 128, 96, 4),
            },
        };
    }

    private static RenderFrame WithGlobeLayers(RenderFrame frame, CloudLayers? layers)
    {
        var sky = frame.Sky!.Value;
        return frame with
        {
            Sky = sky with { CloudLayers = layers, CloudLighting = layers.HasValue ? sky.CloudLighting : null },
        };
    }

    /// <summary>A sea at this height above the vertices of the globe.</summary>
    private static RenderFrame WithGlobeWater(RenderFrame frame, double level)
    {
        var eye = frame.Sky!.Value.EyeMeters;
        return frame with
        {
            Scene = frame.Scene!.Value with
            {
                Water = SceneWater(0) with { RadiusMeters = GlobeRadius + level, Eye = new(eye.X, eye.Y, eye.Z) },
            },
        };
    }

    // The composite covers every opaque pixel, so a second world below it cannot show.
    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    [DataRow(26f, -.1f)]
    [DataRow(125f, -.3f)]
    [DataRow(1250f, -.9f)]
    public void WarpVolumeAuroraSceneOutputSessionGlobeDrawsTheWorldOnce(float altitude, float slope)
    {
        var resources = new ResourceDiagnostics();
        using var gpu = SessionGlobeDevice(resources: resources);
        var frame = SessionGlobeFrame(altitude, slope);
        // Between the corners and the middle of the triangles, so that land and sea are in view.
        foreach (var view in new[] { WithGlobeLayers(frame, GlobeLayers), WithGlobeClouds(frame) })
        {
            var wet = WithGlobeWater(view, -.3);
            gpu.DrawsHiddenWorldForTests = true;
            var dryTwice = RenderSessionGlobe(gpu, view, D3D12OpticalStatus.ReadyRasterForeground);
            AssertHiddenWorld(true, water: false);
            var twice = RenderSessionGlobe(gpu, wet, D3D12OpticalStatus.ReadyRasterForeground);
            AssertHiddenWorld(true, water: true);
            gpu.DrawsHiddenWorldForTests = false;
            var dry = RenderSessionGlobe(gpu, view, D3D12OpticalStatus.ReadyRasterForeground);
            AssertHiddenWorld(false, water: false);
            AssertVolumeAuroraSame(dryTwice, dry);
            var once = RenderSessionGlobe(gpu, wet, D3D12OpticalStatus.ReadyRasterForeground);
            AssertHiddenWorld(false, water: true);
            // Neither the water nor the composite writes alpha, so the hidden world leaves another value at the horizon,
            // where the sea stands before no ground.
            for (var y = 0; y < once.Height; y++)
            for (var x = 0; x < once.Width; x++)
            {
                Assert.IsTrue(twice.ColorAt(x, y)[..3].SequenceEqual(once.ColorAt(x, y)[..3]), $"Color differs at ({x},{y}).");
                Assert.AreEqual(twice.DepthAt(x, y), once.DepthAt(x, y), $"Depth differs at ({x},{y}).");
                Assert.AreEqual(255, once.ColorAt(x, y)[3], $"Alpha at ({x},{y}).");
            }
            int sea = 0, land = 0;
            for (var y = 0; y < dry.Height; y++)
            for (var x = 0; x < dry.Width; x++)
            {
                if (dry.DepthAt(x, y) == 1) continue;
                if (dry.DepthAt(x, y) == once.DepthAt(x, y)) land++;
                else sea++;
            }
            Console.WriteLine($"SESSION GLOBE WATER {altitude}: sea={sea}; land={land}");
            Assert.IsGreaterThan(200, sea);
            Assert.IsGreaterThan(200, land);
        }
        CloseFilteringDevice(gpu);

        void AssertHiddenWorld(bool present, bool water)
        {
            Assert.IsTrue(resources.TryRead(out var snapshot));
            Assert.AreEqual(water, snapshot.TryGetPass(GpuPassPlan.Water, out _));
            Assert.IsTrue(snapshot.TryGetPass(GpuPassPlan.ForegroundLegacySky, out _));
            Assert.AreEqual(present, snapshot.TryGetPass(GpuPassPlan.ForegroundLegacyTerrain, out _));
            Assert.AreEqual(present && water, snapshot.TryGetPass(GpuPassPlan.ForegroundWaterCopy, out _));
        }
    }

    private static OffscreenFrame RenderSessionGlobe(GpuDevice gpu, RenderFrame frame, CloudLayers? layers, D3D12OpticalStatus expected,
        int width = 192, int height = 108) =>
        RenderSessionGlobe(gpu, WithGlobeLayers(frame, layers), expected, width, height);

    private static OffscreenFrame RenderSessionGlobe(GpuDevice gpu, RenderFrame request, D3D12OpticalStatus expected,
        int width = 192, int height = 108)
    {
        Assert.IsTrue(request.IsValid, "A refusal must come from the renderer, not from an invalid frame.");
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        try
        {
            var pixels = GpuDevice.RenderOffscreen(gpu, width, height, request);
            Assert.AreEqual(expected, gpu.OpticalStatusForTests);
            return pixels;
        }
        finally { Console.WriteLine($"SESSION GLOBE frame {System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalSeconds:F2} s"); }
    }

    // The lens gives a pixel the size that it has in a game.
    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    [DataRow(125f, -.32f)]
    [DataRow(300f, -.6f)]
    public void WarpVolumeAuroraSceneOutputSessionGlobeTakesCloudsOverTheGroundFromTheLastFrames(float altitude, float slope)
    {
        const float field = .13f;
        using var gpu = SessionGlobeDevice();
        var full = RenderSessionGlobe(gpu, View(0, temporal: false), D3D12OpticalStatus.ReadyRasterForeground);
        var first = RenderSessionGlobe(gpu, View(0), D3D12OpticalStatus.ReadyRasterForeground);
        Assert.IsFalse(gpu.TemporalCloudHistoryUsedForTests);
        int ground = 0, soft = 0;
        for (var y = 0; y < full.Height; y++)
        for (var x = 0; x < full.Width; x++)
        {
            if (full.DepthAt(x, y) == 1) continue;
            ground++;
            if (!full.ColorAt(x, y).SequenceEqual(first.ColorAt(x, y))) soft++;
        }
        Console.WriteLine($"SESSION GLOBE TEMPORAL {altitude}: ground={ground}; soft={soft}");
        Assert.IsGreaterThan(full.Width * full.Height / 2, ground);
        Assert.IsGreaterThan(ground / 20, soft, "Ground must take its clouds from the marched quarter of the pixels.");

        var settled = first;
        for (var frame = 0; frame < 4; frame++)
        {
            settled = RenderSessionGlobe(gpu, View(0), D3D12OpticalStatus.ReadyRasterForeground);
            Assert.IsTrue(gpu.TemporalCloudHistoryUsedForTests);
        }
        Assert.IsTrue(gpu.TemporalGroundMarchedForTests);
        SaveVolumeSeamEvidence(first, settled, $"session-globe-temporal-{altitude:0}");
        var start = CompareTemporalClouds($"globe first {altitude}", full, first);
        var exact = CompareTemporalClouds($"globe settled {altitude}", full, settled);
        Assert.IsLessThan(start.Mean, exact.Mean);
        Assert.IsLessThanOrEqualTo(.1, exact.Mean);
        Assert.IsLessThanOrEqualTo(4, exact.Percentile);

        // A slow descent. The frames continue the still view.
        OffscreenFrame moved = settled;
        for (var frame = 1; frame <= 5; frame++)
        {
            moved = RenderSessionGlobe(gpu, View(frame), D3D12OpticalStatus.ReadyRasterForeground);
            Assert.IsTrue(gpu.TemporalCloudHistoryUsedForTests);
        }
        var moving = CompareTemporalClouds($"globe moving {altitude}",
            RenderSessionGlobe(gpu, View(5, temporal: false), D3D12OpticalStatus.ReadyRasterForeground), moved);
        Assert.IsLessThan(start.Mean, moving.Mean, "The last frames must improve a slowly moving view.");
        CloseFilteringDevice(gpu);

        RenderFrame View(int frame, bool temporal = true)
        {
            var view = WithGlobeLayers(SessionGlobeFrame(altitude - .05f * frame, slope, field), GlobeLayers);
            return temporal ? view with { Sky = WithTemporalClouds(view.Sky!.Value) } : view;
        }
    }

    // The second view is the one towards the limb whose single pixels failed before: 18.5 degrees down.
    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    [DataRow(-.4f, .13f, 4)]
    [DataRow(-.3346f, .147f, 8)]
    public void WarpVolumeAuroraSceneOutputSessionGlobeKeepsTheTemporalGroundSilhouette(float slope, float field, int leastGround)
    {
        using var gpu = SessionGlobeDevice();
        var view = WithGlobeLayers(SessionGlobeFrame(300, slope, field), GlobeLayers);
        var full = RenderSessionGlobe(gpu, view, D3D12OpticalStatus.ReadyRasterForeground);
        var temporal = view with { Sky = WithTemporalClouds(view.Sky!.Value) };
        var settled = RenderSessionGlobe(gpu, temporal, D3D12OpticalStatus.ReadyRasterForeground);
        for (var frame = 0; frame < 4; frame++)
        {
            settled = RenderSessionGlobe(gpu, temporal, D3D12OpticalStatus.ReadyRasterForeground);
            Assert.IsTrue(gpu.TemporalCloudHistoryUsedForTests);
        }
        var ground = 0;
        for (var y = 0; y < full.Height; y++)
        for (var x = 0; x < full.Width; x++)
            if (full.DepthAt(x, y) < 1) ground++;
        Assert.IsGreaterThan(full.Width * full.Height / leastGround, ground);
        Assert.IsLessThan(full.Width * full.Height * 3 / 4, ground, "The view must cross the limb.");
        // Each of the four frames marches other pixels, so each can lose a value.
        for (var frame = 0; frame < 4; frame++)
        {
            if (frame > 0) settled = RenderSessionGlobe(gpu, temporal, D3D12OpticalStatus.ReadyRasterForeground);
            var difference = CompareTemporalClouds($"globe ground silhouette {slope} {frame}", full, settled, groundOnly: true);
            Assert.IsLessThanOrEqualTo(.1, difference.Mean);
            Assert.IsLessThanOrEqualTo(4, difference.Percentile);
        }
        SaveVolumeSeamEvidence(full, settled, $"session-globe-temporal-silhouette{slope * 100:0}");
        CloseFilteringDevice(gpu);
    }

    // The lowest layer begins at 82 m. Below it the ground marches itself in full.
    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    public void WarpVolumeAuroraSceneOutputSessionGlobeKeepsItsHistoryThroughTheCloudBase()
    {
        using var gpu = SessionGlobeDevice();
        RenderSessionGlobe(gpu, View(26), D3D12OpticalStatus.ReadyRasterForeground);
        var below = RenderSessionGlobe(gpu, View(26), D3D12OpticalStatus.ReadyRasterForeground);
        Assert.IsTrue(gpu.TemporalCloudHistoryUsedForTests);
        Assert.IsFalse(gpu.TemporalGroundMarchedForTests);
        var full = RenderSessionGlobe(gpu, View(26, temporal: false), D3D12OpticalStatus.ReadyRasterForeground);
        var ground = 0;
        for (var y = 0; y < full.Height; y++)
        for (var x = 0; x < full.Width; x++)
        {
            if (full.DepthAt(x, y) == 1) continue;
            ground++;
            for (var channel = 0; channel < 3; channel++)
                Assert.AreEqual(full.ColorAt(x, y)[channel], below.ColorAt(x, y)[channel], 1, $"Ground at ({x},{y}).");
        }
        Assert.IsGreaterThan(1000, ground);

        RenderSessionGlobe(gpu, View(81.9f), D3D12OpticalStatus.ReadyRasterForeground);
        foreach (var (altitude, marches) in new[] { (81.95f, false), (82.05f, true), (82.1f, true), (81.95f, false) })
        {
            RenderSessionGlobe(gpu, View(altitude), D3D12OpticalStatus.ReadyRasterForeground);
            Assert.IsTrue(gpu.TemporalCloudHistoryUsedForTests, $"{altitude}");
            Assert.AreEqual(marches, gpu.TemporalGroundMarchedForTests, $"{altitude}");
        }
        CloseFilteringDevice(gpu);

        static RenderFrame View(float altitude, bool temporal = true)
        {
            var view = WithGlobeLayers(SessionGlobeFrame(altitude, -.1f), GlobeLayers);
            return temporal ? view with { Sky = WithTemporalClouds(view.Sky!.Value) } : view;
        }
    }

    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    [DataRow(true, false)]
    [DataRow(true, true)]
    [DataRow(false, false)]
    public void WarpVolumeAuroraSceneOutputSessionGlobeTakesTheCloudPipelinesOfTheLastRenderer(bool layers, bool detail)
    {
        var copy = detail ? "Detail" : "";
        string[] shared = ["SceneOutput.ps.dxil", "SceneColor.VolumeOptical.ps.dxil", "SceneColor.Preview.Sky.ps.dxil",
            .. layers ? ["CloudColumns.cs.dxil", "CloudBulges.cs.dxil", $"SceneColor.TemporalCloudTrace{copy}.ps.dxil",
                $"SceneColor.TemporalCloudTraceGround{copy}.ps.dxil",
                "SceneColor.TemporalCloudResolve.ps.dxil", $"SceneColor.VolumeForegroundOpticalTemporal{copy}.ps.dxil"]
                : (string[])["SceneColor.VolumeForegroundOptical.ps.dxil"]];
        var frame = SessionGlobeFrame(125, -.3f);
        frame = layers ? WithGlobeLayers(frame, GlobeLayers) : WithGlobeClouds(frame);
        if (layers) frame = frame with { Sky = WithTemporalClouds(frame.Sky!.Value) };
        if (detail) frame = frame with { Sky = WithCloudDetail(frame.Sky!.Value) };
        using var session = new D3D12DeviceSession(QualificationDiagnostics, useWarp: true);
        var pixels = new OffscreenFrame[2];
        for (var index = 0; index < pixels.Length; index++)
        {
            var trace = new D3D12PipelineTrace();
            using var gpu = SessionGlobeDevice(deviceSession: session, trace: trace);
            pixels[index] = RenderSessionGlobe(gpu, frame, D3D12OpticalStatus.ReadyRasterForeground);
            if (index == 1)
            {
                // The renderer owns references of its own, so it still draws after the session has ended.
                session.Dispose();
                _ = RenderSessionGlobe(gpu, frame, D3D12OpticalStatus.ReadyRasterForeground);
            }
            var records = trace.Read(out var dropped);
            Assert.AreEqual(0L, dropped);
            foreach (var shader in shared)
                Assert.AreEqual(index == 0 ? 1 : 0, records.Count(record => record.Shader == shader), $"{shader} in renderer {index}");
            if (index == 1) CloseFilteringDevice(gpu);
        }
        AssertVolumeAuroraSame(pixels[0], pixels[1]);
    }

    private static GpuDevice SessionGlobeDevice(bool session = true, bool warp = true, bool diagnostics = true,
        D3D12DeviceSession? deviceSession = null, D3D12PipelineTrace? trace = null,
        ResourceDiagnostics? resources = null, bool normals = false) =>
        new(warp, enableDebugLayer: diagnostics, enableDred: diagnostics, region: SessionGlobeRegion(normals),
            twilightPreview: true, opticalPreview: true, volumeForegroundOpticalPreview: true, sessionOrbitalMeshes: session,
            sceneColorOutput: PlainSceneOutput, session: deviceSession, pipelineTrace: trace, resourceDiagnostics: resources);

    // Two halves, because one mesh of this detail exceeds the index limit.
    private static RenderMeshRegion SessionGlobeRegion(bool withNormals = false)
    {
        const int rings = 96, segments = 192;
        var positions = new Vector3[(rings + 1) * (segments + 1)];
        for (var ring = 0; ring <= rings; ring++)
        for (var segment = 0; segment <= segments; segment++)
        {
            var (sine, cosine) = MathF.SinCos(MathF.PI * ring / rings);
            var (east, north) = MathF.SinCos(2 * MathF.PI * segment / segments);
            positions[ring * (segments + 1) + segment] = GlobeRadius * new Vector3(sine * north, cosine, sine * east);
        }
        var colors = Enumerable.Repeat(0xff20a020u, positions.Length).ToArray();
        // Ten bits for each axis, as the vertex shader unpacks them.
        var normals = withNormals ? positions.Select(position => Pack(position / GlobeRadius)).ToArray() : [];
        return new([Half(0), Half(rings / 2)]);

        static uint Pack(Vector3 normal) => Bits(normal.X) | Bits(normal.Y) << 10 | Bits(normal.Z) << 20;
        static uint Bits(float value) => (uint)(int)MathF.Round(value * 511) & 1023;

        RenderMeshInstance Half(int first)
        {
            var indices = new List<uint>();
            for (var ring = first; ring < first + rings / 2; ring++)
            for (var segment = 0; segment < segments; segment++)
            {
                var a = (uint)(ring * (segments + 1) + segment);
                var c = a + segments + 1;
                // The poles hold one triangle for each segment. Both faces, so the test does not depend on the winding.
                if (ring > 0) indices.AddRange([a, a + 1, c + 1, c + 1, a + 1, a]);
                if (ring < rings - 1) indices.AddRange([a, c + 1, c, c, c + 1, a]);
            }
            return new(RenderMesh.CreateWithTerrainNormals(positions, [.. indices], colors, normals), Vector3.Zero);
        }
    }

    private static RenderFrame SessionGlobeFrame(float altitude, float slope, float field = 1.05f)
    {
        var up = Vector3.Normalize(new(.2f, 1, .3f));
        var east = Vector3.Normalize(Vector3.Cross(up, Vector3.UnitZ));
        var eye = up * (GlobeRadius + altitude);
        var forward = Vector3.Normalize(east + slope * up);
        var sun = Vector3.Normalize(new(.4f, .8f, .5f));
        // The view matrix gets the vertical, as in an orbital flight camera. The sky needs the perpendicular up vector.
        var skyUp = Vector3.Normalize(up - forward * Vector3.Dot(forward, up));
        var scene = new RenderScene(Matrix4x4.Identity, Vector4.One, Matrix4x4.CreateLookTo(eye, forward, up), field, 1, 10_000);
        return new(1, Vector4.UnitW, scene)
        {
            Sky = new RenderSky(eye, forward, skyUp, field, GlobeRadius, GlobeRadius + 112, 40, 14, new(.0012f, .0026f, .005f),
                new(.002f), new(.0014f, .003f, .006f), new(.0024f), sun, 16, .009f, 7)
            {
                Optical = new(1, RenderOpticalQuality.FullResolution128) { VolumeSky = true, VolumeForeground = true },
                CloudLighting = new(sun, new(16), new(.265f), .95f, 40, 4),
            },
        };
    }
}
