using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Groundwork.InterfaceAtlasCooker;

/// <summary>The input of the cooker. File names are relative to the recipe.</summary>
internal sealed record Recipe
{
    /// <summary>Size of the em square and of the box of an icon in the atlas.</summary>
    public required int TexelsPerEm { get; init; }
    /// <summary>Distance in texels between the field values zero and one.</summary>
    public required int DistanceRange { get; init; }
    /// <summary>Width of the atlas. The height follows from the content.</summary>
    public required int Width { get; init; }
    public IReadOnlyList<FontRecipe> Fonts { get; init; } = [];
    public IReadOnlyList<ShapeRecipe> Icons { get; init; } = [];

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectNullableAnnotations = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
    };

    internal static Recipe Parse(ReadOnlySpan<byte> json)
    {
        var recipe = JsonSerializer.Deserialize<Recipe>(json, Options) ?? throw new InvalidDataException("The recipe is empty.");
        if (recipe.TexelsPerEm is < 16 or > 256 || recipe.DistanceRange is < 2 or > 32 || recipe.Width is < 64 or > 2048)
            throw new InvalidDataException("The recipe needs 16 to 256 texels per em, a distance range of 2 to 32 and a width of 64 to 2048.");
        return recipe;
    }
}

internal sealed record FontRecipe
{
    public required string Name { get; init; }
    public required string File { get; init; }
    public required string Source { get; init; }
    public required string License { get; init; }
    /// <summary>Code points such as "0020-007E" or "20AC".</summary>
    public required IReadOnlyList<string> Characters { get; init; }
    /// <summary>Shapes for characters that the font does not have, such as the symbols of keys. Their box stands on the
    /// baseline and is as high as a capital letter.</summary>
    public IReadOnlyList<ShapeRecipe> Symbols { get; init; } = [];

    internal SortedSet<int> ParseCharacters()
    {
        var characters = new SortedSet<int>();
        foreach (var range in Characters)
        {
            var ends = range.Split('-');
            int first = CodePoint(ends[0]), last = CodePoint(ends[^1]);
            if (ends.Length > 2 || first > last)
                throw new InvalidDataException($"The characters '{range}' are invalid.");
            for (var character = first; character <= last; character++)
                characters.Add(character);
        }
        return characters;
    }

    internal static int CodePoint(string text) =>
        int.TryParse(text, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var value) && System.Text.Rune.IsValid(value)
            ? value : throw new InvalidDataException($"The code point '{text}' is invalid.");
}

internal sealed record ShapeRecipe
{
    /// <summary>Name of an icon or code point of a symbol.</summary>
    public required string Name { get; init; }
    /// <summary>Path data of an SVG file.</summary>
    public required string Path { get; init; }
    /// <summary>Width and height of the view box.</summary>
    public required double Box { get; init; }
    /// <summary>Width of a round pen that follows the path. Without it the path is filled.</summary>
    public double? Stroke { get; init; }
    public required string Source { get; init; }
    public required string License { get; init; }

    internal Field Cook(double texels, double range)
    {
        if (!(Box is > 0 and <= 4096) || Stroke is { } pen && !(pen > 0 && pen <= Box))
            throw new InvalidDataException($"The box or stroke of '{Name}' is invalid.");
        try
        {
            return DistanceField.Create(SvgPath.Parse(Path, Stroke is null), texels / Box, range, Stroke)
                ?? throw new InvalidDataException("The path is empty.");
        }
        catch (InvalidDataException error)
        {
            throw new InvalidDataException($"{Name}: {error.Message}", error);
        }
    }
}
