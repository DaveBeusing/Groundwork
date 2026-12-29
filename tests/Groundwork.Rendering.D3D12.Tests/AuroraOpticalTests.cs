using System.Numerics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace Groundwork.Rendering.D3D12.Tests;

public sealed partial class PresentationSmokeTests
{
    [TestMethod]
    public void OpticalConstantLayoutFitsOneAlignedRingSlice()
    {
        var constants = typeof(GpuDevice).GetNestedType("OpticalConstants", BindingFlags.NonPublic)!;
        Assert.AreEqual(256, Marshal.SizeOf(constants));
        var basis = AuroraOpticalSky();
        Assert.IsTrue(new RenderFrame(1, Vector4.Zero) { Sky = basis }.IsValid);
        foreach (var profile in new[] { new RenderOpticalProfile(float.NaN), new(-1), new(17),
            new(1, (RenderOpticalQuality)0), new(1, (RenderOpticalQuality)255) })
            Assert.IsFalse(new RenderFrame(1, Vector4.Zero) { Sky = basis with { Optical = profile } }.IsValid);
        Assert.IsFalse(new RenderFrame(1, Vector4.Zero) { Sky = basis with { Optical = null } }.IsValid);
        foreach (var quality in new[] { RenderOpticalQuality.ReducedClouds, RenderOpticalQuality.TemporalCloudLayers })
        {
            var volume = new RenderOpticalProfile(1, quality);
            Assert.IsFalse(volume.IsValid);
            Assert.IsFalse((volume with { ReferenceBody = true }).IsValid);
            Assert.IsTrue((volume with { VolumeSky = true }).IsValid);
            Assert.IsTrue((volume with { VolumeSky = true, VolumeForeground = true }).IsValid);
            Assert.IsTrue((volume with { VolumeSky = true, VolumeForeground = true, ClearDepthIsSky = true }).IsValid);
            Assert.IsFalse((volume with { VolumeSky = true, ClearDepthIsSky = true }).IsValid);
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void WarpAuroraComposesBeforeOpaqueOrbitTerrainAndPreservesPause(bool preview) => VerifyAuroraOptical(true, preview);

    [TestMethod]
    [TestCategory("WindowsDesktopSmoke")]
    [DataRow(false)]
    [DataRow(true)]
    public void NvidiaAuroraComposesBeforeOpaqueOrbitTerrainAndPreservesPause(bool preview) => VerifyAuroraOptical(false, preview);

    private static void VerifyAuroraOptical(bool warp, bool preview)
    {
        var highResolution = !warp && preview && Environment.GetEnvironmentVariable("GROUNDWORK_AURORA_1080P") == "1";
        var width = highResolution ? 1920 : 321;
        var height = highResolution ? 1080 : 181;
        var basis = AuroraOpticalSky();
        var forward = basis.Forward;
        var up = basis.Up;
        var ledger = new ResourceDiagnostics();
        var captures = new List<object>();
        var timings = new List<object>();
        var hooks = new GpuRetirementTestHooks(
            AfterSkyTimingRetired: (sequence, fence, frameUs, passUs, present) =>
                timings.Add(new { Sequence = sequence, Fence = fence, FrameMicroseconds = frameUs,
                    OpticalOrLegacySkyMicroseconds = passUs, HasPass = present }),
            AfterSkyRecordMeasured: (sequence, fence, recordUs, bytes, draws) =>
                timings.Add(new { Sequence = sequence, Fence = fence, RecordMicroseconds = recordUs,
                    RecordAllocatedBytes = bytes, Draws = draws }));
        var root = Environment.GetEnvironmentVariable("GROUNDWORK_AURORA_EVIDENCE_DIRECTORY");
        var directory = string.IsNullOrEmpty(root) ? null : Path.Combine(root, (warp ? "warp" : "nvidia") + (preview ? "-preview" : "-legacy"));
        if (directory is not null) Directory.CreateDirectory(directory);
        using var gpu = new GpuDevice(warp, enableDebugLayer: true, enableDred: true,
            twilightPreview: preview, opticalPreview: true, skySolarTable: false, fuseTerrainSky: false,
            resourceDiagnostics: ledger, retirementHooks: hooks, region: AuroraOpaquePlane(forward, up));
        AssertPlanetAdapter(gpu.Adapter, warp);
        Assert.IsTrue(gpu.DebugLayerEnabled);
        gpu.EnableSkyTimingForTests();
        ulong sequence = 0;
        var scene = new RenderScene(Matrix4x4.Identity, Vector4.One,
            Matrix4x4.CreateLookAt(Vector3.Zero, forward, up), basis.VerticalFieldOfView, .1f, 20000);
        scene = scene with { PropOrigin = new(basis.EyeMeters.X, basis.EyeMeters.Y, basis.EyeMeters.Z),
            PropEye = new(basis.EyeMeters.X, basis.EyeMeters.Y, basis.EyeMeters.Z) };
        var legacy = Read(basis with { Aurora = null, Optical = null }, scene, "legacy");
        var opticalEmpty = Read(basis with { Aurora = basis.Aurora!.Value with { Activity = 0 } }, scene, "optical-no-emission");
        var foreground = Read(basis, scene, "orbital-foreground");
        Assert.IsGreaterThan(100, Changed(opticalEmpty, foreground));
        Assert.IsLessThan(1f, foreground.DepthAt(width / 2, height / 2));
        Assert.AreEqual(D3D12OpticalStatus.Ready, gpu.OpticalStatusForTests);
        Assert.IsTrue(ledger.TryRead(out var submitted));
        Assert.AreEqual(sequence, submitted.FrameSequence);
        Assert.AreEqual(D3D12OpticalStatus.Ready, submitted.OpticalStatus);
        Read(basis with { Optical = new(1, RenderOpticalQuality.FullResolution64) { ReferenceBody = true } }, scene, "quality-64");
        var paused = Read(basis, scene, "paused");
        Assert.AreEqual(0, Changed(foreground, paused));
        var animated = Read(basis with { Aurora = basis.Aurora!.Value with { SimulationTimeSeconds = 3 } }, scene, "animated-3s");
        Assert.IsGreaterThan(100, Changed(foreground, animated));
        var zero = Read(basis with { Aurora = basis.Aurora!.Value with { Activity = 0 } }, scene, "activity-zero");
        Assert.AreEqual(0, Changed(opticalEmpty, zero));
        var wall = Read(basis, scene with { World = Matrix4x4.CreateTranslation(forward * -292) }, "near-wall-blocks");
        Assert.AreEqual(0, Changed(opticalEmpty, wall), "A nearer opaque wall must block all auroral emission behind it.");
        var attenuated = Read(basis with { RayleighExtinction = new(.005f, .01f, .02f) }, scene, "rgb-extinction");
        Assert.IsLessThan(Mean(foreground), Mean(attenuated));
        // Observe the finite curtain from just equatorward of its seeded oval, looking across it.
        var seedPhase = Groundwork.Rendering.Optics.AuroraField.SeedPhase(7);
        var latitude = (float)(.79 + .025 * Math.Sin(seedPhase) + .02 * Math.Sin(2 * seedPhase));
        var observerLatitude = latitude - .035f;
        var observer = new Vector3(MathF.Sqrt(1 - observerLatitude * observerLatitude), observerLatitude, 0);
        var tangent = Vector3.Normalize(Vector3.UnitY - observer * observerLatitude);
        var surfaceForward = Vector3.Normalize(tangent + observer * .4f);
        var surfaceUp = Vector3.Normalize(observer - surfaceForward * Vector3.Dot(observer, surfaceForward));
        var surface = basis with { EyeMeters = observer * 4104, Forward = surfaceForward, Up = surfaceUp,
            Celestial = new(Quaternion.Identity, 1, .2f) };
        Read(surface, null, "surface-stars");
        for (var animationFrame = 0; animationFrame < 16; animationFrame++)
            Read(surface with { Aurora = basis.Aurora.Value with { SimulationTimeSeconds = animationFrame * .25 } },
                null, $"sequence-{animationFrame:D2}");
        var rebasedBy = new Vector3(1200, -40, 70);
        var rebased = Read(basis, scene with { World = Matrix4x4.CreateTranslation(rebasedBy),
            View = Matrix4x4.CreateLookAt(rebasedBy, rebasedBy + forward, up),
            PropOrigin = new(basis.EyeMeters.X - rebasedBy.X, basis.EyeMeters.Y - rebasedBy.Y, basis.EyeMeters.Z - rebasedBy.Z) }, "rebased");
        Assert.IsLessThanOrEqualTo(.01, Math.Abs(Mean(foreground) - Mean(rebased)));
        Read(basis, scene, "resized", 161, 91);
        var restored = Read(basis, scene, "restored-extent");
        Assert.AreEqual(0, Changed(foreground, restored));
        var restoredLegacy = Read(basis with { Aurora = null, Optical = null }, scene, "legacy-restored");
        Assert.AreEqual(0, Changed(legacy, restoredLegacy));
        Assert.IsNull(gpu.CaptureDred());
        if (directory is not null)
            File.WriteAllText(Path.Combine(directory, "captures.json"), JsonSerializer.Serialize(new
            {
                Width = width, Height = height, Warp = warp, Adapter = gpu.Adapter,
                Runtime = Environment.Version.ToString(), Captures = captures, Timings = timings,
                TimingScope = "Diagnostic retired GPU query / native record only; neither paired p95/p99 nor Present/display qualification",
                Scope = "Finite common HDR/depth optical correctness; no timing, installed or production qualification",
            }, SkyDepthCaptureOptions));
        gpu.Dispose();
        AssertCleanDiagnostics(new(gpu.Adapter, gpu.DebugLayerEnabled, gpu.DredEnabled, gpu.FinalDebugSummary, null), true);
        Assert.IsTrue(ledger.TryRead(out var released));
        Assert.AreEqual(0, released.GetBalance(D3D12ResourceOwner.Optical).Live);
        Assert.AreEqual(0, released.GetBalance(D3D12ResourceOwner.Optical).Retained);

        OffscreenFrame Read(RenderSky sky, RenderScene? content, string name, int w = 0, int h = 0)
        {
            if (w == 0) w = width;
            if (h == 0) h = height;
            var image = GpuDevice.RenderOffscreen(gpu, w, h, new RenderFrame(++sequence, Vector4.UnitW, content) { Sky = sky });
            if (directory is not null)
            {
                var path = Path.Combine(directory, name + ".bmp");
                WriteSkyDepthBitmap(path, w, h, image);
                captures.Add(new { File = name + ".bmp", Sha256 = SkyDepthFileHash(path), Sequence = sequence,
                    Width = w, Height = h, Eye = sky.EyeMeters.ToString(), sky.Aurora, sky.Optical });
            }
            return image;
        }
        int Changed(OffscreenFrame a, OffscreenFrame b)
        {
            var count = 0;
            for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
                if (!a.ColorAt(x, y).SequenceEqual(b.ColorAt(x, y))) count++;
            return count;
        }
        double Mean(OffscreenFrame image)
        {
            double sum = 0;
            for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                var colour = image.ColorAt(x, y);
                sum += colour[0] + colour[1] + colour[2];
            }
            return sum / (width * height * 3 * 255);
        }
    }

    private static RenderSky AuroraOpticalSky()
    {
        var pole = Vector3.Normalize(new Vector3(.613f, .79f, 0));
        var forward = -pole;
        var up = Vector3.Normalize(Vector3.UnitY - pole * Vector3.Dot(Vector3.UnitY, pole));
        return new(pole * 4396, forward, up, 1, 4096, 4440, 64, 32,
            Vector3.Zero, Vector3.Zero, Vector3.Zero, Vector3.Zero, Vector3.UnitX, 0, .01f, 7)
        {
            Celestial = new(Quaternion.Identity, 0, 0),
            Aurora = new(Quaternion.Identity, 0, 7, 1, 64, 96, 4),
            Optical = new(1) { ReferenceBody = true },
        };
    }

    private static RenderMeshRegion AuroraOpaquePlane(Vector3 forward, Vector3 up)
    {
        var right = Vector3.Normalize(Vector3.Cross(forward, up));
        var centre = forward * 300;
        Vector3[] positions = [centre - right * 400 - up * 400, centre + right * 400 - up * 400,
            centre + right * 400 + up * 400, centre - right * 400 + up * 400];
        var mesh = RenderMesh.Create(positions, [0u, 1, 2, 0, 2, 3], [0xff080c10u, 0xff080c10u, 0xff080c10u, 0xff080c10u]);
        return new([new(mesh, Vector3.Zero)]);
    }
}
