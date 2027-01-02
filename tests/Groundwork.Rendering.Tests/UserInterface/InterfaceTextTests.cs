using System.Numerics;
using System.Text;
using Groundwork.Rendering.UserInterface;

namespace Groundwork.Rendering.Tests.UserInterface;

[TestClass]
public sealed class InterfaceTextTests
{
    private const float Size = 20;
    private static InterfaceTextStyle Style => new(InterfaceArtFixture.Font, Size);

    [TestMethod]
    public void AnEmptyTextIsOneLineHigh()
    {
        var text = Set("", Style, 100);
        Assert.AreEqual(0, text.QuadCount);
        Assert.AreEqual(0, text.Width);
        Assert.AreEqual(1, text.LineCount);
        Assert.AreEqual(Style.Font.LineHeight * Size, text.Height);
        Assert.AreEqual(0, text.Draw([], 0, 0, Vector4.One));
    }

    [TestMethod]
    public void LinesBreakAtWordsAndKeepTheirWidth()
    {
        var word = Width("Druck");
        var text = Set("Druck Druck Druck", Style, Width("Druck Druck") + 1);
        Assert.AreEqual(2, text.LineCount);
        Assert.AreEqual(Width("Druck Druck"), text.Width, 0.001f);
        Assert.AreEqual(2 * Style.Font.LineHeight * Size, text.Height, 0.001f);

        // A box with the measured width never breaks the text that it was measured for.
        foreach (var line in new[] { "Druck", "Sauerstoff 87 %", "Die Schleuse öffnet sich." })
            Assert.AreEqual(1, Set(line, Style, Width(line)).LineCount, line);
        // Spaces at a break belong to no line.
        Assert.AreEqual(word, Set("Druck    Druck", Style, word).Width, 0.001f);
        Assert.AreEqual(2, Set("Druck    Druck", Style, word).LineCount);
        Assert.AreEqual(3, Set("Druck\r\n\nDruck", Style).LineCount);
        Assert.AreEqual(2, Set("Sauerstoff-Flasche", Style, Width("Sauerstoff-")).LineCount);
        Assert.AreEqual(Width("Sauerstoff-"), Set("Sauerstoff-Flasche", Style, Width("Sauerstoff-")).Width, 0.001f);
        // A minus sign stays with its number.
        Assert.AreEqual(2, Set("Druck -40", Style, word).LineCount);
    }

    [TestMethod]
    [DataRow(1, 40f)]
    [DataRow(7, 64f)]
    [DataRow(0, 90f)]
    public void EveryLineFitsAndNoCharacterIsLost(int maximumLines, float width)
    {
        const string source = "Im Donaudampfschifffahrtsgesellschaftskapitänsmützenschrank ist ein Druck-Ausgleichs-Ventil, 1.234,5 hPa.";
        var style = Style with { MaximumLines = maximumLines };
        var text = Set(source, style, width);
        Assert.IsLessThanOrEqualTo(width + Size / 256, text.Width);
        Assert.AreEqual(maximumLines > 0, text.IsShortened);
        if (maximumLines == 0)
            Assert.AreEqual(source.Count(character => character != ' '), text.QuadCount);
        else
            Assert.AreEqual(maximumLines, text.LineCount);
        // Advances include the space beside a letter, so a shape may reach a little beyond them.
        foreach (var quad in InterfaceArtFixture.Quads(text))
            Assert.IsLessThanOrEqualTo(width + Size * 0.12f, quad.Bounds.Right);
    }

    [TestMethod]
    public void ATokenThatIsTooWideBreaksAnywhere()
    {
        var text = Set("WWWWWWWWWW", Style, Width("WWW") + 1);
        Assert.AreEqual(4, text.LineCount);
        Assert.AreEqual(10, text.QuadCount);
        // Every line keeps at least one character, even in a box without room.
        Assert.AreEqual(3, Set("WWW", Style, 0).LineCount);
    }

    [TestMethod]
    public void AShortenedTextEndsWithAnEllipsis()
    {
        var style = Style with { MaximumLines = 1 };
        Assert.IsFalse(Set("Sauerstoff", style, Width("Sauerstoff")).IsShortened);
        var text = Set("Sauerstoff", style, Width("Sauer…") + 0.5f);
        Assert.IsTrue(text.IsShortened);
        CollectionAssert.AreEqual(InterfaceArtFixture.Quads(Set("Sauer…", Style)), InterfaceArtFixture.Quads(text));
        // No space stands before the ellipsis, and a lost line counts too.
        Assert.AreEqual(Width("Druck…"), Set("Druck aus", style, Width("Druck…") + 1).Width, 0.001f);
        Assert.AreEqual(Width("Druck…"), Set("Druck\naus", style).Width, 0.001f);
        Assert.AreEqual(1, Set("Druck", style, 0).QuadCount);
    }

    [TestMethod]
    public void GermanTextAndKeySymbolsHaveGlyphs()
    {
        var text = Set("ÄÖÜäöüß „Größe“ – 20 °C · ⇧ + F", Style);
        Assert.AreEqual(0, text.MissingCharacters);
        Assert.IsNull(text.FirstMissingCharacter);
        // The dots of an umlaut are higher than its base letter.
        var quads = InterfaceArtFixture.Quads(Set("Aaä", Style));
        Assert.IsLessThan(quads[1].Bounds.Top, quads[2].Bounds.Top);
    }

    [TestMethod]
    public void AMissingGlyphIsVisibleAndReported()
    {
        var text = Set("a☃😀", Style);
        Assert.AreEqual(3, text.QuadCount);
        Assert.AreEqual(2, text.MissingCharacters);
        Assert.AreEqual(new Rune('☃'), text.FirstMissingCharacter);
        var quads = InterfaceArtFixture.Quads(text);
        Assert.AreEqual(quads[1].Source, quads[2].Source);
        Assert.IsGreaterThan(10, InterfaceArtFixture.Draw(quads.AsSpan(1, 1), InterfaceArtFixture.Art.Atlas, 64, 32).Sum());
        Assert.AreEqual(1, Set("\ud83d", Style).MissingCharacters);
        text.Set("a", Style);
        Assert.AreEqual(0, text.MissingCharacters);
    }

    [TestMethod]
    public void PairsAreKerned()
    {
        Assert.IsLessThan(Width("A") + Width("V") - 0.5f, Width("AV"));
        Assert.AreEqual(Width("H") * 2, Width("HH"), 0.001f);
        var tracked = Set("HHH", Style with { Tracking = 0.1f });
        Assert.AreEqual(Width("HHH") + 2 * 0.1f * Size, tracked.Width, 0.001f);
    }

    [TestMethod]
    public void EqualDigitsKeepANumberInPlace()
    {
        var style = Style with { EqualDigits = true };
        Assert.AreNotEqual(Width("1111"), Width("8888"), 0.5f);
        var expected = Set("000,0 %", style);
        for (var digit = '1'; digit <= '9'; digit++)
        {
            var text = Set($"{digit}{digit}{digit},{digit} %", style);
            Assert.AreEqual(expected.Width, text.Width, 0.001f);
            Assert.AreEqual(InterfaceArtFixture.Quads(expected)[^1].Bounds, InterfaceArtFixture.Quads(text)[^1].Bounds);
        }
    }

    [TestMethod]
    public void LinesAlignInTheirBoxOnWholeBaselines()
    {
        var left = InterfaceArtFixture.Quads(Set("Druck", Style, 200), 10.25f, 5.4f);
        var center = InterfaceArtFixture.Quads(Set("Druck", Style with { Alignment = InterfaceTextAlignment.Center }, 200), 10.25f, 5.4f);
        var right = InterfaceArtFixture.Quads(Set("Druck", Style with { Alignment = InterfaceTextAlignment.Right }, 200), 10.25f, 5.4f);
        var free = 200 - Width("Druck");
        Assert.AreEqual(left[0].Bounds.Left + free / 2, center[0].Bounds.Left, 0.001f);
        Assert.AreEqual(left[0].Bounds.Left + free, right[0].Bounds.Left, 0.001f);

        // All lines meet the pixels in the same way, although their distance is not whole.
        var lines = InterfaceArtFixture.Quads(Set("H\nH\nH", Style with { LineHeight = 1.33f }), 0, 5.4f);
        foreach (var quad in lines)
        {
            var distance = quad.Bounds.Top - lines[0].Bounds.Top;
            Assert.AreEqual(MathF.Round(distance), distance, 0.001f);
        }
    }

    [TestMethod]
    public void UnchangedTextDoesNoWorkAndChangedTextReusesItsMemory()
    {
        var text = new InterfaceText();
        var quads = new InterfaceQuad[64];
        string[] values = ["Sauerstoff 87 %", "Sauerstoff 86 %"];
        var style = Style with { EqualDigits = true };
        foreach (var value in values)
            Assert.IsTrue(text.Set(value, style, 100));
        text.Draw(quads, 0, 0, Vector4.One);
        var before = GC.GetAllocatedBytesForCurrentThread();
        var unchanged = 0;
        for (var round = 0; round < 100; round++)
        {
            text.Set(values[round & 1], style, 100);
            unchanged += text.Set(values[round & 1], style, 100) ? 0 : 1;
            text.Draw(quads, 0, 0, Vector4.One);
        }
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.AreEqual(0, allocated);
        Assert.AreEqual(100, unchanged);
        Assert.IsTrue(text.Set(values[1], style with { Size = 21 }, 100));
        Assert.IsTrue(text.Set(values[1], style with { Size = 21 }, 99));
    }

    [TestMethod]
    public void InvalidStylesAreRefused()
    {
        var text = new InterfaceText();
        Assert.ThrowsExactly<ArgumentNullException>(() => text.Set("a", default));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => text.Set("a", Style with { Size = 0 }));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => text.Set("a", Style with { Size = float.NaN }));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => text.Set("a", Style with { Tracking = float.NaN }));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => text.Set("a", Style with { MaximumLines = -1 }));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => text.Set("a", Style, float.NaN));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => text.Set("a", Style, -1));
        text.Set("ab", Style);
        Assert.ThrowsExactly<ArgumentException>(() => text.Draw(new InterfaceQuad[1], 0, 0, Vector4.One));
    }

    /// <summary>18 units are the smallest text of an interface, here at 100, 125, 150 and 200 percent.</summary>
    [TestMethod]
    [DataRow(18f)]
    [DataRow(22.5f)]
    [DataRow(27f)]
    [DataRow(36f)]
    public void SmallTextIsCloseToItsExactCoverage(float size)
    {
        const int width = 420, height = 52, finer = 12;
        var quads = InterfaceArtFixture.Quads(Set("Öffne 0689 Waage & ß", new(InterfaceArtFixture.Font, size)), 4, 4);
        var image = InterfaceArtFixture.Draw(quads, InterfaceArtFixture.Art.Atlas, width, height);
        for (var index = 0; index < quads.Length; index++)
        {
            var bounds = quads[index].Bounds;
            quads[index] = quads[index] with { Bounds = new(bounds.Left * finer, bounds.Top * finer, bounds.Right * finer, bounds.Bottom * finer) };
        }
        var fine = InterfaceArtFixture.Draw(quads, InterfaceArtFixture.Art.Atlas, width * finer, height * finer);
        var exact = new float[width * height];
        for (var index = 0; index < fine.Length; index++)
            exact[index / (width * finer) / finer * width + index % (width * finer) / finer] += fine[index] / (finer * finer);

        double error = 0, touched = 0;
        for (var index = 0; index < image.Length; index++)
        {
            if (image[index] == 0 && exact[index] == 0)
                continue;
            error += (image[index] - exact[index]) * (image[index] - exact[index]);
            touched++;
        }
        Assert.IsLessThan(0.045, Math.Sqrt(error / touched));
        Assert.AreEqual(1, image.Sum() / exact.Sum(), 0.01);

        // Stems between two pixels are as heavy as stems on one.
        var stems = InterfaceArtFixture.Quads(Set("llllllll", new(InterfaceArtFixture.Font, size)), 4, 4)
            .Select(quad => InterfaceArtFixture.Draw([quad], InterfaceArtFixture.Art.Atlas, width, height).Sum()).ToArray();
        Assert.IsLessThan(stems.Average() * 0.04f, stems.Max() - stems.Min());
    }

    private static InterfaceText Set(string value, InterfaceTextStyle style, float width = float.PositiveInfinity)
    {
        var text = new InterfaceText();
        Assert.IsTrue(text.Set(value, style, width));
        return text;
    }

    private static float Width(string value) => Set(value, Style).Width;
}
