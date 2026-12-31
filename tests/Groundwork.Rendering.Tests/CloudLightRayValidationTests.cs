using System.Numerics;
using Groundwork.Rendering.Optics;

namespace Groundwork.Rendering.Tests;

[TestClass]
public sealed class CloudLightRayValidationTests
{
    private const float Radius = 4096;
    private static readonly CloudIllumination Light = new(Vector3.UnitY, new(16), new(.265f), .98f, 2 * Radius, 4);

    [TestMethod]
    public void UnrepresentableLightRayIsRejectedWithZeroOutput()
    {
        var layers = new CloudLayers(7, Vector3.UnitX, new(82, 12, 1, 8, 70, 0, 0, 0), default, default);
        Assert.IsTrue(layers.IsValid(Radius));
        Assert.IsFalse(CloudLayerField.TryOpticalDepthToSun(layers, Radius, new(0, float.MaxValue, 0), Light, out var depth));
        Assert.AreEqual(0f, depth);
    }

    [TestMethod]
    public void RayFromPlanetCentreHasFiniteRadialLightSamples()
    {
        var layers = new CloudLayers(7, Vector3.UnitX, new(0, Radius, 1, 8, 70, 0, 0, 0), default, default);
        Assert.IsTrue(layers.IsValid(Radius));
        Assert.IsTrue(CloudLayerField.TryOpticalDepthToSun(layers, Radius, Vector3.Zero, Light, out var depth));
        Assert.IsTrue(float.IsFinite(depth));
        Assert.IsGreaterThan(0f, depth);
    }
}
