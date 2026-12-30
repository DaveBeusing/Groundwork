using System.Globalization;
using System.Numerics;
using System.Text.RegularExpressions;
using Groundwork.Rendering.Celestial;

namespace Groundwork.Rendering.Tests.Celestial;

/// <summary>Checks the shipped BrightStarsJ2000V3 nebula table against independent J2000 positions.</summary>
[TestClass]
public sealed partial class CookedNebulaTests
{
    private const int CellsPerSide = 8;
    private const float Margin = 1.3f;

    // Name, RA hours, Dec degrees, long side in degrees and its position angle from north through east.
    [TestMethod]
    [DataRow("M42 Orion Nebula", 5.5881, -5.391, 1.5, 40)]
    [DataRow("Rosette Nebula", 6.5625, 4.950, 2.0, 0)]
    [DataRow("Pleiades reflection", 3.7912, 24.105, 2.0, 0)]
    [DataRow("Eta Carinae Nebula", 10.7522, -59.868, 2.8, 135)]
    [DataRow("North America Nebula", 20.9881, 44.330, 2.3, 0)]
    [DataRow("Andromeda Galaxy", 0.7123, 41.269, 3.4, 35)]
    public void KnownObjectsKeepPositionSizeAndOrientation(string name, double hours, double degrees, double size, double angle)
    {
        var nebula = Table().Single(n => n.Name == name);
        Assert.IsTrue(CelestialCoordinates.TryDirection(hours, degrees, out var expected));
        Assert.IsLessThan(0.1, Degrees(expected, nebula.Centre));
        Assert.AreEqual(size * Margin / 2, Math.Asin(1 / nebula.Major.Length()) * 180 / Math.PI, 0.01);
        Assert.IsLessThan(0.0001f, MathF.Abs(Vector3.Dot(Vector3.Normalize(nebula.Major), Vector3.Normalize(nebula.Minor))));
        // Neighbouring catalogue directions give north and east without the cooker's formulas.
        Assert.IsTrue(CelestialCoordinates.TryDirection(hours, degrees + 0.5, out var north));
        Assert.IsTrue(CelestialCoordinates.TryDirection(hours + 0.05, degrees, out var east));
        var along = (Vector3.Dot(nebula.Major, Vector3.Normalize(north - expected)), Vector3.Dot(nebula.Major, Vector3.Normalize(east - expected)));
        Assert.AreEqual(angle, Math.Atan2(along.Item2, along.Item1) * 180 / Math.PI, 1);
    }

    [TestMethod]
    public void CellMasksContainEveryPointOfEveryObject()
    {
        var table = Table();
        var cells = Cells();
        Assert.HasCount(6 * CellsPerSide * CellsPerSide, cells);
        Assert.IsLessThanOrEqualTo(32, table.Count);
        for (var i = 0; i < table.Count; i++)
        {
            var nebula = table[i];
            for (var ring = 0; ring <= 20; ring++)
            for (var step = 0; step < 128; step++)
            {
                var (sine, cosine) = MathF.SinCos(step * MathF.Tau / 128);
                var radius = ring / 20f;
                // Invert the shader's projection onto the two scaled axes.
                var offset = radius * (cosine * nebula.Major / nebula.Major.LengthSquared() + sine * nebula.Minor / nebula.Minor.LengthSquared());
                var ray = offset + MathF.Sqrt(1 - offset.LengthSquared()) * nebula.Centre;
                Assert.AreNotEqual(0u, cells[Cell(ray)] & (1u << i), $"{nebula.Name} is missing at radius {radius}, step {step}.");
            }
        }
    }

    [TestMethod]
    public void CellMasksNeverListAnObjectOfTheOppositeHemisphere()
    {
        // The shader does not test the hemisphere. A mirrored object would appear on the far side.
        var table = Table();
        var cells = Cells();
        for (var y = 0; y < 64; y++)
        for (var x = 0; x < 128; x++)
        {
            var (sine, cosine) = MathF.SinCos((y + 0.5f) / 64 * MathF.PI);
            var (s, c) = MathF.SinCos((x + 0.5f) / 128 * MathF.Tau);
            var ray = new Vector3(sine * c, cosine, sine * s);
            for (var mask = cells[Cell(ray)]; mask != 0; mask &= mask - 1)
                Assert.IsGreaterThan(0.5f, Vector3.Dot(ray, table[BitOperations.TrailingZeroCount(mask)].Centre));
        }
    }

    // The cell choice of NightNebulae.hlsli.
    private static int Cell(Vector3 ray)
    {
        var a = Vector3.Abs(ray);
        var axis = a.X >= MathF.Max(a.Y, a.Z) ? 0 : a.Y >= a.Z ? 1 : 2;
        var primary = ray[axis];
        var uv = axis == 0 ? new Vector2(ray.Y, ray.Z) : axis == 1 ? new Vector2(ray.X, ray.Z) : new Vector2(ray.X, ray.Y);
        uv = (uv / MathF.Abs(primary) * 0.5f + new Vector2(0.5f)) * CellsPerSide;
        return (axis * 2 + (primary < 0 ? 1 : 0)) * CellsPerSide * CellsPerSide +
            Math.Clamp((int)uv.Y, 0, CellsPerSide - 1) * CellsPerSide + Math.Clamp((int)uv.X, 0, CellsPerSide - 1);
    }

    private static double Degrees(Vector3 a, Vector3 b) =>
        Math.Atan2(Vector3.Cross(a, b).Length(), Vector3.Dot(a, b)) * 180 / Math.PI;

    private static string Text() => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Celestial", "Fixtures", "NightNebulae.generated.hlsli"));

    private static List<(string Name, Vector3 Centre, Vector3 Major, Vector3 Minor)> Table()
    {
        var table = Rows().Matches(Text()).Select(m =>
        {
            var major = Vector(m, 2);
            var minor = Vector(m, 5);
            // Increasing right ascension projects left, so the minor axis lies to the left of the major one.
            return (m.Groups[1].Value.TrimEnd('\r'), Vector3.Normalize(Vector3.Cross(minor, major)), major, minor);
        }).ToList();
        Assert.HasCount(26, table);
        return table;

        static Vector3 Vector(Match m, int group) => new(Parse(m, group), Parse(m, group + 1), Parse(m, group + 2));
        static float Parse(Match m, int group) => float.Parse(m.Groups[group].Value, CultureInfo.InvariantCulture);
    }

    private static uint[] Cells()
    {
        var text = Text();
        return Masks().Matches(text[text.IndexOf("NightNebulaCells[", StringComparison.Ordinal)..])
            .Select(m => uint.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)).ToArray();
    }

    [GeneratedRegex(@"// ([^\n]+)\n    float4\(([^,]+), ([^,]+), ([^,]+), [^)]+\),\r?\n    float4\(([^,]+), ([^,]+), ([^,]+), [^)]+\)")]
    private static partial Regex Rows();

    [GeneratedRegex(@"(\d+)u,")]
    private static partial Regex Masks();
}
