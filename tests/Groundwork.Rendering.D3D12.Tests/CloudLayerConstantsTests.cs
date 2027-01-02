using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Groundwork.Rendering.Optics;

namespace Groundwork.Rendering.D3D12.Tests;

[TestClass]
public sealed class CloudLayerConstantsTests
{
    [TestMethod]
    public void NativeConstantsKeepTheShaderLayout()
    {
        const float radius = 4096;
        var wind = Vector3.Normalize(new(1, 0, .35f));
        var layers = new CloudLayers(7, wind, new(82, 24, .4f, 20, 45, 1, 0, 0) { AdvectionOffsetCells = new(1, 2, 3) },
            default, new(138, 8, .5f, .7f, 60, 0, 1, 0)) { Detail = .75f };
        Assert.IsTrue(layers.IsValid(radius));
        var constants = CloudLayerConstants.Create(layers, radius);
        Assert.AreEqual(CloudLayerConstants.Bytes, Unsafe.SizeOf<CloudLayerConstants>());
        var words = MemoryMarshal.Cast<CloudLayerConstants, float>(new ReadOnlySpan<CloudLayerConstants>(ref constants));
        Assert.AreEqual(1 + 82 / radius, words[0]);
        Assert.AreEqual(0f, words[6], "An absent layer has no extinction.");
        Assert.AreEqual(new Vector4(.4f, 1, 0, 0), new Vector4(words.Slice(12, 4)));
        Assert.AreEqual(new Vector4(1, 2, 3, wind.X), new Vector4(words.Slice(24, 4)));
        Assert.AreEqual(wind.Z, words[35]);
        Assert.AreEqual(7u, constants.Seed);
        Assert.AreEqual(1 + 82 / radius, words[37]);
        Assert.AreEqual(1 + 146 / radius, words[38]);
        Assert.AreEqual(.75f, words[39]);
    }
}
