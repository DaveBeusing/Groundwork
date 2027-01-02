using System.Numerics;
using Groundwork.Rendering.UserInterface;

namespace Groundwork.Rendering.Tests.UserInterface;

[TestClass]
public sealed class InterfaceListTests
{
    private static readonly Vector4 White = Vector4.One;

    [TestMethod]
    public void InvalidAndOversizedListsAreRefusedAsAWhole()
    {
        var atlas = new InterfaceAtlas(8, 4, new byte[8 * 4 * 4], distanceRange: 2);
        var coverage = new InterfaceAtlas(8, 4, new byte[8 * 4 * 4]);
        var valid = InterfaceQuad.Rectangle(new(0, 0, 4, 4), White);
        var region = new InterfaceRegion(0, 0, 8, 4);
        Assert.IsTrue(InterfaceList.TryCreate([valid, InterfaceQuad.Glyph(valid.Bounds, region, White)], atlas, out _));
        Assert.IsTrue(InterfaceList.TryCreate([InterfaceQuad.Mask(valid.Bounds, region, White)], coverage, out _));
        InterfaceQuad[] invalid =
        [
            valid with { Bounds = new(float.NaN, 0, 4, 4) },
            valid with { Bounds = new(0, 0, float.PositiveInfinity, 4) },
            valid with { Bounds = new(0, 0, InterfaceList.MaximumCoordinate * 2, 4) },
            valid with { Bounds = new(4, 0, 0, 4) },
            valid with { Color = new(1.01f, 0, 0, 1) },
            valid with { Color = new(0, 0, 0, float.NaN) },
            valid with { EndColor = new(-.01f) },
            valid with { Clip = new(0, float.NaN, 4, 4) },
            valid with { CornerRadius = -1 },
            valid with { Border = float.NaN },
            InterfaceQuad.Glyph(valid.Bounds, region, White) with { Border = 1 },
            InterfaceQuad.Glyph(valid.Bounds, default, White),
            InterfaceQuad.Glyph(valid.Bounds, new(1, 0, 8, 4), White),
            InterfaceQuad.Glyph(valid.Bounds, new(-1, 0, 8, 4), White),
            InterfaceQuad.Glyph(valid.Bounds, new(1, 0, int.MaxValue, 4), White),
        ];
        foreach (var quad in invalid)
        {
            Assert.IsFalse(InterfaceList.TryCreate([valid, quad], atlas, out var list), quad.ToString());
            Assert.IsNull(list);
        }
        Assert.IsFalse(InterfaceList.TryCreate([InterfaceQuad.Mask(valid.Bounds, region, White)], null, out _));
        Assert.IsFalse(InterfaceList.TryCreate([InterfaceQuad.Glyph(valid.Bounds, region, White)], coverage, out _), "No distance field.");

        var many = Enumerable.Repeat(valid, InterfaceList.MaximumQuads + 1).ToArray();
        Assert.IsFalse(InterfaceList.TryCreate(many, null, out _));
        Assert.IsTrue(InterfaceList.TryCreate(many.AsSpan(1), null, out var full));
        Assert.AreEqual(InterfaceList.MaximumQuads, full!.Count);
    }

    [TestMethod]
    public void AnAtlasKeepsItsOwnCopyWithinItsLimits()
    {
        var texels = new byte[4];
        var atlas = new InterfaceAtlas(1, 1, texels);
        texels[0] = 9;
        Assert.AreEqual(0, atlas.Texels[0]);
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new InterfaceAtlas(0, 1, []));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new InterfaceAtlas(InterfaceAtlas.MaximumExtent + 1, 1, []));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new InterfaceAtlas(1, 2, new byte[4]));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new InterfaceAtlas(1, 1, new byte[4], float.NaN));
    }

    [TestMethod]
    public void QuadsWithoutPixelsAreLeftOut()
    {
        var quad = InterfaceQuad.Rectangle(new(2, 2, 6, 6), White);
        Assert.AreEqual(0, Create().Count);
        Assert.AreEqual(1, Create(quad with { Bounds = new(3, 2, 3, 6) }, quad with { Bounds = new(-9, 0, -1, 4) },
            quad with { Clip = new(6, 0, 9, 9) }, quad with { Clip = new(5, 5, 1, 1) }, quad).Count);
        Assert.AreEqual(new InterfaceRectangle(2, 3, 4, 6), quad.Bounds.Intersect(new(0, 3, 4, 9)));
    }

    [TestMethod]
    public void PackedQuadsKeepTheirPixelsAndColors()
    {
        var random = new Random(616);
        var atlas = new InterfaceAtlas(64, 64, new byte[64 * 64 * 4], distanceRange: 2);
        var (packed, left) = (0, 0);
        for (var round = 0; round < 20_000; round++)
        {
            // Quarters put many edges exactly on pixels and on their centers.
            var bounds = Rectangle(random);
            InterfaceRectangle? clip = random.Next(2) == 0 ? Rectangle(random) : null;
            Vector4? end = random.Next(2) == 0 ? Color(random) : null;
            var color = Color(random);
            var quad = (random.Next(2) == 0 ? InterfaceQuad.Rectangle(bounds, color) : InterfaceQuad.Glyph(bounds, new(3, 4, 20, 30), color))
                with { Clip = clip, EndColor = end };
            var valid = bounds.Width >= 0 && bounds.Height >= 0;
            Assert.AreEqual(valid, InterfaceList.TryCreate([quad], atlas, out var list), quad.ToString());
            if (!valid) continue;

            int[] pixels = [Low(bounds.Left, clip?.Left), Low(bounds.Top, clip?.Top), High(bounds.Right, clip?.Right), High(bounds.Bottom, clip?.Bottom)];
            var visible = pixels[0] < pixels[2] && pixels[1] < pixels[3] && bounds.Width > 0 && bounds.Height > 0;
            Assert.AreEqual(visible ? 1 : 0, list!.Count, quad.ToString());
            if (!visible) { left++; continue; }
            packed++;
            var instance = list.Instances[0];
            CollectionAssert.AreEqual(pixels, new int[] { instance.Left, instance.Top, instance.Right, instance.Bottom }, quad.ToString());
            Assert.AreEqual(Pack(color), instance.Color);
            Assert.AreEqual(Pack(end ?? color), instance.EndColor);
            Assert.AreEqual((uint)quad.Kind | (end.HasValue ? InterfaceInstance.Gradient : 0), instance.Flags);
        }
        Assert.IsGreaterThan(1_000, packed);
        Assert.IsGreaterThan(1_000, left);

        static InterfaceRectangle Rectangle(Random random)
        {
            var (x, y) = (Edge(random), Edge(random));
            return new(x, y, x + random.Next(-8, 400) / 4f, y + random.Next(-8, 400) / 4f);
        }
        static float Edge(Random random) => random.Next(8) == 0 ? random.Next(16_300, 16_400) : random.Next(-200, 400) / 4f;
        static Vector4 Color(Random random) => new(random.NextSingle(), random.Next(256) / 255f, random.Next(2), random.NextSingle());
        static int Low(float edge, float? clip) => Window(Math.Max(MathF.Floor(edge), clip is { } inner ? MathF.Ceiling(inner - .5f) : float.MinValue));
        static int High(float edge, float? clip) => Window(Math.Min(MathF.Ceiling(edge), clip is { } inner ? MathF.Ceiling(inner - .5f) : float.MaxValue));
        static int Window(float value) => (int)Math.Clamp(value, 0, 16_384);
        static uint Pack(Vector4 color) => Channel(color.X) | Channel(color.Y) << 8 | Channel(color.Z) << 16 | Channel(color.W) << 24;
        static uint Channel(float value) => (uint)(value * 255 + .5f);
    }

    [TestMethod]
    public void EdgesBetweenPixelsCoverTheirExactShare()
    {
        var image = Draw(4, 3, Create(InterfaceQuad.Rectangle(new(.25f, 1, 2.5f, 2), White)));
        CollectionAssert.AreEqual(new byte[] { 191, 255, 128, 0 }, Row(image, 4, 1));
        CollectionAssert.AreEqual(new byte[4], Row(image, 4, 0));
        CollectionAssert.AreEqual(new byte[4], Row(image, 4, 2));
        // A line thinner than a pixel stays a faint line.
        image = Draw(1, 2, Create(InterfaceQuad.Rectangle(new(0, .25f, 1, .5f), White)));
        Assert.AreEqual(64, image[0]);
    }

    [TestMethod]
    public void ClipRectanglesKeepWholePixels()
    {
        var quad = InterfaceQuad.Rectangle(new(0, 0, 6, 1), White);
        CollectionAssert.AreEqual(new byte[] { 0, 0, 255, 255, 0, 0 }, Row(Draw(6, 1, Create(quad with { Clip = new(2, 0, 4, 1) })), 6, 0));
        // Two clips that share an edge never draw a pixel twice, wherever that edge is.
        foreach (var edge in new[] { 2.25f, 2.5f, 2.75f })
        {
            var half = quad with { Color = new(.5f) };
            CollectionAssert.AreEqual(Enumerable.Repeat((byte)128, 6).ToArray(),
                Row(Draw(6, 1, Create(half with { Clip = new(0, 0, edge, 1) }, half with { Clip = new(edge, 0, 6, 1) })), 6, 0));
        }
    }

    [TestMethod]
    public void OutlinesStayInsideTheirBounds()
    {
        var image = Draw(8, 8, Create(InterfaceQuad.Rectangle(new(1, 1, 7, 7), White) with { Border = 1 }));
        CollectionAssert.AreEqual(new byte[] { 0, 255, 255, 255, 255, 255, 255, 0 }, Row(image, 8, 1));
        CollectionAssert.AreEqual(new byte[] { 0, 255, 0, 0, 0, 0, 255, 0 }, Row(image, 8, 3));
        // An outline that is wider than the rectangle fills it.
        image = Draw(8, 8, Create(InterfaceQuad.Rectangle(new(1, 1, 7, 7), White) with { Border = 3 }));
        CollectionAssert.AreEqual(new byte[] { 0, 255, 255, 255, 255, 255, 255, 0 }, Row(image, 8, 3));
    }

    [TestMethod]
    public void RoundCornersCoverTheAreaOfTheirCircles()
    {
        const float radius = 6;
        foreach (var border in new[] { 0f, 2f })
        {
            var image = Draw(32, 24, Create(InterfaceQuad.Rectangle(new(2, 2, 30, 22), White) with { CornerRadius = radius, Border = border }));
            double sum = 0;
            for (var y = 0; y < 24; y++)
            for (var x = 0; x < 32; x++)
            {
                sum += image[(y * 32 + x) * 4] / 255.0;
                Assert.AreEqual(image[(y * 32 + x) * 4], image[((23 - y) * 32 + 31 - x) * 4], "The shape is symmetric.");
            }
            var outer = 28 * 20 - (4 - Math.PI) * radius * radius;
            var inner = border == 0 ? 0 : 24 * 16 - (4 - Math.PI) * (radius - border) * (radius - border);
            Assert.AreEqual(outer - inner, sum, 1.5);
        }
        // More than half of the shorter side is a capsule.
        CollectionAssert.AreEqual(Draw(16, 8, Create(InterfaceQuad.Rectangle(new(0, 0, 16, 8), White) with { CornerRadius = 4 })),
            Draw(16, 8, Create(InterfaceQuad.Rectangle(new(0, 0, 16, 8), White) with { CornerRadius = 99 })));
    }

    [TestMethod]
    public void QuadsBlendInOrderOnDisplayValues()
    {
        var back = InterfaceQuad.Rectangle(new(0, 0, 2, 1), InterfaceQuad.Premultiply(new(1, 0, 0), 1));
        var front = InterfaceQuad.Rectangle(new(0, 0, 1, 1), InterfaceQuad.Premultiply(new(0, 1, 0), .5f));
        var image = Draw(2, 1, Create(back, front));
        CollectionAssert.AreEqual(new byte[] { 127, 128, 0, 7, 255, 0, 0, 7 }, image);
        image = Draw(2, 1, Create(front, back));
        CollectionAssert.AreEqual(new byte[] { 255, 0, 0, 7, 255, 0, 0, 7 }, image);
        // Color without alpha adds light and never wraps around.
        image = Draw(2, 1, Create(back, back with { Color = new(.5f, .25f, 0, 0) }));
        CollectionAssert.AreEqual(new byte[] { 255, 64, 0, 7, 255, 64, 0, 7 }, image);
    }

    [TestMethod]
    public void GradientsRunFromTheFirstToTheSecondEdge()
    {
        var quad = InterfaceQuad.Rectangle(new(0, 0, 4, 4), new(0, 0, 0, 1)) with { EndColor = White };
        CollectionAssert.AreEqual(new byte[] { 32, 96, 159, 223 }, Row(Draw(4, 4, Create(quad)), 4, 2));
        CollectionAssert.AreEqual(Enumerable.Repeat((byte)159, 4).ToArray(), Row(Draw(4, 4, Create(quad with { Vertical = true })), 4, 2));
    }

    [TestMethod]
    public void GlyphsKeepTheirShapeAtEverySizeAndIgnoreTheirNeighbours()
    {
        // A disc as a distance field between full texels that must not show.
        const int cell = 16;
        const float range = 4, disc = 5;
        var texels = Enumerable.Repeat((byte)255, (cell + 2) * (cell + 2) * 4).ToArray();
        for (var y = 0; y < cell; y++)
        for (var x = 0; x < cell; x++)
        {
            var distance = disc - Vector2.Distance(new(x + .5f, y + .5f), new(cell / 2f));
            texels.AsSpan(((y + 1) * (cell + 2) + x + 1) * 4, 4).Fill((byte)(Math.Clamp(distance / range + .5f, 0, 1) * 255 + .5f));
        }
        var atlas = new InterfaceAtlas(cell + 2, cell + 2, texels, range);
        foreach (var scale in new[] { 1, 2, 4 })
        {
            var size = cell * scale;
            Assert.IsTrue(InterfaceList.TryCreate([InterfaceQuad.Glyph(new(0, 0, size, size), new(1, 1, cell, cell), White)], atlas, out var list));
            var image = Draw(size, size, list!);
            var area = Enumerable.Range(0, size * size).Sum(index => image[index * 4] / 255.0);
            Assert.AreEqual(Math.PI * disc * disc * scale * scale, area, area * .03, $"Scale {scale}");
            Assert.AreEqual(0, image[0]);
            // Only the outline has partial coverage, about one pixel wide.
            var partial = Enumerable.Range(0, size * size).Count(index => image[index * 4] is > 8 and < 247);
            Assert.IsLessThan(2 * Math.PI * disc * scale * 2, partial, $"Scale {scale}");
        }
    }

    [TestMethod]
    public void MasksShowTheirCoverageTexelByTexel()
    {
        byte[] texels = [1, 2, 3, 0, 1, 2, 3, 100, 1, 2, 3, 200, 1, 2, 3, 255];
        Assert.IsTrue(InterfaceList.TryCreate([InterfaceQuad.Mask(new(1, 0, 3, 2), new(0, 0, 2, 2), White)], new(2, 2, texels), out var list));
        var image = Draw(4, 2, list!);
        CollectionAssert.AreEqual(new byte[] { 0, 0, 100, 0 }, Row(image, 4, 0));
        CollectionAssert.AreEqual(new byte[] { 0, 200, 255, 0 }, Row(image, 4, 1));
    }

    private static InterfaceList Create(params InterfaceQuad[] quads)
    {
        Assert.IsTrue(InterfaceList.TryCreate(quads, null, out var list));
        return list!;
    }

    // Black with an alpha of seven, which must survive.
    private static byte[] Draw(int width, int height, InterfaceList list)
    {
        var pixels = new byte[width * height * 4];
        for (var index = 3; index < pixels.Length; index += 4) pixels[index] = 7;
        InterfaceRasterizer.Draw(list, pixels, width, height);
        for (var index = 3; index < pixels.Length; index += 4) Assert.AreEqual(7, pixels[index]);
        return pixels;
    }

    private static byte[] Row(byte[] image, int width, int y) =>
        [.. Enumerable.Range(0, width).Select(x => image[(y * width + x) * 4])];
}
