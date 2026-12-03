using System.Diagnostics;
using System.Numerics;
using System.Reflection;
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
            if (AxisSamplingBindings(gpu) is { } bindings)
                Assert.AreEqual(IsSingleAxisPose(phase) ? 1UL : 0UL, bindings, phase);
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
    public void SingleAxisTerrainCertificateChecksIndexedTriangles()
    {
        foreach (var (phase, normal) in AxisSamplingPoses)
        {
            var (region, _) = AxisSamplingInput(normal);
            Assert.AreEqual(IsSingleAxisPose(phase),
                GpuDevice.MeshGeometry.HasSingleAxisTerrainTriangles(region.Instances[0].Mesh), phase);
        }

        var x = PackedTerrainNormal.Encode(Vector3.UnitX);
        var y = PackedTerrainNormal.Encode(-Vector3.UnitY);
        var twoTriangles = AxisCertificateMesh([x, x, x, y, y, y], [2, 0, 1, 5, 3, 4]);
        Assert.IsTrue(GpuDevice.MeshGeometry.HasSingleAxisTerrainTriangles(twoTriangles),
            "Different triangles can choose different axes, including expanded draw-order indices.");
        Assert.IsFalse(GpuDevice.MeshGeometry.HasSingleAxisTerrainTriangles(
            AxisCertificateMesh([x, x, y, y, y, y], [2, 0, 1, 5, 3, 4])));
        Assert.IsFalse(GpuDevice.MeshGeometry.HasSingleAxisTerrainTriangles(
            AxisCertificateMesh([x, x, x, y, y, y], [2, 0, 1, 5, 3, 4], mixedMapping: true)));
        Assert.IsFalse(GpuDevice.MeshGeometry.HasSingleAxisTerrainTriangles(
            AxisCertificateMesh([x | (1u << 31), x, x, y, y, y], [2, 0, 1])));
        Assert.IsFalse(GpuDevice.MeshGeometry.HasSingleAxisTerrainTriangles(
            AxisCertificateMesh([0, 0, 0, y, y, y], [2, 0, 1])));
        Assert.IsTrue(GpuDevice.MeshGeometry.HasSingleAxisTerrainTriangles(
            AxisCertificateMesh([x, x, x, 0, 0, 0], [2, 0, 1])), "Unreferenced normals cannot contribute.");
        Assert.IsFalse(GpuDevice.MeshGeometry.HasSingleAxisTerrainTriangles(
            RenderMesh.Create(twoTriangles.Positions, twoTriangles.Indices)));
        Assert.IsFalse(GpuDevice.MeshGeometry.HasSingleAxisTerrainTriangles(RenderMesh.Create([], [])));
    }

    [TestMethod]
    public void WarpSingleAxisTerrainCertificateFollowsMeshReplacement()
    {
        var (axis, _) = AxisSamplingInput(Vector3.UnitZ);
        var (differentAxis, _) = AxisSamplingInput(-Vector3.UnitX);
        var (mixed, _) = AxisSamplingInput(Vector3.Normalize(new Vector3(1, 0, 1)));
        var aligned = axis.Instances[0];
        var empty = new RenderMeshInstance(RenderMesh.Create([], []), Vector3.Zero);
        using var gpu = new GpuDevice(warp: true, enableDebugLayer: true, enableDred: true,
            region: new([empty, aligned, differentAxis.Instances[0]]), twilightPreview: true);
        AssertPlanetAdapter(gpu.Adapter, true);
        Assert.IsNotNull(gpu.ActiveMeshGeometry);
        Assert.IsTrue(gpu.ActiveMeshGeometry.HasSingleAxisTerrainNormals);

        Replace(new([aligned, mixed.Instances[0]]), expected: false);
        Replace(new([aligned]), expected: true);
        Replace(new([empty]), expected: false);
        Assert.IsNull(gpu.CaptureDred());
        gpu.Dispose();
        AssertCleanDiagnostics(new(gpu.Adapter, gpu.DebugLayerEnabled, gpu.DredEnabled, gpu.FinalDebugSummary, null), true);

        void Replace(RenderMeshRegion region, bool expected)
        {
            var previous = gpu.ActiveMeshGeometry;
            gpu.ActiveMeshGeometry = gpu.PrepareMeshGeometry(region);
            previous?.Dispose();
            Assert.IsNotNull(gpu.ActiveMeshGeometry);
            Assert.AreEqual(expected, gpu.ActiveMeshGeometry.HasSingleAxisTerrainNormals);
        }
    }

    [TestMethod]
    public void WarpSingleAxisWarmPipelineRespectsEachFrameAndMesh()
    {
        const int width = 160, height = 90;
        var (aligned, scene) = AxisSamplingInput(Vector3.UnitZ);
        var (mixed, mixedScene) = AxisSamplingInput(Vector3.Normalize(new Vector3(1, 0, 1)));
        using var gpu = new GpuDevice(warp: true, enableDebugLayer: true, enableDred: true,
            region: aligned, twilightPreview: true, skyLookupPrototype: false, skySolarTable: false);
        AssertPlanetAdapter(gpu.Adapter, true);
        Assert.IsTrue(gpu.DebugLayerEnabled);
        BindAxisSamplingMaps(gpu, new Int01Textures(), MakePackedShadowNormal(), packed: true);

        var frame = new RenderFrame(1, Vector4.Zero, scene);
        Draw(frame, expected: 1);
        Replace(mixed);
        Draw(frame with { Sequence = 2, Scene = mixedScene }, expected: 1);
        Replace(aligned);
        Draw(frame with { Sequence = 3 }, expected: 2);

        Draw(frame with { Sequence = 4, Sky = SkyFixture() }, expected: 2);
        Draw(frame with { Sequence = 5, Scene = scene with { ShadowOrigin = new(0, 0, 0) } }, expected: 2);
        Assert.AreEqual(2UL, gpu.RecordedShadowPasses);
        Draw(frame with { Sequence = 6, Scene = scene with { World = Matrix4x4.CreateTranslation(.1f, 0, 0) } }, expected: 2);
        Draw(frame with { Sequence = 7 }, expected: 3);

        Assert.IsNull(gpu.CaptureDred());
        gpu.Dispose();
        AssertCleanDiagnostics(new(gpu.Adapter, gpu.DebugLayerEnabled, gpu.DredEnabled, gpu.FinalDebugSummary, null), true);

        void Draw(RenderFrame input, ulong expected)
        {
            var image = GpuDevice.RenderOffscreen(gpu, width, height, input);
            Assert.IsLessThan(1f, image.DepthAt(width / 2, height / 2));
            Assert.AreEqual(expected, gpu.TerrainSingleAxisBindingsForTests, $"Frame {input.Sequence}");
        }

        void Replace(RenderMeshRegion region)
        {
            var previous = gpu.ActiveMeshGeometry;
            gpu.ActiveMeshGeometry = gpu.PrepareMeshGeometry(region);
            previous?.Dispose();
        }
    }

    [TestMethod]
    [DataRow(unchecked((int)0x8007000e), false)]
    [DataRow(unchecked((int)0x887a0004), true)]
    public void WarpSingleAxisPipelineFailureKeepsGenericMappedTerrain(int failure, bool packed)
    {
        const int width = 160, height = 90;
        var (region, scene) = AxisSamplingInput(Vector3.UnitZ);
        var attempts = 0;
        var hooks = new GpuRetirementTestHooks
        {
            TerrainSingleAxisPipelineCreationFailure = () =>
            {
                attempts++;
                return failure;
            },
        };
        var diagnostics = new ResourceDiagnostics();
        using var gpu = new GpuDevice(warp: true, enableDebugLayer: true, enableDred: true,
            region: region, twilightPreview: true, retirementHooks: hooks, resourceDiagnostics: diagnostics);
        AssertPlanetAdapter(gpu.Adapter, true);
        Assert.IsNotNull(gpu.ActiveMeshGeometry);
        Assert.IsTrue(gpu.ActiveMeshGeometry.HasSingleAxisTerrainNormals);
        BindAxisSamplingMaps(gpu, new Int01Textures(), MakePackedShadowNormal(), packed);

        var frame = new RenderFrame(1, Vector4.Zero, scene);
        var first = GpuDevice.RenderOffscreen(gpu, width, height, frame);
        AssertGenericMappedFrame();
        var second = GpuDevice.RenderOffscreen(gpu, width, height, frame with { Sequence = 2 });
        AssertGenericMappedFrame();
        Assert.AreEqual(0UL, gpu.RecordedShadowPasses);
        Assert.IsLessThan(1f, first.DepthAt(width / 2, height / 2));
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        {
            Assert.AreEqual(first.DepthAt(x, y), second.DepthAt(x, y));
            Assert.IsTrue(first.ColorAt(x, y).SequenceEqual(second.ColorAt(x, y)));
        }
        Assert.IsNull(gpu.CaptureDred());
        gpu.Dispose();
        AssertCleanDiagnostics(new(gpu.Adapter, gpu.DebugLayerEnabled, gpu.DredEnabled, gpu.FinalDebugSummary, null), true);

        void AssertGenericMappedFrame()
        {
            Assert.AreEqual(1, attempts);
            Assert.AreEqual(0UL, gpu.TerrainSingleAxisBindingsForTests);
            Assert.IsTrue(diagnostics.TryRead(out var snapshot));
            Assert.IsTrue(snapshot.TryGetPass(GpuPassPlan.Terrain, out var pass));
            Assert.AreEqual(packed ? 10 : 12, pass.ResourceUses,
                "A failed specialized pipeline must retain the generic mapped texture bindings.");
        }
    }

    private static RenderMesh AxisCertificateMesh(ReadOnlySpan<uint> normals, ReadOnlySpan<uint> indices, bool mixedMapping = false)
    {
        ReadOnlySpan<Vector3> positions =
            [new(0, 0, -3), new(1, 0, -3), new(0, 1, -3), new(-1, 0, -4), new(0, -1, -4), new(1, 0, -4)];
        var appearance = new TerrainAppearanceVertex[positions.Length];
        Array.Fill(appearance, new(Vector3.Zero, Int01Textures.Rock | TerrainAppearanceVertex.MappingBit));
        if (mixedMapping)
            appearance[0] = new(Vector3.Zero, Int01Textures.Rock);
        return RenderMesh.CreateWithTerrainNormals(positions, indices, [], normals, appearance);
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
            if (AxisSamplingBindings(gpu) is { } bindings)
                Assert.AreEqual(IsSingleAxisPose(phase) ? (ulong)(warmup + count) : 0UL, bindings, phase);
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

    private static bool IsSingleAxisPose(string phase) => phase is not ("two-axis" or "three-axis");

    private static ulong? AxisSamplingBindings(GpuDevice gpu)
    {
        // The frozen reference renderer predates this counter, but uses the same fixtures.
        var property = typeof(GpuDevice).GetProperty("TerrainSingleAxisBindingsForTests",
            BindingFlags.Instance | BindingFlags.NonPublic);
        if (property?.GetValue(gpu) is ulong bindings)
            return bindings;
        Assert.AreEqual("1", Environment.GetEnvironmentVariable("GROUNDWORK_AXIS_SAMPLING_REFERENCE"),
            "Only the frozen reference may omit specialized pipeline observations.");
        return null;
    }
}
