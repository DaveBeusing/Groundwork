using System.Globalization;
using System.Numerics;
using System.Text.RegularExpressions;
using Groundwork.Rendering.Celestial;

namespace Groundwork.Rendering.Tests.Celestial;

/// <summary>Angular fixtures for the shipped BrightStarsJ2000V1 shader catalogue against its pinned selection
/// and independent J2000 reference positions (SIMBAD, ICRS epoch J2000).</summary>
[TestClass]
public sealed partial class CookedCelestialCatalogueTests
{
    private const double ToleranceDegrees = 0.1;

    // Name, RA hours, Dec degrees, independent of the HYG selection.
    private static readonly (string Name, double Ra, double Dec)[] Reference =
    [
        ("Dubhe", 11.0621303, 61.7510333), ("Merak", 11.0306881, 56.3824250),
        ("Betelgeuse", 5.9195292, 7.4070639), ("Rigel", 5.2422978, -8.2016389),
        ("Sirius", 6.7524769, -16.7161167), ("Polaris", 2.5303028, 89.2641111),
        ("Vega", 18.6156489, 38.7836889), ("Altair", 19.8463889, 8.8683222),
    ];

    private static readonly (string A, string B)[] Pairs =
        [("Dubhe", "Merak"), ("Betelgeuse", "Rigel"), ("Vega", "Altair"), ("Sirius", "Betelgeuse"), ("Polaris", "Dubhe")];

    [TestMethod]
    public void ShaderRowsMatchPinnedSelection()
    {
        var rows = SelectedRows();
        var cooked = CookedStars();
        Assert.HasCount(925, rows);
        Assert.HasCount(rows.Count, cooked);
        Assert.IsLessThanOrEqualTo(CelestialCatalogue.MaximumStars, cooked.Count);
        var stars = new CelestialStar[rows.Count];
        for (var i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            Assert.IsTrue(CelestialStar.TryCreate(row.Id, row.Ra, row.Dec, row.Magnitude, row.Colour ?? 0.65, out stars[i]),
                $"Selected row {row.Id} was rejected.");
            Assert.IsLessThanOrEqualTo(0.000002f, Vector3.Distance(stars[i].Direction, cooked[i].Direction), $"Row {row.Id} direction.");
            Assert.AreEqual(1, cooked[i].Flux / stars[i].RelativeFlux, 0.00001f, $"Row {row.Id} relative flux.");
        }
        Assert.IsTrue(CelestialCatalogue.TryCreate(stars, out _), "The selection must also pass the bounded runtime catalogue.");
    }

    [TestMethod]
    public void ReferencePairsKeepAngularSeparationAcrossObserverFrames()
    {
        var cooked = CookedByName();
        // Planet axis tilt, latitude/longitude changes and a full orbit-style turn. Rebase and surface/orbit translation
        // never enter the celestial transform, so rotation alone covers those transitions.
        Quaternion[] frames =
        [
            Quaternion.Identity,
            Quaternion.CreateFromAxisAngle(Vector3.UnitX, 23.44f * MathF.PI / 180),
            Quaternion.CreateFromYawPitchRoll(1.1f, -0.9f, 0.3f),
            Quaternion.CreateFromYawPitchRoll(-2.8f, 1.4f, -1.2f),
            Quaternion.CreateFromAxisAngle(Vector3.Normalize(new(1, 2, 3)), MathF.PI),
        ];
        foreach (var (a, b) in Pairs)
        {
            var expected = Separation(Direction(a), Direction(b));
            foreach (var frame in frames)
            {
                Assert.IsTrue(CelestialCoordinates.TryToPlanet(cooked[a], frame, out var planetA));
                Assert.IsTrue(CelestialCoordinates.TryToPlanet(cooked[b], frame, out var planetB));
                var actual = Separation(planetA, planetB);
                Assert.AreEqual(expected, actual, ToleranceDegrees, $"{a}–{b} in frame {frame}.");
            }
        }
    }

    [TestMethod]
    public void NamedStarsSitAtReferencePositionsWithCatalogueBrightnessOrder()
    {
        var cooked = CookedByName();
        foreach (var (name, _, _) in Reference)
            Assert.IsLessThanOrEqualTo(ToleranceDegrees, Separation(Direction(name), cooked[name]), name);
        var flux = CookedStars().Zip(SelectedRows()).ToDictionary(p => p.Second.Name ?? p.Second.Id.ToString(CultureInfo.InvariantCulture), p => p.First.Flux);
        // Sirius > Vega > Rigel > Betelgeuse > Altair > Dubhe > Polaris > Merak in V magnitude.
        string[] order = ["Sirius", "Vega", "Rigel", "Betelgeuse", "Altair", "Dubhe", "Polaris", "Merak"];
        for (var i = 1; i < order.Length; i++)
            Assert.IsGreaterThan(flux[order[i]], flux[order[i - 1]], $"{order[i - 1]} must outshine {order[i]}.");
    }

    private static Vector3 Direction(string name)
    {
        var (_, ra, dec) = Reference.Single(r => r.Name == name);
        Assert.IsTrue(CelestialCoordinates.TryDirection(ra, dec, out var direction));
        return direction;
    }

    private static double Separation(Vector3 a, Vector3 b) =>
        Math.Atan2(Vector3.Cross(a, b).Length(), Vector3.Dot(a, b)) * (180 / Math.PI);

    private static Dictionary<string, Vector3> CookedByName()
    {
        var rows = SelectedRows();
        var cooked = CookedStars();
        var result = new Dictionary<string, Vector3>(StringComparer.Ordinal);
        for (var i = 0; i < rows.Count; i++)
            if (rows[i].Name is { } name && Reference.Any(r => r.Name == name))
                result.Add(name, cooked[i].Direction);
        Assert.HasCount(Reference.Length, result);
        return result;
    }

    private static List<(uint Id, string? Name, double Ra, double Dec, double Magnitude, double? Colour)> SelectedRows()
    {
        var lines = File.ReadAllLines(Fixture("hyg-v41-bright.csv"));
        Assert.AreEqual("id,proper,ra,dec,mag,ci", lines[0]);
        return lines.Skip(1).Where(l => l.Length > 0).Select(line =>
        {
            var f = line.Split(',');
            Assert.HasCount(6, f, line);
            return (uint.Parse(f[0], CultureInfo.InvariantCulture), f[1].Length == 0 ? null : f[1],
                double.Parse(f[2], CultureInfo.InvariantCulture), double.Parse(f[3], CultureInfo.InvariantCulture),
                double.Parse(f[4], CultureInfo.InvariantCulture),
                f[5].Length == 0 ? (double?)null : double.Parse(f[5], CultureInfo.InvariantCulture));
        }).ToList();
    }

    private static List<(Vector3 Direction, float Flux)> CookedStars()
    {
        var text = File.ReadAllText(Fixture("CelestialCatalogue.generated.hlsli"));
        var start = text.IndexOf("static const float4 CelestialStars[", StringComparison.Ordinal);
        Assert.IsGreaterThanOrEqualTo(0, start);
        var end = text.IndexOf("};", start, StringComparison.Ordinal);
        var declared = int.Parse(DeclaredCount().Match(text, start).Groups[1].Value, CultureInfo.InvariantCulture);
        var stars = Float4().Matches(text[start..end]).Select(m => (
            new Vector3(Parse(m, 1), Parse(m, 2), Parse(m, 3)), Parse(m, 4))).ToList();
        Assert.HasCount(declared, stars, "Truncated cooked catalogue.");
        return stars;

        static float Parse(Match m, int group) => float.Parse(m.Groups[group].Value, CultureInfo.InvariantCulture);
    }

    private static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "Celestial", "Fixtures", name);

    [GeneratedRegex(@"CelestialStars\[(\d+)\]")]
    private static partial Regex DeclaredCount();

    [GeneratedRegex(@"float4\(([-0-9.eE+]+), ([-0-9.eE+]+), ([-0-9.eE+]+), ([-0-9.eE+]+)\)")]
    private static partial Regex Float4();
}
