using System.Numerics;
using Groundwork.Rendering.Celestial;

namespace Groundwork.Rendering.D3D12.Tests;

public sealed partial class PresentationSmokeTests
{
    [TestMethod]
    public void WarpCelestialSkyV3DrawsNebulaeAtTheirPlaces()
    {
        const int width = 321, height = 181;
        using var gpu = SceneOutputDevice(new(1, false), twilight: true);
        ulong sequence = 0;
        foreach (var rotation in new[] { Quaternion.Identity, Quaternion.CreateFromYawPitchRoll(1.7f, -.8f, .4f) })
        {
            // Both objects lie away from the bright band, so their own light decides the picture.
            foreach (var (name, hours, degrees) in new[] { ("Pleiades", 3.79, 24.12), ("Andromeda", .712, 41.27) })
            {
                var nebula = Read(hours, degrees, RenderCelestialCatalogue.BrightStarsJ2000V3);
                var centre = Vector2.Zero;
                float total = 0;
                float along = 0, across = 0;
                // Position angle 35 degrees: from north (up) towards east (left).
                var (sine, cosine) = MathF.SinCos(35 * MathF.PI / 180);
                for (var y = 0; y < height; y++)
                for (var x = 0; x < width; x++)
                {
                    var light = Light(nebula, x, y);
                    if (light < 60) continue;
                    var offset = new Vector2(x - width / 2, height / 2 - y);
                    centre += light * offset;
                    along += light * MathF.Pow(cosine * offset.Y - sine * offset.X, 2);
                    across += light * MathF.Pow(sine * offset.Y + cosine * offset.X, 2);
                    total += light;
                }
                Assert.IsGreaterThan(1000, total, name);
                Console.WriteLine($"NEBULA {name}: light={total}; centre={centre / total}; along={along / total:0.0}; across={across / total:0.0}");
                // The view is six degrees high. Uneven gas may shift the light by a quarter degree.
                Assert.IsLessThan(8f, (centre / total).Length(), name);
                if (name == "Andromeda")
                    Assert.IsGreaterThan(4 * across, along, "The galaxy must lie along its position angle.");
            }

            // Near the galactic north pole there is nothing to add.
            var empty = Read(12.8, 27, RenderCelestialCatalogue.BrightStarsJ2000V3);
            var before = Read(12.8, 27, RenderCelestialCatalogue.BrightStarsJ2000V2);
            for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
                Assert.IsTrue(before.ColorAt(x, y).SequenceEqual(empty.ColorAt(x, y)), $"Version 3 changed empty sky at {x},{y}.");

            OffscreenFrame Read(double hours, double degrees, RenderCelestialCatalogue catalogue)
            {
                Assert.IsTrue(CelestialCoordinates.TryDirection(hours, degrees, out var direction));
                var north = Vector3.Normalize(Vector3.UnitY - direction * direction.Y);
                var forward = Vector3.Normalize(Vector3.Transform(direction, rotation));
                var sky = SkyFixture() with
                {
                    EyeMeters = forward * 8192, Forward = forward, Up = Vector3.Normalize(Vector3.Transform(north, rotation)),
                    VerticalFieldOfView = 6 * MathF.PI / 180, SunRadiance = 0, Celestial = new(rotation, 0, 1, catalogue),
                };
                return GpuDevice.RenderOffscreen(gpu, width, height, new(++sequence, Vector4.Zero) { Sky = sky });
            }
        }
        CloseFilteringDevice(gpu);

        static int Light(OffscreenFrame image, int x, int y)
        {
            var color = image.ColorAt(x, y);
            return color[0] + color[1] + color[2];
        }
    }
}
