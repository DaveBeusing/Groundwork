using System.Numerics;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using Groundwork.Rendering.Celestial;

namespace Groundwork.Rendering.D3D12.Tests;

public sealed partial class PresentationSmokeTests
{
    [TestMethod]
    public void CelestialSkyRejectsInvalidProfilesBeforeAdmission()
    {
        var admission = new RendererFrameAdmission();
        admission.MarkInitialized();
        admission.MarkRunning();
        Assert.IsTrue(admission.TrySetSurface(RenderSurfaceState.Drawable, 160, 96));
        var basis = new RenderCelestialSky(Quaternion.Identity, 1, 1);
        var sky = SkyFixture() with { Celestial = basis };
        Assert.AreEqual(RenderSubmissionResult.Accepted, admission.TrySubmit(new RenderFrame(1, Vector4.Zero) { Sky = sky }));
        Assert.IsTrue((basis with { Catalogue = RenderCelestialCatalogue.BrightStarsJ2000V2 }).IsValid);
        Assert.IsTrue((basis with { Catalogue = RenderCelestialCatalogue.BrightStarsJ2000V3 }).IsValid);
        foreach (var invalid in new[]
        {
            basis with { CelestialToPlanet = default },
            basis with { CelestialToPlanet = new(float.NaN, 0, 0, 1) },
            basis with { CelestialToPlanet = new(0, float.PositiveInfinity, 0, 1) },
            basis with { CelestialToPlanet = new(0, 0, 0, 2) },
            basis with { StarRadiance = float.NaN },
            basis with { StarRadiance = float.PositiveInfinity },
            basis with { StarRadiance = -1 },
            basis with { StarRadiance = 16.01f },
            basis with { BackgroundRadiance = float.NaN },
            basis with { BackgroundRadiance = float.NegativeInfinity },
            basis with { BackgroundRadiance = -1 },
            basis with { BackgroundRadiance = 4.01f },
            basis with { Catalogue = (RenderCelestialCatalogue)0 },
            basis with { Catalogue = (RenderCelestialCatalogue)4 },
            basis with { Catalogue = (RenderCelestialCatalogue)255 },
        })
        {
            Assert.AreEqual(RenderSubmissionResult.InvalidFrame,
                admission.TrySubmit(new RenderFrame(2, Vector4.Zero) { Sky = sky with { Celestial = invalid } }));
            Assert.AreEqual(1UL, admission.Read().LastAcceptedSequence);
        }
        Assert.AreEqual(RenderSubmissionResult.Replaced, admission.TrySubmit(new RenderFrame(2, Vector4.Zero)
        { Sky = sky with { Celestial = basis with { StarRadiance = 0, BackgroundRadiance = 0 } } }));
    }

    [TestMethod]
    public void CelestialSkyConstantsFitStandaloneRootsAndFusedStorage()
    {
        var constants = typeof(GpuDevice).GetNestedType("SkyConstants", BindingFlags.NonPublic)!;
        var count = (uint)typeof(GpuDevice).GetField("SkyConstantCount", BindingFlags.Static | BindingFlags.NonPublic)!.GetRawConstantValue()!;
        var stride = (int)typeof(GpuDevice).GetField("FusedSkyConstantStride", BindingFlags.Static | BindingFlags.NonPublic)!.GetRawConstantValue()!;
        Assert.AreEqual(240, Marshal.SizeOf(constants));
        Assert.AreEqual(count * 4, (uint)Marshal.SizeOf(constants));
        Assert.IsLessThanOrEqualTo(64u, count + 2, "The lookup/atlas root adds two one-DWORD descriptor tables.");
        Assert.IsLessThanOrEqualTo(stride, Marshal.SizeOf(constants) + sizeof(uint),
            "The fused vertex threshold follows the complete mirrored sky constants.");
    }

    [TestMethod]
    public void WarpCelestialSkyPreservesDepthRotationAndLegacyFallback() =>
        VerifyCelestialSky(true, RenderCelestialCatalogue.BrightStarsJ2000V1);

    [TestMethod]
    public void WarpCelestialSkyV2PreservesDepthRotationAndLegacyFallback() =>
        VerifyCelestialSky(true, RenderCelestialCatalogue.BrightStarsJ2000V2);

    [TestMethod]
    [TestCategory("WindowsDesktopSmoke")]
    public void NvidiaCelestialSkyPreservesDepthRotationAndLegacyFallback() =>
        VerifyCelestialSky(false, RenderCelestialCatalogue.BrightStarsJ2000V1);

    [TestMethod]
    [TestCategory("WindowsDesktopSmoke")]
    public void NvidiaCelestialSkyV2PreservesDepthRotationAndLegacyFallback() =>
        VerifyCelestialSky(false, RenderCelestialCatalogue.BrightStarsJ2000V2);

    private static void VerifyCelestialSky(bool warp, RenderCelestialCatalogue catalogue)
    {
        var highResolution = !warp && Environment.GetEnvironmentVariable("GROUNDWORK_CELESTIAL_1080P") == "1";
        var width = highResolution ? 1920 : 321;
        var height = highResolution ? 1080 : 181;
        foreach (var preview in new[] { false, true })
        {
            var ledger = new ResourceDiagnostics();
            var capture = CelestialEvidenceDirectory(warp, preview, catalogue);
            var captures = new List<object>();
            var timings = new List<object>();
            var frameSequences = new Dictionary<OffscreenFrame, ulong>();
            using var gpu = new GpuDevice(warp, enableDebugLayer: true, enableDred: true,
                twilightPreview: preview, skyLookupPrototype: false, skySolarTable: preview,
                fuseTerrainSky: preview, skyAtlasPrefilter: preview, flatFusedSky: false,
                skyFallbackAtlas: false, parallelSkyChart: false, skyLookupResourceReuse: false,
                resourceDiagnostics: ledger, region: CelestialAperture());
            AssertPlanetAdapter(gpu.Adapter, warp);
            Assert.IsTrue(gpu.DebugLayerEnabled);
            gpu.EnableSkyTimingForTests();
            ulong sequence = 0;
            var forward = Vector3.Normalize(new Vector3(-.05487556f, -.483835f, .873437f));
            var up = Vector3.Normalize(Vector3.UnitY - forward * Vector3.Dot(Vector3.UnitY, forward));
            var basis = SkyFixture() with
            {
                EyeMeters = forward * 8192, Forward = forward, Up = up, SunRadiance = 0,
                Celestial = new(Quaternion.Identity, 1, 1, catalogue),
            };
            var legacyBefore = Read(basis with { Celestial = null });
            Assert.IsTrue(ledger.TryRead(out var before));
            var dark = Read(basis with { Celestial = new(Quaternion.Identity, 0, 0, catalogue) });
            var stars = Read(basis with { Celestial = new(Quaternion.Identity, 1, 0, catalogue) });
            var background = Read(basis with { Celestial = new(Quaternion.Identity, 0, 1, catalogue) });
            var combined = Read(basis);
            Assert.IsTrue(ledger.TryRead(out var after));
            foreach (var owner in Enum.GetValues<D3D12ResourceOwner>())
            {
                var a = before.GetBalance(owner);
                var b = after.GetBalance(owner);
                Assert.AreEqual(a.LiveBytes + a.RetainedBytes, b.LiveBytes + b.RetainedBytes, owner.ToString());
                Assert.AreEqual(a.Live + a.Retained, b.Live + b.Retained, owner.ToString());
            }
            var rotated = Read(basis with { Celestial = new(Quaternion.CreateFromAxisAngle(Vector3.UnitY, .7f), 1, 1, catalogue) });
            var legacyAfter = Read(basis with { Celestial = null });
            var starPixels = 0;
            var backgroundPixels = 0;
            var rotationPixels = 0;
            for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                var zero = dark.ColorAt(x, y);
                Assert.IsTrue(zero[0] == 0 && zero[1] == 0 && zero[2] == 0);
                Assert.IsTrue(legacyBefore.ColorAt(x, y).SequenceEqual(legacyAfter.ColorAt(x, y)),
                    "Returning to the legacy profile must restore its exact output.");
                if (stars.ColorAt(x, y)[0] > 0) starPixels++;
                if (background.ColorAt(x, y)[0] > 0) backgroundPixels++;
                if (!combined.ColorAt(x, y).SequenceEqual(rotated.ColorAt(x, y))) rotationPixels++;
                Assert.AreEqual(1f, combined.DepthAt(x, y));
            }
            Assert.IsGreaterThan(0, starPixels);
            Assert.IsGreaterThan(0, backgroundPixels);
            Assert.IsGreaterThan(0, rotationPixels);
            Capture("galactic-centre", combined, basis);
            Capture("galactic-rotated", rotated, basis with
            { Celestial = new(Quaternion.CreateFromAxisAngle(Vector3.UnitY, .7f), 1, 1, catalogue) });

            foreach (var landmark in new[]
            {
                (Name: "sirius", Ra: 6.752481, Dec: -16.716116),
                (Name: "betelgeuse", Ra: 5.919529, Dec: 7.407063),
                (Name: "rigel", Ra: 5.242298, Dec: -8.20164),
            })
            {
                Assert.IsTrue(CelestialCoordinates.TryDirection(landmark.Ra, landmark.Dec, out var direction));
                foreach (var rotation in new[] { Quaternion.Identity, Quaternion.CreateFromAxisAngle(Vector3.UnitY, .7f) })
                {
                    var planetDirection = Vector3.Transform(direction, rotation);
                    var starSky = PointAt(basis with { Celestial = new(rotation, 1, 0, catalogue) }, planetDirection);
                    var landmarkImage = Read(starSky);
                    var maximum = -1;
                    var peak = Vector2.Zero;
                    for (var y = height / 2 - 3; y <= height / 2 + 3; y++)
                    for (var x = width / 2 - 3; x <= width / 2 + 3; x++)
                    {
                        var c = landmarkImage.ColorAt(x, y);
                        var sum = c[0] + c[1] + c[2];
                        if (sum > maximum) { maximum = sum; peak = new(x, y); }
                    }
                    Assert.IsGreaterThan(6, maximum, "The declared catalogue landmark must remain visible.");
                    Assert.IsLessThanOrEqualTo(1.5f, Vector2.Distance(new(width / 2, height / 2), peak),
                        "The exact J2000 direction must project to the centre, also after rotation.");
                    Capture(landmark.Name + (rotation == Quaternion.Identity ? "" : "-rotated"), landmarkImage, starSky);
                }
            }
            Assert.IsTrue(CelestialCoordinates.TryDirection(5.6, 0, out var orion));
            var orionSky = PointAt(basis with { Celestial = new(Quaternion.Identity, 1, 0, catalogue) }, orion);
            var orionImage = Read(orionSky);
            Assert.IsTrue(CelestialCoordinates.TryDirection(5.919529, 7.407063, out var betelgeuse));
            Assert.IsTrue(CelestialCoordinates.TryDirection(5.418851, 6.349702, out var bellatrix));
            var betelgeuseProjection = ProjectCelestialLandmark(betelgeuse, orionSky, width, height);
            var bellatrixProjection = ProjectCelestialLandmark(bellatrix, orionSky, width, height);
            Assert.IsLessThan(width / 2f, betelgeuseProjection.X,
                "North-up Orion must place eastern Betelgeuse to the left of the RA5.6h centre.");
            Assert.IsGreaterThan(width / 2f, bellatrixProjection.X,
                "North-up Orion must place western Bellatrix to the right of the RA5.6h centre.");
            Assert.IsLessThan(height / 2f, betelgeuseProjection.Y);
            Assert.IsLessThan(height / 2f, bellatrixProjection.Y);
            var betelgeusePeak = LandmarkPeak(orionImage, betelgeuseProjection);
            var bellatrixPeak = LandmarkPeak(orionImage, bellatrixProjection);
            Assert.IsLessThan(bellatrixPeak.X, betelgeusePeak.X,
                "Actual native pixels must preserve the signed constellation order.");
            Capture("orion", orionImage, orionSky);

            var sunlit = SkyFixture() with
            {
                EyeMeters = new(0, 4097, 0), Forward = Vector3.UnitY, Up = Vector3.UnitZ,
                Celestial = new(Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI / 2), 1, 1, catalogue),
            };
            var daylight = Read(sunlit);
            var midnightSky = sunlit with { SunDirection = -Vector3.UnitY };
            var midnight = Read(midnightSky);
            Assert.IsGreaterThan(MeanLuminance(midnight), MeanLuminance(daylight),
                "Independent celestial brightness must preserve a darker night sky.");
            Capture("daylight", daylight, sunlit);
            Capture("midnight", midnight, midnightSky);

            var scene = new RenderScene(Matrix4x4.Identity, Vector4.One, Matrix4x4.Identity,
                basis.VerticalFieldOfView, .1f, 20);
            var cave = ReadFrame(new RenderFrame(0, Vector4.Zero, scene) { Sky = basis });
            var opaque = ReadFrame(new RenderFrame(0, Vector4.Zero, scene));
            var covered = 0;
            var opening = 0;
            for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                var isOpaque = opaque.DepthAt(x, y) < 1;
                var expected = isOpaque ? opaque.ColorAt(x, y) : combined.ColorAt(x, y);
                Assert.IsTrue(cave.ColorAt(x, y).SequenceEqual(expected), "Opaque aperture must exactly mask celestial light.");
                Assert.AreEqual(opaque.DepthAt(x, y), cave.DepthAt(x, y));
                if (isOpaque) covered++; else opening++;
            }
            Assert.IsGreaterThan(0, covered);
            Assert.IsGreaterThan(0, opening);
            Capture("cave-aperture", cave, basis);

            var blocked = Read(basis with { EyeMeters = new(0, 4096, 0), Forward = -Vector3.UnitY, Up = Vector3.UnitZ });
            for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                var color = blocked.ColorAt(x, y);
                Assert.IsTrue(color[0] == 0 && color[1] == 0 && color[2] == 0,
                    "The planet must block all celestial emission.");
            }
            // Use the exact legacy atlas optical profile and a high sun too;
            // only the explicit celestial profile must exclude both optimizations.
            Read(SkyFixture() with
            {
                EyeMeters = new(0, 4097, 0), AtmosphereRadiusMeters = 4208,
                RayleighHeightMeters = 40, AerosolHeightMeters = 14,
                Celestial = new(Quaternion.Identity, 1, 1, catalogue),
            });
            Assert.AreEqual(0UL, gpu.SkySolarTableDrawsForTests,
                "Catalogue coverage must never enter legacy procedural-star classifiers.");
            Assert.AreEqual(0UL, gpu.SkyPrefilterDispatchesForTests);
            Assert.AreEqual(0UL, gpu.SkyFusedTerrainDrawsForTests);
            Assert.IsFalse(gpu.SkySunlitSelectedForTests);
            Assert.IsNull(gpu.CaptureDred());
            if (capture is not null)
            {
                using var report = new FileStream(Path.Combine(capture, "captures.json"), FileMode.CreateNew);
                JsonSerializer.Serialize(report, new
                {
                    Width = width, Height = height, Preview = preview, Warp = warp,
                    Adapter = gpu.Adapter, Runtime = Environment.Version.ToString(),
                    Scope = "Native sky-only optical preview; fixed opaque aperture, no WYU gameplay or common opaque HDR claim",
                    RootConstantDwords = 60, NewTrackedNativeResourceBytes = 0,
                    Catalogue = catalogue.ToString(),
                    starPixels, backgroundPixels, rotationPixels, OpaquePixels = covered, OpeningPixels = opening,
                    Captures = captures, Timings = timings,
                    TimingScope = "Diagnostic native GPU and host wait/readback at the recorded extent; no performance qualification",
                }, SkyDepthCaptureOptions);
            }
            gpu.Dispose();
            AssertCleanDiagnostics(new(gpu.Adapter, gpu.DebugLayerEnabled, gpu.DredEnabled, gpu.FinalDebugSummary, null), true);

            void Capture(string name, OffscreenFrame image, RenderSky parameters)
            {
                if (capture is null) return;
                var file = Path.Combine(capture, name + ".bmp");
                Assert.IsFalse(File.Exists(file));
                WriteSkyDepthBitmap(file, width, height, image);
                captures.Add(new
                {
                    SourceSequence = frameSequences[image],
                    File = name + ".bmp", Sha256 = SkyDepthFileHash(file), MeanLinearUnormLuminance = MeanLuminance(image),
                    Eye = new[] { parameters.EyeMeters.X, parameters.EyeMeters.Y, parameters.EyeMeters.Z },
                    Forward = new[] { parameters.Forward.X, parameters.Forward.Y, parameters.Forward.Z },
                    Up = new[] { parameters.Up.X, parameters.Up.Y, parameters.Up.Z }, parameters.VerticalFieldOfView,
                    Sun = new[] { parameters.SunDirection.X, parameters.SunDirection.Y, parameters.SunDirection.Z }, parameters.SunRadiance,
                    Rotation = parameters.Celestial is { } p ? new[] { p.CelestialToPlanet.X, p.CelestialToPlanet.Y, p.CelestialToPlanet.Z, p.CelestialToPlanet.W } : null,
                    parameters.Celestial?.StarRadiance, parameters.Celestial?.BackgroundRadiance,
                });
            }

            Vector2 LandmarkPeak(OffscreenFrame image, Vector2 expected)
            {
                var maximum = -1;
                var peak = Vector2.Zero;
                for (var y = (int)MathF.Round(expected.Y) - 3; y <= (int)MathF.Round(expected.Y) + 3; y++)
                for (var x = (int)MathF.Round(expected.X) - 3; x <= (int)MathF.Round(expected.X) + 3; x++)
                {
                    var colour = image.ColorAt(x, y);
                    var intensity = colour[0] + colour[1] + colour[2];
                    if (intensity > maximum) { maximum = intensity; peak = new(x, y); }
                }
                Assert.IsGreaterThan(2, maximum, "Expected Orion source must be visible at its signed projection.");
                Assert.IsLessThanOrEqualTo(2f, Vector2.Distance(expected, peak),
                    "Measured native source must agree with the north-up J2000 projection.");
                return peak;
            }

            double MeanLuminance(OffscreenFrame image)
            {
                double sum = 0;
                for (var y = 0; y < height; y++)
                for (var x = 0; x < width; x++)
                {
                    var c = image.ColorAt(x, y);
                    sum += .2126 * c[0] + .7152 * c[1] + .0722 * c[2];
                }
                return sum / (width * height * 255);
            }

            OffscreenFrame Read(RenderSky sky) => ReadFrame(new RenderFrame(0, Vector4.Zero) { Sky = sky });

            OffscreenFrame ReadFrame(RenderFrame requested)
            {
                var assigned = requested with { Sequence = ++sequence };
                var started = Stopwatch.GetTimestamp();
                var image = GpuDevice.RenderOffscreen(gpu, width, height, assigned);
                var hostMicroseconds = Stopwatch.GetElapsedTime(started).TotalMicroseconds;
                var timing = gpu.ReadSkyTimingForTests(sequence);
                Assert.IsTrue(double.IsFinite(timing.FrameMicroseconds) && double.IsFinite(timing.SkyMicroseconds));
                timings.Add(new
                {
                    Sequence = sequence, timing.HasSky, timing.FrameMicroseconds, timing.SkyMicroseconds,
                    timing.FrameStart, timing.FrameEnd, timing.SkyStart, timing.SkyEnd, timing.Frequency,
                    HostWaitAndReadbackMicroseconds = hostMicroseconds,
                });
                frameSequences.Add(image, sequence);
                return image;
            }
        }
    }

    [TestMethod]
    public void CelestialSkyOrionProjectionPreservesNorthUpHandedness()
    {
        Assert.IsTrue(CelestialCoordinates.TryDirection(5.6, 0, out var forward));
        var sky = PointAt(SkyFixture(), forward);
        Assert.IsTrue(CelestialCoordinates.TryDirection(5.919529, 7.407063, out var betelgeuse));
        Assert.IsTrue(CelestialCoordinates.TryDirection(5.418851, 6.349702, out var bellatrix));
        var left = ProjectCelestialLandmark(betelgeuse, sky, 321, 181);
        var right = ProjectCelestialLandmark(bellatrix, sky, 321, 181);
        Assert.IsLessThan(160f, left.X);
        Assert.IsGreaterThan(160f, right.X);
        Assert.IsLessThan(90f, left.Y);
        Assert.IsLessThan(90f, right.Y);
    }

    [TestMethod]
    [DataRow(RenderCelestialCatalogue.BrightStarsJ2000V1)]
    [DataRow(RenderCelestialCatalogue.BrightStarsJ2000V2)]
    [DataRow(RenderCelestialCatalogue.BrightStarsJ2000V3)]
    public void WarpCelestialSkySceneColorKeepsPointSourcesSharp(RenderCelestialCatalogue catalogue)
    {
        const int width = 321, height = 181;
        Assert.IsTrue(CelestialCoordinates.TryDirection(5.6, 0, out var orion));
        var sky = PointAt(SkyFixture() with { SunRadiance = 0, Celestial = new(Quaternion.Identity, 4, 0, catalogue) }, orion);
        var images = new OffscreenFrame[2];
        foreach (var smooth in new[] { false, true })
        {
            using var gpu = SceneOutputDevice(new(1, smooth), twilight: true);
            images[smooth ? 1 : 0] = GpuDevice.RenderOffscreen(gpu, width, height, new(1, Vector4.Zero) { Sky = sky });
            CloseFilteringDevice(gpu);
        }
        var bright = 0;
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        {
            var sharp = images[0].ColorAt(x, y);
            Assert.AreEqual(255, images[1].ColorAt(x, y)[3], "The point source mark must not reach the display.");
            if (sharp[1] < 40)
                continue;
            bright++;
            Assert.IsTrue(sharp.SequenceEqual(images[1].ColorAt(x, y)), $"The edge filter changed the star at {x},{y}.");
        }
        Assert.IsGreaterThan(5, bright);
    }

    private static Vector2 ProjectCelestialLandmark(Vector3 direction, RenderSky sky, int width, int height)
    {
        var right = Vector3.Normalize(Vector3.Cross(sky.Forward, sky.Up));
        var up = Vector3.Cross(right, sky.Forward);
        var scale = Vector3.Dot(direction, sky.Forward) * MathF.Tan(sky.VerticalFieldOfView * .5f);
        var x = Vector3.Dot(direction, right) / (scale * width / height);
        var y = Vector3.Dot(direction, up) / scale;
        return new((x * .5f + .5f) * width - .5f, (.5f - y * .5f) * height - .5f);
    }

    private static RenderSky PointAt(RenderSky basis, Vector3 direction) => basis with
    {
        EyeMeters = direction * 8192, Forward = direction,
        Up = Vector3.Normalize(Vector3.UnitY - direction * Vector3.Dot(Vector3.UnitY, direction)),
    };

    private static RenderMeshRegion CelestialAperture()
    {
        var positions = new List<Vector3>();
        var indices = new List<uint>();
        Quad(-3, -2, -.6f, 2);
        Quad(.6f, -2, 3, 2);
        Quad(-.6f, -2, .6f, -.4f);
        Quad(-.6f, .4f, .6f, 2);
        var mesh = RenderMesh.Create(positions.ToArray(), indices.ToArray(),
            Enumerable.Repeat(0xff000000u, positions.Count).ToArray());
        return new([new(mesh, Vector3.Zero)]);

        void Quad(float left, float bottom, float right, float top)
        {
            var first = (uint)positions.Count;
            positions.AddRange([new(left, bottom, -2), new(right, bottom, -2), new(right, top, -2), new(left, top, -2)]);
            indices.AddRange([first, first + 1, first + 2, first, first + 2, first + 3]);
        }
    }

    private static string? CelestialEvidenceDirectory(bool warp, bool preview, RenderCelestialCatalogue catalogue)
    {
        var requested = Environment.GetEnvironmentVariable("GROUNDWORK_CELESTIAL_EVIDENCE_DIRECTORY");
        if (string.IsNullOrWhiteSpace(requested)) return null;
        var root = Path.GetFullPath(requested);
        var directory = Path.Combine(root, warp ? "warp" : "nvidia", (preview ? "preview" : "legacy") +
            (catalogue == RenderCelestialCatalogue.BrightStarsJ2000V1 ? "" : "-v2"));
        if (Directory.Exists(directory) || File.Exists(directory))
            throw new InvalidOperationException("Celestial evidence requires a new output directory.");
        Directory.CreateDirectory(directory);
        return directory;
    }
}
