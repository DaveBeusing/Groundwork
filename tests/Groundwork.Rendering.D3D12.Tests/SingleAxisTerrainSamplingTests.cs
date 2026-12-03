using System.Diagnostics;
using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;
using Groundwork.Rendering.Materials;
using Groundwork.Rendering.Textures;
using Groundwork.Voxels;

namespace Groundwork.Rendering.D3D12.Tests;

public sealed partial class PresentationSmokeTests
{
    private static readonly (string Name, Vector3 Normal)[] AxisSamplingPoses =
    [
        ("positive-x", Vector3.UnitX), ("negative-x", -Vector3.UnitX),
        ("positive-y", Vector3.UnitY), ("negative-y", -Vector3.UnitY),
        ("positive-z", Vector3.UnitZ), ("negative-z", -Vector3.UnitZ),
        ("two-axis", Vector3.Normalize(new Vector3(1, 0, 1))),
        ("three-axis", Vector3.Normalize(new Vector3(1, 2, 3))),
    ];

    [TestMethod]
    public void WarpPreviewMappedTerrainSamplesSingleAndMixedAxes() => VerifySingleAxisTerrainSampling(true);

    [TestMethod]
    [TestCategory("WindowsDesktopSmoke")]
    public void NvidiaPreviewMappedTerrainSamplesSingleAndMixedAxes() => VerifySingleAxisTerrainSampling(false);

    private static void VerifySingleAxisTerrainSampling(bool warp)
    {
        const int width = 320, height = 180;
        var fixture = new Int01Textures();
        var packedNormal = MakePackedShadowNormal();
        var output = Environment.GetEnvironmentVariable("GROUNDWORK_AXIS_SAMPLING_OUTPUT");
        var directory = string.IsNullOrEmpty(output) ? null : Path.Combine(Path.GetFullPath(output), warp ? "warp" : "nvidia");
        if (directory is not null)
            Directory.CreateDirectory(directory);

        foreach (var packed in new[] { false, true })
        foreach (var (phase, normal) in AxisSamplingPoses)
        {
            var diagnostics = new ResourceDiagnostics();
            var (region, scene) = AxisSamplingInput(normal);
            using var gpu = new GpuDevice(warp, enableDebugLayer: true, enableDred: true,
                region: region, twilightPreview: true, resourceDiagnostics: diagnostics);
            AssertPlanetAdapter(gpu.Adapter, warp);
            Assert.IsTrue(gpu.DebugLayerEnabled);
            var controls = new RenderFrame(1, Vector4.Zero, scene);
            var numeric = GpuDevice.RenderOffscreen(gpu, width, height, controls);
            BindAxisSamplingMaps(gpu, fixture, packedNormal, packed);
            var mapped = GpuDevice.RenderOffscreen(gpu, width, height, controls with { Sequence = 2 });
            Assert.AreEqual(0UL, gpu.RecordedShadowPasses);
            Assert.IsTrue(diagnostics.TryRead(out var snapshot));
            Assert.IsTrue(snapshot.TryGetPass(GpuPassPlan.Terrain, out var pass));
            Assert.AreEqual(packed ? 10 : 12, pass.ResourceUses,
                "The unshadowed terrain pass must bind the native packed or separate texture set.");

            var mappedPixels = 0;
            for (var y = 16; y < height - 16; y++)
            for (var x = 16; x < width - 16; x++)
            {
                var depth = mapped.DepthAt(x, y);
                Assert.IsLessThan(1f, depth);
                Assert.AreEqual(numeric.DepthAt(x, y), depth);
                var color = mapped.ColorAt(x, y);
                Assert.AreEqual((byte)255, color[3]);
                if (!color.SequenceEqual(numeric.ColorAt(x, y)))
                    mappedPixels++;
            }
            Assert.IsGreaterThan((width - 32) * (height - 32) * 3 / 4, mappedPixels,
                "The mapped mode must visibly differ from the numeric or vertex fallback.");
            Console.WriteLine($"Axis sampling {(packed ? "packed" : "separate")} {phase}: {mappedPixels} mapped pixels.");
            if (directory is not null)
            {
                using var writer = new BinaryWriter(File.Create(Path.Combine(directory,
                    $"axis-{(packed ? "packed" : "separate")}-{phase}.rgba-depth")));
                for (var y = 0; y < height; y++)
                for (var x = 0; x < width; x++)
                {
                    writer.Write(mapped.ColorAt(x, y));
                    writer.Write(mapped.DepthAt(x, y));
                }
            }
            Assert.IsNull(gpu.CaptureDred());
            gpu.Dispose();
            AssertCleanDiagnostics(new(gpu.Adapter, gpu.DebugLayerEnabled, gpu.DredEnabled, gpu.FinalDebugSummary, null), true);
        }
    }

    [TestMethod]
    [TestCategory("WindowsDesktopSmoke")]
    public void NvidiaPreviewMappedSingleAxisSamplingCollects1080pTimings()
    {
        if (Environment.GetEnvironmentVariable("GROUNDWORK_AXIS_SAMPLING_TIMING") != "1")
            Assert.Inconclusive("Opt into the isolated terrain axis timing fixture explicitly.");
        var output = Environment.GetEnvironmentVariable("GROUNDWORK_AXIS_SAMPLING_OUTPUT");
        Assert.IsFalse(string.IsNullOrEmpty(output), "Use a separate output directory per version and run.");
        var directory = Path.GetFullPath(output!);
        const int width = 1920, height = 1080, warmup = 40, count = 400;
        var fixture = new Int01Textures();
        var packedNormal = MakePackedShadowNormal();
        var samples = new List<object>(count * 6);
        object? adapter = null;
        foreach (var packed in new[] { false, true })
        foreach (var (phase, normal) in AxisSamplingPoses.Where(pose => pose.Name is "positive-z" or "two-axis" or "three-axis"))
        {
            var (region, scene) = AxisSamplingInput(normal);
            using var gpu = new GpuDevice(warp: false, enableDebugLayer: true, enableDred: true,
                region: region, twilightPreview: true,
                retirementHooks: new(AfterSkyGpuPassDetailsRetired: (_, _, _, _, _, _) => { }));
            AssertPlanetAdapter(gpu.Adapter, false);
            Assert.IsTrue(gpu.DebugLayerEnabled);
            adapter ??= gpu.Adapter;
            BindAxisSamplingMaps(gpu, fixture, packedNormal, packed);
            gpu.EnableSkyTimingForTests();
            using var target = gpu.CreateSkyTimingTargetForTests(width, height);
            for (var index = -warmup; index < count; index++)
            {
                ulong sequence = (ulong)(index + warmup + 1);
                var frame = new RenderFrame(sequence, Vector4.Zero, scene);
                Assert.AreEqual(GpuFrameSubmitResult.Submitted, gpu.TryRenderSkyTimingForTests(target, frame));
                var started = Stopwatch.GetTimestamp();
                while (!gpu.IsIdle)
                {
                    Assert.IsFalse(gpu.IsRemoved);
                    Assert.IsLessThan(TimeSpan.FromSeconds(10), Stopwatch.GetElapsedTime(started));
                    Thread.Sleep(1);
                }
                var timing = gpu.ReadSkyTimingForTests(sequence);
                Assert.IsFalse(timing.HasSky);
                Assert.IsGreaterThan(timing.PassEdges.TerrainStart, timing.PassEdges.TerrainEnd);
                if (index >= 0)
                    samples.Add(new { layout = packed ? "packed" : "separate", phase, index, sequence, timing });
            }
            Assert.AreEqual(0UL, gpu.RecordedShadowPasses);
            target.Dispose();
            Assert.IsNull(gpu.CaptureDred());
            gpu.Dispose();
            AssertCleanDiagnostics(new(gpu.Adapter, gpu.DebugLayerEnabled, gpu.DredEnabled, gpu.FinalDebugSummary, null), true);
        }
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "timings.json"), JsonSerializer.Serialize(new
        {
            adapter, width, height, warmup, count,
            rendererSha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(typeof(GpuDevice).Assembly.Location))),
            scope = "Offscreen full-rate Preview mapped terrain, unshadowed, static views and native resident material maps.",
            samples,
        }, PbrShadowEvidenceOptions));
    }

    private static (RenderMeshRegion Region, RenderScene Scene) AxisSamplingInput(Vector3 normal)
    {
        var basis = MathF.Abs(normal.Y) > .9f ? Vector3.UnitZ : Vector3.UnitY;
        var right = Vector3.Normalize(Vector3.Cross(basis, normal));
        var up = Vector3.Cross(normal, right);
        var center = -18 * normal;
        var positions = new[]
        {
            center - 16 * right - 10 * up, center + 16 * right - 10 * up,
            center + 16 * right + 10 * up, center - 16 * right + 10 * up,
        };
        var appearance = new TerrainAppearanceVertex[positions.Length];
        for (var i = 0; i < positions.Length; i++)
            appearance[i] = new(positions[i] * PlanetTriplanarMapping.TexelsPerMeter,
                Int01Textures.Rock | TerrainAppearanceVertex.MappingBit);
        var encoded = PackedTerrainNormal.Encode(normal);
        var mesh = RenderMesh.CreateWithTerrainNormals(positions, [0, 1, 2, 0, 2, 3], [],
            [encoded, encoded, encoded, encoded], appearance);
        var scene = new RenderScene(Matrix4x4.Identity, Vector4.One, Matrix4x4.CreateLookAt(Vector3.Zero, center, up),
            .65f, .1f, 100)
        {
            Sunlight = new(Vector3.Normalize(normal + .3f * right), new(1.4f), new(.16f)),
            Fog = new(new(.07f, .11f, .18f), 5, 65, .25f),
        };
        return (new([new(mesh, Vector3.Zero)]), scene);
    }

    private static void BindAxisSamplingMaps(GpuDevice gpu, Int01Textures fixture, CookedTexture packedNormal, bool packed)
    {
        var rock = fixture.Palette.Resolve(Int01Textures.Rock);
        var reference = new MaterialTextureReference(MaterialTextureSemantic.Normal, packedNormal.AssetId);
        var textures = packed ? MaterialTextureSet.FromPackedNormalRoughness(reference, rock.Textures.BaseColor) : rock.Textures;
        var material = new PbrMaterialDescriptor(rock.BaseColor, .1f, rock.Roughness, rock.AmbientOcclusion,
            new(.01f, .02f, .03f), packed ? 1.2f : .8f, textures);
        var palette = new MaterialPalette(1,
            [new(Int01Textures.Rock, material), new(Int01Textures.Ore, fixture.Palette.Resolve(Int01Textures.Ore)),
             new(Int01Textures.OrbitProxy, fixture.Palette.Resolve(Int01Textures.OrbitProxy))]);
        BindMappedShadowMaterials(gpu, palette, key => key == reference ? packedNormal : fixture[key]);
    }
}
