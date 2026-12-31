using System.Numerics;
using System.Runtime.CompilerServices;

namespace Groundwork.Rendering.D3D12.Tests;

[TestClass]
public sealed class SnowGroundTests
{
    private static RenderRain Rain(float top = 0) => new(1, Vector3.UnitX, Vector3.UnitY, new(0, 0, 2), 0,
        Vector3.One, new(-12, -12, Enumerable.Repeat(top, RenderRainGround.Columns).ToArray())) { Snow = 1, GroundSnow = 1 };
    private static Matrix4x4 View(Vector3 eye) => Matrix4x4.CreateLookTo(eye, -Vector3.UnitZ, Vector3.UnitY);

    [TestMethod]
    public void SnowWhiteningRequiresExplicitFiniteOptIn()
    {
        var rain = Rain();
        Assert.IsTrue(rain.IsValid);
        foreach (var invalid in new[] { -.01f, 1.01f, float.NaN, float.PositiveInfinity, float.NegativeInfinity })
            Assert.IsFalse((rain with { GroundSnow = invalid }).IsValid);
        foreach (var value in new[] { 0f, .5f, 1f })
            Assert.IsTrue((rain with { GroundSnow = value }).IsValid);
        Assert.AreEqual(0, new RenderRain().GroundSnow);
        Assert.AreEqual(64, Unsafe.SizeOf<SnowGroundConstants>());
    }

    [TestMethod]
    public void TopProximityAndSlopeKeepRoofsCavesAndWallsUnchanged()
    {
        var rain = Rain();
        var packet = SnowGroundConstants.Prepare(rain, View(new(0, 2, 0)));
        Assert.AreEqual(1, packet.Weight(rain.Ground, Vector3.Zero, Vector3.UnitY), 1e-5f);
        Assert.AreEqual(0, packet.Weight(rain.Ground, new(0, -1, 0), Vector3.UnitY));
        Assert.AreEqual(0, packet.Weight(rain.Ground, new(0, 1, 0), Vector3.UnitY));
        Assert.AreEqual(0, packet.Weight(rain.Ground, Vector3.Zero, Vector3.UnitX));
        Assert.AreEqual(0, packet.Weight(rain.Ground, Vector3.Zero, -Vector3.UnitY));
        Assert.AreEqual(0, packet.Weight(rain.Ground, Vector3.Zero, Vector3.Zero));
        Assert.AreEqual(.5f, packet.Weight(rain.Ground, new(0, -.5f, 0), Vector3.UnitY), 1e-5f);
        foreach (var top in new[] { float.NaN, float.PositiveInfinity, float.NegativeInfinity })
        {
            rain = Rain(top);
            Assert.AreEqual(0, SnowGroundConstants.Prepare(rain, View(new(0, 2, 0))).Weight(rain.Ground, default, Vector3.UnitY));
        }
    }

    [TestMethod]
    public void StrengthAndMapEdgesFadeWithoutPersistingState()
    {
        var rain = Rain();
        var packet = SnowGroundConstants.Prepare(rain, View(new(0, 2, 0)));
        Assert.AreEqual(.5f, packet.Weight(rain.Ground, new(-11, 0, 0), Vector3.UnitY), 1e-5f);
        Assert.AreEqual(0, packet.Weight(rain.Ground, new(-12, 0, 0), Vector3.UnitY));
        Assert.AreEqual(0, packet.Weight(rain.Ground, new(-13, 0, 0), Vector3.UnitY));
        foreach (var dry in new[] { rain with { GroundSnow = 0 }, rain with { Strength = 0 }, rain with { Snow = 0 } })
            Assert.AreEqual(0, SnowGroundConstants.Prepare(dry, View(new(0, 2, 0))).Weight(rain.Ground, default, Vector3.UnitY));
        var sleet = rain with { Strength = .5f, Snow = .5f, GroundSnow = .5f };
        Assert.AreEqual(.125f, SnowGroundConstants.Prepare(sleet, View(new(0, 2, 0))).Weight(rain.Ground, default, Vector3.UnitY), 1e-5f);
    }

    [TestMethod]
    public void TheSameWorldPointKeepsItsWhiteningAcrossRenderOriginRebases()
    {
        var rain = Rain();
        var firstEye = new Vector3(3, 5, -2);
        var firstGround = new Vector3(3, 3, -2);
        var shift = new Vector3(1024, -512, 2048);
        var first = SnowGroundConstants.Prepare(rain, View(firstEye));
        var rebased = SnowGroundConstants.Prepare(rain, View(firstEye - shift));
        Assert.AreEqual(first.Weight(rain.Ground, firstGround, Vector3.UnitY),
            rebased.Weight(rain.Ground, firstGround - shift, Vector3.UnitY), 1e-5f);
    }
}
