using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using System.Text;

namespace Groundwork.Rendering.UserInterface;

/// <summary>A symbol from the atlas that keeps its proportions inside a square box.</summary>
public sealed class InterfaceIcon
{
    private readonly InterfaceRegion _source;
    private readonly InterfaceRectangle _shape;

    internal InterfaceIcon(string name, InterfaceRegion source, InterfaceRectangle shape) => (Name, _source, _shape) = (name, source, shape);

    public string Name { get; }

    /// <param name="left">Left edge of the box in window pixels.</param>
    /// <param name="top">Upper edge of the box in window pixels.</param>
    /// <param name="size">Width and height of the box in window pixels.</param>
    /// <param name="color">Premultiplied display color.</param>
    public InterfaceQuad Draw(float left, float top, float size, Vector4 color) => InterfaceQuad.Glyph(
        new(left + _shape.Left * size, top + _shape.Top * size, left + _shape.Right * size, top + _shape.Bottom * size), _source, color);
}

/// <summary>Fonts and icons that share one atlas, as eng/InterfaceAtlasCooker writes them.</summary>
public sealed class InterfaceArt
{
    public const int FormatVersion = 1;
    public const int MaximumFonts = 16, MaximumIcons = 1024, MaximumGlyphs = 4096, MaximumKerningPairs = 262144;
    internal const uint Magic = 0x49555747; // "GWUI"
    private const float MaximumLength = 16;
    private readonly Dictionary<string, InterfaceFont> _fonts;
    private readonly Dictionary<string, InterfaceIcon> _icons;

    private InterfaceArt(InterfaceAtlas atlas, Dictionary<string, InterfaceFont> fonts, Dictionary<string, InterfaceIcon> icons) =>
        (Atlas, _fonts, _icons) = (atlas, fonts, icons);

    public InterfaceAtlas Atlas { get; }
    public IReadOnlyCollection<InterfaceFont> Fonts => _fonts.Values;
    public IReadOnlyCollection<InterfaceIcon> Icons => _icons.Values;

    public bool TryGetFont(string name, [NotNullWhen(true)] out InterfaceFont? font) => _fonts.TryGetValue(name, out font);
    public bool TryGetIcon(string name, [NotNullWhen(true)] out InterfaceIcon? icon) => _icons.TryGetValue(name, out icon);

    /// <exception cref="InvalidDataException">The file is damaged or has another version.</exception>
    public static InterfaceArt Read(ReadOnlySpan<byte> file)
    {
        var reader = new Reader(file);
        if (reader.UInt32() != Magic || reader.UInt32() != FormatVersion)
            throw new InvalidDataException("The file is no interface art of this version.");
        int width = reader.Count(InterfaceAtlas.MaximumExtent), height = reader.Count(InterfaceAtlas.MaximumExtent);
        var range = reader.Length(0, InterfaceAtlas.MaximumDistanceRange);
        int fontCount = reader.Count(MaximumFonts), iconCount = reader.Count(MaximumIcons);
        if (width == 0 || height == 0 || range == 0)
            throw new InvalidDataException("The atlas is empty.");

        var fonts = new Dictionary<string, InterfaceFont>(StringComparer.Ordinal);
        for (var index = 0; index < fontCount; index++)
        {
            var font = ReadFont(ref reader, width, height);
            if (!fonts.TryAdd(font.Name, font))
                throw new InvalidDataException("Two fonts have the same name.");
        }
        var icons = new Dictionary<string, InterfaceIcon>(StringComparer.Ordinal);
        for (var index = 0; index < iconCount; index++)
        {
            var name = reader.Text();
            var source = reader.Region(width, height);
            if (!icons.TryAdd(name, new(name, source, reader.Shape())) || source.Width == 0)
                throw new InvalidDataException("An icon is empty or has the name of another one.");
        }
        return new(new(width, height, reader.Rest(width * height * InterfaceAtlas.BytesPerTexel), range), fonts, icons);
    }

    private static InterfaceFont ReadFont(ref Reader reader, int width, int height)
    {
        var name = reader.Text();
        var metrics = new InterfaceFontMetrics(Positive(ref reader), Positive(ref reader), Positive(ref reader), Positive(ref reader), Positive(ref reader));
        var glyphs = new InterfaceGlyph[reader.Count(MaximumGlyphs)];
        var last = -1;
        for (var index = 0; index < glyphs.Length; index++)
        {
            var character = reader.Count(0x10FFFF);
            if (character <= last)
                throw new InvalidDataException("The glyphs of a font are not in order.");
            last = character;
            glyphs[index] = new(character, Positive(ref reader), reader.Region(width, height), reader.Shape());
        }
        var pairs = reader.Count(MaximumKerningPairs);
        var kerning = new Dictionary<uint, float>(Math.Min(pairs, reader.Remaining / 8));
        for (var index = 0; index < pairs; index++)
        {
            var pair = reader.UInt32();
            if (pair >> 16 >= glyphs.Length || (pair & 0xffff) >= glyphs.Length || !kerning.TryAdd(pair, reader.Length(-MaximumLength, MaximumLength)))
                throw new InvalidDataException("A kerning pair of a font is invalid.");
        }
        var font = new InterfaceFont(name, metrics, glyphs, kerning);
        return font.Replacement >= 0 && font.Ellipsis >= 0 ? font
            : throw new InvalidDataException("A font needs a replacement glyph and an ellipsis.");

        static float Positive(ref Reader reader) => reader.Length(0, MaximumLength);
    }

    private ref struct Reader(ReadOnlySpan<byte> file)
    {
        private ReadOnlySpan<byte> _rest = file;

        internal readonly int Remaining => _rest.Length;

        internal uint UInt32() => BinaryPrimitives.ReadUInt32LittleEndian(Take(4));

        internal int Count(int maximum) => UInt32() is var value && value <= maximum ? (int)value
            : throw new InvalidDataException("A number in the interface art is too large.");

        internal float Length(float minimum, float maximum)
        {
            var value = BinaryPrimitives.ReadSingleLittleEndian(Take(4));
            return value >= minimum && value <= maximum ? value : throw new InvalidDataException("A length in the interface art is invalid.");
        }

        internal string Text()
        {
            var bytes = Take(Count(128));
            return bytes.Length > 0 ? Encoding.UTF8.GetString(bytes) : throw new InvalidDataException("A name is empty.");
        }

        internal InterfaceRegion Region(int width, int height)
        {
            var region = new InterfaceRegion(Count(width), Count(height), Count(width), Count(height));
            return region.Width <= width - region.Left && region.Height <= height - region.Top && region.Width == 0 == (region.Height == 0)
                ? region : throw new InvalidDataException("A region is outside of the atlas.");
        }

        internal InterfaceRectangle Shape()
        {
            var shape = new InterfaceRectangle(Side(ref this), Side(ref this), Side(ref this), Side(ref this));
            return shape.Width >= 0 && shape.Height >= 0 ? shape : throw new InvalidDataException("A shape is turned inside out.");

            static float Side(ref Reader reader) => reader.Length(-MaximumLength, MaximumLength);
        }

        internal ReadOnlySpan<byte> Rest(int length) => length == _rest.Length ? Take(length)
            : throw new InvalidDataException("The atlas does not have the declared size.");

        private ReadOnlySpan<byte> Take(int length)
        {
            if (length > _rest.Length)
                throw new InvalidDataException("The interface art ends too early.");
            var taken = _rest[..length];
            _rest = _rest[length..];
            return taken;
        }
    }
}
