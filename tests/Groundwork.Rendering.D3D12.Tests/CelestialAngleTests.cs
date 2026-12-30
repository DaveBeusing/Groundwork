using System.Numerics;
using Groundwork.Rendering.Celestial;

namespace Groundwork.Rendering.D3D12.Tests;

public sealed partial class PresentationSmokeTests
{
    private const double StarAngleToleranceDegrees = .1;

    // HYG J2000 positions in hours and degrees, independent of the generated shader rows.
    private static readonly (string Name, (double Hours, double Degrees) A, (double Hours, double Degrees) B)[] StarPairs =
    [
        ("Dubhe-Merak", (11.0621303, 61.7510333), (11.0306881, 56.3824250)),
        ("Betelgeuse-Rigel", (5.9195292, 7.4070639), (5.2422978, -8.2016389)),
    ];

    [TestMethod]
    [DataRow(RenderCelestialCatalogue.BrightStarsJ2000V1)]
    [DataRow(RenderCelestialCatalogue.BrightStarsJ2000V2)]
    [DataRow(RenderCelestialCatalogue.BrightStarsJ2000V3)]
    public void WarpCelestialSkyKeepsKnownStarAnglesAcrossLatitudeAltitudeAndRebase(RenderCelestialCatalogue catalogue)
    {
        const int size = 401;
        using var gpu = SceneOutputDevice(new(1, false), twilight: true);
        ulong sequence = 0;
        foreach (var pair in StarPairs)
        {
            Assert.IsTrue(CelestialCoordinates.TryDirection(pair.A.Hours, pair.A.Degrees, out var a));
            Assert.IsTrue(CelestialCoordinates.TryDirection(pair.B.Hours, pair.B.Degrees, out var b));
            var expected = AngleDegrees(a, b);
            var forward = Vector3.Normalize(a + b);
            var north = Vector3.Normalize(Vector3.UnitY - forward * forward.Y);
            foreach (var latitude in new[] { -35f, 0, 35 })
            foreach (var altitude in new[] { 1f, 600, 8192 })
            foreach (var rebase in new[] { Quaternion.Identity, Quaternion.CreateFromYawPitchRoll(1.7f, -.8f, .4f) })
            {
                // The observer walks along the meridian. The fixed stars keep their direction.
                var (sine, cosine) = MathF.SinCos(latitude * MathF.PI / 180);
                var radial = cosine * forward + sine * north;
                var sky = SkyFixture() with
                {
                    EyeMeters = Vector3.Transform(radial * (4096 + altitude), rebase),
                    Forward = Vector3.Normalize(Vector3.Transform(forward, rebase)),
                    Up = Vector3.Normalize(Vector3.Transform(north, rebase)),
                    VerticalFieldOfView = (float)(expected * 1.3 * Math.PI / 180), SunRadiance = 0,
                    Celestial = new(rebase, 4, 0, catalogue),
                };
                var image = GpuDevice.RenderOffscreen(gpu, size, size, new(++sequence, Vector4.Zero) { Sky = sky });
                var seenA = SeenStar(image, sky, Vector3.Transform(a, rebase));
                var seenB = SeenStar(image, sky, Vector3.Transform(b, rebase));
                var measured = AngleDegrees(seenA, seenB);
                var label = $"{pair.Name} {catalogue} latitude={latitude} altitude={altitude} rebased={rebase != Quaternion.Identity}";
                Console.WriteLine($"STAR ANGLE {label}: expected={expected:0.0000}; measured={measured:0.0000}");
                Assert.AreEqual(expected, measured, StarAngleToleranceDegrees, label);
                Assert.IsLessThan(StarAngleToleranceDegrees, AngleDegrees(seenA, Vector3.Transform(a, rebase)), label);
                Assert.IsLessThan(StarAngleToleranceDegrees, AngleDegrees(seenB, Vector3.Transform(b, rebase)), label);
            }
        }
        CloseFilteringDevice(gpu);
    }

    // The brightness centre around the brightest pixel near the expected place, as a direction.
    private static Vector3 SeenStar(OffscreenFrame image, RenderSky sky, Vector3 direction)
    {
        var expected = ProjectCelestialLandmark(direction, sky, image.Width, image.Height);
        var peak = (X: 0, Y: 0, Light: 0);
        for (var y = (int)expected.Y - 5; y <= (int)expected.Y + 6; y++)
        for (var x = (int)expected.X - 5; x <= (int)expected.X + 6; x++)
            if (Light(x, y) > peak.Light) peak = (x, y, Light(x, y));
        Assert.IsGreaterThan(12, peak.Light, "The known star must be visible.");
        var centre = Vector2.Zero;
        float total = 0;
        for (var y = peak.Y - 2; y <= peak.Y + 2; y++)
        for (var x = peak.X - 2; x <= peak.X + 2; x++)
        {
            centre += Light(x, y) * new Vector2(x, y);
            total += Light(x, y);
        }
        centre /= total;
        var right = Vector3.Normalize(Vector3.Cross(sky.Forward, sky.Up));
        var up = Vector3.Cross(right, sky.Forward);
        var scale = MathF.Tan(sky.VerticalFieldOfView * .5f);
        return Vector3.Normalize(sky.Forward +
            right * (((centre.X + .5f) / image.Width * 2 - 1) * scale * image.Width / image.Height) +
            up * ((1 - (centre.Y + .5f) / image.Height * 2) * scale));

        int Light(int x, int y)
        {
            var color = image.ColorAt(x, y);
            return color[0] + color[1] + color[2];
        }
    }

    // The cross product keeps small angles accurate, where the cosine loses single precision.
    private static double AngleDegrees(Vector3 a, Vector3 b) =>
        Math.Atan2(Vector3.Cross(a, b).Length(), Vector3.Dot(a, b)) * 180 / Math.PI;
}
