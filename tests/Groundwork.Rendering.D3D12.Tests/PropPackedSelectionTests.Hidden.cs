using System.Diagnostics;
using System.Numerics;
using Groundwork.Voxels;

namespace Groundwork.Rendering.D3D12.Tests;

public sealed partial class PropPackedSelectionTests
{
    [TestMethod]
    [DataRow(1)]
    [DataRow(2)]
    public void PackedSelectionLeavesOutExactlyTheCellsBehindTheGround(int seed)
    {
        var random = new Random(seed);
        var cover = GroundHorizonScene.Ridge(default).Cover;
        PropModel[] models = [new(1, 1, 4.5f, 300, 22, 28), new(2, 1, 1.35f, 128, 18, 23), new(3, 1, 1, 32, 10, 14)];
        const int cells = 300, residents = cells * 24;
        var (expected, actual) = (NewLane(), NewLane());
        var keys = Enumerable.Range(0, cells).Select(static i => new PropCellKey(i, 0, 0)).ToArray();
        foreach (var lane in new[] { expected, actual })
            lane.Owner.Publish(new(Guid.Parse("11111111-1111-1111-1111-111111111111"), 1, 1, 1), keys);
        var payloads = new int[]?[cells];
        var boxes = new (PropPoint Origin, Vector3 Minimum, Vector3 Maximum)[cells];
        for (var slot = 0; slot < cells; slot++)
        {
            // With up along Y the ridge lies along X.
            var origin = new PropPoint(280 * random.NextDouble() - 90, 0, 180 * random.NextDouble() - 90);
            var placements = Enumerable.Range(0, 1 + random.Next(24)).Select(i => new PropPlacement((uint)i, random.Next(models.Length),
                new(8 * random.NextSingle(), 4 * random.NextSingle(), 8 * random.NextSingle()), Quaternion.Identity, 0.5f + random.NextSingle(), uint.MaxValue)).ToArray();
            foreach (var lane in new[] { expected, actual })
                Assert.AreEqual(PropCellResult.Accepted, lane.Owner.TryInstall(Stage(lane.Owner, keys[slot], origin, placements)));
            payloads[slot] = Enumerable.Range(slot * 24, placements.Length).ToArray();
            var box = (Origin: origin, Minimum: new Vector3(float.MaxValue), Maximum: new Vector3(float.MinValue));
            foreach (var prop in placements)
            {
                // The axes of the cover are Z, X and Y.
                var place = new Vector3(prop.Translation.Z, prop.Translation.X, prop.Translation.Y);
                var reach = new Vector3(prop.Scale * models[prop.ModelIndex].Radius);
                box = (origin, Vector3.Min(box.Minimum, place - reach), Vector3.Max(box.Maximum, place + reach));
            }
            boxes[slot] = box;
        }

        var (horizon, check) = (new GroundHorizon(), new GroundHorizon());
        var hidden = 0;
        PropFrustumPlane[] wide = [new(Vector3.UnitX, 400), new(-Vector3.UnitX, 400), new(Vector3.UnitY, 400), new(-Vector3.UnitY, 400),
            new(Vector3.UnitZ, 400), new(-Vector3.UnitZ, 400)];
        for (var step = 0; step < 40; step++)
        {
            var eye = new PropPoint(2 * step - 30, 2, random.Next(-20, 20));
            var planes = step % 3 == 0 ? wide : View(random);
            PropCellKey? required = step % 4 == 0 ? keys[random.Next(cells)] : null;
            foreach (var lane in new[] { expected, actual }) lane.Owner.BeginFrame();
            horizon.Begin(cover, eye);
            check.Begin(cover, eye);
            var behind = Enumerable.Range(0, cells).Where(slot => keys[slot] != required && Hides(slot)).ToHashSet();
            var all = expected.Owner.SelectFramePacked(eye, planes, required, out var wanted);
            var count = actual.Owner.SelectFramePacked(eye, planes, required, out var included, 0, horizon);
            Assert.AreEqual(wanted, included);
            Assert.IsLessThanOrEqualTo(behind.Count, actual.Owner.HiddenCells);
            expected.Owner.WriteFrameReferences(default, payloads, expected.Written, 0, [], ref expected.Stamp);
            _ = expected.Packed(eye, planes, default, payloads, required);
            long stamp = 0;
            actual.Owner.WriteFrameReferences(default, payloads, actual.Written, 0, actual.Mapped, ref stamp);
            var visible = expected.Written.AsSpan(0, all).ToArray().Where(reference => !behind.Contains((int)reference.Payload / 24)).ToArray();
            CollectionAssert.AreEqual(visible, actual.Written.AsSpan(0, count).ToArray());
            hidden += all - count;
            // Meshes change with the distance also behind the ground, so nothing jumps when a cell appears.
            foreach (var lane in new[] { expected, actual }) lane.Owner.CommitFrame();
            foreach (var lane in new[] { expected, actual }) lane.Owner.BeginFrame();
            Assert.AreEqual(expected.Owner.SelectFramePacked(eye, wide, null, out _), actual.Owner.SelectFramePacked(eye, wide, null, out _));
            Assert.AreEqual(0, actual.Owner.HiddenCells);
            Assert.IsTrue(expected.Owner.SelectedGroupCounts.SequenceEqual(actual.Owner.SelectedGroupCounts));
            foreach (var lane in new[] { expected, actual }) lane.Owner.AbortFrame();

            bool Hides(int slot)
            {
                var offset = boxes[slot].Origin.RelativeTo(eye);
                var middle = new Vector3((float)offset.Z, (float)offset.X, (float)offset.Y);
                // The selection adds a centimetre.
                return check.Hides(middle + boxes[slot].Minimum - new Vector3(0.011f), middle + boxes[slot].Maximum + new Vector3(0.011f));
            }
        }
        Assert.IsGreaterThan(1000, hidden);

        Lane NewLane()
        {
            var lane = new Lane(new(new(cells, cells, residents, residents, 6), 42, 1, models), residents);
            lane.Owner.EnablePackedSelection();
            return lane;
        }
    }

    // Unqualified numbers of the developer machine: 896 cells with 64 props each around one eye.
    [TestMethod]
    public void PackedSelectionWithAHorizonAllocatesNothing()
    {
        var cover = GroundHorizonScene.Ridge(default).Cover;
        PropModel[] models = [new(1, 1, 4.5f, 300, 22, 28), new(2, 1, 1, 128, 10, 14)];
        const int cells = 896, each = 64;
        var lane = new Lane(new(new(cells, cells, cells * each, cells * each, 4), 42, 1, models), cells * each);
        lane.Owner.EnablePackedSelection();
        var keys = Enumerable.Range(0, cells).Select(static i => new PropCellKey(i, 0, 0)).ToArray();
        lane.Owner.Publish(new(Guid.Parse("11111111-1111-1111-1111-111111111111"), 1, 1, 1), keys);
        for (var slot = 0; slot < cells; slot++)
            Assert.AreEqual(PropCellResult.Accepted, lane.Owner.TryInstall(Stage(lane.Owner, keys[slot], new(slot % 32 * 8 - 64, 0, slot / 32 * 8 - 112),
                Enumerable.Range(0, each).Select(static i => new PropPlacement((uint)i, i % 2, new(i % 8, 0, i / 8), Quaternion.Identity, 1, uint.MaxValue)).ToArray())));
        var horizon = new GroundHorizon();
        PropFrustumPlane[] view = new[] { new Vector3(1, 0, 1), new(1, 0, -1), new(1, 1, 0), new(1, -1, 0), new(1, 0, 0), new(-1, 0, 0) }
            .Select((normal, i) => new PropFrustumPlane(Vector3.Normalize(normal), i == 5 ? 400 : 0)).ToArray();
        foreach (var ground in new[] { null, cover })
        {
            var times = new double[1000];
            long allocated = 0;
            var count = 0;
            for (var round = -1000; round < times.Length; round++)
            {
                lane.Owner.BeginFrame();
                var before = GC.GetAllocatedBytesForCurrentThread();
                var start = Stopwatch.GetTimestamp();
                horizon.Begin(ground, default);
                count = lane.Owner.SelectFramePacked(default, view, null, out _, 0, horizon);
                var elapsed = Stopwatch.GetElapsedTime(start).TotalMicroseconds;
                lane.Owner.CommitFrame();
                if (round < 0) continue;
                times[round] = elapsed;
                allocated += GC.GetAllocatedBytesForCurrentThread() - before;
            }
            Array.Sort(times);
            Console.WriteLine($"HORIZON selection {(ground is null ? "without" : "with")} ground: {count} props, {lane.Owner.HiddenCells} hidden cells, p50 {times[500]:F1} us, p99 {times[990]:F1} us");
            Assert.AreEqual(0, allocated);
            Assert.AreEqual(ground is null, lane.Owner.HiddenCells == 0);
        }
    }

    [TestMethod]
    public void WarpPackedNativeFrameKeepsEveryPixelWithoutTheCellsBehindTheGround()
    {
        var tree = RenderMesh.Create([new(0, -1, -1), new(0, -1, 1), new(0, 1, 0)], [0, 1, 2], [0xff0000ff, 0xff00ff00, 0xffff0000]);
        var (ridge, cover) = GroundHorizonScene.Ridge(default);
        var results = new List<(byte[] Pixels, D3D12PropStatistics Statistics)>();
        foreach (var skip in new[] { false, true })
        {
            var props = new D3D12PropCells(new(3, 3, 24, 24, 2), 8, 42, 1, [new(new(1, 1, 2, 300, 6, 8), tree, tree)], packedSelection: true);
            PropCellKey[] keys = [new(0, 0, 0), new(1, 0, 0), new(2, 0, 0)];
            props.Publish(new(Guid.Parse("22222222-2222-2222-2222-222222222222"), 1, 1, 1), keys);
            // Before the ridge, behind it, and behind it but above its crest.
            StageCell(keys[0], new(12, 1, 0));
            StageCell(keys[1], new(90, 2, 0));
            StageCell(keys[2], new(60, 78, 0));
            using var gpu = new GpuDevice(true, enableDebugLayer: true, region: new([new(ridge, Vector3.Zero)]));
            if (skip) gpu.ActiveMeshGeometry!.Cover = new(cover);
            gpu.PropStream = props;
            var view = new VolumeViewIdentity(1, 1, PlanetLocalFrame.Create(default));
            gpu.PropTerrain = new(1, 1, view, default, 1, "props");
            var camera = new VolumeCamera(view, default, Vector3.UnitX, Vector3.UnitY, 2, .1f, 300, Vector4.One, Vector4.Zero);
            Assert.IsTrue(D3D12Renderer.TryCreateVolumeFrame(camera, 1, out var frame));
            var image = GpuDevice.RenderOffscreen(gpu, 96, 96, frame);
            var pixels = new List<byte>();
            for (var y = 0; y < 96; y++)
                for (var x = 0; x < 96; x++)
                {
                    pixels.AddRange(image.ColorAt(x, y));
                    pixels.AddRange(BitConverter.GetBytes(image.DepthAt(x, y)));
                }
            results.Add((pixels.ToArray(), props.ReadStatistics()));

            void StageCell(PropCellKey key, PropPoint origin)
            {
                Assert.AreEqual(PropCellResult.Accepted, props.TryRequest(key, 8, out var request));
                Assert.AreEqual(PropCellResult.Accepted, props.TryStage(request, origin, Enumerable.Range(0, 8).Select(static i =>
                    new PropPlacement((uint)i, 0, new(0, 0, 2 * i - 7), Quaternion.Identity, 1, uint.MaxValue)).ToArray()));
            }
        }
        CollectionAssert.AreEqual(results[0].Pixels, results[1].Pixels);
        Assert.AreEqual((24, 0, 0), (results[0].Statistics.Instances, results[0].Statistics.HiddenCells, results[0].Statistics.HiddenInstances));
        Assert.AreEqual((16, 1, 8), (results[1].Statistics.Instances, results[1].Statistics.HiddenCells, results[1].Statistics.HiddenInstances));
    }
}
