using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Groundwork.Rendering.UserInterface;

namespace Groundwork.InterfaceAtlasCooker;

/// <summary>The finished file, and a description of what went into it.</summary>
internal sealed record CookedArt(byte[] File, byte[] Manifest);

internal static class AtlasCooker
{
    /// <summary>Changes whenever the same recipe gives other bytes.</summary>
    internal const int Version = 1;

    private static readonly JsonSerializerOptions ManifestOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        NewLine = "\n",
    };

    private sealed class Shape(Field? field)
    {
        internal Field? Field { get; } = field;
        internal int Left, Top;
    }

    private sealed record Glyph(int Character, int Index, float Advance, Shape Shape, double Lift);

    private sealed record Font(FontRecipe Recipe, TrueTypeFont Data, string Hash, List<Glyph> Glyphs, List<(uint Pair, float Change)> Kerning);

    /// <param name="recipeFile">The recipe as UTF-8 JSON.</param>
    /// <param name="open">Returns the bytes of a file that the recipe names.</param>
    internal static CookedArt Cook(byte[] recipeFile, Func<string, byte[]> open)
    {
        var recipe = Recipe.Parse(recipeFile);
        var fonts = recipe.Fonts.Select(font => CookFont(font, recipe, open(font.File))).ToList();
        var icons = recipe.Icons.Select(icon => (Recipe: icon, Shape: new Shape(icon.Cook(recipe.TexelsPerEm, recipe.DistanceRange)))).ToList();
        var shapes = fonts.SelectMany(font => font.Glyphs).Select(glyph => glyph.Shape).Concat(icons.Select(icon => icon.Shape)).ToList();
        var height = Pack(shapes, recipe.Width);

        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.UTF8);
        writer.Write(InterfaceArt.Magic);
        writer.Write(InterfaceArt.FormatVersion);
        writer.Write(recipe.Width);
        writer.Write(height);
        writer.Write((float)recipe.DistanceRange);
        writer.Write(fonts.Count);
        writer.Write(icons.Count);
        foreach (var font in fonts)
            WriteFont(writer, font, recipe.TexelsPerEm);
        foreach (var (icon, shape) in icons)
        {
            WriteText(writer, icon.Name);
            WriteShape(writer, shape, recipe.TexelsPerEm, 0);
        }
        writer.Write(Texels(shapes, recipe.Width, height));
        var file = stream.ToArray();
        // The engine reads every file once before it leaves the cooker.
        InterfaceArt.Read(file);

        var manifest = new
        {
            tool = "Groundwork.InterfaceAtlasCooker",
            toolVersion = Version,
            formatVersion = InterfaceArt.FormatVersion,
            recipeSha256 = Hash(recipeFile),
            outputSha256 = Hash(file),
            atlas = new { width = recipe.Width, height, recipe.TexelsPerEm, recipe.DistanceRange },
            fonts = fonts.Select(font => new
            {
                font.Recipe.Name, font.Recipe.Source, font.Recipe.License, sha256 = font.Hash,
                glyphs = font.Glyphs.Count, kerningPairs = font.Kerning.Count,
            }),
            shapes = recipe.Fonts.SelectMany(font => font.Symbols).Concat(recipe.Icons)
                .Select(shape => new { shape.Name, shape.Source, shape.License }),
        };
        return new(file, [.. JsonSerializer.SerializeToUtf8Bytes(manifest, ManifestOptions), (byte)'\n']);
    }

    private static Font CookFont(FontRecipe recipe, Recipe settings, byte[] file)
    {
        var data = new TrueTypeFont(file);
        double units = data.UnitsPerEm, scale = settings.TexelsPerEm / units;
        var characters = recipe.ParseCharacters();
        characters.Add(InterfaceFont.EllipsisCharacter);
        characters.Remove(InterfaceFont.ReplacementCharacter);
        var glyphs = new List<Glyph>();
        var capHeight = (data.CapHeight > 0 ? data.CapHeight : data.Ascent * 0.7) / units;
        foreach (var symbol in recipe.Symbols)
        {
            var character = FontRecipe.CodePoint(symbol.Name);
            characters.Remove(character);
            glyphs.Add(new(character, -1, (float)(capHeight * 1.1), new(symbol.Cook(settings.TexelsPerEm * capHeight, settings.DistanceRange)), capHeight));
        }
        var missing = characters.Where(character => data.Glyph(character) == 0).ToList();
        if (missing.Count > 0)
            throw new InvalidDataException($"{recipe.Name} has no glyphs for {string.Join(", ", missing.Select(character => $"{character:X4}"))}.");
        foreach (var character in characters)
        {
            var index = data.Glyph(character);
            glyphs.Add(new(character, index, (float)(data.Advance(index) / units), new(CookGlyph(character, index)), 0));
        }
        glyphs.Add(Replacement(capHeight, settings));
        glyphs.Sort((left, right) => left.Character.CompareTo(right.Character));
        if (glyphs.Zip(glyphs.Skip(1)).Any(pair => pair.First.Character == pair.Second.Character))
            throw new InvalidDataException($"{recipe.Name} has two symbols for one character.");

        var kerning = new List<(uint, float)>();
        for (var left = 0; left < glyphs.Count; left++)
        for (var right = 0; right < glyphs.Count; right++)
            if (glyphs[left].Index >= 0 && glyphs[right].Index >= 0 && data.Kerning(glyphs[left].Index, glyphs[right].Index) is not 0 and var change)
                kerning.Add((InterfaceFont.Pair(left, right), (float)(change / units)));
        return new(recipe, data, Hash(file), glyphs, kerning);

        Field? CookGlyph(int character, int index)
        {
            try
            {
                return DistanceField.Create(data.Outline(index), scale, settings.DistanceRange);
            }
            catch (InvalidDataException error)
            {
                throw new InvalidDataException($"{recipe.Name}, character {character:X4}: {error.Message}", error);
            }
        }
    }

    // An upright box as high as a capital letter. It looks the same in every font.
    private static Glyph Replacement(double height, Recipe settings)
    {
        double width = height * 0.6, line = height * 0.1;
        var outline = new Outline();
        Box(0, 0, width, -height);
        // The opposite direction cuts a hole.
        Box(width - line, -line, line, line - height);
        return new(InterfaceFont.ReplacementCharacter, -1, (float)(width * 1.25),
            new(DistanceField.Create(outline, settings.TexelsPerEm, settings.DistanceRange)), 0);

        void Box(double start, double bottom, double end, double top)
        {
            outline.Move(new(start, bottom));
            outline.Line(new(end, bottom));
            outline.Line(new(end, top));
            outline.Line(new(start, top));
            outline.Close();
        }
    }

    // Rows of falling height. The filter of the engine stays inside a region, so the shapes may touch.
    private static int Pack(List<Shape> shapes, int width)
    {
        int left = 0, top = 0, row = 0;
        foreach (var shape in shapes.Where(shape => shape.Field is not null).OrderByDescending(shape => shape.Field!.Height).ThenByDescending(shape => shape.Field!.Width))
        {
            var field = shape.Field!;
            if (field.Width > width)
                throw new InvalidDataException("A shape is wider than the atlas.");
            if (left + field.Width > width)
                (left, top, row) = (0, top + row, 0);
            (shape.Left, shape.Top) = (left, top);
            left += field.Width;
            row = Math.Max(row, field.Height);
        }
        var height = Math.Max(1, top + row);
        return height <= InterfaceAtlas.MaximumExtent ? height
            : throw new InvalidDataException($"The atlas needs {height} rows, but {InterfaceAtlas.MaximumExtent} is the limit. Choose fewer texels per em or a larger width.");
    }

    private static byte[] Texels(List<Shape> shapes, int width, int height)
    {
        var texels = new byte[width * height * InterfaceAtlas.BytesPerTexel];
        foreach (var shape in shapes)
        {
            if (shape.Field is not { } field)
                continue;
            for (var y = 0; y < field.Height; y++)
            for (var x = 0; x < field.Width; x++)
                field.Texels.AsSpan((y * field.Width + x) * 3, 3)
                    .CopyTo(texels.AsSpan(((shape.Top + y) * width + shape.Left + x) * InterfaceAtlas.BytesPerTexel));
        }
        return texels;
    }

    private static void WriteFont(BinaryWriter writer, Font font, int texelsPerEm)
    {
        var data = font.Data;
        WriteText(writer, font.Recipe.Name);
        foreach (var length in (ReadOnlySpan<int>)[data.Ascent, data.Descent, data.Ascent + data.Descent + data.LineGap, data.CapHeight, data.XHeight])
            writer.Write((float)length / data.UnitsPerEm);
        writer.Write(font.Glyphs.Count);
        foreach (var glyph in font.Glyphs)
        {
            writer.Write(glyph.Character);
            writer.Write(glyph.Advance);
            WriteShape(writer, glyph.Shape, texelsPerEm, glyph.Lift);
        }
        writer.Write(font.Kerning.Count);
        foreach (var (pair, change) in font.Kerning)
        {
            writer.Write(pair);
            writer.Write(change);
        }
    }

    private static void WriteShape(BinaryWriter writer, Shape shape, int texelsPerEm, double lift)
    {
        var field = shape.Field;
        writer.Write(shape.Left);
        writer.Write(shape.Top);
        writer.Write(field?.Width ?? 0);
        writer.Write(field?.Height ?? 0);
        double scale = texelsPerEm;
        writer.Write(field is null ? 0 : (float)(field.Left / scale));
        writer.Write(field is null ? 0 : (float)(field.Top / scale - lift));
        writer.Write(field is null ? 0 : (float)((field.Left + field.Width) / scale));
        writer.Write(field is null ? 0 : (float)((field.Top + field.Height) / scale - lift));
    }

    private static void WriteText(BinaryWriter writer, string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        writer.Write(bytes.Length);
        writer.Write(bytes);
    }

    private static string Hash(byte[] data) => Convert.ToHexStringLower(SHA256.HashData(data));
}
