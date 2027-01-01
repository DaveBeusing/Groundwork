using System.Numerics;
using Groundwork.InterfaceAtlasCooker;
using Groundwork.Rendering.UserInterface;

namespace Groundwork.Rendering.Tests.UserInterface;

/// <summary>The small font that all tests of text share. It is cooked once per run.</summary>
internal static class InterfaceArtFixture
{
    private static readonly Lazy<CookedArt> Result = new(() => AtlasCooker.Cook(Open("interface-recipe.json"), Open));
    private static readonly Lazy<InterfaceArt> Loaded = new(() => InterfaceArt.Read(Cooked.File));

    internal static CookedArt Cooked => Result.Value;
    internal static InterfaceArt Art => Loaded.Value;
    internal static InterfaceFont Font => Art.TryGetFont("body", out var font) ? font : throw new AssertFailedException("The font is missing.");

    internal static byte[] Open(string file) => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "UserInterface", "Fixtures", file));

    /// <summary>Coverage of each pixel for white quads on black.</summary>
    internal static float[] Draw(ReadOnlySpan<InterfaceQuad> quads, InterfaceAtlas atlas, int width, int height)
    {
        Assert.IsTrue(InterfaceList.TryCreate(quads, atlas, out var list));
        var pixels = new byte[width * height * 4];
        InterfaceRasterizer.Draw(list, pixels, width, height);
        var coverage = new float[width * height];
        for (var index = 0; index < coverage.Length; index++)
            coverage[index] = pixels[index * 4] / 255f;
        return coverage;
    }

    internal static InterfaceQuad[] Quads(InterfaceText text, float left = 0, float top = 0)
    {
        var quads = new InterfaceQuad[text.QuadCount];
        Assert.AreEqual(quads.Length, text.Draw(quads, left, top, Vector4.One));
        return quads;
    }
}
