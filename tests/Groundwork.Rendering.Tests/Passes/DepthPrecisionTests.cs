using System.Numerics;

namespace Groundwork.Rendering.Tests.Passes;

/// <summary>Which of two surfaces wins far away, computed with the floats of the vertex shader and a 32-bit float depth.
/// A calculation on the processor, not an image.</summary>
[TestClass]
public sealed class DepthPrecisionTests
{
    private const float Near = 0.08f;
    private const float Far = 30_000;
    private static readonly Vector3 Eye = new(613.7f, 1204.3f, -458.1f);

    [TestMethod]
    public void TwoPlanesOneMeterApartAtTenKilometersNeedTheReversedRange()
    {
        var today = FrontWins(Perspective(), reversed: false, 10_000, 1);
        var turned = FrontWins(Reversed(), reversed: true, 10_000, 1);
        Console.WriteLine($"1 m apart at 10 km: {today:P1} correct today, {turned:P1} with the range reversed.");
        Assert.IsLessThan(0.5, today);
        Assert.AreEqual(1, turned);
    }

    [TestMethod]
    [DataRow(1_000f, 0.01f)]
    [DataRow(10_000f, 0.05f)]
    [DataRow(25_000f, 0.05f)]
    public void TheReversedRangeSeparatesCentimeters(float distance, float gap) =>
        Assert.AreEqual(1, FrontWins(Reversed(), reversed: true, distance, gap));

    [TestMethod]
    public void OneStepTodayIsAsLargeAsTheIssueSays()
    {
        Assert.AreEqual(0.75, StepToday(1_000), 0.08);
        Assert.AreEqual(75, StepToday(10_000), 8);
        // About a millimeter with the range reversed.
        Assert.IsLessThan(0.0015, Step(Near / 10_000f) * 10_000d * 10_000 / Near);
    }

    /// <summary>A triangle has one plane for its depth. Interpolation rounds like its nearest corner, so a single triangle from
    /// the feet to the horizon keeps fewer steps than the format has. Patches of distant ground are safe.</summary>
    [TestMethod]
    public void InterpolationKeepsTheOrderOnPatchesThatStartAtOneKilometer()
    {
        foreach (var start in new[] { 1_000f, 4_000f, 9_000f })
            Assert.AreEqual(1, GroundOrder(start), $"patch from {start} m");
        Console.WriteLine($"One triangle from 2 m to 20 km: {GroundOrder(2):P1} correct at 10 km.");
        Assert.IsLessThan(1, GroundOrder(2));
    }

    /// <summary>Share of pixels at which the nearer plane is strictly in front.</summary>
    private static double FrontWins(Matrix4x4 projection, bool reversed, float distance, float gap)
    {
        var clip = Camera(out var forward, out var right, out var up) * projection;
        int correct = 0, count = 0;
        for (var row = -20; row <= 20; row++)
            for (var column = -20; column <= 20; column++)
                for (var shift = 0; shift < 8; shift++)
                {
                    var side = right * (distance * column * 0.02f) + up * (distance * row * 0.02f);
                    var front = Depth(Eye + forward * (distance + shift * 0.37f) + side, clip);
                    var back = Depth(Eye + forward * (distance + shift * 0.37f + gap) + side, clip);
                    if (reversed ? front > back : front < back) correct++;
                    count++;
                }
        return (double)correct / count;
    }

    private static float Depth(Vector3 position, Matrix4x4 clip)
    {
        var projected = Vector4.Transform(new Vector4(position, 1), clip);
        return projected.Z / projected.W;
    }

    /// <summary>Share of samples around 10 km at which ground is in front of ground about one meter farther.</summary>
    private static double GroundOrder(float start)
    {
        const float end = 20_000;
        int correct = 0, count = 0;
        for (var sample = 0; sample < 2_000; sample++)
        {
            var distance = 9_500 + sample * 0.5;
            if (Interpolate(1) > Interpolate(1.0001f)) correct++;
            count++;

            // A larger copy of the triangle around the eye covers the same pixels from farther away.
            float Interpolate(float scale)
            {
                var near = Near / (start * scale);
                var far = Near / (end * scale);
                // The position between both corners on the screen is linear in 1 / distance.
                var weight = (float)((1 / (double)start - 1 / distance) / (1 / (double)start - 1 / (double)end));
                return near + weight * (far - near);
            }
        }
        return (double)correct / count;
    }

    private static Matrix4x4 Camera(out Vector3 forward, out Vector3 right, out Vector3 up)
    {
        forward = Vector3.Normalize(new(0.61f, -0.13f, 0.78f));
        right = Vector3.Normalize(Vector3.Cross(forward, Vector3.UnitY));
        up = Vector3.Cross(right, forward);
        return Matrix4x4.CreateLookTo(Eye, forward, up);
    }

    private static Matrix4x4 Perspective() => Matrix4x4.CreatePerspectiveFieldOfView(1.05f, 16f / 9, Near, Far);

    /// <summary>1 at the near plane, 0 at infinity.</summary>
    private static Matrix4x4 Reversed() => Perspective() with { M33 = 0, M43 = Near };

    private static double StepToday(double distance) => Step(1 - (float)(Near / distance)) * distance * distance / Near;
    private static double Step(float value) => (double)value - MathF.BitDecrement(value);
}
