using System.Numerics;

namespace Groundwork.Rendering.D3D12.Tests;

// Blending between the near and the far mesh of a model (#114): the packed selection against a selection that adds the
// second mesh to the records of the default path.
public sealed partial class PropPackedSelectionTests
{
    [TestMethod]
    [DataRow(1)]
    [DataRow(2)]
    [DataRow(3)]
    public void PackedBlendSelectsBothMeshesBetweenTheirDistancesAndKeepsEverythingElse(int seed)
    {
        // The middle model never blends, and the last one has no distance between its meshes.
        PropModel[] models = [new(7, 20, .4f, 60, 9, 14), new(1, 3, .1f, 40, 4, 12), new(7, 2, 1.5f, 90, 20, 20)];
        const int cells = 30, perCell = 20, residents = 2 * cells * perCell;
        const ulong blendable = 0b101;
        const double fraction = .3;
        var random = new Random(seed);
        var expected = new Lane(new(new(cells, cells, residents, residents, 6), 42, 1, models), residents);
        var actual = new Lane(new(new(cells, cells, residents, residents, 6), 42, 1, models), residents);
        actual.Owner.EnablePackedSelection();
        actual.Owner.EnableMeshBlend();
        var keys = Enumerable.Range(0, cells).Select(i => new PropCellKey(i * 7 % cells, i % 5, 0)).ToArray();
        var payloads = new int[cells][];
        foreach (var lane in new[] { expected, actual })
        {
            lane.Owner.EnableFade();
            lane.Owner.Publish(new(Guid.Parse("11111111-1111-1111-1111-111111111111"), 1, 1, 1), keys);
        }
        for (var i = 0; i < cells; i++) Install(keys[i], i);
        var progress = new float[cells];
        var spans = new PropFadeSpan[residents];
        int blended = 0, unchanged = 0, faded = 0, off = 0, hysteresis = 0;
        PropPoint eye = default;
        var planes = Box;
        for (var step = 0; step < 300; step++)
        {
            if (step % 4 != 3)
            {
                eye = new(random.NextDouble() * 80 - 40, random.NextDouble() * 6, random.NextDouble() * 30 - 8);
                planes = step % 2 == 0 ? Box : View(random);
            }
            if (step % 37 == 9)
            {
                var index = random.Next(cells);
                Assert.IsTrue(expected.Owner.TryEvict(keys[index]) && actual.Owner.TryEvict(keys[index]));
                Install(keys[index], index);
            }
            for (var slot = 0; slot < cells; slot++) progress[slot] = step % 3 == 0 || random.Next(2) == 0 ? 1 : random.Next(3) / 4f;
            var mask = step % 7 == 5 ? 0 : blendable;
            expected.Owner.BeginFrame(); actual.Owner.BeginFrame();
            var single = expected.Owner.SelectFrame(eye, planes, expected.Visible);
            var wanted = new List<(VisibleProp Prop, double Distance, bool Both)>();
            foreach (var visible in expected.Visible.AsSpan(0, single))
            {
                Assert.IsTrue(expected.Owner.TryReadFrame(visible, out var data, out var center));
                var index = Array.FindIndex(models, model => model.Model == visible.Model && model.Material == visible.Material);
                var t = data.Translation;
                var distance = Math.Sqrt(new PropPoint(center.X + t.X, center.Y + t.Y, center.Z + t.Z).RelativeTo(eye).LengthSquared);
                var both = (mask >> index & 1) != 0 && distance > models[index].NearEnter && distance <= models[index].NearExit;
                wanted.Add((visible, distance, both));
                if (both) wanted.Add((visible with { Lod = (byte)(1 - visible.Lod) }, distance, true));
                else if (visible.Lod == 0 && distance > models[index].NearEnter) hysteresis++;
            }
            wanted.Sort((x, y) => x.Prop.CompareTo(y.Prop));

            var count = actual.Owner.SelectFramePacked(eye, planes, null, out _, new(mask, 0));
            Assert.AreEqual(wanted.Count, count, $"Step {step}.");
            Assert.AreEqual(new PropModelSet(mask, 0), actual.Owner.BlendedModels);
            Assert.AreEqual(count, actual.Owner.SelectedGroupCounts.ToArray().Sum());
            var changed = actual.Owner.WriteFrameReferences(default, payloads, actual.Written, _written(step), actual.Mapped, ref actual.Stamp);
            if (changed == 0 && count != 0) unchanged++;
            for (var i = 0; i < count; i++)
                Assert.AreEqual((uint)payloads[(int)wanted[i].Prop.CellSlot][wanted[i].Prop.InstanceIndex], actual.Mapped[i].Payload, $"Step {step}, reference {i}.");

            var found = actual.Owner.CollectFadeSpans(eye, fraction, progress, spans);
            Assert.IsGreaterThanOrEqualTo(0, found);
            var shares = new Dictionary<PropInstanceId, float>();
            for (int i = 0, span = 0; i < count; i++)
            {
                while (span < found && spans[span].Start + spans[span].Count <= i) span++;
                var run = span < found && spans[span].Start <= i ? spans[span] : default;
                var (prop, distance, both) = wanted[i];
                if (!both)
                {
                    if (run.Count != 0) { Assert.AreEqual((0f, 1f), (run.Lower, run.Upper)); faded++; }
                    else Assert.AreEqual(1f, progress[(int)prop.CellSlot]);
                    continue;
                }
                var model = models.Single(m => m.Model == prop.Model && m.Material == prop.Material);
                var share = (float)((model.NearExit - distance) / (model.NearExit - model.NearEnter));
                Assert.AreEqual(progress[(int)prop.CellSlot], run.Progress);
                Assert.AreEqual(prop.Lod == 0 ? 0f : share, run.Lower, 1e-5f);
                Assert.AreEqual(prop.Lod == 0 ? share : 1f, run.Upper, 1e-5f);
                // Both meshes meet at exactly the same bound.
                var bound = prop.Lod == 0 ? run.Upper : run.Lower;
                if (!shares.TryAdd(prop.Id, bound)) Assert.AreEqual(shares[prop.Id], bound);
                blended++;
            }
            var without = actual.Owner.CollectFadeSpans(eye, 0, progress, spans, fade: false);
            Assert.IsLessThanOrEqualTo(2 * shares.Count, without);
            Assert.AreEqual(2 * shares.Count, spans.AsSpan(0, without).ToArray().Sum(static span => span.Count));
            Assert.IsTrue(spans.AsSpan(0, without).ToArray().All(static span => span.Progress == 1));
            if (mask == 0) off++;
            if (step % 9 == 8) { expected.Owner.AbortFrame(); actual.Owner.AbortFrame(); }
            else { expected.Owner.CommitFrame(); actual.Owner.CommitFrame(); }
            Assert.AreEqual(expected.Owner.ResidentColorRevision, actual.Owner.ResidentColorRevision);
        }
        foreach (var (name, covered) in new[] { ("blended", blended), ("unchanged", unchanged), ("faded", faded), ("off", off), ("hysteresis", hysteresis) })
            Assert.IsGreaterThan(0, covered, $"The route never produced the case: {name}.");

        // Everything counts as written before, so only the stamp decides what a frame compares.
        static int _written(int step) => step == 0 ? 0 : residents;

        void Install(PropCellKey key, int index)
        {
            var placements = Enumerable.Range(0, random.Next(1, perCell + 1)).Select(ordinal => new PropPlacement((uint)ordinal,
                random.Next(models.Length), new((float)random.NextDouble() * 8 - 4, 0, (float)random.NextDouble() * 8 - 4),
                Quaternion.Identity, .5f + (float)random.NextDouble(), uint.MaxValue)).ToArray();
            foreach (var owner in new[] { expected.Owner, actual.Owner })
            {
                var request = Stage(owner, key, new(key.X * 3 - 36, 0, index % 3 * 8), placements);
                Assert.AreEqual(PropCellResult.Accepted, owner.ReadStagedLength(request, out var slot, out var length));
                Assert.AreEqual(PropCellResult.Accepted, owner.TryInstall(request));
                payloads[slot] = Enumerable.Range(random.Next(1000) * perCell, length).ToArray();
            }
        }
    }

    [TestMethod]
    public void PackedBlendStaysInsideItsBoundsAndChangesTheMostFrequentModelAtOnce()
    {
        PropModel[] models = [new(1, 1, 1, 60, 10, 20), new(2, 1, 1, 60, 10, 20), new(3, 1, 1, 60, 5, 8)];
        const int many = PropCellAdmission.MaximumBlendedInstances + 1, few = 20;
        Assert.AreEqual((many + 2 * few, 0b110ul), Select(many + few, spare: 1000));
        // The references never outgrow the table of the resident instances.
        Assert.AreEqual((2 * (2 * few + 3), 0b111ul), Select(2 * few + 3, spare: few + 3 + few));
        Assert.AreEqual((few + 3 + 2 * few, 0b110ul), Select(2 * few + 3, spare: few));
        Assert.AreEqual((2 * few + 3, 0b100ul), Select(2 * few + 3, spare: few - 1));

        (int Count, ulong Blended) Select(int instances, int spare)
        {
            var limits = new PropCellLimits(1, 1, instances, instances + spare, 6);
            var owner = new PropCellAdmission(limits, 1, 1, models);
            owner.EnablePackedSelection();
            var before = owner.MeasureOwnedArrayBytes();
            owner.EnableMeshBlend();
            owner.Publish(new(Guid.NewGuid(), 1, 1, 1), [default]);
            Assert.AreEqual(PropCellResult.Accepted, owner.TryInstall(Stage(owner, default, default, Enumerable.Range(0, instances).Select(i =>
                new PropPlacement((uint)i, i < few ? 1 : 0, new(15, 0, i * .001f), Quaternion.Identity, 1, 0)).ToArray())));
            var written = new PropFrameReference[limits.ResidentInstances];
            int[][] payloads = [Enumerable.Range(0, instances).ToArray()];
            var spans = new PropFadeSpan[2 * PropCellAdmission.MaximumBlendedInstances];
            long stamp = 0;
            var result = Step();
            var allocated = GC.GetAllocatedBytesForCurrentThread();
            var again = Step();
            Assert.AreEqual(allocated, GC.GetAllocatedBytesForCurrentThread());
            Assert.AreEqual(result, again);
            Assert.AreEqual(2 * (result.Count - instances), result.Drawn);
            owner.BeginFrame(); owner.AbortFrame();
            var words = (instances + 63) / 64;
            Assert.IsLessThanOrEqualTo(PropCellAdmission.MeshBlendUpperBoundBytes(limits),
                owner.MeasureOwnedArrayBytes().Scratch - before.Scratch - limits.ResidentInstances - 1 - sizeof(int) + words * sizeof(ulong));
            return (result.Count, result.Blended);

            (int Count, ulong Blended, int Drawn) Step()
            {
                owner.BeginFrame();
                var count = owner.SelectFramePacked(default, Box, null, out _, new(ulong.MaxValue, ulong.MaxValue));
                owner.WriteFrameReferences(default, payloads, written, 0, written, ref stamp);
                var blended = owner.BlendedModels;
                // Neighbours at the same distance share a run.
                var runs = owner.CollectFadeSpans(default, 0, [1], spans, fade: false);
                var drawn = 0;
                foreach (ref readonly var span in spans.AsSpan(0, runs)) drawn += span.Count;
                owner.CommitFrame();
                Assert.AreEqual(0ul, blended.High, "The stream has three models.");
                return (count, blended.Low, drawn);
            }
        }
    }

    [TestMethod]
    public void PackedBlendRejectsInvalidStreamsAndNeedsPackedSelection()
    {
        var mesh = RenderMesh.Create([default, Vector3.UnitX, Vector3.UnitY], [0, 1, 2]);
        var asset = new D3D12PropAsset(new(1, 1, 2, 40, 10, 15), mesh, mesh) { BlendsMeshes = true };
        var fade = new D3D12PropFade(default, .1f);
        Assert.AreEqual(PropModelSet.Of(0), new D3D12PropCells(new(1, 1, 1, 1, 2), 1, 42, 1, [asset], packedSelection: true, fade).MeshBlends);
        Assert.AreEqual(default, new D3D12PropCells(new(1, 1, 1, 1, 2), 1, 42, 1, [asset], packedSelection: false, fade).MeshBlends);
        Assert.ThrowsExactly<ArgumentException>(() => new D3D12PropCells(new(1, 1, 1, 1, 2), 1, 42, 1, [asset]));
        Assert.ThrowsExactly<ArgumentException>(() => new D3D12PropCells(new(1, 1, 1, 1, 2), 1, 42, 1, [asset with { Transparent = true }], fade));
        Assert.ThrowsExactly<InvalidOperationException>(new PropCellAdmission(new(1, 1, 1, 1, 2), 1, 1, [asset.Model]).EnableMeshBlend);
    }
}
