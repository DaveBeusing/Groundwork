using System.Numerics;

namespace Groundwork.Rendering.D3D12.Tests;

public sealed partial class PresentationSmokeTests
{
    [TestMethod]
    [TestCategory("WindowsDesktopSmoke")]
    public void WarpNativeOrbitalCaptureNormalConePreservesPixelsAndOnlyRemovesSubmittedGroups() =>
        VerifyNativeOrbitalNormalCone(true);

    [TestMethod]
    [TestCategory("WindowsDesktopSmoke")]
    public void NvidiaNativeOrbitalCaptureNormalConePreservesPixelsAndOnlyRemovesSubmittedGroups() =>
        VerifyNativeOrbitalNormalCone(false);

    // #212: the same fixed orbital source with and without opt-in normal-cone rejection. Each view must render
    // bit-identical color and depth, submit a subset of the groups and report every rejected group exactly once.
    private static void VerifyNativeOrbitalNormalCone(bool warp)
    {
        var tiles = ClosedCubeTiles();
        var marker = new RenderMeshInstance(RenderMesh.Create(
            [new(20, 0, -1.05f), new(20.1f, 0, -1.05f), new(20, .1f, -1.05f)], [0, 1, 2, 2, 1, 0]), Vector3.Zero);
        var plain = RenderMeshRegion.CreateFixedOrbital(tiles, marker, true, true, .9, enableNormalConeCulling: false);
        var coned = RenderMeshRegion.CreateFixedOrbital(tiles, marker, true, true, .9, enableNormalConeCulling: true);
        Assert.IsFalse(plain.UsesNormalConeCulling);
        Assert.IsTrue(coned.UsesNormalConeCulling);
        Vector3[] eyes = [new(0, 0, 4), new(2.2f, 1.6f, 3.1f), new(-1.3f, -2.4f, 2.6f), new(.3f, .2f, 2.2f)];
        var totalBackFacing = 0;
        foreach (var eye in eyes)
        {
            var scene = new RenderScene(Matrix4x4.Identity, Vector4.One,
                Matrix4x4.CreateLookAt(eye, Vector3.Zero, MathF.Abs(eye.Y) > 2 ? Vector3.UnitZ : Vector3.UnitY), 1, .1f, 20);
            var admitted = RenderNormalConeView(warp, plain, scene, false, out var plainRecord);
            var culled = RenderNormalConeView(warp, coned, scene, false, out var conedRecord);
            // Admission needs the eye and near plane outside the cube's outer radius (sqrt 3).
            Assert.IsTrue(plainRecord.HorizonAdmitted, $"eye {eye}"); Assert.IsTrue(conedRecord.HorizonAdmitted, $"eye {eye}");
            Assert.IsFalse(plainRecord.NormalConeEnabled); Assert.IsTrue(conedRecord.NormalConeEnabled);
            Assert.AreEqual(0, Count(plainRecord.BackFacingRejected));
            AssertNormalConeRecord(conedRecord, coned.Instances);
            AssertNormalConeRecord(plainRecord, plain.Instances);
            for (var index = 0; index < coned.Instances.Length; index++)
                if (conedRecord.TerrainSubmitted.Contains(index))
                    Assert.IsTrue(plainRecord.TerrainSubmitted.Contains(index), $"Group {index} must not gain submission from the cone.");
            Assert.IsLessThanOrEqualTo(plainRecord.SubmittedTerrainTriangles, conedRecord.SubmittedTerrainTriangles);
            Assert.IsFalse(conedRecord.BackFacingRejected.Contains(96), "The marker is never cone-rejected.");
            Assert.AreEqual(plainRecord.TerrainSubmitted.Contains(96), conedRecord.TerrainSubmitted.Contains(96));
            AssertSamePixels(admitted, culled);
            var backFacing = Count(conedRecord.BackFacingRejected);
            totalBackFacing += backFacing;
            Console.WriteLine($"NORMAL CONE NATIVE adapter={(warp ? "warp" : "hardware")}; eye=({eye.X:R},{eye.Y:R},{eye.Z:R}); " +
                $"backFacing={backFacing}; submittedTrianglesPlain={plainRecord.SubmittedTerrainTriangles}; " +
                $"submittedTrianglesCone={conedRecord.SubmittedTerrainTriangles}");

            // Without an admitted horizon the cone has no closed-shell proof and must not reject anything.
            var suppressedPlain = RenderNormalConeView(warp, plain, scene, true, out var suppressedPlainRecord);
            var suppressedCone = RenderNormalConeView(warp, coned, scene, true, out var suppressedConeRecord);
            Assert.IsFalse(suppressedConeRecord.HorizonAdmitted);
            Assert.AreEqual(0, Count(suppressedConeRecord.BackFacingRejected));
            Assert.AreEqual(suppressedPlainRecord.TerrainSubmitted, suppressedConeRecord.TerrainSubmitted);
            Assert.AreEqual(suppressedPlainRecord.SubmittedTerrainTriangles, suppressedConeRecord.SubmittedTerrainTriangles);
            AssertSamePixels(suppressedPlain, suppressedCone);
            AssertSamePixels(admitted, suppressedCone);
        }
        Assert.IsGreaterThan(0, totalBackFacing, "The fixture views must exercise back-facing rejection.");
    }

    private static OffscreenFrame RenderNormalConeView(bool warp, RenderMeshRegion region, RenderScene scene, bool suppress,
        out D3D12OrbitalFrameRecord record)
    {
        var trace = new GpuOrbitalCaptureTrace(4);
        var frame = new RenderFrame(1, new(.15f, .25f, .35f, 1), scene with { SuppressOrbitalHorizon = suppress })
            { OrbitalCaptureBinding = OrbitalBindingA };
        using var gpu = new GpuDevice(warp, enableDebugLayer: true, enableDred: true, region: region,
            twilightPreview: false, sessionOrbitalMeshes: true, orbitalCapture: trace);
        AssertPlanetAdapter(gpu.Adapter, warp);
        var pixels = GpuDevice.RenderOffscreen(gpu, 128, 96, frame);
        Assert.IsTrue(trace.TryRead(out record));
        Assert.IsTrue(record.Complete);
        Assert.AreEqual(97, record.GroupCount);
        Assert.AreEqual(0L, trace.DroppedCount); Assert.AreEqual(0L, trace.AttachmentFailures);
        Assert.IsNull(gpu.CaptureDred()); gpu.Dispose();
        AssertCleanDiagnostics(new(gpu.Adapter, gpu.DebugLayerEnabled, gpu.DredEnabled, gpu.FinalDebugSummary, null), true);
        return pixels;
    }

    private static void AssertNormalConeRecord(in D3D12OrbitalFrameRecord record, ReadOnlySpan<RenderMeshInstance> instances)
    {
        Assert.IsTrue(record.MatrixAvailable); Assert.AreEqual(0, Count(record.Unknown));
        ulong triangles = 0;
        for (var index = 0; index < instances.Length; index++)
        {
            var decisions = (record.FrustumRejected.Contains(index) ? 1 : 0) + (record.HorizonRejected.Contains(index) ? 1 : 0) +
                (record.DamageRejected.Contains(index) ? 1 : 0) + (record.BackFacingRejected.Contains(index) ? 1 : 0) +
                (record.TerrainSubmitted.Contains(index) ? 1 : 0);
            Assert.AreEqual(1, decisions, $"Actual group {index} must have one final decision.");
            if (record.TerrainSubmitted.Contains(index)) triangles += (ulong)instances[index].Mesh.Indices.Length / 3;
        }
        Assert.AreEqual(triangles, record.SubmittedTerrainTriangles);
    }

    private static void AssertSamePixels(OffscreenFrame expected, OffscreenFrame actual)
    {
        for (var y = 0; y < 96; y++) for (var x = 0; x < 128; x++)
        {
            Assert.IsTrue(expected.ColorAt(x, y).SequenceEqual(actual.ColorAt(x, y)), $"Color differs at ({x},{y}).");
            Assert.AreEqual(expected.DepthAt(x, y), actual.DepthAt(x, y), $"Depth differs at ({x},{y}).");
        }
    }
}
