using System.Numerics;
using Groundwork.Core;
using Groundwork.Rendering.Passes;

namespace Groundwork.Rendering.D3D12.Tests;

/// <summary>The image steps on the CPU reference. SceneOutputImageTests compares the GPU with it.</summary>
[TestClass]
public sealed class SceneOutputImageEffectsTests
{
    private static readonly RenderAutoExposure Full = new(1000) { Strength = 1, MinimumStops = -8, MaximumStops = 8 };

    [TestMethod]
    public void EveryPartIsOffAndInvalidValuesAreRejected()
    {
        Assert.IsNull(new RenderFrame().Image);
        Assert.IsTrue(new RenderImage().IsEmpty);
        Assert.IsTrue(new RenderImage { AutoExposure = new(0), Glow = RenderImage.MaximumGlow, Dither = true }.IsValid);
        foreach (var glow in new[] { -0.01f, 0.51f, float.NaN })
            Assert.IsFalse(new RenderFrame(1, Vector4.UnitW) { Image = new() { Glow = glow } }.IsValid);
        foreach (var exposure in new[]
        {
            new RenderAutoExposure(double.NaN), new(double.PositiveInfinity), new(0) { MinimumStops = 2, MaximumStops = 1 },
            new(0) { MinimumStops = float.NaN }, new(0) { MaximumStops = 17 }, new(0) { BiasStops = float.NaN },
            new(0) { Strength = 1.1f }, new(0) { BrightSeconds = -1 }, new(0) { DarkSeconds = float.NaN },
        })
            Assert.IsFalse(new RenderFrame(1, Vector4.UnitW) { Image = new() { AutoExposure = exposure } }.IsValid, exposure.ToString());
    }

    [TestMethod]
    public void AConstantImageReachesTheSameExposureFromAboveAndBelow()
    {
        foreach (var gray in new[] { 0.0007f, 0.02f, 0.18f, 0.5f, 3f })
        {
            var image = Constant(64, 48, new(gray));
            var constants = Constants(image, Full);
            var measured = ImageEffects.Measure(ImageEffects.Histogram(image, constants));
            Assert.AreEqual(MathF.Log2(gray), measured, 0.03f);
            float above = 8, below = -8;
            for (var frame = 0; frame < 1200; frame++)
            {
                var (high, low) = (ImageEffects.Adapt(above, measured, constants), ImageEffects.Adapt(below, measured, constants));
                Assert.IsTrue(high <= above && low >= below, "The exposure must not swing.");
                (above, below) = (high, low);
            }
            Assert.AreEqual(above, below, 1e-3f);
            Assert.AreEqual(0.18f, gray * MathF.Pow(2, above), 0.005f);
        }
    }

    [TestMethod]
    public void TheWayToTheNewExposureDependsOnTimeAndNotOnFrames()
    {
        var image = Constant(8, 8, new(0.18f));
        foreach (var start in new[] { 4f, -4f })
        {
            var seconds = start > 0 ? Full.BrightSeconds : Full.DarkSeconds;
            foreach (var frames in new[] { 1, 10, 200 })
            {
                var constants = Constants(image, Full, (double)seconds / frames);
                var stops = start;
                for (var frame = 0; frame < frames; frame++) stops = ImageEffects.Adapt(stops, -2.4739312f, constants);
                Assert.AreEqual(start / MathF.E, stops, 1e-3f, $"{start} {frames}");
            }
        }
        Assert.IsLessThan(Full.DarkSeconds, Full.BrightSeconds);
        // A pause holds, and a cut or the first frame takes the whole way, also during a pause.
        foreach (var elapsed in new[] { 0d, -5 })
            Assert.AreEqual(4f, ImageEffects.Adapt(4, -2.4739312f, Constants(image, Full, elapsed)));
        foreach (var last in new RenderAutoExposure?[] { null, Full with { Cuts = 1 } })
            Assert.AreEqual(0f, ImageEffects.Adapt(4, -2.4739312f, ImageExposureConstants.Create(8, 8, 1, Full, last)), 1e-6f);
    }

    [TestMethod]
    public void AReplacedFrameLosesNeitherItsCutNorItsTime()
    {
        var drawn = Full;
        // The renderer draws only the second frame. The first one carries the cut, or half of the time.
        foreach (var (cuts, seconds) in new[] { (1u, 1000.01), (1u, 1000.11) })
        {
            var admission = new RendererFrameAdmission();
            admission.MarkInitialized();
            admission.MarkRunning();
            Assert.IsTrue(admission.TrySetSurface(RenderSurfaceState.Drawable, 160, 96));
            Assert.AreEqual(RenderSubmissionResult.Accepted, admission.TrySubmit(Frame(1, Full with { Cuts = cuts, Seconds = seconds - .05 })));
            Assert.AreEqual(RenderSubmissionResult.Replaced, admission.TrySubmit(Frame(2, Full with { Cuts = cuts, Seconds = seconds })));
            Assert.IsTrue(admission.TryTakeLatest(out var frame));
            var settings = frame.Image!.Value.AutoExposure!.Value;
            var constants = ImageExposureConstants.Create(8, 8, 1, settings, drawn);
            Assert.AreEqual(drawn.Cuts == cuts ? 1 - MathF.Exp(-.1f / Full.BrightSeconds) : 1, constants.BrightShare, 1e-5f);
            drawn = settings;
            // Drawn again after a resize, the same frame changes nothing.
            Assert.AreEqual(0f, ImageExposureConstants.Create(8, 8, 1, settings, drawn).BrightShare);
        }

        static RenderFrame Frame(ulong sequence, RenderAutoExposure exposure) =>
            new(sequence, Vector4.UnitW) { Image = new() { AutoExposure = exposure } };
    }

    [TestMethod]
    public void LimitsBiasAndStrengthShapeTheExposure()
    {
        float Target(RenderAutoExposure settings, float measured, float exposure = 1) => ImageEffects.Adapt(0, measured,
            ImageExposureConstants.Create(8, 8, exposure, settings, last: null));
        const float middle = -2.4739312f;
        Assert.AreEqual(3f, Target(new(0), -14));
        Assert.AreEqual(-2f, Target(new(0), 12));
        Assert.AreEqual(1.2f, Target(new(0), middle - 2), 1e-5f);
        Assert.AreEqual(1.7f, Target(new(0) { BiasStops = 0.5f }, middle - 2), 1e-5f);
        Assert.AreEqual(0f, Target(new(0) { Strength = 0 }, middle - 2));
        // Stops count from the fixed exposure: an image that suits it stays as it is.
        Assert.AreEqual(0f, Target(new(0), middle - 2, exposure: 4), 1e-5f);
    }

    [TestMethod]
    public void TheSunAndDarkBordersHardlyMoveTheExposure()
    {
        const int width = 320, height = 180;
        var image = Constant(width, height, new(0.1f));
        var constants = Constants(image, Full);
        var plain = ImageEffects.Measure(ImageEffects.Histogram(image, constants));
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        {
            if (new Vector2(x - 160, y - 60).Length() < 12) image.Pixels[y * width + x] = new(60000);
            if (y >= 170) image.Pixels[y * width + x] = Vector3.Zero;
        }
        Assert.AreEqual(plain, ImageEffects.Measure(ImageEffects.Histogram(image, constants)), 0.05f);

        // The middle counts more than the border: the same bright area moves the exposure further there.
        Assert.IsGreaterThan(Band(0, 45) + 0.5f, Band(67, 112));

        float Band(int from, int to)
        {
            var bright = Constant(width, height, new(0.1f));
            Array.Fill(bright.Pixels, new(1), from * width, (to - from) * width);
            return ImageEffects.Measure(ImageEffects.Histogram(bright, constants));
        }
    }

    [TestMethod]
    [DataRow(1, 1)]
    [DataRow(3, 1)]
    [DataRow(163, 97)]
    [DataRow(7680, 4320)]
    public void SamplesStayInsideTheImageAndTheCounterHolds(int width, int height)
    {
        var constants = ImageExposureConstants.Create(width, height, 1, new(0), last: null);
        Assert.IsLessThanOrEqualTo((uint)ImageExposureConstants.MaximumSamples, constants.SamplesX * constants.SamplesY);
        Assert.IsTrue(constants is { SamplesX: > 0, SamplesY: > 0 });
        Assert.IsTrue(width == 1 || (constants.SamplesX - 1) * constants.Step + 1 < width);
        var (glowWidth, glowHeight, levels) = ImageEffects.GlowExtent(width, height);
        Assert.IsTrue(levels is >= 1 and <= ImageEffects.MaximumGlowLevels && Math.Max(glowWidth, glowHeight) >> (levels - 1) > 0);
        Assert.IsTrue(GpuPassPlan.TryCreate(Shape(width, height), out _));
    }

    [TestMethod]
    public void GlowKeepsAnEvenImageAndTheWholeLight()
    {
        foreach (var (width, height) in new[] { (160, 96), (37, 21), (1, 1), (5, 1) })
        {
            var even = ImageEffects.Glow(Constant(width, height, new(2, 0.5f, 0.1f)), 1);
            foreach (var color in even.Pixels)
                Assert.IsLessThan(1e-4f, (color - new Vector3(2, 0.5f, 0.1f)).Length());
        }
        // Without the weights for bright boxes the steps only move light. The light lies far from the border here.
        const int size = 512;
        var image = Constant(size, size, Vector3.Zero);
        for (var y = 250; y < 262; y++) Array.Fill(image.Pixels, new(4), y * size + 250, 12);
        var spread = ImageEffects.Glow(image, 0);
        float before = image.Pixels.Sum(color => color.X), after = 4 * spread.Pixels.Sum(color => color.X);
        Assert.AreEqual(before, after, before * 0.01f);
        Assert.IsGreaterThan(0f, spread.Pixels[128 * spread.Width + 128 + 40].X, "Light must reach far.");
    }

    [TestMethod]
    public void ASingleBrightPixelDoesNotFlashWhileItMoves()
    {
        float darkest = float.MaxValue, brightest = 0, unweighted = 0;
        for (var step = 0; step < 32; step++)
        {
            var image = Constant(256, 128, new(0.1f));
            image.Pixels[64 * 256 + 100 + step] = new(5000);
            darkest = Math.Min(darkest, Peak(image, 1));
            brightest = Math.Max(brightest, Peak(image, 1));
            unweighted = Math.Max(unweighted, Peak(image, 0));
        }
        Assert.IsGreaterThan(50f, unweighted);
        Assert.IsLessThan(1f, brightest);
        Assert.IsLessThan(0.2f, brightest - darkest);

        static float Peak(ImageEffects.Image image, float exposure) => ImageEffects.Glow(image, exposure).Pixels.Max(color => color.X);
    }

    [TestMethod]
    public void ThePlanMeasuresBeforeTheGlowAndBothBeforeTheOutput()
    {
        Assert.IsTrue(GpuPassPlan.TryCreate(Shape(163, 97), out var plan));
        var ids = plan!.Passes.Select(pass => pass.Id).ToArray();
        var output = Array.IndexOf(ids, GpuPassPlan.SceneOutput);
        Assert.AreEqual(GpuPassPlan.ImageExposure, ids[output - 2]);
        Assert.AreEqual(GpuPassPlan.ImageGlow, ids[output - 1]);
        Assert.HasCount(3, plan.Passes[output].Inputs);
        foreach (var (exposure, glow) in new[] { (true, false), (false, true), (false, false) })
        {
            Assert.IsTrue(GpuPassPlan.TryCreate(Shape(163, 97) with { ImageExposure = exposure, ImageGlow = glow }, out var part));
            Assert.AreEqual(exposure, part!.Passes.Any(pass => pass.Id == GpuPassPlan.ImageExposure));
            Assert.AreEqual(glow, part.Passes.Any(pass => pass.Id == GpuPassPlan.ImageGlow));
        }
        Assert.IsFalse(GpuPassPlan.TryCreate(Shape(163, 97) with { SceneColor = false, ImageGlow = false }, out _));
        Assert.IsFalse(GpuPassPlan.TryCreate(Shape(163, 97) with { SceneColor = false, ImageExposure = false }, out _));
    }

    private static GpuPassShape Shape(int width, int height) => new(width, height, 4096, Scene: true, Sky: true, Props: false, FollowOn: false,
        ShadowPassKind.Disabled, ShadowPassKind.Disabled, Readback: false, Present: true, SceneColor: true, ImageExposure: true, ImageGlow: true);

    private static ImageExposureConstants Constants(in ImageEffects.Image image, RenderAutoExposure settings, double elapsed = 1d / 60) =>
        ImageExposureConstants.Create(image.Width, image.Height, 1, settings, settings with { Seconds = settings.Seconds - elapsed });

    private static ImageEffects.Image Constant(int width, int height, Vector3 color) =>
        new(width, height, Enumerable.Repeat(color, width * height).ToArray());
}
