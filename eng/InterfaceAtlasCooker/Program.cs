using System.Text.Json;
using Groundwork.InterfaceAtlasCooker;

if (args.Length != 2)
{
    Console.Error.WriteLine("Usage: InterfaceAtlasCooker <recipe.json> <new-output-directory>");
    return 2;
}

try
{
    var recipe = Path.GetFullPath(args[0]);
    var output = Path.TrimEndingDirectorySeparator(Path.GetFullPath(args[1]));
    if (Path.Exists(output))
        throw new IOException("Choose an output directory that does not exist yet.");
    var art = AtlasCooker.Cook(File.ReadAllBytes(recipe), file => File.ReadAllBytes(Path.Combine(Path.GetDirectoryName(recipe)!, file)));
    // A failure never leaves a directory with only one of both files.
    var staging = $"{output}.{Guid.NewGuid():N}";
    try
    {
        Directory.CreateDirectory(staging);
        File.WriteAllBytes(Path.Combine(staging, "interface.gwui"), art.File);
        File.WriteAllBytes(Path.Combine(staging, "manifest.json"), art.Manifest);
        Directory.Move(staging, output);
    }
    finally
    {
        if (Directory.Exists(staging))
            Directory.Delete(staging, recursive: true);
    }
    return 0;
}
catch (Exception error) when (error is IOException or InvalidDataException or JsonException or UnauthorizedAccessException or
    ArgumentOutOfRangeException or OverflowException or IndexOutOfRangeException)
{
    Console.Error.WriteLine($"Interface atlas rejected: {error.Message}");
    return 1;
}
