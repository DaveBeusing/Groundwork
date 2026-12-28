using System.Numerics;
using Groundwork.Rendering.Optics;

namespace Groundwork.Rendering.D3D12.Tests;

[TestClass]
public sealed class CloudLayerOpticalSkyTests
{
    private static readonly CloudLayers Layers = new(1, Vector3.UnitX, new(82, 24, .4f, 20, 45, 1, 0, 0), default,
        new(138, 8, .5f, .7f, 60, 0, 1, 0));

    private static readonly RenderSky Sky = new(new(0, 4120, 0), Vector3.UnitX, Vector3.UnitY, 1.1f, 4096, 4256, 16, 8,
        new(.0001f), new(.0001f), new(.0001f), new(.0001f), Vector3.UnitY, 1, .01f, 7)
    {
        Optical = new() { VolumeSky = true }, CloudLayers = Layers,
        CloudLighting = new(Vector3.UnitY, new(1), new(.2f), .9f, 64, 4),
    };

    [TestMethod]
    public void CloudLayersAreValidInTheVolumeSkyOnly()
    {
        Assert.IsTrue(Sky.IsValid);
        Assert.IsTrue((Sky with { CloudLayers = null, CloudLighting = null }).IsValid);
        Assert.IsFalse((Sky with { Optical = null }).IsValid);
        Assert.IsFalse((Sky with { Optical = new() { ReferenceBody = true } }).IsValid);
        Assert.IsFalse((Sky with { CloudLighting = null }).IsValid, "Layers have no light of their own.");
        Assert.IsFalse((Sky with { CloudLayers = null }).IsValid, "Lighting without clouds is a caller error.");
        Assert.IsFalse((Sky with { CloudLayers = Layers with { WindAxis = default } }).IsValid);
        Assert.IsFalse((Sky with { CloudLayers = default(CloudLayers) }).IsValid);
        var single = new CloudProfile(CloudShape.Stratus, 42, 0, 64, 32, 24, new(2, 0, 0), 1, new(.02f), new(.03f));
        Assert.IsTrue((Sky with { CloudLayers = null, Clouds = single }).IsValid);
        Assert.IsFalse((Sky with { Clouds = single }).IsValid, "Both cloud inputs at once are ambiguous.");
    }

    [TestMethod]
    public void CloudRadiiCoverEveryRequestedLayer()
    {
        Assert.AreEqual((4178d, 4242d), Sky.CloudRadiiMeters);
        Assert.IsTrue(Sky.HasClouds);
        Assert.IsFalse((Sky with { CloudLayers = null }).HasClouds);
    }
}
