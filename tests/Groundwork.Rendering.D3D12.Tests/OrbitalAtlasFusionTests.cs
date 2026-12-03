using System.Numerics;

namespace Groundwork.Rendering.D3D12.Tests;

public sealed partial class PresentationSmokeTests
{
    [TestMethod]
    public void WarpFusedColorSessionReusesImmutablePipelines()
    {
        using var session = new D3D12DeviceSession(QualificationDiagnostics, useWarp: true);
        (nint Root, nint Interior, nint Exterior) first = default;
        for (var owner = 0; owner < 3; owner++)
        {
            using var gpu = new GpuDevice(warp: true, enableDebugLayer: true, enableDred: true,
                session: session, twilightPreview: true, skySolarTable: true, fuseTerrainSky: true);
            Assert.IsTrue(gpu.TryPrepareFusedTerrainSkyPipeline(exterior: false));
            var handles = gpu.FusedColorPipelineHandlesForTests;
            Assert.AreNotEqual((nint)0, handles.Root);
            Assert.AreNotEqual((nint)0, handles.Interior);
            Assert.AreNotEqual((nint)0, handles.Exterior, "Interior preparation prewarms the complete immutable Color pair.");
            if (owner == 0) first = handles;
            else Assert.AreEqual(first, handles, "Successive owners must reuse actual native Color pipelines.");
            if (owner == 2)
            {
                session.Dispose();
                Assert.IsTrue(gpu.TryPrepareFusedTerrainSkyPipeline(exterior: true));
                var exterior = gpu.FusedColorPipelineHandlesForTests;
                Assert.AreEqual(first.Root, exterior.Root);
                Assert.AreEqual(first.Interior, exterior.Interior);
                Assert.AreNotEqual((nint)0, exterior.Exterior);
            }
            gpu.Dispose();
            var summary = gpu.FinalDebugSummary!;
            if (owner < 2)
            {
                Assert.AreEqual(3, summary.RetainedSessionPreviewObjects);
                Assert.AreEqual(3, summary.LiveChildObjects);
            }
            else
                AssertCleanDiagnostics(new(gpu.Adapter, gpu.DebugLayerEnabled, gpu.DredEnabled, summary, null), true);
        }
    }

    [TestMethod]
    [DataRow(4, 2)]
    [DataRow(65_534, 4)]
    public void WarpIndexedOrbitalTerrainIncludesFusedAtlasBackground(int vertexCount, int indexStride)
    {
        const int width = 64, height = 48;
        var positions = new Vector3[vertexCount];
        var colors = new uint[vertexCount];
        Array.Fill(positions, new Vector3(-1, -.75f, -3));
        positions[^3] = new(.7f, -.75f, -3);
        positions[^2] = new(-1, .65f, -3);
        positions[^1] = new(.7f, .65f, -3);
        colors[^4] = 0xff387b2au;
        colors[^3] = 0xff1673d0u;
        colors[^2] = 0xffa35334u;
        colors[^1] = 0xff627cc9u;
        var first = (uint)(vertexCount - 4);
        var mesh = RenderMesh.Create(positions, [first, first + 1, first + 2, first + 1, first + 3, first + 2], colors);
        var region = new RenderMeshRegion([new(mesh, Vector3.Zero)]);
        var scene = new RenderScene(Matrix4x4.Identity, Vector4.One, Matrix4x4.Identity, 1, .1f, 20);
        var frame = new RenderFrame(1, new(.15f, .25f, .35f, 1), scene);

        using var session = new D3D12DeviceSession(useWarp: true);
        OffscreenFrame skyOff;
        using (var baseline = new GpuDevice(warp: true, enableDebugLayer: true, enableDred: true, region: region,
            session: session, twilightPreview: true, skyLookupPrototype: false, skySolarTable: false,
            fuseTerrainSky: false, sessionOrbitalMeshes: true))
        {
            skyOff = GpuDevice.RenderOffscreen(baseline, width, height, frame);
        }

        var standaloneDraws = 0;
        using var candidate = new GpuDevice(warp: true, enableDebugLayer: true, enableDred: true, region: region,
            session: session, retirementHooks: new GpuRetirementTestHooks(SkyDrawRecorded: () => standaloneDraws++),
            twilightPreview: true, skyLookupPrototype: false, skySolarTable: true, fuseTerrainSky: true,
            flatFusedSky: true, sessionOrbitalMeshes: true);
        AssertPlanetAdapter(candidate.Adapter, true);
        var packed = candidate.ActiveMeshGeometry!;
        Assert.IsTrue(packed.HasPackedNormals);
        // The third sky index equals 65,536 in the larger case, so the full index view must be widened.
        const int skyTail = 3, packedVertexBytes = 20;
        var indexBytes = (mesh.Indices.Length + skyTail) * indexStride;
        Assert.AreEqual((vertexCount + skyTail) * packedVertexBytes + ((indexBytes + 3) & ~3), packed.PackedBytes);

        var fused = GpuDevice.RenderOffscreen(candidate, width, height, frame with { Sky = SkyFixture() });
        Assert.AreEqual(1UL, candidate.SkyFusedTerrainDrawsForTests);
        Assert.AreEqual(0, standaloneDraws);
        byte[] skyColor = [255, 0, 255, 255];
        var terrainPixels = 0;
        var skyPixels = 0;
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        {
            var expectedDepth = skyOff.DepthAt(x, y);
            if (expectedDepth < 1)
            {
                terrainPixels++;
                Assert.AreEqual(expectedDepth, fused.DepthAt(x, y), $"Terrain depth at {x},{y}.");
                Assert.IsTrue(skyOff.ColorAt(x, y).SequenceEqual(fused.ColorAt(x, y)), $"Terrain RGBA at {x},{y}.");
            }
            else
            {
                skyPixels++;
                Assert.AreEqual(MathF.BitDecrement(1), fused.DepthAt(x, y), $"Sky depth at {x},{y}.");
                Assert.IsTrue(fused.ColorAt(x, y).SequenceEqual(skyColor), $"Sky RGBA at {x},{y}.");
            }
        }
        Assert.IsGreaterThan(0, terrainPixels);
        Assert.IsGreaterThan(0, skyPixels);
        Assert.IsNull(candidate.CaptureDred());
        candidate.Dispose();
        AssertCleanDiagnostics(new(candidate.Adapter, candidate.DebugLayerEnabled, candidate.DredEnabled,
            candidate.FinalDebugSummary, null), true);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void WarpFixedOrbitKeepsSkyAndMarkerWhenHorizonRejectsTheLastTile(bool markerInView)
    {
        const int width = 64, height = 48;
        var tiles = ClosedCubeTiles();
        var markerOrigin = new Vector3(markerInView ? 0 : 20, 0, -1.05f);
        var marker = new RenderMeshInstance(RenderMesh.Create(
            [markerOrigin, markerOrigin + new Vector3(.1f, 0, 0), markerOrigin + new Vector3(0, .1f, 0)],
            [0, 1, 2, 2, 1, 0]), Vector3.Zero);
        var grouped = RenderMeshRegion.CreateFixedOrbital(tiles, marker, enableHorizonCulling: false);
        var culled = RenderMeshRegion.CreateFixedOrbital(tiles, marker, enableHorizonCulling: true);
        Assert.IsTrue(culled.UsesOrbitalHorizon);

        var scene = new RenderScene(Matrix4x4.Identity, Vector4.One,
            Matrix4x4.CreateLookAt(new(0, 0, 4), Vector3.Zero, Vector3.UnitY), 1, .1f, 20);
        var matrix = scene.View * Matrix4x4.CreatePerspectiveFieldOfView(
            scene.VerticalFieldOfView, (float)width / height, scene.NearPlane, scene.FarPlane);
        var plain = new RenderFrame(1, new(.15f, .25f, .35f, 1), scene);
        using var session = new D3D12DeviceSession(useWarp: true);

        OffscreenFrame baseline;
        using (var gpu = Create(grouped))
        {
            using var target = gpu.CreateSkyTimingTargetForTests(width, height);
            var unculledHost = gpu.ActiveMeshGeometry!.FindFusionBatch(matrix, scene, target, damage: null, out _, out _);
            Assert.AreEqual(markerInView ? tiles.Length : tiles.Length - 1, unculledHost);
            baseline = GpuDevice.RenderOffscreen(gpu, width, height, plain);
        }

        var standaloneDraws = 0;
        var preparations = 0;
        using var candidate = Create(culled, new GpuRetirementTestHooks(SkyDrawRecorded: () => standaloneDraws++)
        {
            MeshVisibilityPrepared = () => preparations++,
        });
        using (var target = candidate.CreateSkyTimingTargetForTests(width, height))
        {
            var host = candidate.ActiveMeshGeometry!.FindFusionBatch(matrix, scene, target, damage: null, out var firstSky, out _);
            if (markerInView)
                Assert.AreEqual(tiles.Length, host, "The marker is outside the shell test even when behind the occluder.");
            else
                Assert.IsTrue(host >= 0 && host < tiles.Length - 1, "The hidden last tile cannot host a terrain-and-sky draw.");
            Assert.IsGreaterThan(0u, firstSky);
        }

        var beforePreparations = preparations;
        var fused = GpuDevice.RenderOffscreen(candidate, width, height, plain with { Sky = SkyFixture() });
        Assert.AreEqual(beforePreparations + 1, preparations,
            "Fused admission and drawing must share one camera/horizon preparation.");
        Assert.AreEqual(1UL, candidate.SkyFusedTerrainDrawsForTests);
        Assert.AreEqual(0, standaloneDraws);
        byte[] skyColor = [255, 0, 255, 255];
        var terrainPixels = 0;
        var skyPixels = 0;
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        {
            var depth = baseline.DepthAt(x, y);
            if (depth < 1)
            {
                terrainPixels++;
                Assert.AreEqual(depth, fused.DepthAt(x, y), $"Terrain depth at {x},{y}.");
                Assert.IsTrue(baseline.ColorAt(x, y).SequenceEqual(fused.ColorAt(x, y)), $"Terrain RGBA at {x},{y}.");
            }
            else
            {
                skyPixels++;
                Assert.AreEqual(MathF.BitDecrement(1), fused.DepthAt(x, y), $"Sky depth at {x},{y}.");
                Assert.IsTrue(fused.ColorAt(x, y).SequenceEqual(skyColor), $"Sky RGBA at {x},{y}.");
            }
        }
        Assert.IsGreaterThan(0, terrainPixels);
        Assert.IsGreaterThan(0, skyPixels);
        Assert.IsNull(candidate.CaptureDred());

        GpuDevice Create(RenderMeshRegion region, GpuRetirementTestHooks? hooks = null) =>
            new(warp: true, enableDebugLayer: true, enableDred: true, region: region, session: session,
                retirementHooks: hooks, twilightPreview: true, skyLookupPrototype: false, skySolarTable: true,
                fuseTerrainSky: true, flatFusedSky: true, sessionOrbitalMeshes: true);
    }

    [TestMethod]
    public void WarpDamageFusionFallbackKeepsFullAndDamageVisibilitySeparate()
    {
        var indexed = RenderMesh.CreateWithTerrainNormals(
            [new(-.8f, -.3f, -2), new(-.2f, -.3f, -2), new(-.2f, .3f, -2), new(-.8f, .3f, -2)],
            [0, 1, 2, 0, 2, 3], [], [0, 0, 0, 0]);
        var tail = RenderMesh.CreateWithTerrainNormals(
            [new(.3f, -.3f, -2), new(.8f, -.3f, -2), new(.55f, .3f, -2)],
            [0, 1, 2], [], [0, 0, 0]);
        using var gpu = new GpuDevice(warp: true, enableDebugLayer: true, enableDred: true,
            region: new([new(indexed, Vector3.Zero), new(tail, Vector3.Zero)]),
            twilightPreview: true, skyLookupPrototype: false, skySolarTable: true,
            fuseTerrainSky: true, flatFusedSky: true);
        using var target = gpu.CreateSkyTimingTargetForTests(128, 96);
        var scene = new RenderScene(Matrix4x4.Identity, Vector4.One, Matrix4x4.Identity, 1, .1f, 20);
        var matrix = Matrix4x4.CreatePerspectiveFieldOfView(1, 128f / 96, .1f, 20);
        var damage = new GpuDevice.ScreenDamage(0, 0, 64, 96);
        Span<GpuDevice.MeshClipPlane> fullPlanes = stackalloc GpuDevice.MeshClipPlane[6];
        Span<GpuDevice.MeshClipPlane> damagePlanes = stackalloc GpuDevice.MeshClipPlane[6];
        var meshes = gpu.ActiveMeshGeometry!;
        var visibility = meshes.PrepareVisibility(matrix, scene, target, damage, fullPlanes, damagePlanes);
        var host = meshes.FindFusionBatch(in visibility, out var firstSky, out var skipped);
        Assert.AreEqual(1, host, "The full-frustum host must survive the indexed damage-batch fallback.");
        Assert.AreEqual(3u, firstSky);
        Assert.AreEqual((0UL, 0UL), skipped, "Full-frustum fallback resets the damage skip receipt.");
        Assert.IsTrue(visibility.HasDamage, "Drawing must retain the original damage clip planes.");
        Assert.AreEqual(host, meshes.FindFusionBatch(matrix, scene, target, damage, out var originalFirst, out var originalSkipped));
        Assert.AreEqual(firstSky, originalFirst);
        Assert.AreEqual(skipped, originalSkipped);
    }

    [TestMethod]
    public void WarpFrustumErrorAllowanceKeepsBoundaryAndNonfiniteDistances()
    {
        var triangle = RenderMesh.CreateWithTerrainNormals(
            [new(-.2f, -.2f, -2), new(.2f, -.2f, -2), new(0, .2f, -2)],
            [0, 1, 2], [], [0, 0, 0]);
        using var gpu = new GpuDevice(warp: true, enableDebugLayer: true, enableDred: true,
            region: new([new(triangle, Vector3.Zero)]),
            twilightPreview: true, skyLookupPrototype: false, skySolarTable: true,
            fuseTerrainSky: true, flatFusedSky: true);
        const float allowance = 16f / 16_777_216f;
        Span<GpuDevice.MeshClipPlane> planes = stackalloc GpuDevice.MeshClipPlane[1];
        foreach (var (distance, errorScale, rejected) in new[]
        {
            (1f, 1f, false), (0f, 1f, false), (-0f, 1f, false),
            (-allowance * .5f, 1f, false), (-allowance, 1f, false),
            (-allowance * 2, 1f, true),
            (float.NaN, 1f, false), (float.PositiveInfinity, 1f, false),
            (float.NegativeInfinity, 1f, false),
            (-1f, float.NaN, false), (-1f, float.PositiveInfinity, false),
        })
        {
            planes[0] = new(new(0, 0, 0, distance), new(0, 0, 0, errorScale));
            var visibility = new GpuDevice.MeshVisibilityContext(planes, [], null);
            var host = gpu.ActiveMeshGeometry!.FindFusionBatch(in visibility, out _, out _);
            Assert.AreEqual(rejected ? -1 : 0, host, $"Distance {distance:R}, error scale {errorScale:R}.");
        }
    }

    private static RenderMeshInstance[] ClosedCubeTiles()
    {
        const int tileCount = 4;
        const int cells = 16;
        const int row = cells + 1;
        var tiles = new List<RenderMeshInstance>(RenderMeshRegion.FixedOrbitalTileCount);
        Vector3[] normals = [Vector3.UnitZ, Vector3.UnitX, -Vector3.UnitX, Vector3.UnitY, -Vector3.UnitY, -Vector3.UnitZ];
        foreach (var normal in normals)
        {
            var axis = MathF.Abs(normal.Y) > .5f ? Vector3.UnitZ : Vector3.UnitY;
            var horizontal = Vector3.Cross(axis, normal);
            var vertical = Vector3.Cross(normal, horizontal);
            for (var tileY = 0; tileY < tileCount; tileY++)
            for (var tileX = 0; tileX < tileCount; tileX++)
            {
                var positions = new Vector3[row * row];
                var colors = new uint[positions.Length];
                Array.Fill(colors, normal.Z < 0 ? 0xffc04020u : 0xff2040c0u);
                var indices = new uint[cells * cells * 6];
                for (var y = 0; y < row; y++)
                for (var x = 0; x < row; x++)
                {
                    var u = (tileX * cells + x) * (2f / (tileCount * cells)) - 1;
                    var v = (tileY * cells + y) * (2f / (tileCount * cells)) - 1;
                    positions[y * row + x] = normal + u * horizontal + v * vertical;
                }
                var next = 0;
                for (uint y = 0; y < cells; y++)
                for (uint x = 0; x < cells; x++)
                {
                    var a = y * row + x;
                    indices[next++] = a;
                    indices[next++] = a + 1;
                    indices[next++] = a + row;
                    indices[next++] = a + 1;
                    indices[next++] = a + row + 1;
                    indices[next++] = a + row;
                }
                tiles.Add(new(RenderMesh.Create(positions, indices, colors), Vector3.Zero));
            }
        }
        // End on a central back tile with a positive margin inside the horizon cone.
        (tiles[^1], tiles[^11]) = (tiles[^11], tiles[^1]);
        return tiles.ToArray();
    }
}
