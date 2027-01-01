using System.Numerics;
using Groundwork.Rendering.Celestial;

namespace Groundwork.Rendering.Tests.Celestial;

[TestClass]
public sealed class CelestialCatalogueTests
{
    [TestMethod]
    public void ReferenceAxesSeamAndPolesAreCanonical()
    {
        Assert.IsTrue(CelestialCoordinates.TryDirection(0, 0, out var zero));
        Assert.IsTrue(CelestialCoordinates.TryDirection(6, 0, out var six));
        Assert.IsTrue(CelestialCoordinates.TryDirection(12, 0, out var twelve));
        Assert.IsTrue(CelestialCoordinates.TryDirection(18, 90, out var north));
        Assert.IsTrue(CelestialCoordinates.TryDirection(0, -90, out var south));
        Near(Vector3.UnitX, zero);
        Near(-Vector3.UnitZ, six);
        Near(-Vector3.UnitX, twelve);
        Near(Vector3.UnitY, north);
        Near(-Vector3.UnitY, south);
        Assert.IsTrue(CelestialCoordinates.TryDirection(23.999999, 0, out var seam));
        Near(zero, seam);
    }

    [TestMethod]
    public void InvalidCoordinatesAndRotationsFailClosed()
    {
        foreach (var ra in new[] { double.NaN, double.PositiveInfinity, -0.001, 24 })
            Assert.IsFalse(CelestialCoordinates.TryDirection(ra, 0, out _));
        foreach (var dec in new[] { double.NaN, double.NegativeInfinity, -90.001, 90.001 })
            Assert.IsFalse(CelestialCoordinates.TryDirection(0, dec, out _));
        Assert.IsFalse(CelestialCoordinates.TryToPlanet(Vector3.Zero, Quaternion.Identity, out _));
        Assert.IsFalse(CelestialCoordinates.TryToPlanet(Vector3.UnitX, default, out _));
        Assert.IsFalse(CelestialCoordinates.TryToPlanet(Vector3.UnitX, new(float.NaN, 0, 0, 1), out _));
        Assert.IsFalse(CelestialCoordinates.TryToGalactic(new(float.PositiveInfinity, 0, 0), out _));
    }

    [TestMethod]
    [DataRow(.99991f)]
    [DataRow(1.00009f)]
    public void AcceptedRotationRoundoffKeepsDirectionsUsableForTheNextTransform(float squaredLength)
    {
        var component = MathF.Sqrt(squaredLength / 2);
        var rotation = new Quaternion(0, 0, component, component);
        Assert.IsLessThanOrEqualTo(.0001f, MathF.Abs(rotation.LengthSquared() - 1));
        foreach (var direction in new[] { Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ })
        {
            Assert.IsTrue(CelestialCoordinates.TryToPlanet(direction, rotation, out var planet));
            Assert.IsTrue(CelestialCoordinates.TryToGalactic(planet, out var galactic));
            Assert.AreEqual(1f, planet.LengthSquared(), .000001f);
            Assert.AreEqual(1f, galactic.LengthSquared(), .000001f);
        }
    }

    [TestMethod]
    [DataRow(.99991f)]
    [DataRow(1.00009f)]
    public void AcceptedDirectionRoundoffProducesAUnitDirection(float squaredLength)
    {
        var direction = Vector3.UnitX * MathF.Sqrt(squaredLength);
        Assert.IsTrue(CelestialCoordinates.TryToPlanet(direction, Quaternion.Identity, out var planet));
        Near(Vector3.UnitX, planet);
        Assert.IsTrue(CelestialCoordinates.TryToGalactic(planet, out _));
    }

    [TestMethod]
    public void OrientationPreservesAngularPatternsAndHasNoTranslation()
    {
        Assert.IsTrue(CelestialCoordinates.TryDirection(5.242298, -8.20164, out var rigel));
        Assert.IsTrue(CelestialCoordinates.TryDirection(5.919529, 7.407063, out var betelgeuse));
        var separation = MathF.Acos(Vector3.Dot(rigel, betelgeuse)) * 180 / MathF.PI;
        Assert.IsTrue(separation is > 18.59f and < 18.63f);
        var orientation = Quaternion.CreateFromYawPitchRoll(1.7f, -0.8f, 0.4f);
        Assert.IsTrue(CelestialCoordinates.TryToPlanet(rigel, orientation, out var pRigel));
        Assert.IsTrue(CelestialCoordinates.TryToPlanet(betelgeuse, orientation, out var pBetelgeuse));
        Assert.AreEqual(Vector3.Dot(rigel, betelgeuse), Vector3.Dot(pRigel, pBetelgeuse), 0.000001f);
        Near(rigel, Vector3.Transform(pRigel, Quaternion.Conjugate(orientation)));
    }

    [TestMethod]
    public void OrionHasCorrectSignedNorthUpChirality()
    {
        Assert.IsTrue(CelestialCoordinates.TryDirection(5.65, 0, out var forward));
        Assert.IsTrue(CelestialCoordinates.TryDirection(5.919529, 7.407063, out var betelgeuse));
        Assert.IsTrue(CelestialCoordinates.TryDirection(5.418851, 6.349703, out var bellatrix));
        var right = Vector3.Normalize(Vector3.Cross(forward, Vector3.UnitY));
        var betelgeuseX = Vector3.Dot(betelgeuse, right) / Vector3.Dot(betelgeuse, forward);
        var bellatrixX = Vector3.Dot(bellatrix, right) / Vector3.Dot(bellatrix, forward);
        Assert.IsLessThan(bellatrixX, betelgeuseX, "Higher-RA Betelgeuse must appear left of Bellatrix.");
        Assert.IsLessThan(0, betelgeuseX);
        Assert.IsGreaterThan(0, bellatrixX);
    }

    [TestMethod]
    public void GalacticCentreAndNorthPoleMapToDeclaredAxes()
    {
        Assert.IsTrue(CelestialCoordinates.TryDirection(266.4051 / 15, -28.936175, out var centre));
        Assert.IsTrue(CelestialCoordinates.TryToGalactic(centre, out var galacticCentre));
        Near(Vector3.UnitX, galacticCentre, 0.00001f);
        Assert.IsTrue(CelestialCoordinates.TryDirection(192.85948 / 15, 27.12825, out var north));
        Assert.IsTrue(CelestialCoordinates.TryToGalactic(north, out var galacticNorth));
        Near(Vector3.UnitZ, galacticNorth, 0.00001f);
    }

    [TestMethod]
    public void MagnitudesPreserveFluxRatiosAndColourLuminance()
    {
        Assert.IsTrue(CelestialStar.TryCreate(1, 0, 0, 0, -0.3, out var blue));
        Assert.IsTrue(CelestialStar.TryCreate(2, 0, 0, 5, 1.8, out var red));
        Assert.AreEqual(100, blue.RelativeFlux / red.RelativeFlux, 0.0001f);
        Assert.IsGreaterThan(blue.LinearColour.X, blue.LinearColour.Z);
        Assert.IsGreaterThan(red.LinearColour.Z, red.LinearColour.X);
        foreach (var star in new[] { blue, red })
            Assert.AreEqual(1, Vector3.Dot(star.LinearColour, new(0.2126f, 0.7152f, 0.0722f)), 0.000001f);
    }

    [TestMethod]
    public void CatalogueCopiesSourceAndRejectsDuplicateInvalidAndOverCapData()
    {
        Assert.IsTrue(CelestialStar.TryCreate(1, 0, 0, 0, 0, out var star));
        CelestialStar[] source = [star];
        Assert.IsTrue(CelestialCatalogue.TryCreate(source, out var catalogue));
        source[0] = default;
        Assert.IsNotNull(catalogue);
        Assert.AreEqual(star, catalogue.Stars[0]);
        Assert.IsFalse(CelestialCatalogue.TryCreate([], out _));
        Assert.IsFalse(CelestialCatalogue.TryCreate([star, star], out _));
        Assert.IsFalse(CelestialCatalogue.TryCreate([default], out _));
        Assert.IsFalse(CelestialCatalogue.TryCreate([star with { RelativeFlux = float.NaN }], out _));
        Assert.IsFalse(CelestialCatalogue.TryCreate([star with { LinearColour = new(float.NaN) }], out _));
        Assert.IsFalse(CelestialCatalogue.TryCreate(new CelestialStar[CelestialCatalogue.MaximumStars + 1], out _));
        var cap = Enumerable.Range(1, CelestialCatalogue.MaximumStars).Select(i => star with { SourceId = (uint)i }).ToArray();
        Assert.IsTrue(CelestialCatalogue.TryCreate(cap, out var maximum));
        Assert.AreEqual(CelestialCatalogue.MaximumStars, maximum!.Stars.Length);
    }

    [TestMethod]
    public void MalformedSourceDataCannotBecomeAStar()
    {
        Assert.IsFalse(CelestialStar.TryCreate(0, 0, 0, 0, 0, out _));
        Assert.IsFalse(CelestialStar.TryCreate(1, 0, 0, double.NaN, 0, out _));
        Assert.IsFalse(CelestialStar.TryCreate(1, 0, 0, -10.1, 0, out _));
        Assert.IsFalse(CelestialStar.TryCreate(1, 0, 0, 20.1, 0, out _));
        Assert.IsFalse(CelestialStar.TryCreate(1, 0, 0, 0, double.PositiveInfinity, out _));
        Assert.IsFalse(CelestialStar.TryCreate(1, 0, 0, 0, -0.51, out _));
        Assert.IsFalse(CelestialStar.TryCreate(1, 0, 0, 0, 4.01, out _));
    }

    private static void Near(Vector3 expected, Vector3 actual, float tolerance = 0.000001f) =>
        Assert.IsLessThanOrEqualTo(tolerance, Vector3.Distance(expected, actual), $"Expected {expected}; actual {actual}");
}
