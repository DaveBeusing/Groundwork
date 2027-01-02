using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using Groundwork.Rendering.Assets;
using Groundwork.Rendering.Materials;

namespace Groundwork.Rendering.D3D12.Tests;

public sealed partial class PresentationSmokeTests
{
    // The prop is a 2 m square 5 m in front of the origin. The sun moves its shadow 5 m to the left on a wall 10 m
    // behind it, so the camera sees both next to each other. The prop is outside the depth range of the wall.
    private static RenderMeshRegion PropShadowWall() => new([new(PropShadowQuad(new(-5, 0, -15), new(4, 0, 0), new(0, 5, 0)), Vector3.Zero)]);

    private static RenderMesh PropShadowQuad(Vector3 center, Vector3 x, Vector3 y)
    {
        var normal = PackedTerrainNormal.Encode(Vector3.Normalize(Vector3.Cross(x, y)));
        return RenderMesh.CreateWithTerrainNormals([center - x - y, center + x - y, center + x + y, center - x + y],
            [0, 1, 2, 0, 2, 3], [], [normal, normal, normal, normal]);
    }

    private static VolumeCamera WithPropShadows(VolumeCamera camera) => camera with { PropShadows = true };

    // The far camera uses the far cascade and the far mesh.
    private static VolumeCamera FarPropShadowCamera(VolumeCamera camera) =>
        camera with { Position = new(0, 0, 22), FieldOfView = .4f, PropShadows = true };

    [TestMethod]
    public void WarpPropMaterialShadowFollowsTheSwitchAndKeepsTerrainIdentical() => VerifyPropShadow(true);

    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    public void HardwarePropMaterialShadowFollowsTheSwitchAndKeepsTerrainIdentical() => VerifyPropShadow(false);

    private static void VerifyPropShadow(bool warp)
    {
        OffscreenFrame plain;
        using (var f = new PropUvFixture(warp, terrain: PropShadowWall()))
        {
            f.DrawLit(null, static camera => camera);
            plain = f.DrawLit(null, static camera => camera);
            // The switch alone does nothing for props that are not marked.
            AssertPropUvSamePixels(plain, f.DrawLit(null, WithPropShadows));
            Assert.AreEqual(2UL, f.Gpu.RecordedShadowPasses);
        }

        using var g = new PropUvFixture(warp, terrain: PropShadowWall(), castsShadow: true);
        g.DrawLit(null, static camera => camera);
        var off = g.DrawLit(null, static camera => camera);
        AssertPropUvSamePixels(plain, off);
        Assert.AreEqual(2UL, g.Gpu.RecordedShadowPasses);
        Assert.AreEqual((0, 0), Statistics());

        var on = g.DrawLit(null, WithPropShadows);
        SavePropUvArtifact(on, $"{(warp ? "warp" : "hardware")}-shadow");
        Assert.AreEqual(4UL, g.Gpu.RecordedShadowPasses);
        Assert.AreEqual((2, 2), Statistics());
        foreach (var x in new[] { 4, 9 })
            Assert.IsGreaterThan(on.ColorAt(x, 32)[0] + 80, (int)off.ColorAt(x, 32)[0], $"x={x}");
        for (var y = 0; y < 64; y++)
        for (var x = 0; x < 64; x++)
        {
            Assert.AreEqual(off.DepthAt(x, y), on.DepthAt(x, y));
            // The shadow covers x from 2 to 12 and y from 27 to 37.
            if (x >= 14 || y is < 25 or > 38)
                Assert.IsTrue(off.ColorAt(x, y).SequenceEqual(on.ColorAt(x, y)), $"Pixel {x},{y}");
        }

        AssertPropUvSamePixels(on, g.DrawLit(null, WithPropShadows));
        Assert.AreEqual(4UL, g.Gpu.RecordedShadowPasses, "Unchanged props and terrain keep both maps.");
        Assert.AreEqual((0, 0), Statistics());
        AssertPropUvSamePixels(off, g.DrawLit(null, static camera => camera));
        Assert.AreEqual(6UL, g.Gpu.RecordedShadowPasses);

        AssertPropUvSamePixels(on, g.DrawLit(null, WithPropShadows));
        Assert.IsTrue(g.Props.TryEvict(default));
        var evicted = g.DrawLit(null, WithPropShadows);
        foreach (var x in new[] { 4, 9, 14 })
            Assert.IsTrue(off.ColorAt(x, 32).SequenceEqual(evicted.ColorAt(x, 32)), "A removed prop leaves no shadow.");

        (int Draws, int Instances) Statistics()
        {
            var statistics = g.Props.ReadStatistics();
            return (statistics.ShadowDraws, statistics.ShadowInstances);
        }
    }

    [TestMethod]
    public void WarpPropMaterialShadowUsesTheAlphaMaskAndMeshOfTheDrawnProp() => VerifyPropShadowMask(true);

    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    public void HardwarePropMaterialShadowUsesTheAlphaMaskAndMeshOfTheDrawnProp() => VerifyPropShadowMask(false);

    private static void VerifyPropShadowMask(bool warp)
    {
        using var f = new PropUvFixture(warp, alphaMaskRequired: true, varyingMaskUvs: true, terrain: PropShadowWall(), castsShadow: true);
        f.DrawLit(null, WithPropShadows);
        var off = f.DrawLit(null, WithPropShadows);
        Assert.AreEqual(0, f.Props.ReadStatistics().ShadowDraws, "A prop without its mask is neither drawn nor casts.");
        var texture = PropUvTexture(MaterialTextureSemantic.BaseColor, [0, 255, 0, 0], [0, 255, 0, 255]);
        var target = f.Publish(new(Vector3.One, 0, .8f, 1, Vector3.Zero, 1,
            new(baseColor: new(MaterialTextureSemantic.BaseColor, texture.AssetId))), alphaMaskCutoff: .5f);
        AssertPropUvSamePixels(off, f.DrawLit(f.Capture(), WithPropShadows));
        f.Upload(target[0], texture);
        var cut = f.Capture();

        var near = f.DrawLit(cut, WithPropShadows);
        SavePropUvArtifact(near, $"{(warp ? "warp" : "hardware")}-shadow-mask");
        Assert.IsTrue(off.ColorAt(4, 32).SequenceEqual(near.ColorAt(4, 32)), "Transparent texels cast no shadow.");
        Assert.IsGreaterThan(near.ColorAt(9, 32)[0] + 80, (int)off.ColorAt(9, 32)[0]);

        // The far mesh mirrors the mask. The first frame selects it, the next one casts it.
        f.DrawLit(cut, FarPropShadowCamera);
        var far = f.DrawLit(cut, FarPropShadowCamera);
        Assert.IsGreaterThan(far.ColorAt(8, 32)[0] + 80, (int)far.ColorAt(12, 32)[0]);
        Assert.IsTrue(far.ColorAt(12, 32).SequenceEqual(far.ColorAt(17, 32)));
    }

    [TestMethod]
    public void WarpPropMaterialShadowDissolvesWithAFadingProp()
    {
        using var f = new PropUvFixture(true, terrain: PropShadowWall(), castsShadow: true, fade: TimeFade);
        var none = Draw(0);
        Assert.AreEqual(none, Draw(.5), "The shadow follows the last drawn state of the prop.");
        var half = Draw(.5);
        var last = Draw(1);
        Assert.AreEqual(half, last);
        var full = Draw(1);
        Assert.IsGreaterThan(full + (none - full) / 4, half);
        Assert.IsLessThan(none - (none - full) / 4, half);
        var passes = f.Gpu.RecordedShadowPasses;
        Assert.AreEqual(full, Draw(1));
        Assert.AreEqual(passes, f.Gpu.RecordedShadowPasses, "A finished fade keeps the maps.");

        int Draw(double seconds)
        {
            f.Gpu.PropFadeClockForTests = () => (long)(seconds * System.Diagnostics.Stopwatch.Frequency);
            var image = f.DrawLit(null, WithPropShadows);
            var sum = 0;
            for (var y = 28; y < 36; y++)
                for (var x = 4; x < 11; x++) sum += image.ColorAt(x, y)[0];
            return sum;
        }
    }

    [TestMethod]
    public void WarpPropMaterialShadowOfAnEvictedCellIsNeverSubmitted()
    {
        PropUvFixture? fixture = null;
        ulong evictAt = 0;
        var hooks = new GpuRetirementTestHooks(BeforeValidateRecordedBindings: (sequence, attempt) =>
        {
            if (sequence == evictAt && attempt == 0) Assert.IsTrue(fixture!.Props.TryEvict(default));
        });
        using var f = fixture = new PropUvFixture(true, terrain: PropShadowWall(), castsShadow: true, hooks: hooks);
        var first = f.DrawLit(null, WithPropShadows);
        evictAt = f.Sequence + 1;
        var image = f.DrawLit(null, WithPropShadows);
        Assert.AreEqual(1f, image.DepthAt(40, 32), "The retry shows no prop.");
        foreach (var x in new[] { 4, 9, 14 })
            Assert.IsTrue(first.ColorAt(x, 32).SequenceEqual(image.ColorAt(x, 32)), "The retry shows no shadow of it.");
        AssertPropUvSamePixels(image, f.DrawLit(null, WithPropShadows));
    }

    [TestMethod]
    public void WarpPropMaterialShadowRecordingDoesNotAllocate()
    {
        var allocated = -1L;
        var hooks = new GpuRetirementTestHooks { AfterShadowRecordMeasured = (_, _, bytes) => allocated = bytes };
        using var f = new PropUvFixture(true, terrain: PropShadowWall(), castsShadow: true, hooks: hooks);
        for (var i = 0; i < 6; i++)
        {
            // A new sun direction redraws both maps.
            var sun = new Vector3(.5f, .01f * i, 1);
            f.DrawLit(null, camera => camera with { PropShadows = true, Sunlight = new(Vector3.Normalize(sun), new(.8f), new(.15f)) });
            if (i < 3) continue;
            Assert.AreEqual(2, f.Props.ReadStatistics().ShadowDraws);
            Assert.AreEqual(0L, allocated);
        }
    }

    [TestMethod]
    public void WarpPropMaterialShadowRejectsTransparentCasters()
    {
        var mesh = RenderMesh.Create([new(-1, -1, 0), new(1, -1, 0), new(1, 1, 0)], [0, 1, 2]);
        var asset = new D3D12PropAsset(new(1, 1, 2, 40, 20, 24), mesh, mesh) { CastsShadow = true };
        Assert.AreEqual(PropModelSet.Of(0), new D3D12PropCells(new(1, 1, 1, 1, 2), 1, 42, 1, [asset]).ShadowCasters);
        Assert.ThrowsExactly<ArgumentException>(() => new D3D12PropCells(new(1, 1, 1, 1, 2), 1, 42, 1, [asset with { Transparent = true }]));
    }

    /// <summary>Opt-in GPU comparison of the terrain shadow maps without and with props. See docs/wp15-cascades.md.</summary>
    [TestMethod]
    [TestCategory("WindowsDesktopSmoke")]
    public void OptInPropShadowGpuScreenEmitsPairedSamples()
    {
        var adapter = Environment.GetEnvironmentVariable("GROUNDWORK_WP15_PROP_SHADOW_SCREEN");
        if (string.IsNullOrEmpty(adapter)) Assert.Inconclusive("An explicit GPU measurement window and opt-in are required.");
        Assert.IsTrue(adapter is "Hardware" or "Warp", "The opt-in must be exactly Hardware or Warp.");
        RunPropShadowScreen(adapter == "Warp");
    }

    /// <summary>A short run of the comparison, so that the command works when a measurement window opens.</summary>
    [TestMethod]
    public void WarpPropMaterialShadowScreenRuns() => RunPropShadowScreen(warp: true);

    private static void RunPropShadowScreen(bool warp)
    {
        var frames = warp ? 8 : 2000;
        const int warmup = PropShadowScreenWarmup;
        var (width, height) = warp ? (320, 180) : (1920, 1080);
        for (var pair = 0; pair < (warp ? 1 : 5); pair++)
            foreach (var on in new[] { pair % 2 == 1, pair % 2 == 0 })
            {
                (double Microseconds, long Allocated) cpu = default;
                var hooks = new GpuRetirementTestHooks { AfterShadowRecordMeasured = (_, time, bytes) => cpu = (time, bytes) };
                var ground = new RenderMeshRegion([new(PropShadowQuad(new(0, 0, -60), new(120, 0, 0), new(0, 0, -120)), Vector3.Zero)]);
                using var f = new PropUvFixture(warp, hooks: hooks, terrain: ground, cells: PropShadowScreenCells, debug: false);
                f.Gpu.EnableShadowTimingForTests();
                var texture = PropUvTexture(MaterialTextureSemantic.BaseColor, [57, 123, 87, 0], [57, 123, 87, 255]);
                var target = f.Publish(new(Vector3.One, 0, .8f, 1, Vector3.Zero, 1,
                    new(baseColor: new(MaterialTextureSemantic.BaseColor, texture.AssetId))), alphaMaskCutoff: .5f);
                f.Upload(target[0], texture);
                var cut = f.Capture();
                List<double> near = [], far = [], terrain = [], whole = [], recording = [];
                long allocated = 0, triangles = 0;
                D3D12PropStatistics statistics = default;
                for (var i = 0; i < frames + warmup; i++)
                {
                    f.DrawLit(cut, camera => PropShadowScreenCamera(camera, i) with { PropShadows = on }, width, height);
                    if (i < warmup) continue;
                    var timing = f.Gpu.ReadShadowTimingForTests(f.Sequence);
                    Assert.AreEqual(2, timing.ShadowPassCount, $"Frame {i} reused a shadow map.");
                    near.Add(timing.NearShadowMicroseconds);
                    far.Add(timing.FarShadowMicroseconds);
                    terrain.Add(timing.TerrainMicroseconds);
                    whole.Add(timing.FrameMicroseconds);
                    recording.Add(cpu.Microseconds);
                    allocated = Math.Max(allocated, cpu.Allocated);
                    triangles = Math.Max(triangles, f.Gpu.PropShadowTriangles);
                    statistics = f.Props.ReadStatistics();
                    Assert.AreEqual(on, statistics.ShadowDraws != 0);
                }
                Console.WriteLine("PROP SHADOW SCREEN " + JsonSerializer.Serialize(new
                {
                    pair, arm = on ? "props" : "terrain", adapter = f.Gpu.Adapter.Description, width, height, samples = near.Count,
                    statistics.Instances, statistics.ShadowDraws, statistics.ShadowInstances, maximumShadowTriangles = triangles,
                    nearShadowGpuUs = Percentiles(near), farShadowGpuUs = Percentiles(far), terrainGpuUs = Percentiles(terrain),
                    frameGpuUs = Percentiles(whole), shadowCpuUs = Percentiles(recording), shadowAllocatedBytes = allocated,
                }));
            }

        static double[] Percentiles(List<double> values)
        {
            values.Sort();
            return [At(.5), At(.95), At(.99)];
            double At(double quantile) => values[(int)Math.Ceiling(quantile * values.Count) - 1];
        }
    }

    internal const int PropShadowScreenWarmup = 32;

    // The camera turns to and fro by equal steps. A map is reused while it moves by less than one texel, so the turn must
    // not slow down at its ends.
    internal static VolumeCamera PropShadowScreenCamera(VolumeCamera camera, int frame)
    {
        var angle = .03f * (Math.Abs(frame % 40 - 20) - 10);
        return camera with
        {
            Position = new(0, 2, 0), Forward = new(MathF.Sin(angle), 0, -MathF.Cos(angle)), FieldOfView = 1.2f, FarPlane = 200,
            Sunlight = new(Vector3.Normalize(new(.6f, .6f, .4f)), new(.8f), new(.15f)),
        };
    }

    // 128 cells with eight props each, as near the ground in the game: masked crowns of 96 leaf quads and opaque rocks.
    private static D3D12PropCells PropShadowScreenCells(Guid world)
    {
        var (near, nearLeaves) = Crown(96);
        var (far, farLeaves) = Crown(12);
        var rock = RenderMesh.Create([new(-.6f, 0, -.6f), new(.6f, 0, -.6f), new(0, 0, .7f), new(0, .8f, 0)], [0, 1, 3, 1, 2, 3, 2, 0, 3]);
        var props = new D3D12PropCells(new(128, 128, 1024, 1024, 4), 8, 42, 1,
        [
            new(new(1, 65_537, 7, 120, 20, 24), near, far)
                { AlphaMaskRequired = true, NearAttributes = nearLeaves, FarAttributes = farLeaves, CastsShadow = true },
            new(new(2, 1, 1.2f, 120, 20, 24), rock, rock) { CastsShadow = true },
        ]);
        var keys = Enumerable.Range(0, 128).Select(i => new PropCellKey(i % 16, i / 16, 0)).ToArray();
        props.Publish(new(world, 1, 1, 1), keys);
        foreach (var key in keys)
        {
            Assert.AreEqual(PropCellResult.Accepted, props.TryRequest(key, 8, out var request));
            Assert.AreEqual(PropCellResult.Accepted, props.TryStage(request, new((key.X - 8) * 8, 0, -4 - key.Y * 8), Enumerable.Range(0, 8).Select(i =>
                new PropPlacement((uint)i, i % 2, new(i % 4 * 2, 0, -(i / 4) * 4), Quaternion.Identity, 1, uint.MaxValue)).ToArray()));
        }
        return props;

        static (RenderMesh Mesh, CookedVertexAttributes Attributes) Crown(int leaves)
        {
            var positions = new Vector3[leaves * 4];
            var indices = new uint[leaves * 6];
            var bytes = new byte[16 + positions.Length * 36];
            "GWVA"u8.CopyTo(bytes);
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4), 1);
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(8), (uint)positions.Length);
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(12), 7);
            for (var leaf = 0; leaf < leaves; leaf++)
            {
                // A spiral from the ground to the top of a 6 m tree.
                var (sin, cos) = MathF.SinCos(leaf * 2.4f);
                var height = 1.5f + 3.8f * leaf / leaves;
                var center = new Vector3(cos, 0, sin) * (1.6f * (1 - (float)leaf / leaves)) + new Vector3(0, height, 0);
                var side = new Vector3(-sin, 0, cos) * .6f;
                var up = Vector3.Normalize(new Vector3(cos * .5f, 1, sin * .5f)) * .6f;
                for (var corner = 0; corner < 4; corner++)
                {
                    var uv = new Vector2(corner is 1 or 2 ? 1 : 0, corner >= 2 ? 1 : 0);
                    var vertex = leaf * 4 + corner;
                    positions[vertex] = center + side * (uv.X * 2 - 1) + up * (uv.Y * 2 - 1);
                    MemoryMarshal.Write(bytes.AsSpan(16 + vertex * 12), Vector3.UnitY);
                    MemoryMarshal.Write(bytes.AsSpan(16 + positions.Length * 12 + vertex * 8), uv);
                    MemoryMarshal.Write(bytes.AsSpan(16 + positions.Length * 20 + vertex * 16), new Vector4(1, 0, 0, 1));
                }
                ReadOnlySpan<int> quad = [0, 1, 2, 0, 2, 3];
                for (var i = 0; i < 6; i++) indices[leaf * 6 + i] = (uint)(leaf * 4 + quad[i]);
            }
            Assert.AreEqual(CookedAssetReadError.None, CookedVertexAttributesReader.Read(bytes,
                Convert.ToHexStringLower(SHA256.HashData(bytes)), positions.Length, new(bytes.Length, bytes.Length, positions.Length), out var attributes));
            return (RenderMesh.Create(positions, indices), attributes!);
        }
    }
}
