using System.Numerics;
using System.Text;

namespace Groundwork.Rendering.UserInterface;

public enum InterfaceTextAlignment : byte { Left, Center, Right }

/// <summary>How an <see cref="InterfaceText"/> sets its characters.</summary>
/// <param name="Font">Font with all glyphs.</param>
/// <param name="Size">Size of the em square in window pixels, after the scale of display and player.</param>
public readonly record struct InterfaceTextStyle(InterfaceFont Font, float Size)
{
    public InterfaceTextAlignment Alignment { get; init; }

    /// <summary>Gives all digits the same width, so a changing number does not move.</summary>
    public bool EqualDigits { get; init; }

    /// <summary>Additional space between two characters as a part of the size.</summary>
    public float Tracking { get; init; }

    /// <summary>Distance between two baselines as a part of the size. Zero takes the one of the font.</summary>
    public float LineHeight { get; init; }

    /// <summary>Shortens the text with an ellipsis after this many lines. Zero sets no limit.</summary>
    public int MaximumLines { get; init; }
}

/// <summary>
/// One text that is measured, broken into lines and placed. A host keeps an instance for each label. Setting the same text
/// again does no work, and a changed one reuses the memory. An instance belongs to one thread at a time.
/// </summary>
public sealed class InterfaceText
{
    private struct Placed
    {
        internal int Glyph;
        internal float Left;
        // Right edge without tracking.
        internal float Right;
    }

    private struct Line
    {
        internal int Start, End;
        internal float Width;
    }

    private char[] _text = [];
    private int _length = -1;
    private InterfaceTextStyle _style;
    private float _maximumWidth;
    private Placed[] _glyphs = [];
    private int _count;
    private Line[] _lines = new Line[1];

    /// <summary>Width of the longest line in window pixels, without spaces at its end.</summary>
    public float Width { get; private set; }

    /// <summary>Height of all lines in window pixels. An empty text is one line high.</summary>
    public float Height { get; private set; }

    public int LineCount { get; private set; }

    /// <summary>Quads that <see cref="Draw"/> writes.</summary>
    public int QuadCount { get; private set; }

    /// <summary>True when an ellipsis replaces the end of the text.</summary>
    public bool IsShortened { get; private set; }

    /// <summary>Characters without a glyph. Each of them shows the replacement box of the font.</summary>
    public int MissingCharacters { get; private set; }

    /// <summary>The first character without a glyph, for the log of the host.</summary>
    public Rune? FirstMissingCharacter { get; private set; }

    /// <summary>Sets the text. A line ends at a line feed, or at a space or hyphen before the maximum width. A word that is
    /// wider than a whole line breaks anywhere.</summary>
    /// <param name="text">Composed characters, as in "ä" instead of "a" and a combining diaeresis.</param>
    /// <param name="style">Font, size and alignment.</param>
    /// <param name="maximumWidth">Width of the box in window pixels. Infinity never breaks a line.</param>
    /// <returns>False when nothing changed.</returns>
    public bool Set(ReadOnlySpan<char> text, in InterfaceTextStyle style, float maximumWidth = float.PositiveInfinity)
    {
        if (_length == text.Length && maximumWidth == _maximumWidth && style == _style && text.SequenceEqual(_text.AsSpan(0, _length)))
            return false;
        ArgumentNullException.ThrowIfNull(style.Font, nameof(style));
        if (!(style.Size is > 0 and <= 4096 && MathF.Abs(style.Tracking) <= 1 && style.LineHeight is >= 0 and <= 16 && style.MaximumLines >= 0))
            throw new ArgumentOutOfRangeException(nameof(style));
        if (!(maximumWidth >= 0))
            throw new ArgumentOutOfRangeException(nameof(maximumWidth));
        if (_text.Length < text.Length)
            _text = new char[Math.Max(text.Length, _text.Length * 2)];
        text.CopyTo(_text);
        (_length, _style, _maximumWidth) = (text.Length, style, maximumWidth);
        Arrange();
        return true;
    }

    /// <summary>Writes the glyphs of the text. Baselines lie on whole pixels, so all lines look the same.</summary>
    /// <param name="target">Room for <see cref="QuadCount"/> quads.</param>
    /// <param name="left">Left edge of the box in window pixels.</param>
    /// <param name="top">Upper edge of the box in window pixels.</param>
    /// <param name="color">Premultiplied display color.</param>
    /// <param name="clip">Hides every pixel whose center is outside.</param>
    /// <returns>The number of quads.</returns>
    public int Draw(Span<InterfaceQuad> target, float left, float top, Vector4 color, InterfaceRectangle? clip = null)
    {
        if (target.Length < QuadCount)
            throw new ArgumentException("The target is too short for the text.", nameof(target));
        if (QuadCount == 0)
            return 0;
        var font = _style.Font;
        var size = _style.Size;
        var lineHeight = Height / LineCount;
        // The box of the font lies in the middle of its line.
        var baseline = top + (lineHeight + (font.Ascent - font.Descent) * size) / 2;
        var box = float.IsFinite(_maximumWidth) ? _maximumWidth : Width;
        var written = 0;
        for (var number = 0; number < LineCount; number++)
        {
            var line = _lines[number];
            var x = left + _style.Alignment switch
            {
                InterfaceTextAlignment.Center => (box - line.Width) / 2,
                InterfaceTextAlignment.Right => box - line.Width,
                _ => 0
            };
            var y = MathF.Floor(baseline + number * lineHeight + 0.5f);
            for (var index = line.Start; index < line.End; index++)
            {
                ref readonly var glyph = ref font[_glyphs[index].Glyph];
                if (glyph.Source.Width == 0)
                    continue;
                var pen = x + _glyphs[index].Left;
                var shape = glyph.Shape;
                target[written++] = InterfaceQuad.Glyph(new(pen + shape.Left * size, y + shape.Top * size, pen + shape.Right * size, y + shape.Bottom * size),
                    glyph.Source, color) with { Clip = clip };
            }
        }
        return written;
    }

    private void Arrange()
    {
        (_count, LineCount, QuadCount, Width, IsShortened, MissingCharacters, FirstMissingCharacter) = (0, 0, 0, 0, false, 0, null);
        // Positions are sums of rounded numbers. A box with exactly the measured width must still fit.
        var limit = _maximumWidth + _style.Size / 256;
        int start = 0, breakAt = 0;
        float pen = 0, inkEnd = 0, breakWidth = 0;
        int previous = -1, previousCharacter = 0;
        foreach (var rune in _text.AsSpan(0, _length).EnumerateRunes())
        {
            var character = rune.Value;
            if (character == '\r')
                continue;
            if (character == '\n')
            {
                if (IsLastLine)
                {
                    IsShortened = true;
                    break;
                }
                EndLine(_count, inkEnd);
                (start, breakAt, pen, inkEnd, previous, previousCharacter) = (_count, _count, 0, 0, -1, 0);
                continue;
            }

            if (character == '\t')
                character = ' ';
            var glyph = _style.Font.Find(character);
            if (glyph < 0 || glyph == _style.Font.Replacement)
            {
                glyph = _style.Font.Replacement;
                FirstMissingCharacter ??= rune;
                MissingCharacters++;
            }
            var placed = Place(glyph, character, pen, previous, previousCharacter, out var next);
            if (character != ' ' && placed.Right > limit && _count > start)
            {
                if (IsLastLine)
                {
                    IsShortened = true;
                    break;
                }
                if (breakAt > start)
                {
                    // The word moves to the next line with everything that is already placed.
                    EndLine(breakAt, breakWidth);
                    var shift = breakAt < _count ? _glyphs[breakAt].Left : placed.Left;
                    for (var index = breakAt; index < _count; index++)
                    {
                        _glyphs[index].Left -= shift;
                        _glyphs[index].Right -= shift;
                    }
                    start = breakAt;
                    placed.Left -= shift;
                    placed.Right -= shift;
                    next -= shift;
                }
                if (placed.Right > limit && _count > start)
                {
                    if (IsLastLine)
                    {
                        IsShortened = true;
                        break;
                    }
                    EndLine(_count, _glyphs[_count - 1].Right);
                    start = breakAt = _count;
                    placed = Place(glyph, character, 0, -1, 0, out next);
                }
            }

            Add(placed);
            pen = next;
            if (character == ' ')
                (breakAt, breakWidth) = (_count, inkEnd);
            else
            {
                inkEnd = placed.Right;
                if (character == '-' && Rune.IsLetter(new(previousCharacter)))
                    (breakAt, breakWidth) = (_count, inkEnd);
            }
            (previous, previousCharacter) = (glyph, character);
        }
        if (IsShortened)
            inkEnd = Shorten(start, limit);
        EndLine(_count, inkEnd);

        Height = LineCount * _style.Size * (_style.LineHeight > 0 ? _style.LineHeight : _style.Font.LineHeight);
        for (var index = 0; index < _count; index++)
            if (_style.Font[_glyphs[index].Glyph].Source.Width > 0)
                QuadCount++;
    }

    private bool IsLastLine => _style.MaximumLines > 0 && LineCount == _style.MaximumLines - 1;

    private Placed Place(int glyph, int character, float pen, int previous, int previousCharacter, out float next)
    {
        var font = _style.Font;
        ref readonly var shape = ref font[glyph];
        float advance = shape.Advance, inset = 0;
        bool isDigit = character is >= '0' and <= '9', followsDigit = previousCharacter is >= '0' and <= '9';
        if (_style.EqualDigits && isDigit)
            (advance, inset) = (font.DigitAdvance, (font.DigitAdvance - shape.Advance) / 2);
        // Kerning differs between digits, so next to one of them it would move the number again.
        if (previous >= 0 && !(_style.EqualDigits && (isDigit || followsDigit)))
            pen += font.Kerning(previous, glyph) * _style.Size;
        var right = pen + advance * _style.Size;
        next = right + _style.Tracking * _style.Size;
        return new() { Glyph = glyph, Left = pen + inset * _style.Size, Right = right };
    }

    // Removes characters from the last line until the ellipsis fits.
    private float Shorten(int start, float limit)
    {
        var font = _style.Font;
        while (true)
        {
            while (_count > start && font[_glyphs[_count - 1].Glyph].Source.Width == 0)
                _count--;
            var end = _count > start ? _glyphs[_count - 1].Right + _style.Tracking * _style.Size : 0;
            var ellipsis = Place(font.Ellipsis, InterfaceFont.EllipsisCharacter, end, -1, 0, out _);
            if (ellipsis.Right <= limit || _count == start)
            {
                Add(ellipsis);
                return ellipsis.Right;
            }
            _count--;
        }
    }

    private void Add(Placed placed)
    {
        if (_count == _glyphs.Length)
            Array.Resize(ref _glyphs, Math.Max(16, _count * 2));
        _glyphs[_count++] = placed;
    }

    private void EndLine(int end, float width)
    {
        if (LineCount == _lines.Length)
            Array.Resize(ref _lines, LineCount * 2);
        _lines[LineCount] = new() { Start = LineCount > 0 ? _lines[LineCount - 1].End : 0, End = end, Width = width };
        LineCount++;
        Width = MathF.Max(Width, width);
    }
}
