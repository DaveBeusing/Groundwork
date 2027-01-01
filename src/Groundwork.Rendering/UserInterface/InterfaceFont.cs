using System.Text;

namespace Groundwork.Rendering.UserInterface;

/// <summary>Glyphs, advances and kerning of one font in an <see cref="InterfaceArt"/>. All lengths are parts of the text size.</summary>
public sealed class InterfaceFont
{
    internal const int ReplacementCharacter = 0xFFFD, EllipsisCharacter = 0x2026;
    private const int DirectCharacters = 0x180;
    private readonly InterfaceGlyph[] _glyphs;
    private readonly Dictionary<int, int> _characters = [];
    private readonly short[] _direct = new short[DirectCharacters];
    private readonly Dictionary<uint, float> _kerning;

    /// <param name="name">Name from the recipe.</param>
    /// <param name="metrics">Lengths that hold for the whole font.</param>
    /// <param name="glyphs">Glyphs in the order of their characters.</param>
    /// <param name="kerning">Changes of the advance, by the indices of both glyphs.</param>
    internal InterfaceFont(string name, in InterfaceFontMetrics metrics, InterfaceGlyph[] glyphs, Dictionary<uint, float> kerning)
    {
        (Name, _glyphs, _kerning) = (name, glyphs, kerning);
        (Ascent, Descent, LineHeight) = (metrics.Ascent, metrics.Descent, metrics.LineHeight);
        (CapHeight, XHeight) = (metrics.CapHeight, metrics.XHeight);
        _direct.AsSpan().Fill(-1);
        for (var index = 0; index < glyphs.Length; index++)
        {
            var glyph = glyphs[index];
            _characters.Add(glyph.Character, index);
            if (glyph.Character < DirectCharacters)
                _direct[glyph.Character] = (short)index;
            if (glyph.Character is >= '0' and <= '9')
                DigitAdvance = MathF.Max(DigitAdvance, glyph.Advance);
        }
        Replacement = Find(ReplacementCharacter);
        Ellipsis = Find(EllipsisCharacter);
    }

    public string Name { get; }
    /// <summary>Height of the font above the baseline.</summary>
    public float Ascent { get; }
    /// <summary>Depth of the font below the baseline.</summary>
    public float Descent { get; }
    /// <summary>Distance between two baselines that the font suggests.</summary>
    public float LineHeight { get; }
    public float CapHeight { get; }
    public float XHeight { get; }

    public bool Contains(Rune character) => Find(character.Value) >= 0;

    /// <summary>The widest digit.</summary>
    internal float DigitAdvance { get; }
    internal int Replacement { get; }
    internal int Ellipsis { get; }

    internal ref readonly InterfaceGlyph this[int index] => ref _glyphs[index];

    /// <returns>A negative index for a character without a glyph.</returns>
    internal int Find(int character) =>
        character < DirectCharacters ? _direct[character] : _characters.GetValueOrDefault(character, -1);

    internal float Kerning(int left, int right) => _kerning.GetValueOrDefault(Pair(left, right));

    internal static uint Pair(int left, int right) => (uint)left << 16 | (uint)right;
}

internal readonly record struct InterfaceFontMetrics(float Ascent, float Descent, float LineHeight, float CapHeight, float XHeight);

/// <param name="Character">Unicode code point.</param>
/// <param name="Advance">Distance to the next glyph.</param>
/// <param name="Source">Region in the atlas. It is empty for a space.</param>
/// <param name="Shape">Place of the region relative to the pen on the baseline.</param>
internal readonly record struct InterfaceGlyph(int Character, float Advance, InterfaceRegion Source, InterfaceRectangle Shape);
