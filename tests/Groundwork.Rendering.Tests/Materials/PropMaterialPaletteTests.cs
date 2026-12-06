using System.Numerics;
using Groundwork.Rendering.Materials;
namespace Groundwork.Rendering.Tests;
[TestClass]
public sealed class PropMaterialPaletteTests
{
    private static readonly PbrMaterialDescriptor Material = new(Vector3.One, 0, 1, 1, default, 0);
    [TestMethod]
    public void OwnsFullWidthKeysIncludingZeroAndUsesVisibleFallback()
    {
        PropMaterialPaletteEntry[] source = [new(uint.MaxValue, Material), new(65537, Material), new(1, Material), new(0, Material)];
        var palette = new PropMaterialPalette(1, source);
        source[0] = new(7, Material);
        Assert.IsTrue(palette.Entries.SequenceEqual([new(0, Material), new(1, Material), new(65537, Material), new(uint.MaxValue, Material)]));
        foreach (var key in new uint[] { 0, 1, 65537, uint.MaxValue }) Assert.AreSame(Material, palette.Resolve(key));
        Assert.AreSame(MaterialPalette.MissingMaterial, palette.Resolve(7));
    }
    [TestMethod]
    public void RejectsConflictingRevisionsDuplicatesAndMissingDescriptors()
    {
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new PropMaterialPalette(0, []));
        Assert.ThrowsExactly<ArgumentException>(() => new PropMaterialPalette(1, [new(0, Material), new(0, Material)]));
        Assert.ThrowsExactly<ArgumentException>(() => new PropMaterialPalette(1, [new(1, null!)]));
        var palette = new PropMaterialPalette(2, [new(0, Material)]);
        Assert.AreSame(palette, palette.AcceptReplacement(new(2, palette.Entries)));
        Assert.ThrowsExactly<ArgumentException>(() => palette.AcceptReplacement(new(1, [])));
        Assert.ThrowsExactly<ArgumentException>(() => palette.AcceptReplacement(new(2, [])));
        var next = new PropMaterialPalette(3, []);
        Assert.AreSame(next, palette.AcceptReplacement(next));
    }
}
