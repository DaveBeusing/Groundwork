using System.Buffers.Binary;
using System.Diagnostics;
using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;

namespace Groundwork.Rendering.D3D12.Tests;

public sealed partial class PresentationSmokeTests
{
    [TestMethod]
    public void WarpSharedIndexBindingPreservesMixedMeshDraws() => VerifySharedIndexBindingMixedMeshDraws(true);

    [TestMethod]
    [TestCategory("WindowsDesktopSmoke")]
    public void NvidiaSharedIndexBindingPreservesMixedMeshDraws() => VerifySharedIndexBindingMixedMeshDraws(false);

    private static void VerifySharedIndexBindingMixedMeshDraws(bool warp)
    {
        uint[] colors = [0xff0000ff, 0xff00ff00, 0xffff0000, 0xff00ffff, 0xffff00ff];
        float[] centers = [-5, -2.5f, 0, 2.5f, 5];
        var meshes = new RenderMesh[centers.Length];
        for (var index = 0; index < meshes.Length; index++)
            meshes[index] = IndexBindingQuad(new(centers[index], 0, -8), .68f, colors[index], expanded: index == 2, wide: index == 3);

        var output = Environment.GetEnvironmentVariable("GROUNDWORK_INDEX_BINDING_OUTPUT");
        var directory = string.IsNullOrEmpty(output) ? null : Path.GetFullPath(output);
        if (directory is not null)
            Directory.CreateDirectory(directory);
        var scene = IndexBindingScene();
        using var gpu = new GpuDevice(warp, enableDebugLayer: true, enableDred: true,
            region: Region(Vector3.Zero, cullFirst: false), twilightPreview: true,
            skyLookupPrototype: false, skySolarTable: false);
        AssertPlanetAdapter(gpu.Adapter, warp);
        Assert.IsTrue(gpu.DebugLayerEnabled);

        Draw("mixed", 1, 161, 97, scene, cullFirst: false);
        Replace(Region(Vector3.Zero, cullFirst: true));
        Draw("culled-first", 2, 161, 97, scene, cullFirst: true);
        var shift = new Vector3(32, -16, 8);
        Replace(Region(shift, cullFirst: false));
        var rebased = scene with { View = Matrix4x4.CreateTranslation(-shift) };
        Draw("rebased", 3, 161, 97, rebased, cullFirst: false);
        Draw("rebased-resized", 4, 163, 99, rebased, cullFirst: false);
        Draw("follow-on", 5, 163, 99, rebased, cullFirst: false, subsequent: rebased with
        {
            View = rebased.View * Matrix4x4.CreateTranslation(0, 0, .5f),
            Tint = new(0, 1, 1, 1),
        });
        if (directory is not null)
            File.WriteAllText(Path.Combine(directory, "renderer-sha256.txt"), IndexBindingRendererHash());
        Assert.IsNull(gpu.CaptureDred());
        gpu.Dispose();
        AssertCleanDiagnostics(new(gpu.Adapter, gpu.DebugLayerEnabled, gpu.DredEnabled, gpu.FinalDebugSummary, null), true);

        RenderMeshRegion Region(Vector3 translation, bool cullFirst)
        {
            var instances = new RenderMeshInstance[meshes.Length];
            for (var index = 0; index < instances.Length; index++)
                instances[index] = new(meshes[index], translation + (cullFirst && index == 0 ? new Vector3(-200, 0, 0) : Vector3.Zero));
            return new(instances);
        }

        void Replace(RenderMeshRegion next)
        {
            var previous = gpu.ActiveMeshGeometry;
            gpu.ActiveMeshGeometry = gpu.PrepareMeshGeometry(next);
            previous?.Dispose();
        }

        void Draw(string name, ulong sequence, int width, int height, RenderScene input, bool cullFirst,
            RenderScene? subsequent = null)
        {
            var frame = GpuDevice.RenderOffscreen(gpu, width, height, new RenderFrame(sequence, Vector4.Zero, input), subsequent);
            var projection = Matrix4x4.CreatePerspectiveFieldOfView(input.VerticalFieldOfView,
                (float)width / height, input.NearPlane, input.FarPlane);
            Span<byte> expected = stackalloc byte[sizeof(uint)];
            for (var index = 0; index < centers.Length; index++)
            {
                var clip = Vector4.Transform(new Vector4(centers[index], 0, subsequent.HasValue ? -7.5f : -8, 1), projection);
                var x = (int)((clip.X / clip.W + 1) * width * .5f);
                var y = height / 2;
                var culled = cullFirst && index == 0;
                var color = subsequent.HasValue ? colors[index] & 0xffffff00u : colors[index];
                BinaryPrimitives.WriteUInt32LittleEndian(expected, culled ? 0 : color);
                Assert.IsTrue(frame.ColorAt(x, y).SequenceEqual(expected), $"{name} mesh {index} at ({x},{y}).");
                if (culled) Assert.AreEqual(1f, frame.DepthAt(x, y));
                else Assert.IsLessThan(1f, frame.DepthAt(x, y));
            }
            if (directory is null)
                return;
            using var writer = new BinaryWriter(File.Create(Path.Combine(directory, name + ".rgba-depth")));
            for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                writer.Write(frame.ColorAt(x, y));
                writer.Write(frame.DepthAt(x, y));
            }
        }
    }

    [TestMethod]
    [DataRow(9, false)]
    [DataRow(97, false)]
    [DataRow(97, true)]
    public void WarpSharedIndexBindingCpuProbeRecordsWithoutSubmission(int count, bool expanded)
    {
        var recorded = 0;
        var executed = 0;
        var signaled = 0;
        var hooks = new GpuRetirementTestHooks(RejectRecordedPlan: _ => { recorded++; return true; },
            BeforeExecute: _ => executed++, SignalFailure: (_, _) => { signaled++; return null; });
        using var gpu = new GpuDevice(warp: true, enableDebugLayer: true, enableDred: true,
            region: IndexBindingGrid(count, expanded, cull: false), twilightPreview: true,
            skyLookupPrototype: false, skySolarTable: false, retirementHooks: hooks);
        AssertPlanetAdapter(gpu.Adapter, true);
        Assert.IsTrue(gpu.DebugLayerEnabled);
        using var target = gpu.CreateSkyTimingTargetForTests(1920, 1080);
        var beforeExecution = executed;
        var beforeSignal = signaled;
        for (ulong sequence = 1; sequence <= 2; sequence++)
        {
            var frame = new RenderFrame(sequence, Vector4.Zero, IndexBindingScene());
            Assert.AreEqual(GpuFrameSubmitResult.Rejected,
                gpu.TryRenderWithPresentReadback(target, in frame, owner: null!));
            Assert.IsTrue(gpu.IsIdle);
        }
        Assert.AreEqual(2, recorded);
        Assert.AreEqual(beforeExecution, executed);
        Assert.AreEqual(beforeSignal, signaled);
        target.Dispose();
        Assert.IsNull(gpu.CaptureDred());
        gpu.Dispose();
        AssertCleanDiagnostics(new(gpu.Adapter, gpu.DebugLayerEnabled, gpu.DredEnabled, gpu.FinalDebugSummary, null), true);
    }

    [TestMethod]
    public void WarpSharedIndexBindingCollectsCpuRecordings()
    {
        if (Environment.GetEnvironmentVariable("GROUNDWORK_INDEX_BINDING_CPU_TIMING") != "1")
            Assert.Inconclusive("Opt into the isolated CPU recording benchmark explicitly.");
        var output = Environment.GetEnvironmentVariable("GROUNDWORK_INDEX_BINDING_OUTPUT");
        Assert.IsFalse(string.IsNullOrEmpty(output), "Use a separate output directory per version and run.");
        const int width = 1920, height = 1080, warmup = 4096, recordings = 512, batches = 40, poseCount = 64;
        var cases = new[] { ("indexed-1", 1, false, false), ("indexed-9", 9, false, false),
            ("indexed-97", 97, false, false), ("expanded-97", 97, true, false), ("culled-indexed-9", 9, false, true) };
        var samples = new List<object>(batches * cases.Length);
        object? adapter = null;
        var frames = new RenderFrame[poseCount];
        var scene = IndexBindingScene();
        for (var index = 0; index < frames.Length; index++)
            frames[index] = new RenderFrame((ulong)index + 1, Vector4.Zero,
                scene with { View = Matrix4x4.CreateTranslation(index * .001f, 0, 0) });

        foreach (var (name, count, expanded, cull) in cases)
        {
            var recorded = 0;
            using var gpu = new GpuDevice(warp: true, enableDebugLayer: false, enableDred: false,
                region: IndexBindingGrid(count, expanded, cull), twilightPreview: true,
                skyLookupPrototype: false, skySolarTable: false,
                retirementHooks: new(RejectRecordedPlan: _ => { recorded++; return true; }));
            AssertPlanetAdapter(gpu.Adapter, true);
            Assert.IsFalse(gpu.DebugLayerEnabled);
            adapter ??= gpu.Adapter;
            using var target = gpu.CreateSkyTimingTargetForTests(width, height);
            Assert.AreEqual(warmup, RecordBatch(gpu, target, frames, warmup));
            Assert.AreEqual(warmup, recorded);
            Assert.IsTrue(gpu.IsIdle);
            for (var batch = 0; batch < batches; batch++)
            {
                var before = recorded;
                var allocated = GC.GetAllocatedBytesForCurrentThread();
                var started = Stopwatch.GetTimestamp();
                var rejected = RecordBatch(gpu, target, frames, recordings);
                var ticks = Stopwatch.GetTimestamp() - started;
                var allocatedBytes = GC.GetAllocatedBytesForCurrentThread() - allocated;
                var closed = recorded - before;
                Assert.AreEqual(recordings, rejected);
                Assert.AreEqual(recordings, closed);
                Assert.IsTrue(gpu.IsIdle);
                samples.Add(new { category = name, count, expanded, cull, batch, ticks, allocatedBytes, rejected, recorded = closed });
            }
            target.Dispose();
            Assert.IsNull(gpu.CaptureDred());
            gpu.Dispose();
            Assert.IsNull(gpu.FinalDebugSummary);
        }

        var directory = Path.GetFullPath(output!);
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "cpu-recordings.json"), JsonSerializer.Serialize(new
        {
            adapter, width, height, warmup, recordings, batches, poseCount,
            frequency = Stopwatch.Frequency, runtime = Environment.Version.ToString(),
            rendererSha256 = IndexBindingRendererHash(),
            scope = "WARP CPU wall time for native reset, terrain and readback-copy command recording, closed and rejected before Execute/Signal.",
            samples,
        }, DirectShadowEvidenceOptions));

        static int RecordBatch(GpuDevice gpu, GpuTarget target, RenderFrame[] frames, int count)
        {
            var rejected = 0;
            for (var index = 0; index < count; index++)
                rejected += gpu.TryRenderWithPresentReadback(target, in frames[index & (poseCount - 1)], owner: null!) ==
                    GpuFrameSubmitResult.Rejected ? 1 : 0;
            return rejected;
        }
    }

    private static string IndexBindingRendererHash() =>
        Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(typeof(GpuDevice).Assembly.Location)));

    private static RenderScene IndexBindingScene() => new(Matrix4x4.Identity, Vector4.One, Matrix4x4.Identity, 1, .1f, 100);

    private static RenderMeshRegion IndexBindingGrid(int count, bool expanded, bool cull)
    {
        if (count == RenderMeshRegion.FixedOrbitalTileCount + 1)
        {
            // The public ordinary region only accepts nine batches.
            var tiles = new RenderMeshInstance[RenderMeshRegion.FixedOrbitalTileCount];
            for (var index = 0; index < tiles.Length; index++)
                tiles[index] = new(IndexBindingTile(IndexBindingGridLocation(index), expanded), Vector3.Zero);
            var marker = IndexBindingQuad(IndexBindingGridLocation(tiles.Length), .23f, 0xff8ea780, expanded, wide: false);
            return RenderMeshRegion.CreateFixedOrbital(tiles, new(marker, Vector3.Zero), enableHorizonCulling: false);
        }

        var mesh = IndexBindingQuad(Vector3.Zero, .23f, 0xff8ea780, expanded, wide: false);
        var instances = new RenderMeshInstance[count];
        for (var index = 0; index < count; index++)
            instances[index] = new(mesh, IndexBindingGridLocation(index) + (cull && index > 0 ? new Vector3(100, 0, 0) : Vector3.Zero));
        return new(instances);
    }

    private static Vector3 IndexBindingGridLocation(int index) => new((index % 11 - 5) * .58f, (index / 11 - 4) * .58f, -16);

    private static RenderMesh IndexBindingTile(Vector3 center, bool expanded)
    {
        const int indexCount = 512 * 3;
        ReadOnlySpan<Vector3> corners =
            [center + new Vector3(-.23f, -.23f, 0), center + new Vector3(.23f, -.23f, 0),
             center + new Vector3(.23f, .23f, 0), center + new Vector3(-.23f, .23f, 0)];
        ReadOnlySpan<uint> pattern = [0, 1, 2, 0, 2, 3];
        var indices = new uint[indexCount];
        if (!expanded)
        {
            for (var index = 0; index < indices.Length; index++)
                indices[index] = pattern[index % pattern.Length];
            return RenderMesh.Create(corners, indices);
        }

        var positions = new Vector3[indexCount];
        for (var index = 0; index < indices.Length; index++)
        {
            indices[index] = (uint)index;
            positions[index] = corners[(int)pattern[index % pattern.Length]];
        }
        return RenderMesh.Create(positions, indices);
    }

    private static RenderMesh IndexBindingQuad(Vector3 center, float size, uint color, bool expanded, bool wide)
    {
        var bottomLeft = center + new Vector3(-size, -size, 0);
        var bottomRight = center + new Vector3(size, -size, 0);
        var topRight = center + new Vector3(size, size, 0);
        var topLeft = center + new Vector3(-size, size, 0);
        if (expanded)
            return RenderMesh.Create([bottomLeft, bottomRight, topRight, bottomLeft, topRight, topLeft],
                [0, 1, 2, 3, 4, 5], [color, color, color, color, color, color]);
        if (!wide)
            return RenderMesh.Create([bottomLeft, bottomRight, topRight, topLeft], [0, 1, 2, 0, 2, 3], [color, color, color, color]);

        const int first = ushort.MaxValue + 1;
        var positions = new Vector3[first + 4];
        Array.Fill(positions, center);
        positions[first] = bottomLeft;
        positions[first + 1] = bottomRight;
        positions[first + 2] = topRight;
        positions[first + 3] = topLeft;
        var colors = new uint[positions.Length];
        Array.Fill(colors, color);
        return RenderMesh.Create(positions, [first, first + 1, first + 2, first, first + 2, first + 3], colors);
    }
}
