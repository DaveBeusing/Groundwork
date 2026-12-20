using System.Numerics;
using Groundwork.Rendering.Celestial;

namespace Groundwork.Rendering.D3D12.Tests;

public sealed partial class PresentationSmokeTests
{
    [TestMethod]
    public void WarpVolumeAuroraTwilightApertureOraclePreservesOpaquePixels()
    {
        // Reuse the established opaque-aperture proxy. This adds twilight binding
        // coverage, not a second cave geometry system or actual-world qualification.
        const int width = 321, height = 181;
        using var gpu = new GpuDevice(true, enableDebugLayer: true, enableDred: true,
            twilightPreview: false, skyLookupPrototype: false, skySolarTable: false,
            fuseTerrainSky: false, skyAtlasPrefilter: false, flatFusedSky: false,
            skyFallbackAtlas: false, parallelSkyChart: false, skyLookupResourceReuse: false,
            region: CelestialAperture());
        AssertPlanetAdapter(gpu.Adapter, true);
        Assert.IsTrue(gpu.DebugLayerEnabled);
        var forward = Vector3.Normalize(new Vector3(-.05487556f, -.483835f, .873437f));
        var up = Vector3.Normalize(Vector3.UnitY - forward * Vector3.Dot(Vector3.UnitY, forward));
        var sky = SkyFixture() with
        {
            EyeMeters = forward * 8192, Forward = forward, Up = up, SunRadiance = 0,
        };
        var fullNight = new RenderCelestialSky(Quaternion.Identity, 1, 1);
        var band = CelestialTwilight.Astronomical;
        Assert.IsTrue(band.TryApply(fullNight, 0, out var zero));
        Assert.IsTrue(band.TryApply(fullNight,
            MathF.Sin((band.VisibleBelowRadians + band.FullBelowRadians) * .5f), out var middle));
        Assert.IsTrue(band.TryApply(fullNight, -1, out var night));
        Assert.AreEqual(fullNight with { StarRadiance = 0, BackgroundRadiance = 0 }, zero);
        Assert.IsTrue(middle.StarRadiance is > 0 and < 1);
        Assert.AreEqual(middle.StarRadiance, middle.BackgroundRadiance);
        Assert.AreEqual(fullNight, night);
        var scene = new RenderScene(Matrix4x4.Identity, Vector4.One, Matrix4x4.Identity,
            sky.VerticalFieldOfView, .1f, 20);
        ulong sequence = 0;
        // Scene, camera, sun and exposure stay fixed. Only the celestial gains vary.
        var opaque = Read(null);
        var dark = Read(sky with { Celestial = zero });
        var dusk = Read(sky with { Celestial = middle });
        var bright = Read(sky with { Celestial = night });
        var compared = new[] { dark, dusk, bright };
        int covered = 0, opening = 0, duskVisible = 0, nightVisible = 0;
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        {
            var depth = opaque.DepthAt(x, y);
            foreach (var frame in compared)
            {
                Assert.AreEqual(depth, frame.DepthAt(x, y));
                if (depth < 1)
                    Assert.IsTrue(opaque.ColorAt(x, y).SequenceEqual(frame.ColorAt(x, y)),
                        "Celestial gain changed an opaque aperture pixel.");
            }
            if (depth < 1) { covered++; continue; }
            opening++;
            var a = dark.ColorAt(x, y);
            var b = dusk.ColorAt(x, y);
            var c = bright.ColorAt(x, y);
            var zeroLuma = a[0] + a[1] + a[2];
            var middleLuma = b[0] + b[1] + b[2];
            var nightLuma = c[0] + c[1] + c[2];
            Assert.IsTrue(zeroLuma <= middleLuma && middleLuma <= nightLuma,
                "Increasing celestial gain must not darken the fixed clear opening.");
            if (middleLuma > zeroLuma) duskVisible++;
            if (nightLuma > zeroLuma) nightVisible++;
        }
        Assert.IsGreaterThan(0, covered);
        Assert.IsGreaterThan(0, opening);
        Assert.IsGreaterThan(0, duskVisible);
        Assert.IsGreaterThan(0, nightVisible);
        SaveVolumeSeamEvidence(dark, dusk, "celestial-twilight-mid");
        SaveVolumeSeamEvidence(dark, bright, "celestial-twilight-night");
        Assert.IsNull(gpu.CaptureDred());
        gpu.Dispose();
        AssertCleanDiagnostics(new(gpu.Adapter, gpu.DebugLayerEnabled, gpu.DredEnabled,
            gpu.FinalDebugSummary, null), true);

        OffscreenFrame Read(RenderSky? profile) => GpuDevice.RenderOffscreen(gpu, width, height,
            new RenderFrame(++sequence, Vector4.Zero, scene) { Sky = profile });
    }
}