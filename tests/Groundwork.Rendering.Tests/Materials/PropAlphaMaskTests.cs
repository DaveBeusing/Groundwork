using System.Numerics;
using Groundwork.Rendering.Materials;

namespace Groundwork.Rendering.Tests;

[TestClass]
public sealed class PropAlphaMaskTests
{
    private static readonly MaterialTextureReference BaseMap = new(MaterialTextureSemantic.BaseColor,
        "sha256:" + new string('a', 64));
    private static PbrMaterialDescriptor Descriptor(bool map = true) => new(Vector3.One, 0, 1, 1, Vector3.Zero, 0,
        map ? new(baseColor: BaseMap) : null);

    [TestMethod]
    public void MaskRequiresFiniteThresholdAndBaseTextureWithoutChangingOpaqueDescriptors()
    {
        _ = new PropMaterialPalette(1, [new(65537, Descriptor(false))]);
        foreach (var cutoff in new[] { 0f, .5f, 1f })
            _ = new PropMaterialPalette(1, [new(65537, Descriptor()) { AlphaMaskCutoff = cutoff }]);
        foreach (var cutoff in new[] { float.NaN, float.NegativeInfinity, float.PositiveInfinity, -.01f, 1.01f })
            Assert.ThrowsExactly<ArgumentException>(() => new PropMaterialPalette(1,
                [new(65537, Descriptor()) { AlphaMaskCutoff = cutoff }]));
        Assert.ThrowsExactly<ArgumentException>(() => new PropMaterialPalette(1,
            [new(65537, Descriptor(false)) { AlphaMaskCutoff = .5f }]));
    }

    [TestMethod]
    public void MaskThresholdAndModeBelongToImmutableFullWidthVisualRevision()
    {
        PropMaterialPaletteEntry entry = new(65537, Descriptor()) { AlphaMaskCutoff = .5f };
        var palette = new PropMaterialPalette(2, [entry]);
        Assert.AreSame(palette, palette.AcceptReplacement(new(2, [entry])));
        Assert.ThrowsExactly<ArgumentException>(() => palette.AcceptReplacement(new(2,
            [entry with { AlphaMaskCutoff = .25f }])));
        Assert.ThrowsExactly<ArgumentException>(() => palette.AcceptReplacement(new(2,
            [entry with { AlphaMaskCutoff = null }])));
        Assert.AreSame(PropMaterialPalette.MissingMaterial, palette.Resolve(1));
        var next = new PropMaterialPalette(3, [entry with { AlphaMaskCutoff = 1 }]);
        Assert.AreSame(next, palette.AcceptReplacement(next));
    }
}
