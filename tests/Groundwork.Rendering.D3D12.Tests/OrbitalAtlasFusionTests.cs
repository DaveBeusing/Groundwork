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
}
