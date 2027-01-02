using System.Text.RegularExpressions;

namespace Groundwork.Rendering.Tests.Passes;

/// <summary>Keeps docs/architecture/depth-uses.md complete. Each line of the two rendering projects that reads, compares,
/// clears or writes depth, or that depends on its range, has to be counted there.</summary>
[TestClass]
public sealed partial class DepthUseTests
{
    private const string Table = "docs/architecture/depth-uses.md";
    private static readonly string[] Sources = ["src/Groundwork.Rendering", "src/Groundwork.Rendering.D3D12"];
    private static readonly string[] Changes = ["turns", "follows", "keeps"];

    private static readonly (string Kind, Regex Pattern)[] Kinds =
    [
        ("projection", Projection()), ("range", Planes()), ("matrix", Matrix()), ("state", State()), ("clear", Clear()),
        ("read", Read()), ("compare", Compare()), ("unproject", Unproject()), ("write", Write()),
    ];

    [TestMethod]
    public void EveryUseOfDepthIsInTheTable()
    {
        var root = Root();
        var found = new Dictionary<(string, string), List<int>>();
        foreach (var file in Sources.SelectMany(source => Directory.EnumerateFiles(Path.Combine(root, source), "*", SearchOption.AllDirectories)))
        {
            var name = Path.GetRelativePath(Path.Combine(root, "src"), file).Replace('\\', '/');
            if (!IsSource(name)) continue;
            var number = 0;
            foreach (var line in File.ReadLines(file))
            {
                number++;
                foreach (var kind in Classify(line))
                {
                    if (!found.TryGetValue((name, kind), out var lines)) found.Add((name, kind), lines = []);
                    lines.Add(number);
                }
            }
        }

        var errors = new List<string>();
        var listed = new HashSet<(string, string)>();
        foreach (var row in Rows(root))
        {
            if (!listed.Add((row.File, row.Kind))) errors.Add($"{row.File}: '{row.Kind}' is listed twice.");
            var lines = found.GetValueOrDefault((row.File, row.Kind)) ?? [];
            if (lines.Count != row.Lines)
                errors.Add($"{row.File}: '{row.Kind}' is listed with {row.Lines} lines, but there are {lines.Count}: {string.Join(", ", lines)}.");
        }
        errors.AddRange(found.Where(use => !listed.Contains(use.Key))
            .Select(use => $"{use.Key.Item1}: '{use.Key.Item2}' is not listed. Lines: {string.Join(", ", use.Value)}."));
        errors.Sort(StringComparer.Ordinal);
        Assert.IsEmpty(errors, $"Depth is used in a way that {Table} does not describe. Say there what happens when the range " +
            $"turns, and correct the number of lines.{Environment.NewLine}{string.Join(Environment.NewLine, errors)}");
    }

    [TestMethod]
    public void EveryRowSaysWhatHappensAndNamesATest()
    {
        var root = Root();
        var tests = Directory.EnumerateFiles(Path.Combine(root, "tests"), "*Tests*.cs", SearchOption.AllDirectories)
            .Select(Path.GetFileNameWithoutExtension).ToHashSet(StringComparer.Ordinal);
        var rows = Rows(root);
        Assert.IsGreaterThan(50, rows.Count);
        foreach (var row in rows)
        {
            Assert.Contains(row.Change, Changes, $"{row.File}: '{row.Kind}'");
            Assert.IsTrue(File.Exists(Path.Combine(root, "src", row.File)), row.File);
            Assert.IsFalse(string.IsNullOrWhiteSpace(row.Use), $"{row.File}: '{row.Kind}'");
            Assert.Contains(row.Test, tests, $"{row.File}: '{row.Kind}'");
        }
    }

    [TestMethod]
    [DataRow("float depth = SceneDepth.Load(int3(pixel, 0));", "read")]
    [DataRow("Texture2D<float> SmokeDepth : register(t3);", "read")]
    [DataRow("_device->CreateShaderResourceView(_depth, &depth, view);", "read")]
    [DataRow("RecordTransition(commands, _depth, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_DEPTH_WRITE,", "read")]
    [DataRow("if (depth == 1) return true;", "compare")]
    [DataRow("return sceneDepth < 1f ? 0 : 1;", "compare")]
    [DataRow("if (OpticalDepth.Load(int3(pixel, 0)) != 1) continue;", "read,compare")]
    [DataRow("return SceneDepth.Load(place) == 1;", "read,compare")]
    [DataRow("float metres = DepthOffset / (DepthScale - depth);", "unproject")]
    [DataRow("float PS() : SV_Depth", "write")]
    [DataRow("vertex.Position = float4(vertex.Screen, 1, 1);", "write")]
    [DataRow("DepthFunc = D3D12_COMPARISON_FUNC.D3D12_COMPARISON_FUNC_LESS,", "state")]
    [DataRow("commands->ClearDepthStencilView(handle, flags, 1, 0, 0, null);", "clear")]
    [DataRow("ClearFrameDepth(commands, dsv, damage, MathF.BitDecrement(1));", "clear")]
    [DataRow("var lens = Matrix4x4.CreatePerspectiveFieldOfView(angle, 1, scene.NearPlane, scene.FarPlane);", "projection,range")]
    [DataRow("var far = lens.M43 / (1 + lens.M33);", "matrix")]
    [DataRow("// A depth == 1 in a comment is no use.", "")]
    [DataRow("float2 viewDepth = 0;", "")]
    [DataRow("if (layer.OpticalDepth <= 0) continue;", "")]
    [DataRow("layout.Footprint.Depth != 1 ||", "")]
    public void UsesAreRecognized(string line, string kinds) => Assert.AreEqual(kinds, string.Join(',', Classify(line)));

    private static bool IsSource(string name) =>
        (name.EndsWith(".cs", StringComparison.Ordinal) || name.EndsWith(".hlsl", StringComparison.Ordinal) ||
            name.EndsWith(".hlsli", StringComparison.Ordinal)) &&
        !name.Contains(".generated.", StringComparison.Ordinal) && !name.Contains("/obj/", StringComparison.Ordinal) &&
        !name.Contains("/bin/", StringComparison.Ordinal);

    private static IEnumerable<string> Classify(string line)
    {
        var comment = line.IndexOf("//", StringComparison.Ordinal);
        var code = comment < 0 ? line : line[..comment];
        return Kinds.Where(kind => kind.Pattern.IsMatch(code)).Select(kind => kind.Kind);
    }

    private static List<(string File, string Kind, int Lines, string Change, string Use, string Test)> Rows(string root)
    {
        var rows = new List<(string, string, int, string, string, string)>();
        foreach (var line in File.ReadLines(Path.Combine(root, Table)))
        {
            if (!line.StartsWith("| `", StringComparison.Ordinal)) continue;
            var cells = line.Trim('|', ' ').Split('|', StringSplitOptions.TrimEntries);
            Assert.HasCount(6, cells, line);
            rows.Add(("Groundwork." + cells[0].Trim('`'), cells[1],
                int.Parse(cells[2], System.Globalization.CultureInfo.InvariantCulture), cells[3], cells[4], cells[5].Trim('`')));
        }
        return rows;
    }

    private static string Root()
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
            if (File.Exists(Path.Combine(folder.FullName, "Groundwork.slnx"))) return folder.FullName;
        throw new DirectoryNotFoundException("The tests run outside of the repository.");
    }

    [GeneratedRegex(@"\bCreate(?:Perspective|Orthographic)\w*\(")] private static partial Regex Projection();
    [GeneratedRegex(@"\b(?:Near|Far)Plane\b")] private static partial Regex Planes();
    [GeneratedRegex(@"\.M[34]3\b")] private static partial Regex Matrix();
    [GeneratedRegex(@"\b(?:DepthFunc|DepthBias|SlopeScaledDepthBias)\s*=|D3D12_VIEWPORT\b.*\bM(?:in|ax)Depth\b")] private static partial Regex State();
    [GeneratedRegex(@"\bClearDepthStencilView\(|\bClearFrameDepth\(|\bBitDecrement\(1f?\)|\bDepthStencil\.Depth\s*=")] private static partial Regex Clear();
    [GeneratedRegex(@"(?:View|Srv|Transition|Record)\([^;]*\b_depth\b|\b(?:Optical|Scene|Near|Far)Depth\.(?:Load|Sample|Gather)|\bTexture2D<float>\s+\w*Depth\b")]
    private static partial Regex Read();
    [GeneratedRegex(@"(?<!\bFootprint\.)\b(?<!\.(?=Optical))\w*[dD]epth\s*(?:==|!=|<=?|>=?)\s*[01]f?(?![\w.])|\b\w*Depth\.\w+\(.*\)(?:\.\w+)?\s*(?:==|!=|<=?|>=?)\s*[01]f?(?![\w.])")]
    private static partial Regex Compare();
    [GeneratedRegex(@"\b(?:VolumeDepthProjection|DepthScale|DepthOffset|OpticalParameters\.[xy])\b")] private static partial Regex Unproject();
    [GeneratedRegex(@"\bSV_Depth\b|\bLastDepth\b|\b0x3f7fffffu?\b|\bPosition\.z\s*=[^=]|\bPosition\s*=\s*float4\([^;]*,\s*[01]\s*,\s*1\)")]
    private static partial Regex Write();
}
