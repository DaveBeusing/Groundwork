namespace Groundwork.LooseBodyPrototype;

/// <summary>Pure pre-dispatch validation; option values cannot masquerade as modes.</summary>
internal static class FleetReferenceMeshArguments
{
    public static void Validate(string[] arguments)
    {
        if (Array.IndexOf(arguments, "--reference-mesh") < 0) return;
        bool reference = false, verification = false, output = false;
        for (int index = 0; index < arguments.Length; index++)
        {
            switch (arguments[index])
            {
                case "--reference-mesh" when !reference:
                    reference = true;
                    break;
                case "--verify-only" when !verification:
                    verification = true;
                    break;
                case "--output" when !output && index + 1 < arguments.Length:
                    string path = arguments[++index];
                    if (string.IsNullOrWhiteSpace(path) || path.StartsWith("--", StringComparison.Ordinal))
                        throw InvalidArguments();
                    output = true;
                    break;
                default:
                    throw InvalidArguments();
            }
        }
        if (!reference || !verification) throw InvalidArguments();
    }

    private static ArgumentException InvalidArguments() => new(
        "Reference mesh requires exactly one --verify-only, plus optional --output path only; timing modes remain blocked until contact qualification passes.");
}
