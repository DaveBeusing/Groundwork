using System.Numerics;

namespace Groundwork.Rendering.D3D12.Tests;

public sealed partial class PresentationSmokeTests
{
    private static void AssertQuantizedGrazingSupport(float component, double expected)
    {
        Assert.AreEqual(expected, Math.Round((double)MathF.BitDecrement(component) * 256));
        Assert.AreEqual(expected, Math.Round((double)MathF.BitIncrement(component) * 256));
    }

    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    public async Task WarpVolumeOpticalGrazingSphereMissAddsSkyWithoutChangingOpaqueOrUnprovedPixels()
    {
        // The existing fixture eye is outside its actual mesh envelope and below
        // the optical shell. Its slightly downward central rays miss that envelope.
        await using var run = await VolumeAuroraNativeRun.Start(true);
        run.CaptureOpticalTiles = true;
        try
        {
            var camera = run.Camera();
            var baseline = await run.Draw(camera);
            var actual = await run.Draw(camera with { Sky = VolumeCloudSky() });
            Assert.AreEqual(D3D12OpticalStatus.ReadyRasterSky, actual.Snapshot.OpticalStatus);
            Assert.IsTrue(run.OpticalRays.TryGetValue(actual.Sequence, out var observation));
            // Bracket the pre-conversion binary64 inverse-eye midpoint with adjacent
            // floats. Both bounds must produce the same integer support normal.
            AssertQuantizedGrazingSupport(observation.Eye.X, 38912d);
            AssertQuantizedGrazingSupport(observation.Eye.Y, 0d);
            AssertQuantizedGrazingSupport(observation.Eye.Z, 0d);
            Assert.IsTrue(run.OpticalTileWords.TryGetValue(actual.Sequence, out var words));
            Assert.IsNotNull(words);
            int changedGrazing = 0, opaque = 0, unproved = 0;
            for (int y = 0; y < actual.Pixels.Height; y++)
            for (int x = 0; x < actual.Pixels.Width; x++)
            {
                float depth = baseline.Pixels.DepthAt(x, y);
                Assert.AreEqual(depth, actual.Pixels.DepthAt(x, y));
                double weight = VolumeSeamWeight(words, actual.Pixels.Width, actual.Pixels.Height, x, y);
                bool same = baseline.Pixels.ColorAt(x, y).SequenceEqual(actual.Pixels.ColorAt(x, y));
                if (depth != 1) opaque++;
                if (weight == 0) unproved++;
                if (depth != 1 || weight == 0)
                    Assert.IsTrue(same, $"Opaque/unproved RGBA changed at ({x},{y}).");
                var screen = new Vector2((x + .5f) * observation.ScreenScale.X + observation.ScreenBias.X,
                    (y + .5f) * observation.ScreenScale.Y + observation.ScreenBias.Y);
                var q = observation.Forward + screen.X * observation.Right + screen.Y * observation.Up;
                // A strictly negative member of this tile's support-direction
                // interval cannot pass the original positive-direction proof.
                // The checked quantized support normal has positive X only.
                double supportDirection = q.X;
                if (depth == 1 && weight > 0 && supportDirection < -.01 && !same &&
                    !baseline.Pixels.ColorAt(x, y)[..3].SequenceEqual(actual.Pixels.ColorAt(x, y)[..3]))
                    changedGrazing++;
            }
            Assert.IsGreaterThan(0, opaque);
            Assert.IsGreaterThan(0, unproved);
            Assert.IsGreaterThan(0, changedGrazing, "Newly certified downward grazing sky must change actual RGB.");
            SaveVolumeSeamEvidence(baseline.Pixels, actual.Pixels, "grazing-clouds");
            Assert.AreEqual(1, run.Executions[actual.Sequence]);
        }
        catch (Exception primary) { LogVolumeAuroraPrimaryFailure(primary); throw; }
    }
}
