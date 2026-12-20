using System.Numerics;
using Groundwork.Rendering.Optics;

namespace Groundwork.Rendering.Tests;

[TestClass]
public sealed partial class GroundFogFieldTests
{
    private const float Radius = 1000;
    private const ulong Revision = 17;
    private static readonly GroundFogProfile Profile = new(GroundFogShape.ValleyMist, 0, 100, 20, 0.8f,
        new(0.1f, 0.2f, 0.3f), new(1, 2, 3));

    [TestMethod]
    public void MissingAndStaleTerrainAreEmptyWithoutAccessingMissingHeight()
    {
        foreach (var terrain in new[] {
            new GroundFogTerrainSample(false, Revision, double.NaN),
            new GroundFogTerrainSample(true, Revision - 1, double.NaN) })
        {
            Assert.IsTrue(GroundFogField.TrySample(Profile, Radius, new(0, 1012, 0), terrain, Revision, out var medium));
            Assert.AreEqual(default, medium);
        }
    }

    [TestMethod]
    public void RadialAltitudeAndTerrainHeightAreIndependentOfPlanetAxis()
    {
        var terrain = new GroundFogTerrainSample(true, Revision, 10);
        Assert.IsTrue(GroundFogField.TryDensity(Profile, Radius, new(0, 1012, 0), terrain, Revision, out var reference));
        Assert.IsGreaterThan(0f, reference);
        foreach (var point in new[] { new Vector3(1012, 0, 0), new(0, 0, -1012) })
        {
            Assert.IsTrue(GroundFogField.TryDensity(Profile, Radius, point, terrain, Revision, out var rotated));
            Assert.AreEqual(reference, rotated);
        }
        Assert.IsTrue(GroundFogField.TryDensity(Profile, Radius, new(0, 1012, 0),
            terrain with { TerrainAltitudeMeters = 0 }, Revision, out var aboveLowerTerrain));
        Assert.IsLessThan(reference, aboveLowerTerrain);
        Assert.IsTrue(GroundFogField.TrySample(Profile, Radius, new(0, 1012, 0),
            terrain with { TerrainAltitudeMeters = 13 }, Revision, out var underground));
        Assert.AreEqual(default, underground);
    }

    [TestMethod]
    public void RegionalValleyAndMountainProfilesFavorTheirTerrainElevations()
    {
        var low = new GroundFogTerrainSample(true, Revision, 20);
        var high = low with { TerrainAltitudeMeters = 70 };
        foreach (var shape in new[] { GroundFogShape.ValleyMist, GroundFogShape.MountainHaze })
        {
            var profile = Profile with { Shape = shape };
            Assert.IsTrue(GroundFogField.TryDensity(profile, Radius, new(1022, 0, 0), low, Revision, out var valley));
            Assert.IsTrue(GroundFogField.TryDensity(profile, Radius, new(1072, 0, 0), high, Revision, out var mountain));
            Assert.IsGreaterThan(0f, valley);
            Assert.IsGreaterThan(0f, mountain);
            if (shape == GroundFogShape.ValleyMist)
                Assert.IsLessThan(valley, mountain);
            else
                Assert.IsLessThan(mountain, valley);
        }
    }

    [TestMethod]
    public void FiniteRadialAndTerrainSupportHaveEmptyContinuousOuterBoundaries()
    {
        var terrain = new GroundFogTerrainSample(true, Revision, 20);
        foreach (var altitude in new[] { -1f, 0f, 40f, 100f, 101f })
        {
            Assert.IsTrue(GroundFogField.TrySample(Profile, Radius, new(Radius + altitude, 0, 0),
                terrain, Revision, out var medium));
            Assert.AreEqual(default, medium);
        }
        Assert.IsTrue(GroundFogField.TryDensity(Profile, Radius, new(1039.9999f, 0, 0), terrain, Revision, out var atTop));
        Assert.IsLessThan(1e-8f, atTop);
        Assert.IsTrue(GroundFogField.TrySample(Profile with { Density = 0 }, Radius, new(1022, 0, 0),
            terrain, Revision, out var disabled));
        Assert.AreEqual(default, disabled);
    }

    [TestMethod]
    public void InvalidInputsFailWithEmptyOutputEvenWithoutTerrainCoverage()
    {
        GroundFogProfile[] invalid = [
            Profile with { Shape = (GroundFogShape)99 },
            Profile with { MinimumRadialAltitudeMeters = float.NaN },
            Profile with { MinimumRadialAltitudeMeters = -501 },
            Profile with { MaximumRadialAltitudeMeters = float.PositiveInfinity },
            Profile with { MaximumRadialAltitudeMeters = 0 },
            Profile with { MaximumHeightAboveTerrainMeters = 0 },
            Profile with { MaximumHeightAboveTerrainMeters = float.NaN },
            Profile with { Density = 1.01f },
            Profile with { Density = float.NaN },
            Profile with { ExtinctionPerMeter = new(-1, 0, 0) },
            Profile with { SourceRadiancePerMeter = new(0, 1025, 0) }];
        foreach (var profile in invalid)
        {
            Assert.IsFalse(GroundFogField.TrySample(profile, Radius, new(1022, 0, 0), default, Revision, out var medium));
            Assert.AreEqual(default, medium);
        }
        foreach (var height in new[] { double.NaN, double.PositiveInfinity, -1000d, 1001d })
        {
            var terrain = new GroundFogTerrainSample(true, Revision, height);
            Assert.IsFalse(GroundFogField.TrySample(Profile, Radius, new(1022, 0, 0), terrain, Revision, out var medium));
            Assert.AreEqual(default, medium);
        }
        Assert.IsFalse(GroundFogField.TryDensity(Profile, float.NaN, new(1022, 0, 0), default, Revision, out _));
        Assert.IsFalse(GroundFogField.TryDensity(Profile, Radius, new(float.PositiveInfinity, 0, 0), default, Revision, out _));
    }

    [TestMethod]
    public void FogCombinesLocallyWithCloudAtmosphereAndAurora()
    {
        var terrain = new GroundFogTerrainSample(true, Revision, 20);
        Assert.IsTrue(GroundFogField.TrySample(Profile, Radius, new(1022, 0, 0), terrain, Revision, out var fog));
        Assert.IsTrue(fog.IsValid);
        var cloud = new OpticalMedium(new(0.3f), new(0.4f));
        var atmosphere = new OpticalMedium(new(0.01f), new(0.02f));
        var aurora = new OpticalMedium(Vector3.Zero, new(4, 2, 1));
        Assert.IsTrue(OpticalComposition.TryIntegrateHomogeneous([fog, cloud, atmosphere, aurora], 5, out var combined));
        Assert.IsTrue(OpticalComposition.TryIntegrateHomogeneous(
            [new(fog.ExtinctionPerMeter + cloud.ExtinctionPerMeter + atmosphere.ExtinctionPerMeter,
                fog.SourceRadiancePerMeter + cloud.SourceRadiancePerMeter +
                atmosphere.SourceRadiancePerMeter + aurora.SourceRadiancePerMeter)], 5, out var summed));
        Assert.IsLessThan(1e-5f, Vector3.Distance(summed.Radiance, combined.Radiance));
        Assert.IsLessThan(1e-6f, Vector3.Distance(summed.Transmittance, combined.Transmittance));
        Assert.IsTrue(combined.IsValid);
        Assert.IsLessThan(1f, combined.Transmittance.X);
    }

    [TestMethod]
    public void DensityAndCoefficientsAreBoundedAndRepeatedSamplingDoesNotAllocate()
    {
        var terrain = new GroundFogTerrainSample(true, Revision, 20);
        foreach (var shape in new[] { GroundFogShape.ValleyMist, GroundFogShape.MountainHaze })
        for (var altitude = 20f; altitude < 40; altitude += 0.5f)
        {
            var profile = Profile with { Shape = shape };
            Assert.IsTrue(GroundFogField.TryDensity(profile, Radius, new(Radius + altitude, 0, 0),
                terrain, Revision, out var density));
            Assert.IsTrue(density >= 0 && density <= profile.Density);
            Assert.IsTrue(GroundFogField.TrySample(profile, Radius, new(Radius + altitude, 0, 0),
                terrain, Revision, out var medium));
            Assert.AreEqual(profile.ExtinctionPerMeter * density, medium.ExtinctionPerMeter);
            Assert.AreEqual(profile.SourceRadiancePerMeter * density, medium.SourceRadiancePerMeter);
        }
        Assert.IsTrue(GroundFogField.TrySample(Profile, Radius, new(1022, 0, 0), terrain, Revision, out _));
        var before = GC.GetAllocatedBytesForCurrentThread();
        var success = true;
        for (var i = 0; i < 1000; i++)
            success &= GroundFogField.TrySample(Profile, Radius, new(1022, 0, 0), terrain, Revision, out _);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.IsTrue(success);
        Assert.AreEqual(0L, allocated);
    }
}
