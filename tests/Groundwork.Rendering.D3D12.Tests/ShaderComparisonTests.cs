using System.Reflection;
using System.Text.RegularExpressions;

namespace Groundwork.Rendering.D3D12.Tests;

[TestClass]
public sealed class ShaderComparisonTests
{
    public TestContext TestContext { get; set; } = null!;

    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    public async Task ShaderComparisonRun()
    {
        var wanted = new Regex("^Warp(GroundTextures|TerrainGrain|LampsOn|LampsLight|SceneOutputWetGround(Changes|Matches|Puddles)|PropSurfaces|PropSunlight|VolumeAuroraSceneOutputEffectTiming|VolumeAuroraSceneOutputBounced|.*Snow.*Ground)");
        var different = 0;
        foreach (var method in typeof(PresentationSmokeTests).GetMethods().Where(method => method.GetCustomAttribute<TestMethodAttribute>() is not null && wanted.IsMatch(method.Name))
            .OrderBy(method => method.Name.Contains("Timing") ? 1 : 0))
        {
            var rows = method.GetCustomAttributes<DataRowAttribute>().Select(row => row.Data).DefaultIfEmpty([]).ToArray();
            foreach (var row in rows)
            {
                var name = $"{method.Name}({string.Join(", ", row!)})";
                var (before, beforeTime) = await Run(method, row!, old: true, name);
                var (after, afterTime) = await Run(method, row!, old: false, name);
                var line = $"COMPARE {name}: {before.Count}/{after.Count} images";
                var changed = Compare(before, after);
                line += $", {changed}; terrain pipelines {beforeTime} -> {afterTime}";
                if (changed.Images > 0 || before.Count != after.Count)
                {
                    different++;
                    var (again, _) = await Run(method, row!, old: true, name);
                    line += $"; CONTROL old against old {Compare(before, again)}";
                }
                Console.WriteLine(line);
                TestContext.WriteLine(line);
            }
        }
        TestContext.WriteLine($"COMPARE old shaders used: {string.Join(", ", ShaderComparison.Used.Order())}");
        TestContext.WriteLine($"COMPARE different tests: {different}");
    }

    private async Task<(List<(int Width, byte[] Colors, float[] Depths)>, string)> Run(MethodInfo method, object?[] row, bool old, string name)
    {
        ShaderComparison.Old = old;
        ShaderComparison.Frames.Clear();
        ShaderComparison.Pipelines.Clear();
        var target = new PresentationSmokeTests();
        typeof(PresentationSmokeTests).GetProperty("TestContext")?.SetValue(target, TestContext);
        try
        {
            if (method.Invoke(target, row) is Task task) await task;
        }
        catch (Exception exception)
        {
            TestContext.WriteLine($"COMPARE {name} old={old} threw {(exception.InnerException ?? exception).Message}");
        }
        var terrain = ShaderComparison.Pipelines.Where(item => item.Shader.Contains("Terrain") || item.Shader.StartsWith("Cube", StringComparison.Ordinal)).ToArray();
        return ([.. ShaderComparison.Frames], $"{terrain.Length}x {terrain.Sum(item => item.Milliseconds):F0} ms of {ShaderComparison.Pipelines.Count}x {ShaderComparison.Pipelines.Sum(item => item.Milliseconds):F0} ms");
    }

    private static (int Images, long Pixels, int Largest, int Depths) Compare(List<(int Width, byte[] Colors, float[] Depths)> left, List<(int Width, byte[] Colors, float[] Depths)> right)
    {
        int images = 0, largest = 0, depths = 0;
        long pixels = 0;
        for (var i = 0; i < Math.Min(left.Count, right.Count); i++)
        {
            var (a, b) = (left[i], right[i]);
            if (!a.Depths.AsSpan().SequenceEqual(b.Depths)) depths++;
            if (a.Colors.AsSpan().SequenceEqual(b.Colors)) continue;
            images++;
            if (a.Colors.Length != b.Colors.Length) { largest = 999; continue; }
            for (var p = 0; p < a.Colors.Length; p += 4)
            {
                var delta = 0;
                for (var c = 0; c < 4; c++) delta = Math.Max(delta, Math.Abs(a.Colors[p + c] - b.Colors[p + c]));
                if (delta > 0) pixels++;
                largest = Math.Max(largest, delta);
            }
        }
        return (images, pixels, largest, depths);
    }
}
