using System.Globalization;
using System.Numerics;
using System.Text.Json;

namespace Groundwork.Rendering.D3D12.Tests;

public sealed partial class PresentationSmokeTests
{
    [TestMethod]
    public void WarpDirectAerosolPhasePreservesNativeAtmosphereOutput() => VerifyDirectAerosolPhase(true);

    [TestMethod]
    [TestCategory("WindowsDesktopSmoke")]
    public void NvidiaDirectAerosolPhasePreservesNativeAtmosphereOutput() => VerifyDirectAerosolPhase(false);

    private static void VerifyDirectAerosolPhase(bool warp)
    {
        using var gpu = new GpuDevice(warp, enableDebugLayer: true, enableDred: true,
            twilightPreview: true, skyLookupPrototype: false, skySolarTable: false);
        AssertPlanetAdapter(gpu.Adapter, warp);
        Assert.IsTrue(gpu.DebugLayerEnabled);
        // Odd extents put a ray exactly along Forward; the aligned sun exercises
        // the phase denominator's lower clamp, not merely nearby oblique pixels.
        const int width = 321, height = 181;
        var output = Environment.GetEnvironmentVariable("GROUNDWORK_AEROSOL_PHASE_OUTPUT");
        var directory = string.IsNullOrEmpty(output) ? null :
            Path.Combine(Path.GetFullPath(output), warp ? "warp" : "nvidia");
        if (directory is not null) Directory.CreateDirectory(directory);
        var fixtures = new List<object>();
        var contributing = new int[3];
        ulong sequence = 0;
        var index = 0;
        Vector3[] eyes = [new(0, 4097, 0), new(0, 4230, 0), new(0, 0, 8192)];
        Vector3[] suns = [-Vector3.UnitZ, Vector3.Normalize(new(.7f, .3f, -1)), Vector3.UnitZ];
        for (var altitude = 0; altitude < eyes.Length; altitude++)
        for (var direction = 0; direction < suns.Length; direction++)
        foreach (var disk in new[] { .001f, .25f })
        foreach (var maximumCoefficients in new[] { false, true })
        {
            var sky = SkyFixture() with
            {
                EyeMeters = eyes[altitude], SunDirection = suns[direction], SunAngularRadius = disk,
                VerticalFieldOfView = 1.2f, RayleighScattering = Vector3.Zero, RayleighExtinction = Vector3.Zero,
                AerosolScattering = new(maximumCoefficients ? 128f / 4096 : .002f),
                AerosolExtinction = new(maximumCoefficients ? 128f / 4096 : .0024f),
            };
            var frame = GpuDevice.RenderOffscreen(gpu, width, height,
                new RenderFrame(++sequence, Vector4.Zero) { Sky = sky });
            // Keep extinction, stars and solar disk fixed, removing only the
            // aerosol source to establish that these fixtures exercise scattering.
            var reference = GpuDevice.RenderOffscreen(gpu, width, height,
                new RenderFrame(++sequence, Vector4.Zero) { Sky = sky with { AerosolScattering = Vector3.Zero } });
            var changed = 0;
            for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                var color = frame.ColorAt(x, y);
                var unscattered = reference.ColorAt(x, y);
                Assert.AreEqual((byte)255, color[3]);
                Assert.AreEqual((byte)255, unscattered[3]);
                Assert.IsTrue(float.IsFinite(frame.DepthAt(x, y)));
                Assert.AreEqual(1f, frame.DepthAt(x, y));
                Assert.AreEqual(reference.DepthAt(x, y), frame.DepthAt(x, y));
                if (!color.SequenceEqual(unscattered)) changed++;
            }
            contributing[altitude] += changed;
            fixtures.Add(new { index, altitude, direction, maximumCoefficients, sky, scatteringPixels = changed });
            if (directory is not null)
            {
                Write(frame, index.ToString(CultureInfo.InvariantCulture));
                Write(reference, index.ToString(CultureInfo.InvariantCulture) + "-source-off");
            }
            index++;
        }
        foreach (var count in contributing)
            Assert.IsGreaterThan(0, count, "Every altitude cohort must contain visible aerosol scattering.");
        Assert.AreEqual(0UL, gpu.SkySolarTableDrawsForTests);
        Assert.AreEqual(0UL, gpu.SkyPrefilterDispatchesForTests);
        if (directory is not null)
            File.WriteAllText(Path.Combine(directory, "fixtures.json"), JsonSerializer.Serialize(new
            { width, height, gpu.Adapter, fixtures }, DirectShadowEvidenceOptions));
        Assert.IsNull(gpu.CaptureDred());
        gpu.Dispose();
        AssertCleanDiagnostics(new(gpu.Adapter, gpu.DebugLayerEnabled, gpu.DredEnabled, gpu.FinalDebugSummary, null), true);

        void Write(OffscreenFrame frame, string name)
        {
            using var stream = File.Create(Path.Combine(directory!, name + ".rgba-depth"));
            using var writer = new BinaryWriter(stream);
            for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                writer.Write(frame.ColorAt(x, y));
                writer.Write(frame.DepthAt(x, y));
            }
        }
    }
}
