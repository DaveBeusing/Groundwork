using System.Diagnostics;
using System.Numerics;
using Groundwork.Voxels;

namespace Groundwork.Rendering.D3D12.Tests;

public sealed partial class PresentationSmokeTests
{
    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(false, true)]
    [DataRow(true, true)]
    public async Task VolumeTerrainReuseEqualsTheFullBuildAfterAnEdit(bool appearance, bool atLodBorder)
    {
        using var run = new VolumeRun(editable: true, openFloor: true);
        var (before, after, frame) = await EditForReuse(run, atLodBorder);
        using (before)
        using (after)
        {
            var first = PackForReuse(before.Meshes, frame, appearance, null);
            AssertSameVertices(FullPack(before.Meshes, frame, appearance), first);
            Assert.AreEqual(0, first.CopiedTriangles + first.SharedTriangles);

            var edited = PackForReuse(after.Meshes, frame, appearance, first);
            AssertSameVertices(FullPack(after.Meshes, frame, appearance), edited);
            var total = edited.PackedTriangles + edited.CopiedTriangles + edited.SharedTriangles;
            Console.WriteLine($"VOLUME_REUSE appearance={appearance} lodBorder={atLodBorder} draws={edited.Slices.Length} " +
                $"packed={edited.PackedTriangles} copied={edited.CopiedTriangles} shared={edited.SharedTriangles}");

            Assert.IsTrue(edited.PackedTriangles > 0 && edited.SharedTriangles > 0);
            Assert.IsLessThan(0.7 * total, total - edited.SharedTriangles, "A small edit must save 30 percent of the upload.");

            // The way back, an unchanged window and another origin.
            AssertSameVertices(FullPack(before.Meshes, frame, appearance), PackForReuse(before.Meshes, frame, appearance, edited));
            var same = PackForReuse(after.Meshes, frame, appearance, edited);
            Assert.AreEqual(total, same.SharedTriangles);
            Assert.IsTrue(frame.TryRebase(new(96, 32, 0), out var moved));
            var rebased = PackForReuse(after.Meshes, moved, appearance, edited);
            Assert.AreEqual(total, rebased.CopiedTriangles);
            AssertSameVertices(FullPack(after.Meshes, moved, appearance), rebased);
        }
    }

    [TestMethod]
    public async Task VolumeTerrainReuseFallsBackForOtherLayoutsColorsAndCredits()
    {
        using var run = new VolumeRun(editable: true, openFloor: true);
        var (before, after, frame) = await EditForReuse(run, atLodBorder: false);
        using (before)
        using (after)
        {
            var first = PackForReuse(before.Meshes, frame, appearance: true, null);
            // Textured vertices cannot be taken over into a colored layout.
            var colored = PackForReuse(after.Meshes, frame, appearance: false, first);
            Assert.AreEqual(0, colored.CopiedTriangles + colored.SharedTriangles);
            AssertSameVertices(FullPack(after.Meshes, frame, false), colored);

            // A policy that changes or refuses is noticed although the meshes are unchanged.
            var changed = D3D12Renderer.PackVolumeTerrainReusing(before.Meshes, null, frame, long.MaxValue, long.MaxValue,
                static (_, _, _) => 7u, out var rejected, out _, true, first);
            Assert.IsFalse(rejected);
            Assert.AreEqual(0, changed!.CopiedTriangles + changed.SharedTriangles);
            Assert.AreEqual(7u, changed.Sources[0].Mesh.Colors[0]);
            Assert.IsNull(D3D12Renderer.PackVolumeTerrainReusing(before.Meshes, null, frame, long.MaxValue, long.MaxValue,
                static (_, _, _) => null, out rejected, out _, true, first));
            Assert.IsTrue(rejected);

            // Reuse never widens the admission.
            Assert.IsNull(D3D12Renderer.PackVolumeTerrainReusing(before.Meshes, null, frame, 65535, long.MaxValue,
                TestSurfaceColor, out rejected, out _, true, first));
            Assert.IsFalse(rejected);

            // Another window finds the meshes it has in common.
            var shifted = before.Meshes.ToArray().Reverse().Skip(1).ToArray();
            var part = PackForReuse(shifted, frame, appearance: true, first);
            Assert.AreEqual(0, part.PackedTriangles);
            AssertSameVertices(FullPack(shifted, frame, true), part);
        }
    }

    [TestMethod]
    public async Task VolumeTerrainReuseJoinsManyEditsInAFullBuild()
    {
        using var run = new VolumeRun(editable: true, openFloor: true, qualificationOverlayRows: 16384);
        var view = run.Terrain.View;
        Assert.IsTrue(run.Terrain.ConfirmMask(view));
        await run.Publish(1, cut: false);
        D3D12Renderer.VolumeTerrainPack? last = null;
        var (shared, joined) = (0, 0);
        for (var edit = 0; edit <= 13; edit++)
        {
            if (edit != 0)
            {
                var (x, y) = (8 + edit % 4 * 5, 8 + edit / 4 * 5);
                await run.CutFloor(null, CancellationToken.None, new VolumeBrushIntent(0, (ulong)edit, (ulong)edit, new(x - 1, y - 1, -2),
                    new(x + 1, y + 1, 1), VolumeBrushOperation.Remove), new(edit % 2 * 32 + 1, 32, 0));
            }
            using var lease = run.Terrain.TryRead();
            Assert.IsNotNull(lease);
            using (var registered = run.Terrain.TryRegisterFrame(lease.Info.Generation, run.Terrain.View, (ulong)edit + 1))
                Assert.IsTrue(registered is not null && run.Terrain.AcknowledgeFrame(registered));
            var pack = PackForReuse(lease.Meshes, view.Frame, appearance: true, last);
            AssertSameVertices(FullPack(lease.Meshes, view.Frame, true), pack);
            Assert.IsLessThanOrEqualTo(D3D12Renderer.MaximumVolumeSlices, pack.Slices.Length);
            Assert.IsLessThanOrEqualTo(D3D12Renderer.MaximumVolumeSources, pack.Sources.Length);
            var (held, live) = (pack.Sources.Sum(source => source.Mesh.Positions.Length), pack.Slices.Sum(slice => slice.Count * 3));
            Assert.IsLessThanOrEqualTo(live * 3L / 2, (long)held);
            shared += pack.SharedTriangles != 0 ? 1 : 0;
            joined += edit != 0 && pack.SharedTriangles == 0 ? 1 : 0;
            last = pack;
        }
        Console.WriteLine($"VOLUME_REUSE_CHAIN shared={shared} joined={joined}");
        Assert.IsTrue(shared > joined && joined > 0, "Unused triangles must end in a full build, but not after every edit.");
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task WarpVolumeTerrainReuseDrawsTheFullBuildAndSharesUnchangedBuffers(bool atLodBorder)
    {
        using var run = new VolumeRun(editable: true, openFloor: true);
        var (before, after, frame) = await EditForReuse(run, atLodBorder);
        using (before)
        using (after)
        {
            var gpu = new GpuDevice(true, enableDebugLayer: true, enableDred: true);
            using (gpu)
            {
                var first = PackForReuse(before.Meshes, frame, false, null);
                gpu.ActiveMeshGeometry = gpu.PrepareVolumeGeometry(first, long.MaxValue);
                Assert.AreEqual(0L, gpu.ActiveMeshGeometry.SavedBytes);
                AssertSameImage(before);
                var installedBytes = gpu.LiveMeshBytes;

                var edited = PackForReuse(after.Meshes, frame, false, first);
                // A candidate that is never installed leaves the active buffers alone.
                using (var cancelled = gpu.PrepareVolumeGeometry(edited, long.MaxValue))
                {
                    Assert.AreEqual(2, gpu.LiveMeshBuffers);
                    Assert.IsLessThan(2 * installedBytes, gpu.LiveMeshBytes);
                }
                Assert.AreEqual(1, gpu.LiveMeshBuffers);
                Assert.AreEqual(installedBytes, gpu.LiveMeshBytes);
                AssertSameImage(before);

                var candidate = gpu.PrepareVolumeGeometry(edited, long.MaxValue);
                Assert.IsLessThan(0.7 * (candidate.UploadedBytes + candidate.SavedBytes), candidate.UploadedBytes);
                Assert.IsGreaterThan(0, candidate.UploadedBytes);
                gpu.ActiveMeshGeometry.Dispose();
                gpu.ActiveMeshGeometry = candidate;
                Assert.AreEqual(1, gpu.LiveMeshBuffers);
                AssertSameImage(after);
                Console.WriteLine($"VOLUME_REUSE_UPLOAD lodBorder={atLodBorder} uploaded={candidate.UploadedBytes} " +
                    $"saved={candidate.SavedBytes}");

                // An unchanged window writes nothing. Without the old buffers the same pack is uploaded in full.
                var same = PackForReuse(after.Meshes, frame, false, edited);
                using (var unchanged = gpu.PrepareVolumeGeometry(same, long.MaxValue))
                    Assert.AreEqual(0, unchanged.UploadedBytes);
                gpu.ActiveMeshGeometry.Dispose();
                gpu.ActiveMeshGeometry = null;
                Assert.AreEqual(0L, gpu.LiveMeshBytes);
                gpu.ActiveMeshGeometry = gpu.PrepareVolumeGeometry(same, long.MaxValue);
                AssertSameImage(after);
                Assert.IsNull(gpu.CaptureDred());

                void AssertSameImage(VolumeStreamingLease lease)
                {
                    foreach (var height in new[] { 4d, 24d })
                    {
                        var camera = VolumeCameraAt(new(1, 1, frame), 32, height) with
                        {
                            Sunlight = new(Vector3.Normalize(new Vector3(1, 0.25f, 0.6f)), Vector3.One, new(0.12f)),
                            TerrainShadows = true,
                        };
                        Assert.IsTrue(D3D12Renderer.TryCreateVolumeFrame(camera, 1, out var scene));
                        var chunked = GpuDevice.RenderOffscreen(gpu, TerrainWidth, TerrainHeight, scene);
                        var kept = gpu.ActiveMeshGeometry;
                        var full = gpu.PrepareMeshGeometry(FullPack(lease.Meshes, frame, false));
                        gpu.ActiveMeshGeometry = full;
                        var expected = GpuDevice.RenderOffscreen(gpu, TerrainWidth, TerrainHeight, scene);
                        gpu.ActiveMeshGeometry = kept;
                        full.Dispose();
                        for (var y = 0; y < TerrainHeight; y++)
                            for (var x = 0; x < TerrainWidth; x++)
                                Assert.IsTrue(expected.DepthAt(x, y).Equals(chunked.DepthAt(x, y)) &&
                                    expected.ColorAt(x, y).SequenceEqual(chunked.ColorAt(x, y)), $"Pixel {x}, {y} at height {height} differs.");
                    }
                }
            }
            Assert.AreEqual(0, gpu.LiveMeshBuffers);
            Assert.AreEqual(0L, gpu.LiveMeshBytes);
            AssertCleanDiagnostics(new D3D12DiagnosticsSnapshot(gpu.Adapter, gpu.DebugLayerEnabled, gpu.DredEnabled,
                gpu.FinalDebugSummary, null), diagnosticsRequested: true);
        }
    }

    // Set GROUNDWORK_VOLUME_REUSE_MEASURE=1. Compares the CPU packing of one edit with the full build in turns.
    [TestMethod]
    public async Task VolumeTerrainReuseMeasurement()
    {
        if (Environment.GetEnvironmentVariable("GROUNDWORK_VOLUME_REUSE_MEASURE") != "1")
            return;
        using var run = new VolumeRun(editable: true, openFloor: true);
        var (before, after, frame) = await EditForReuse(run, atLodBorder: false);
        using (before)
        using (after)
        {
            var first = PackForReuse(before.Meshes, frame, true, null);
            List<double> full = [], reused = [];
            for (var round = 0; round < 40; round++)
            {
                Measure(full, null);
                Measure(reused, first);
            }
            Report("full", full);
            Report("reused", reused);

            void Measure(List<double> samples, D3D12Renderer.VolumeTerrainPack? previous)
            {
                var started = Stopwatch.GetTimestamp();
                _ = PackForReuse(after.Meshes, frame, true, previous);
                samples.Add(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            }
            static void Report(string name, List<double> samples)
            {
                var sorted = samples.Skip(10).Order().ToArray();
                Console.WriteLine(FormattableString.Invariant(
                    $"VOLUME_REUSE_MEASURE {name} median={sorted[15]:F3} ms p95={sorted[28]:F3} ms"));
            }
        }
    }

    private static async Task<(VolumeStreamingLease Before, VolumeStreamingLease After, PlanetLocalFrame Frame)> EditForReuse(
        VolumeRun run, bool atLodBorder)
    {
        var view = run.Terrain.View;
        Assert.IsTrue(run.Terrain.ConfirmMask(view));
        await run.Publish(1, cut: false);
        var before = run.Terrain.TryRead();
        Assert.IsNotNull(before);
        using (var registered = run.Terrain.TryRegisterFrame(before.Info.Generation, view, 1))
        {
            Assert.IsNotNull(registered);
            Assert.IsTrue(run.Terrain.AcknowledgeFrame(registered));
        }
        var transitions = before.Meshes.ToArray().SelectMany(mesh => mesh.Triangles.ToArray().Where(triangle => triangle.IsTransition)
            .Select(triangle => new LatticeCoordinate(mesh.Origin.X + (long)triangle.A.Position.X,
                mesh.Origin.Y + (long)triangle.A.Position.Y, 0))).OrderBy(place => Math.Abs(place.X - 32) + Math.Abs(place.Y - 32)).ToArray();
        Assert.IsNotEmpty(transitions);
        var center = atLodBorder ? transitions[0] : new LatticeCoordinate(16, 16, 0);
        await run.CutFloor(null, CancellationToken.None, new VolumeBrushIntent(0, 1, 1, new(center.X - 2, center.Y - 2, -2),
            new(center.X + 2, center.Y + 2, 1), VolumeBrushOperation.Remove));
        var after = run.Terrain.TryRead();
        Assert.IsNotNull(after);
        Assert.AreEqual(2UL, after.Info.TerrainRevision);
        return (before, after, view.Frame);
    }

    [TestMethod]
    public async Task VolumeTerrainReuseKeepsTheBouncedLightOfTheGroundBefore()
    {
        using var run = new VolumeRun(editable: true, openFloor: true);
        var (before, after, frame) = await EditForReuse(run, atLodBorder: false);
        using (before)
        using (after)
        {
            var first = PackForReuse(before.Meshes, frame, false, null);
            first.AddBouncedSurface(null);
            await first.BouncedSurface!.Ready;
            var old = first.BouncedSurface.Read();
            Assert.IsNotNull(old);

            // An edit and another origin give new cells, and the old ones serve until then.
            Assert.IsTrue(frame.TryRebase(new(96, 32, 0), out var moved));
            var rebased = PackForReuse(after.Meshes, moved, false, first);
            rebased.AddBouncedSurface(first);
            Assert.IsNotNull(rebased.BouncedSurface!.Read());
            await rebased.BouncedSurface.Ready;
            var edited = rebased.BouncedSurface.Read();
            Assert.IsNotNull(edited);
            Assert.AreNotSame(old, edited);
            Assert.IsNotEmpty(edited.Changed(old));
            Assert.IsLessThan(edited.Bricks, edited.Changed(old).Count, "Ground that did not change keeps its cells.");

            // The same triangles share the work.
            var same = PackForReuse(after.Meshes, moved, false, rebased);
            same.AddBouncedSurface(rebased);
            Assert.AreSame(rebased.BouncedSurface, same.BouncedSurface);
        }
    }

    private static D3D12Renderer.VolumeTerrainPack PackForReuse(ReadOnlySpan<PlanetVolumeMesh> meshes, PlanetLocalFrame frame,
        bool appearance, D3D12Renderer.VolumeTerrainPack? previous)
    {
        var pack = D3D12Renderer.PackVolumeTerrainReusing(meshes, null, frame, long.MaxValue, long.MaxValue, TestSurfaceColor,
            out var rejected, out _, appearance, previous);
        Assert.IsFalse(rejected);
        Assert.IsNotNull(pack);
        return pack;
    }

    private static RenderMeshRegion FullPack(ReadOnlySpan<PlanetVolumeMesh> meshes, PlanetLocalFrame frame, bool appearance)
    {
        var region = D3D12Renderer.PackVolumeTerrain(meshes, frame, long.MaxValue, long.MaxValue, TestSurfaceColor, out _, appearance);
        Assert.IsNotNull(region);
        return region;
    }

    // Slices only move the limits between draws. Order, winding and every vertex stay.
    private static void AssertSameVertices(RenderMeshRegion expected, D3D12Renderer.VolumeTerrainPack actual)
    {
        List<(int, int, int, uint, uint, TerrainAppearanceVertex)> left = [], right = [];
        foreach (var instance in expected.Instances)
            Flatten(left, instance.Mesh, 0, instance.Mesh.Indices.Length / 3);
        foreach (var slice in actual.Slices)
        {
            Assert.AreEqual(right.Count / RenderMesh.MaximumVertexCount, slice.Batch);
            Flatten(right, slice.Mesh, slice.First, slice.Count);
            Assert.AreEqual((right.Count - 1) / RenderMesh.MaximumVertexCount, slice.Batch);
        }
        Assert.HasCount(left.Count, right);
        for (var index = 0; index < left.Count; index++)
            Assert.AreEqual(left[index], right[index], $"Drawn vertex {index} differs.");

        static void Flatten(List<(int, int, int, uint, uint, TerrainAppearanceVertex)> result, RenderMesh mesh, int first, int count)
        {
            foreach (var index in mesh.Indices.Slice(first * 3, count * 3))
            {
                var position = mesh.Positions[(int)index];
                result.Add((BitConverter.SingleToInt32Bits(position.X), BitConverter.SingleToInt32Bits(position.Y),
                    BitConverter.SingleToInt32Bits(position.Z), mesh.Colors[(int)index], mesh.PackedNormals[(int)index],
                    mesh.TerrainAppearance.IsEmpty ? default : mesh.TerrainAppearance[(int)index]));
            }
        }
    }
}
