using System.Diagnostics;
using System.Numerics;
using Groundwork.Voxels;

namespace Groundwork.Rendering.D3D12.Tests;

// WP16 packed frame selection with fused reference write (#114): exact parity with the per-instance
// selection, reference build and change scan, and an unqualified alternating A/B timing screen.
[TestClass]
public sealed partial class PropPackedSelectionTests
{
    private static readonly PropFrustumPlane[] Box = [new(Vector3.UnitX, 64), new(-Vector3.UnitX, 64),
        new(Vector3.UnitY, 64), new(-Vector3.UnitY, 64), new(Vector3.UnitZ, 64), new(-Vector3.UnitZ, 64)];

    [TestMethod]
    [DataRow(1)]
    [DataRow(2)]
    [DataRow(3)]
    public void PackedReferencesMatchDefaultAcrossViewsReplacementEvictionRebaseAndMixedPaths(int seed)
    {
        // Model order differs from identity order, ranges differ, and one model has no near LOD.
        PropModel[] models = [new(7, 20, .4f, 60, 9, 14), new(1, 3, .1f, 18, 4, 8), new(7, 2, 1.5f, 90, 20, 20),
            new(3, 9, .2f, 40, 0, 0), new(2, 1, .7f, 35, 12, 30)];
        const int cells = 40, perCell = 150, residents = cells * perCell;
        var random = new Random(seed);
        var expected = new Lane(new(new(cells, cells, residents, residents, 10), 42, 1, models), residents);
        var actual = new Lane(new(new(cells, cells, residents, residents, 10), 42, 1, models), residents);
        actual.Owner.EnablePackedSelection();
        var keys = Enumerable.Range(0, 60).Select(i => new PropCellKey(i * 7 % 60 - 30, i % 5, i % 3)).ToArray();
        var world = Guid.Parse("11111111-1111-1111-1111-111111111111");
        foreach (var lane in new[] { expected, actual })
            lane.Owner.Publish(new(world, 1, 1, 1), keys.AsSpan(0, cells));
        var payloads = new int[cells][];
        var nextPayload = 0;
        for (var i = 0; i < cells; i++) Install(keys[i]);

        int partial = 0, empty = 0, replaced = 0, aborted = 0, evicted = 0, unchanged = 0, hysteresis = 0;
        var eye = default(PropPoint);
        var planes = Box;
        var origin = new PropPoint(100.5, -3, 7);
        for (var step = 0; step < 500; step++)
        {
            if (step % 4 != 3) // Every fourth frame repeats the view.
            {
                eye = step % 41 == 0 ? new(5000, 0, 0) : new(random.NextDouble() * 80 - 40, random.NextDouble() * 12 - 6, random.NextDouble() * 80 - 40);
                planes = step % 5 == 0 ? Box : View(random);
            }
            if (step % 29 == 0) origin = new(random.Next(-9, 9) * 32, 0, random.Next(-9, 9) * 32);
            if (step % 31 == 7)
            {
                var key = keys[random.Next(cells)];
                Assert.IsTrue(expected.Owner.TryEvict(key) && actual.Owner.TryEvict(key));
                Install(key); // Reuses the freed physical slot.
                evicted++;
            }
            if (step % 11 == 4)
            {
                // The public path changes the authoritative near flags of the packed owner directly.
                var count = expected.Owner.Select(eye, planes, expected.Visible);
                Assert.AreEqual(count, actual.Owner.Select(eye, planes, actual.Visible));
                CollectionAssert.AreEqual(expected.Visible[..count], actual.Visible[..count]);
            }
            expected.Owner.BeginFrame();
            actual.Owner.BeginFrame();
            var framePayloads = (int[]?[])payloads.Clone();
            PropCellRequest[]? pending = null;
            if (step % 9 == 2)
            {
                var key = keys[random.Next(cells)];
                var placements = Placements(random.Next(1, perCell + 1));
                var center = Origin(key);
                pending = [Stage(expected.Owner, key, center, placements), Stage(actual.Owner, key, center, placements)];
                foreach (var (owner, request) in new[] { (expected.Owner, pending[0]), (actual.Owner, pending[1]) })
                {
                    Assert.AreEqual(PropCellResult.Accepted, owner.ReadStagedLength(request, out var slot, out _));
                    owner.PrepareFrameInstall(request, slot);
                    framePayloads[slot] = NewPayload(placements.Length);
                }
            }
            var required = step % 3 == 0 ? (PropCellKey?)null : keys[random.Next(cells)];
            var wanted = expected.Default(eye, planes, origin, framePayloads!, required);
            // Mix the default frame path into the packed owner as well.
            var got = step % 13 == 6 ? actual.Default(eye, planes, origin, framePayloads!, required) :
                actual.Packed(eye, planes, origin, framePayloads!, required);
            Assert.AreEqual(wanted, got, $"Count, changed references or required cell differ at step {step}.");
            CollectionAssert.AreEqual(expected.Written[..wanted.Count], actual.Written[..wanted.Count], $"References differ at step {step}.");
            CollectionAssert.AreEqual(expected.Mapped, actual.Mapped, $"Mapped references differ at step {step}.");
            CollectionAssert.AreEqual(expected.Owner.SelectedGroupCounts.ToArray(), actual.Owner.SelectedGroupCounts.ToArray());
            for (int group = 0, start = 0; group < models.Length * 2; start += expected.Owner.SelectedGroupCounts[group++])
                if (expected.Owner.SelectedGroupCounts[group] != 0)
                    Assert.AreEqual((expected.Visible[start].Model, expected.Visible[start].Material, expected.Visible[start].Lod),
                        actual.Owner.SelectedGroupKey(group));
            if (wanted.Count == 0) empty++;
            else if (wanted.Count < expected.Owner.Usage.ResidentInstances) partial++;
            if (wanted.Changed == 0 && wanted.Count != 0) unchanged++;
            for (var i = 0; i < wanted.Count; i++)
            {
                var visible = expected.Visible[i];
                Assert.IsTrue(expected.Owner.TryReadFrame(visible, out var data, out var center));
                var model = models.Single(m => m.Model == visible.Model && m.Material == visible.Material);
                var distance = new PropPoint(center.X + data.Translation.X, center.Y + data.Translation.Y,
                    center.Z + data.Translation.Z).RelativeTo(eye).LengthSquared;
                if (visible.Lod == 0 && distance > (double)model.NearEnter * model.NearEnter) hysteresis++;
            }
            if (step % 7 == 6 || pending is not null && step % 2 == 0)
            {
                expected.Owner.AbortFrame(); actual.Owner.AbortFrame();
                if (pending is not null)
                {
                    Assert.IsTrue(expected.Owner.TryCancel(pending[0]) && actual.Owner.TryCancel(pending[1]));
                    aborted++;
                }
            }
            else
            {
                expected.Owner.CommitFrame(); actual.Owner.CommitFrame();
                if (pending is not null) { payloads = framePayloads!; replaced++; }
            }
            Assert.AreEqual(expected.Owner.ResidentColorRevision, actual.Owner.ResidentColorRevision, $"Color revision differs at step {step}.");
            Assert.AreEqual(expected.Owner.Usage, actual.Owner.Usage);
        }
        foreach (var (name, covered) in new[] { ("partial", partial), ("empty", empty), ("replaced", replaced), ("aborted", aborted),
            ("evicted", evicted), ("unchanged", unchanged), ("hysteresis", hysteresis) })
            Assert.IsGreaterThan(0, covered, $"The route never produced the case: {name}.");

        void Install(PropCellKey key)
        {
            var placements = Placements(random.Next(1, perCell + 1));
            var slot = -1;
            foreach (var owner in new[] { expected.Owner, actual.Owner })
            {
                var request = Stage(owner, key, Origin(key), placements);
                Assert.AreEqual(PropCellResult.Accepted, owner.ReadStagedLength(request, out slot, out _));
                Assert.AreEqual(PropCellResult.Accepted, owner.TryInstall(request));
            }
            payloads[slot] = NewPayload(placements.Length);
        }

        static PropPoint Origin(PropCellKey key) => new(key.X * 2.5 + .125, key.Y, key.Z * 9 - 9);
        int[] NewPayload(int count) { nextPayload += count; return Enumerable.Range(nextPayload - count, count).Reverse().ToArray(); }

        PropPlacement[] Placements(int count) => Enumerable.Range(0, count).Select(i => new PropPlacement((uint)(i * 2 + 1),
            random.Next(models.Length), new((float)random.NextDouble() * 12 - 6, (float)random.NextDouble() * 4, (float)random.NextDouble() * 12 - 6),
            Quaternion.Identity, .25f + (float)random.NextDouble() * 3, uint.MaxValue)).ToArray();
    }

    [TestMethod]
    [DataRow(1)]
    [DataRow(2)]
    public void PackedFadeSpansMatchTheRecordsAndCoverEveryChangingInstance(int seed)
    {
        const double fraction = .3;
        const int cells = 24, perCell = 12, residents = cells * perCell;
        PropModel[] models = [new(7, 20, .4f, 40, 9, 14), new(1, 3, .1f, 18, 4, 8), new(3, 9, 2, 6, 0, 0)];
        var random = new Random(seed);
        var records = new Lane(new(new(cells, cells, residents, residents, 6), 42, 1, models), residents);
        var packed = new Lane(new(new(cells, cells, residents, residents, 6), 42, 1, models), residents);
        packed.Owner.EnablePackedSelection();
        var keys = Enumerable.Range(0, cells).Select(i => new PropCellKey(i * 7 % cells, i % 5, 0)).ToArray();
        var payloads = new int[cells][];
        foreach (var lane in new[] { records, packed })
        {
            lane.Owner.EnableFade();
            lane.Owner.Publish(new(Guid.Parse("11111111-1111-1111-1111-111111111111"), 1, 1, 1), keys);
        }
        for (var i = 0; i < cells; i++)
        {
            var placements = Enumerable.Range(0, random.Next(1, perCell + 1)).Select(ordinal => new PropPlacement((uint)ordinal,
                random.Next(models.Length), new((float)random.NextDouble() * 8 - 4, 0, (float)random.NextDouble() * 8 - 4),
                Quaternion.Identity, .5f + (float)random.NextDouble(), uint.MaxValue)).ToArray();
            foreach (var owner in new[] { records.Owner, packed.Owner })
            {
                var request = Stage(owner, keys[i], new(keys[i].X * 3 - 36, 0, i % 3 * 8), placements);
                Assert.AreEqual(PropCellResult.Accepted, owner.ReadStagedLength(request, out var slot, out var length));
                Assert.AreEqual(PropCellResult.Accepted, owner.TryInstall(request));
                payloads[slot] = Enumerable.Range(slot * perCell, length).ToArray();
            }
        }
        var progress = new float[cells];
        PropFadeSpan[] expected = new PropFadeSpan[residents], actual = new PropFadeSpan[residents];
        int byTime = 0, byDistance = 0, settled = 0, joined = 0;
        for (var step = 0; step < 300; step++)
        {
            // Some frames have no running fade, and cells that arrived together share their progress.
            for (var slot = 0; slot < cells; slot++)
                progress[slot] = step % 3 == 0 || random.Next(2) == 0 ? 1 : random.Next(3) / 4f;
            var eye = new PropPoint(random.NextDouble() * 80 - 40, random.NextDouble() * 6, random.NextDouble() * 40 - 20);
            var planes = step % 2 == 0 ? Box : View(random);
            records.Owner.BeginFrame(); packed.Owner.BeginFrame();
            var count = records.Default(eye, planes, default, payloads, null).Count;
            Assert.AreEqual(count, packed.Packed(eye, planes, default, payloads, null).Count);
            var spans = records.Owner.CollectFadeSpans(records.Visible.AsSpan(0, count), eye, fraction, progress, expected);
            Assert.AreEqual(spans, packed.Owner.CollectFadeSpans(eye, fraction, progress, actual));
            CollectionAssert.AreEqual(expected[..spans], actual[..spans], $"Spans differ at step {step}.");
            if (spans > 1)
            {
                Assert.AreEqual(-1, records.Owner.CollectFadeSpans(records.Visible.AsSpan(0, count), eye, fraction, progress, new PropFadeSpan[spans - 1]));
                Assert.AreEqual(-1, packed.Owner.CollectFadeSpans(eye, fraction, progress, new PropFadeSpan[spans - 1]));
            }
            for (int i = 0, span = 0; i < count; i++)
            {
                var visible = records.Visible[i];
                while (span < spans && expected[span].Start + expected[span].Count <= i) span++;
                var inside = span < spans && expected[span].Start <= i;
                if (inside)
                {
                    Assert.AreEqual(progress[(int)visible.CellSlot], expected[span].Progress);
                    if (progress[(int)visible.CellSlot] < 1) byTime++; else byDistance++;
                    if (i > expected[span].Start && records.Visible[i - 1].CellSlot != visible.CellSlot) joined++;
                    continue;
                }
                settled++;
                Assert.AreEqual(1f, progress[(int)visible.CellSlot]);
                var model = models.Single(m => m.Model == visible.Model);
                Assert.IsTrue(records.Owner.TryReadFrame(visible, out var data, out var center));
                var distance = Math.Sqrt(new PropPoint(center.X + data.Translation.X, center.Y + data.Translation.Y,
                    center.Z + data.Translation.Z).RelativeTo(eye).LengthSquared);
                var largest = 0f;
                for (var j = 0; j < count; j++)
                    if (records.Visible[j].Model == visible.Model && records.Owner.TryReadFrame(records.Visible[j], out var other, out _))
                        largest = Math.Max(largest, other.Scale);
                // The drawn instances bound the recorded radius from below, and with it the begin from above.
                Assert.IsLessThanOrEqualTo(model.Range * (1 - fraction) - largest * model.Radius, distance + data.Scale * model.Radius);
            }
            records.Owner.CommitFrame(); packed.Owner.CommitFrame();
        }
        foreach (var covered in new[] { byTime, byDistance, settled, joined }) Assert.IsGreaterThan(0, covered);
        var warm = GC.GetAllocatedBytesForCurrentThread();
        packed.Owner.BeginFrame();
        packed.Packed(default, Box, default, payloads, null);
        var last = packed.Owner.CollectFadeSpans(default, fraction, progress, actual);
        packed.Owner.AbortFrame();
        Assert.AreEqual(warm, GC.GetAllocatedBytesForCurrentThread());
        Assert.IsGreaterThan(0, last);
    }

    [TestMethod]
    public void PackedFadeEndsBeforeAnInstanceLeavesItsRangeAndRejectsInvalidSettings()
    {
        var owner = new PropCellAdmission(new(1, 1, 2, 2, 4), 1, 1, [new(1, 1, 2, 40, 10, 15), new(2, 1, 5, 4, 2, 3)]);
        owner.EnableFade();
        owner.Publish(new(Guid.NewGuid(), 1, 1, 1), [default]);
        Stage(owner, default, default, [new(0, 0, default, Quaternion.Identity, 1.5f, 0), new(1, 1, default, Quaternion.Identity, 1, 0)]);
        Assert.AreEqual((27d, 37d), owner.FadeDistances(0, .25));
        Assert.AreEqual((27d, 37d), owner.FadeDistances(1, .25));
        Assert.AreEqual((double.MaxValue, double.MaxValue), owner.FadeDistances(0, 0));
        Assert.AreEqual((double.MaxValue, double.MaxValue), owner.FadeDistances(2, .25), "A model larger than its range keeps its pixels.");
        Assert.ThrowsExactly<InvalidOperationException>(owner.EnableFade);

        var mesh = RenderMesh.Create([default, Vector3.UnitX, Vector3.UnitY], [0, 1, 2]);
        D3D12PropAsset[] assets = [new(new(1, 1, 2, 40, 10, 15), mesh, mesh)];
        Assert.IsFalse(new D3D12PropCells(new(1, 1, 1, 1, 2), 1, 42, 1, assets).Fade.IsEnabled);
        Assert.IsTrue(new D3D12PropCells(new(1, 1, 1, 1, 2), 1, 42, 1, assets, new D3D12PropFade(default, .1f)).Fade.IsEnabled);
        foreach (var invalid in new D3D12PropFade[] { new(TimeSpan.FromTicks(-1), 0), new(TimeSpan.FromHours(1), 0),
            new(default, 1), new(default, -.1f), new(default, float.NaN) })
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new D3D12PropCells(new(1, 1, 1, 1, 2), 1, 42, 1, assets, invalid));
    }

    [TestMethod]
    public void PackedSelectionKeepsInclusiveThresholdsAndPlaneLimits()
    {
        // Instances on, one float step inside and one step outside every limit.
        PropModel[] models = [new(1, 1, .5f, 40, 10, 15)];
        float[] limits = [10, 15, 40, 20.5f, -20.5f];
        var positions = limits.SelectMany(x => new[] { x, MathF.BitDecrement(x), MathF.BitIncrement(x) }).ToArray();
        PropFrustumPlane[] planes = [new(-Vector3.UnitX, 60), new(Vector3.UnitX, 20), new(Vector3.UnitY, 60),
            new(-Vector3.UnitY, 60), new(Vector3.UnitZ, 60), new(-Vector3.UnitZ, 60)];
        var expected = new Lane(new(new(1, 1, 64, 64, 2), 1, 1, models), 64);
        var actual = new Lane(new(new(1, 1, 64, 64, 2), 1, 1, models), 64);
        actual.Owner.EnablePackedSelection();
        foreach (var lane in new[] { expected, actual })
        {
            lane.Owner.Publish(new(Guid.NewGuid(), 1, 1, 1), [default]);
            Assert.AreEqual(PropCellResult.Accepted, lane.Owner.TryInstall(Stage(lane.Owner, default, default,
                positions.Select((x, i) => new PropPlacement((uint)i, 0, new(x, 0, 0), Quaternion.Identity, 1, 0)).ToArray())));
        }
        int[][] payloads = [Enumerable.Range(0, positions.Length).ToArray()];
        // The second view brings everything near; the third returns into the hysteresis band.
        // A render origin of 1e-60 turns the offset into negative zero, which must not count as a change.
        foreach (var (eye, origin) in new (PropPoint, PropPoint)[] { (default, default), (new(12, 0, 0), new(1e-60, 0, 0)),
            (default, default), (new(200, 0, 0), new(8, 0, 0)), (default, new(1e-60, 0, 0)), (default, default) })
        {
            expected.Owner.BeginFrame(); actual.Owner.BeginFrame();
            Assert.AreEqual(expected.Default(eye, planes, origin, payloads, null), actual.Packed(eye, planes, origin, payloads, null));
            CollectionAssert.AreEqual(expected.Written, actual.Written);
            CollectionAssert.AreEqual(expected.Owner.SelectedGroupCounts.ToArray(), actual.Owner.SelectedGroupCounts.ToArray());
            expected.Owner.CommitFrame(); actual.Owner.CommitFrame();
        }
    }

    [TestMethod]
    public void PackedSelectionAllocatesNothingAfterWarmupAndStaysInsideItsMemoryBound()
    {
        var fixture = new LargeFixture(4, packed: true);
        for (var i = 0; i < 64; i++) Step(i);
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 128; i++) Step(i);
        Assert.AreEqual(allocated, GC.GetAllocatedBytesForCurrentThread());

        var plain = new LargeFixture(4, packed: false);
        var packedBytes = fixture.Lane.Owner.MeasureOwnedArrayBytes();
        plain.Lane.Owner.BeginFrame(); plain.Lane.Owner.AbortFrame(); // Creates the shared frame scratch.
        var plainBytes = plain.Lane.Owner.MeasureOwnedArrayBytes();
        var added = packedBytes.Resident + packedBytes.Pending + packedBytes.Scratch - plainBytes.Resident - plainBytes.Pending - plainBytes.Scratch;
        Assert.IsTrue(added > 0 && added <= PropCellAdmission.PackedSelectionUpperBoundBytes(fixture.Limits, LargeFixture.Models.Length));

        void Step(int i)
        {
            fixture.Lane.Owner.BeginFrame();
            var result = fixture.Lane.Packed(new(i % 7, 0, 0), Box, new((i & 1) * 8, 0, 0), fixture.Payloads, null);
            Assert.AreEqual(LargeFixture.Instances, result.Count);
            if ((i & 3) == 0) fixture.Lane.Owner.AbortFrame(); else fixture.Lane.Owner.CommitFrame();
        }
    }

    [TestMethod]
    public void PackedSelectionRejectsMisuseWithoutTouchingReferences()
    {
        var fixture = new LargeFixture(4, packed: true);
        var owner = fixture.Lane.Owner;
        Assert.ThrowsExactly<InvalidOperationException>(owner.EnablePackedSelection);
        Assert.ThrowsExactly<InvalidOperationException>(() => owner.SelectFramePacked(default, Box, null, out _));
        owner.BeginFrame();
        Assert.ThrowsExactly<InvalidOperationException>(() => owner.WriteFrameReferences(default, fixture.Payloads, fixture.Lane.Written, 0, [], ref fixture.Lane.Stamp));
        Assert.ThrowsExactly<ArgumentException>(() => owner.SelectFramePacked(default, Box.AsSpan(0, 5), null, out _));
        var count = owner.SelectFramePacked(default, Box, null, out _);
        Assert.AreEqual(LargeFixture.Instances, count);
        Assert.ThrowsExactly<ArgumentException>(() => owner.WriteFrameReferences(default, fixture.Payloads, new PropFrameReference[count - 1], 0, [], ref fixture.Lane.Stamp));
        Assert.ThrowsExactly<ArgumentException>(() => owner.WriteFrameReferences(default, fixture.Payloads, fixture.Lane.Written, 0, new PropFrameReference[count - 1], ref fixture.Lane.Stamp));
        // Counting alone reports every pending change and writes nothing.
        Assert.AreEqual(count, owner.WriteFrameReferences(default, fixture.Payloads, fixture.Lane.Written, 0, [], ref fixture.Lane.Stamp));
        Assert.IsTrue(fixture.Lane.Written.All(static reference => reference == default));
        // A later selection of another kind retires the packed result.
        owner.SelectFrame(default, Box, fixture.Lane.Visible);
        Assert.ThrowsExactly<InvalidOperationException>(() => owner.WriteFrameReferences(default, fixture.Payloads, fixture.Lane.Written, 0, [], ref fixture.Lane.Stamp));
        var missing = (int[]?[])fixture.Payloads.Clone();
        missing[3] = null;
        owner.SelectFramePacked(default, Box, null, out _);
        Assert.ThrowsExactly<InvalidOperationException>(() => owner.WriteFrameReferences(default, missing, fixture.Lane.Written, 0, [], ref fixture.Lane.Stamp));
        owner.AbortFrame();
        var plain = new LargeFixture(4, packed: false).Lane.Owner;
        plain.BeginFrame();
        Assert.ThrowsExactly<InvalidOperationException>(() => plain.SelectFramePacked(default, Box, null, out _));
        plain.AbortFrame();
    }

    [TestMethod]
    public void PackedReferenceWriteRecoversAfterAnInterruptedWrite()
    {
        var expected = new LargeFixture(4, packed: false);
        var actual = new LargeFixture(4, packed: true);
        var missing = (int[]?[])actual.Payloads.Clone();
        missing[3] = null;
        PropFrustumPlane[] half = [new(Vector3.UnitX, -4), .. Box[1..]];
        foreach (var fixture in new[] { expected, actual }) fixture.Lane.Owner.BeginFrame();
        Compare(Box);
        // The other cells' references have already moved over the last cell's when its payload is missed.
        Assert.ThrowsExactly<InvalidOperationException>(() => actual.Lane.Packed(default, half, default, missing, null));
        Assert.AreEqual(0, actual.Lane.Stamp);
        Compare(Box);
        Compare(half);
        Compare(Box);

        void Compare(PropFrustumPlane[] planes)
        {
            var count = expected.Lane.Default(default, planes, default, expected.Payloads, null).Count;
            Assert.AreEqual(count, actual.Lane.Packed(default, planes, default, actual.Payloads, null).Count);
            Assert.IsTrue(expected.Lane.Written.AsSpan(0, count).SequenceEqual(actual.Lane.Written.AsSpan(0, count)));
            Assert.IsTrue(expected.Lane.Mapped.AsSpan(0, count).SequenceEqual(actual.Lane.Mapped.AsSpan(0, count)));
        }
    }

    [TestMethod]
    public void PackedSelectionIsTheDefaultAndYieldsToTheMemoryLimit()
    {
        Assert.IsTrue(D3D12PropCells.IsPackedSelectionRequested(null));
        Assert.IsTrue(D3D12PropCells.IsPackedSelectionRequested("1"));
        Assert.IsFalse(D3D12PropCells.IsPackedSelectionRequested("0"));

        // Many models and pending cells: the stream itself fits the CPU limit, the added columns do not.
        PropCellLimits limits = new(4096, 4096, 65_536, 65_536, 96);
        foreach (var (vertices, enabled) in new[] { (3, true), (6000, false) })
        {
            var mesh = RenderMesh.Create(new Vector3[vertices], [0, 1, 2]);
            var assets = Enumerable.Range(0, 48).Select(i => new D3D12PropAsset(new((uint)i + 1, 1, 1, 40, 6, 8), mesh, mesh)).ToArray();
            Assert.AreEqual(enabled, new D3D12PropCells(limits, 16, 42, 1, assets, packedSelection: true).Admission.PackedSelectionEnabled);
            Assert.IsFalse(new D3D12PropCells(limits, 16, 42, 1, assets, packedSelection: false).Admission.PackedSelectionEnabled);
        }
    }

    [TestMethod]
    public void TheLastModelOfAFullStreamIsSelectedClassifiedAndCastsShadow()
    {
        const int last = PropCellAdmission.MaximumModels - 1;
        var mesh = RenderMesh.Create([Vector3.Zero, Vector3.UnitX, Vector3.UnitY], [0, 1, 2]);
        var assets = Enumerable.Range(0, last + 2).Select(i => new D3D12PropAsset(new((uint)i + 1, 1, 1, 40, 6, 8), mesh, mesh) { CastsShadow = i == last }).ToArray();
        PropCellLimits limits = new(1, 1, last + 1, last + 1, 2 * PropCellAdmission.MaximumModels);
        foreach (var transparent in new[] { false, true })
        {
            // The first asset decides, so the last one keeps its bit in both cases.
            assets[0] = assets[0] with { Transparent = transparent };
            var stream = new D3D12PropCells(limits, last + 1, 42, 1, assets.AsSpan(0, last + 1), packedSelection: true);
            Assert.AreEqual(PropModelSet.Of(last), stream.ShadowCasters);
            var owner = stream.Admission;
            PropCellKey key = new(0, 0, 0);
            owner.Publish(new(Guid.Parse("11111111-1111-1111-1111-111111111111"), 1, 1, 1), [key]);
            var placements = Enumerable.Range(0, last + 1).Select(i => new PropPlacement((uint)i, i, new(0, 0, 20), Quaternion.Identity, 1, uint.MaxValue)).ToArray();
            Assert.AreEqual(PropCellResult.Accepted, owner.TryInstall(Stage(owner, key, default, placements)));

            PropFrustumPlane[] planes = [new(Vector3.UnitX, 64), new(-Vector3.UnitX, 64), new(Vector3.UnitY, 64), new(-Vector3.UnitY, 64),
                new(Vector3.UnitZ, 64), new(-Vector3.UnitZ, 64)];
            owner.BeginFrame();
            Assert.AreEqual(last + 1, owner.SelectFramePacked(default, planes, null, out _));
            for (var group = 0; group < 2 * (last + 1); group++)
                Assert.AreEqual(group & 1, owner.SelectedGroupCounts[group], "One far instance of every model.");
            owner.AbortFrame();

            Assert.AreEqual(!transparent, owner.TryGetOpticalOpaqueBounds(default, 1, out _));
            var selection = new PropShadowSelection(last + 1);
            owner.SelectShadowCasters(default, default, new(Vector3.UnitX, Vector3.UnitY, 0, 0, 10), stream.ShadowCasters, default,
                [Enumerable.Range(0, last + 1).ToArray()], [], 0, selection);
            Assert.AreEqual(1, selection.Count);
            selection.Write(new PropFrameReference[1]);
            Assert.AreEqual(1, selection.Counts[2 * last + 1]);
        }

        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new D3D12PropCells(limits, last + 1, 42, 1, assets));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new D3D12PropCells(limits with { Groups = limits.Groups + 2 }, last + 1, 42, 1, assets));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() =>
            new PropCellAdmission(limits with { Groups = limits.Groups + 1 }, 42, 1, [assets[0].Model]));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new PropCellAdmission(limits, 42, 1, [assets[0].Model], new(2, 0)));
    }

    [TestMethod]
    public void ModelSetsKeepEveryModelApart()
    {
        Assert.IsTrue(PropModelSet.First(0).IsEmpty);
        for (var model = 0; model < PropModelSet.Capacity; model++)
        {
            var (below, one) = (PropModelSet.First(model), PropModelSet.Of(model));
            for (var other = 0; other < PropModelSet.Capacity; other++)
                Assert.AreEqual((other < model, other == model), (below.Contains(other), one.Contains(other)));
            Assert.IsFalse(below.Intersects(one) || one.IsWithin(below) || one.IsEmpty);
            Assert.AreEqual(PropModelSet.First(model + 1), below.With(model));
            Assert.AreEqual(below, below.With(model).Without(model));
            Assert.IsTrue(below.IsWithin(below.With(model)) && one.Intersects(below.With(model)));
            Assert.AreEqual(one, one & PropModelSet.First(model + 1));
        }
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => PropModelSet.First(PropModelSet.Capacity + 1));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => PropModelSet.First(-1));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void AModelInTheSecondWordBlendsFadesSwaysAndCastsLikeItsTwinInTheFirst(bool table)
    {
        // Both models stand at the same place between their mesh distances. They differ by 64, so a lost upper word mixes them up.
        const int first = 5, second = first + 64;
        var models = Enumerable.Range(0, PropCellAdmission.MaximumModels).Select(i => new PropModel((uint)i + 1, 1, 1, 60, 10, 20)).ToArray();
        foreach (var chosen in new[] { first, second })
        {
            var set = PropModelSet.Of(chosen);
            var owner = new PropCellAdmission(new(1, 1, 8, 8, 2 * models.Length), 42, 1, models);
            owner.EnablePackedSelection();
            owner.EnableMeshBlend();
            if (table) owner.EnableShadowTable(PropModelSet.First(models.Length));
            owner.Publish(new(Guid.NewGuid(), 1, 1, 1), [default]);
            Assert.AreEqual(PropCellResult.Accepted, owner.TryInstall(Stage(owner, default, default,
                [new(0, first, new(0, 0, 15), Quaternion.Identity, 1, 0), new(1, second, new(0, 0, 15), Quaternion.Identity, 1, 0)])));
            owner.BeginFrame();
            Assert.AreEqual(3, owner.SelectFramePacked(default, Box, null, out _, set));
            Assert.AreEqual(set, owner.BlendedModels);
            Assert.AreEqual(1, owner.SelectedGroupCounts[2 * chosen]);
            Assert.AreEqual(1, owner.SelectedGroupCounts[2 * chosen + 1]);
            owner.CommitFrame();

            PropShadowColumn column = new(Vector3.UnitX, Vector3.UnitY, 0, 0, 10);
            Assert.IsTrue(owner.HasFadingShadowCaster(default, default, column, set, [.5f]));
            Assert.IsFalse(owner.HasFadingShadowCaster(default, default, column, PropModelSet.Of(chosen + 1), [.5f]));
            Assert.AreEqual(45, owner.ShadowEyeSlack(default, default, column, set, default, 0, 0), 1e-5);
            Assert.IsFalse(owner.HasSwayingShadowCaster(default, default, column, set), "It stands beyond its near distance.");
            Assert.IsTrue(owner.HasSwayingShadowCaster(new(0, 0, 10), default, column, set));
            Assert.IsFalse(owner.HasSwayingShadowCaster(new(0, 0, 10), default, column, PropModelSet.Of(chosen + 1)));

            var selection = new PropShadowSelection(models.Length);
            var written = new PropFrameReference[4];
            owner.SelectShadowCasters(default, default, column, set, set, [[7, 8]], [.5f], 0, selection, set);
            Assert.AreEqual(2, selection.Count, "Only the chosen model casts, with both meshes.");
            selection.Write(written);
            Assert.IsTrue(selection.Counts[2 * chosen] == 1 && selection.Counts[2 * chosen + 1] == 1 && selection.Fading[2 * chosen]);
            Assert.AreEqual(chosen == first ? 7u : 8u, written[0].Payload & PropShadowSelection.MaximumPayload);
        }
    }

    // Measures selection, reference build and change scan together. Every frame of the "rebase" case changes
    // every reference; the "still" case changes none.
    [TestMethod]
    [TestCategory("SelectorStageDiagnostic")]
    [DataRow(4)]
    [DataRow(1024)]
    public void OptInPackedSelectionAlternatingScreenEmitsPairedSamples(int cells)
    {
        var enabled = Environment.GetEnvironmentVariable("GROUNDWORK_WP16_PACKED_SCREEN");
        if (string.IsNullOrEmpty(enabled)) Assert.Inconclusive("Explicit CPU screening window and opt-in are required.");
        Assert.AreEqual("1", enabled, "The diagnostic opt-in must be exactly 1.");
        var legacy = new LargeFixture(cells, packed: false);
        var packed = new LargeFixture(cells, packed: true);
        foreach (var rebase in new[] { false, true })
            for (var pair = 0; pair < 5; pair++)
                foreach (var usePacked in pair % 2 == 0 ? new[] { false, true } : [true, false])
                {
                    var fixture = usePacked ? packed : legacy;
                    for (var i = 0; i < 64; i++) Step(fixture, usePacked, rebase, i);
                    var durations = new long[2000];
                    var allocated = GC.GetAllocatedBytesForCurrentThread();
                    for (var i = 0; i < durations.Length; i++)
                    {
                        var start = Stopwatch.GetTimestamp();
                        var changed = Step(fixture, usePacked, rebase, i);
                        durations[i] = Stopwatch.GetTimestamp() - start;
                        Assert.AreEqual(rebase ? LargeFixture.Instances : 0, changed);
                    }
                    Assert.AreEqual(allocated, GC.GetAllocatedBytesForCurrentThread());
                    Array.Sort(durations);
                    static double Us(long ticks) => ticks * 1_000_000d / Stopwatch.Frequency;
                    Console.WriteLine($"PROP PACKED SCREEN: cells={cells}; case={(rebase ? "rebase" : "still")}; pair={pair}; " +
                        $"arm={(usePacked ? "packed" : "default")}; samples=2000; p50Us={Us(durations[999]):F1}; p95Us={Us(durations[1899]):F1}; " +
                        $"p99Us={Us(durations[1979]):F1}; allocated=0; selection, reference build and change scan into ordinary memory, " +
                        "not native recording or installed qualification.");
                }

        static int Step(LargeFixture fixture, bool packed, bool rebase, int frame)
        {
            var origin = new PropPoint(rebase ? (frame & 1) * 8 : 0, 0, 0);
            fixture.Lane.Owner.BeginFrame();
            var result = packed ? fixture.Lane.Packed(default, Box, origin, fixture.Payloads, null) :
                fixture.Lane.Default(default, Box, origin, fixture.Payloads, null);
            fixture.Lane.Owner.AbortFrame();
            Assert.AreEqual(LargeFixture.Instances, result.Count);
            return result.Changed;
        }
    }

    // Small camera moves over the layout of the dense native route: whole runs are decided at once, some cross
    // a limit, and unchanged cells are skipped. The seeded route above moves too far to repeat cells often.
    [TestMethod]
    [DataRow("dense")]
    [DataRow("rapid-turn")]
    [DataRow("lod-transition")]
    public void PackedReferencesMatchDefaultOnTheDenseRoute(string phase)
    {
        var expected = new DenseRoute(packed: false);
        var actual = new DenseRoute(packed: true);
        int unchanged = 0, changed = 0;
        for (var frame = 0; frame < 230; frame++)
        {
            var wanted = expected.Step(phase, frame, packed: false);
            Assert.AreEqual(wanted, actual.Step(phase, frame, packed: true), $"Frame {frame}.");
            Assert.IsTrue(expected.Lane.Written.AsSpan().SequenceEqual(actual.Lane.Written), $"References differ at frame {frame}.");
            Assert.IsTrue(expected.Lane.Mapped.AsSpan().SequenceEqual(actual.Lane.Mapped), $"Mapped references differ at frame {frame}.");
            Assert.AreEqual(expected.Lane.Owner.ResidentColorRevision, actual.Lane.Owner.ResidentColorRevision);
            CollectionAssert.AreEqual(expected.Lane.Owner.SelectedGroupCounts.ToArray(), actual.Lane.Owner.SelectedGroupCounts.ToArray());
            if (wanted.Changed == 0) unchanged++;
            else changed++;
        }
        Assert.IsGreaterThan(0, unchanged);
        Assert.IsGreaterThan(0, changed);
    }

    [TestMethod]
    [TestCategory("SelectorStageDiagnostic")]
    public void OptInPackedSelectionDenseRouteScreenEmitsSamples()
    {
        var enabled = Environment.GetEnvironmentVariable("GROUNDWORK_WP16_PACKED_SCREEN");
        if (string.IsNullOrEmpty(enabled)) Assert.Inconclusive("Explicit CPU screening window and opt-in are required.");
        Assert.AreEqual("1", enabled, "The diagnostic opt-in must be exactly 1.");
        // Walking this between frames evicts the retained data, as a real frame's other work does.
        var other = new long[32 * 1024 * 1024 / sizeof(long)];
        foreach (var cold in new[] { false, true })
            foreach (var phase in new[] { "dense", "rapid-turn", "lod-transition" })
            {
                var route = new DenseRoute(packed: true);
                for (var i = 0; i < 512; i++)
                {
                    if (i % 128 == 127) Thread.Sleep(150); // Lets tiered compilation finish.
                    route.Step(phase, 0, packed: true);
                }
                var durations = new long[cold ? 1000 : 2000];
                long changed = 0, allocated = 0;
                for (var i = 0; i < durations.Length; i++)
                {
                    if (cold)
                        for (var j = 0; j < other.Length; j += 8) other[j]++;
                    var replacing = route.Prepare(phase, i);
                    var before = GC.GetAllocatedBytesForCurrentThread();
                    var start = Stopwatch.GetTimestamp();
                    changed += route.Render(packed: true, replacing).Changed;
                    durations[i] = Stopwatch.GetTimestamp() - start;
                    allocated += GC.GetAllocatedBytesForCurrentThread() - before;
                }
                Array.Sort(durations);
                double Us(double quantile) => durations[(int)Math.Ceiling(quantile * durations.Length) - 1] * 1_000_000d / Stopwatch.Frequency;
                Console.WriteLine($"PROP DENSE ROUTE SCREEN: phase={phase}; caches={(cold ? "cold" : "warm")}; samples={durations.Length}; " +
                    $"p50Us={Us(.5):F1}; p95Us={Us(.95):F1}; p99Us={Us(.99):F1}; maxUs={Us(1):F1}; changed={changed}; allocated={allocated}; " +
                    "selection, reference write and commit into ordinary memory, not native recording or installed qualification.");
            }
    }

    [TestMethod]
    public void WarpPackedNativeSelectionRendersIdenticalPixelsDrawsAndReferenceBytes() => VerifyNative(true);

    [TestMethod]
    public void HardwarePackedNativeSelectionRendersIdenticalPixelsDrawsAndReferenceBytes() => VerifyNative(false);

    private static void VerifyNative(bool warp)
    {
        var near = RenderMesh.Create([new(-1, -1, 0), new(1, -1, 0), new(0, 1, 0)], [0, 1, 2], [0xff0000ff, 0xff00ff00, 0xffff0000]);
        var far = RenderMesh.Create([new(-.6f, -.6f, 0), new(.6f, -.6f, 0), new(0, .6f, 0)], [0, 1, 2]);
        var results = new List<(byte[] Pixels, D3D12PropStatistics[] Statistics)>();
        foreach (var packed in new[] { false, true })
        {
            var props = new D3D12PropCells(new(2, 2, 16, 16, 4), 8, 42, 1,
                [new(new(1, 1, 2, 40, 6, 8), near, far), new(new(2, 1, 2, 40, 6, 8), far, near)], packed);
            Assert.AreEqual(packed, props.Admission.PackedSelectionEnabled);
            props.Publish(new(Guid.Parse("22222222-2222-2222-2222-222222222222"), 1, 1, 1), [default, new(1, 0, 0)]);
            StageCell(props, default, new(0, 0, -5), 0);
            StageCell(props, new(1, 0, 0), new(0, 0, -12), 1);
            using var gpu = new GpuDevice(warp, enableDebugLayer: true, region: new([new(RenderMesh.Create([], []), Vector3.Zero)]));
            gpu.PropStream = props;
            var pixels = new List<byte>();
            var statistics = new List<D3D12PropStatistics>();
            // Repeat, rebase, replace a resident cell, then repeat.
            foreach (var (sequence, originX) in new[] { (1UL, 0L), (2UL, 0L), (3UL, 8L), (4UL, 8L), (5UL, 8L), (6UL, 8L) })
            {
                if (sequence == 5) StageCell(props, default, new(.5, 0, -6), 1);
                var view = new VolumeViewIdentity(1, sequence, PlanetLocalFrame.Create(new(originX, 0, 0)));
                gpu.PropTerrain = new(1, 1, view, default, 1, "props");
                var camera = new VolumeCamera(view, default, -Vector3.UnitZ, Vector3.UnitY, MathF.PI / 3, .1f, 100, Vector4.One, Vector4.Zero);
                Assert.IsTrue(D3D12Renderer.TryCreateVolumeFrame(camera, sequence, out var frame));
                var image = GpuDevice.RenderOffscreen(gpu, 64, 64, frame);
                for (var y = 0; y < 64; y++)
                    for (var x = 0; x < 64; x++)
                    {
                        pixels.AddRange(image.ColorAt(x, y));
                        pixels.AddRange(BitConverter.GetBytes(image.DepthAt(x, y)));
                    }
                statistics.Add(props.ReadStatistics());
            }
            Assert.IsGreaterThan(0, statistics[0].Draws);
            Assert.IsGreaterThan(0, statistics[4].PayloadBytes);
            Assert.AreEqual(0, statistics[1].MetadataBytes);
            results.Add((pixels.ToArray(), statistics.ToArray()));
        }
        CollectionAssert.AreEqual(results[0].Pixels, results[1].Pixels);
        CollectionAssert.AreEqual(results[0].Statistics, results[1].Statistics);

        static void StageCell(D3D12PropCells props, PropCellKey key, PropPoint origin, int offset)
        {
            Assert.AreEqual(PropCellResult.Accepted, props.TryRequest(key, 8, out var request));
            Assert.AreEqual(PropCellResult.Accepted, props.TryStage(request, origin, Enumerable.Range(0, 8).Select(i =>
                new PropPlacement((uint)i, (i + offset) % 2, new(i % 4 * 1.5f - 2.25f, i / 4 * 1.5f - .75f, i % 3),
                    Quaternion.Identity, .4f, uint.MaxValue)).ToArray()));
        }
    }

    private static PropCellRequest Stage(PropCellAdmission owner, PropCellKey key, PropPoint origin, PropPlacement[] placements)
    {
        Assert.AreEqual(PropCellResult.Accepted, owner.TryRequest(key, placements.Length, out var request));
        Assert.AreEqual(PropCellResult.Accepted, owner.TryStage(request, origin, placements));
        return request;
    }

    // A narrow rotated view, so most cells straddle a plane.
    private static PropFrustumPlane[] View(Random random)
    {
        var rotation = Quaternion.CreateFromYawPitchRoll((float)random.NextDouble() * MathF.Tau, (float)random.NextDouble() - .5f, 0);
        return new[] { new Vector3(1, 0, -1), new(-1, 0, -1), new(0, 1, -1), new(0, -1, -1), new(0, 0, -1), new(0, 0, 1) }
            .Select((normal, i) => new PropFrustumPlane(Vector3.Normalize(Vector3.Transform(normal, rotation)), i == 5 ? 70 : -.1)).ToArray();
    }

    private readonly record struct FrameResult(int Count, int Changed, bool Required);

    private sealed class Lane(PropCellAdmission owner, int residents)
    {
        internal readonly PropCellAdmission Owner = owner;
        internal readonly VisibleProp[] Visible = new VisibleProp[residents];
        internal readonly PropFrameReference[] Written = new PropFrameReference[residents];
        internal readonly PropFrameReference[] Mapped = new PropFrameReference[residents];
        private readonly PropFrameReference[] _references = new PropFrameReference[residents];
        private int _writtenCount;
        internal long Stamp;

        // The default renderer path: selection, per-instance read-back, then the two change-scan passes.
        internal FrameResult Default(PropPoint eye, PropFrustumPlane[] planes, PropPoint origin, int[]?[] payloads, PropCellKey? required)
        {
            var count = Owner.SelectFrame(eye, planes, Visible);
            var included = required is null;
            for (var i = 0; i < count; i++)
            {
                var visible = Visible[i];
                included |= visible.Id.Cell == required;
                if (!Owner.TryReadFrame(visible, out _, out var point)) throw new InvalidOperationException();
                var delta = point.RelativeTo(origin);
                _references[i] = new(new((float)delta.X, (float)delta.Y, (float)delta.Z),
                    (uint)payloads[(int)visible.CellSlot]![visible.InstanceIndex]);
            }
            var changed = 0;
            for (var i = 0; i < count; i++)
                if (i >= _writtenCount || _references[i] != Written[i]) changed++;
            for (var i = 0; i < count; i++)
            {
                if (i < _writtenCount && _references[i] == Written[i]) continue;
                Mapped[i] = _references[i];
                Written[i] = _references[i];
            }
            _writtenCount = Math.Max(_writtenCount, count);
            Stamp = 0;
            return new(count, changed, included);
        }

        internal FrameResult Packed(PropPoint eye, PropFrustumPlane[] planes, PropPoint origin, int[]?[] payloads, PropCellKey? required)
        {
            var count = Owner.SelectFramePacked(eye, planes, required, out var included);
            var changed = Owner.WriteFrameReferences(origin, payloads, Written, _writtenCount, Mapped, ref Stamp);
            _writtenCount = Math.Max(_writtenCount, count);
            return new(count, changed, included);
        }
    }

    // Cells, models, spacing and camera of the installed dense route: 50 grass strips, two boulder cells and one block.
    private sealed class DenseRoute
    {
        private const int Cells = 53, PerCell = 1000, Instances = 52001;
        private static readonly PropModel[] Models = [new(1, 1, .06f, 128, 20, 24), new(2, 2, 1.35f, 128, 30, 35), new(3, 3, .217f, 128, 30, 35)];
        private static readonly PropPoint Eye = new(1003.25, 170.5, -2001.75);
        internal readonly Lane Lane = new(new(new(Cells, Cells, Instances, Instances, 6), 42, 1, Models), Instances);
        private readonly PropFrustumPlane[] _planes = new PropFrustumPlane[6];
        private readonly int[]?[] _payloads = new int[]?[Cells];
        private PropPoint _camera;
        private PropCellRequest _pending;
        private int[]? _pendingPayload;
        private int _coverage = int.MinValue, _nextPayload;

        internal DenseRoute(bool packed)
        {
            if (packed) Lane.Owner.EnablePackedSelection();
            Lane.Owner.Publish(Publication, Keys(0));
            for (var cell = 0; cell < Cells; cell++)
            {
                var request = Stage(Lane.Owner, new(cell, 0, 0), Eye, Placements(cell));
                Assert.AreEqual(PropCellResult.Accepted, Lane.Owner.ReadStagedLength(request, out var slot, out var count));
                Assert.AreEqual(PropCellResult.Accepted, Lane.Owner.TryInstall(request));
                _payloads[slot] = Payload(count);
            }
        }

        private static PropPublication Publication => new(Guid.Parse("11111111-1111-1111-1111-111111111111"), 1, 1, 1);
        private static PropCellKey[] Keys(int first) => Enumerable.Range(0, Cells).Select(i => new PropCellKey(i == 0 ? first : i, 0, 0)).ToArray();
        private int[] Payload(int count) => Enumerable.Range((_nextPayload += count) - count, count).ToArray();

        private static PropPlacement[] Placements(int cell) => Enumerable.Range(0, cell == 52 ? 1 : PerCell).Select(ordinal =>
        {
            var index = cell * PerCell + ordinal;
            return cell < 50 ? New(0, new((index % 224 - 111.5f) * .09f, -25, (index / 224 - 111.5f) * .09f), 1) :
                cell < 52 ? New(1, new((ordinal % 40 - 19.5f) * .3f, cell == 50 ? -20 : -40, (ordinal / 40 - 12) * .3f), .1f) :
                New(2, new(14, -25, 0), 1);
            PropPlacement New(int model, Vector3 position, float scale) => new((uint)ordinal, model, position, Quaternion.Identity, scale, uint.MaxValue);
        }).ToArray();

        internal FrameResult Step(string phase, int frame, bool packed) => Render(packed, Prepare(phase, frame));

        // Moves the camera and, when the route crosses a streaming cell, stages the replacement for the first cell.
        internal bool Prepare(string phase, int frame)
        {
            var angle = phase == "rapid-turn" ? MathF.Sin(frame * .12f) * .22f : 0;
            var transition = phase == "lod-transition";
            _camera = new(Eye.X + (transition ? 4.1 * Math.Sin(frame * Math.PI / 100) : (frame & 1) == 0 ? .001 : -.001),
                Eye.Y + (transition ? 12.5 * (1 - Math.Cos(frame * Math.PI / 100)) : 0), Eye.Z);
            var forward = new Vector3(MathF.Sin(angle), -MathF.Cos(angle), 0);
            var up = Vector3.UnitZ;
            var right = Vector3.Cross(forward, up);
            float vertical = MathF.Tan(.6f), horizontal = vertical * 16 / 9;
            _planes[0] = new(Vector3.Normalize(forward * horizontal + right), 0);
            _planes[1] = new(Vector3.Normalize(forward * horizontal - right), 0);
            _planes[2] = new(Vector3.Normalize(forward * vertical + up), 0);
            _planes[3] = new(Vector3.Normalize(forward * vertical - up), 0);
            _planes[4] = new(forward, -.1);
            _planes[5] = new(-forward, 128);
            var coverage = (int)Math.Floor(_camera.X / 8);
            if (!transition || coverage == _coverage) return false;
            _coverage = coverage;
            var keys = Keys(10000 + coverage);
            Lane.Owner.ReviseCoverage([.. keys], []);
            _pending = Stage(Lane.Owner, keys[0], Eye, Placements(0));
            _pendingPayload = Payload(PerCell);
            return true;
        }

        internal FrameResult Render(bool packed, bool replacing)
        {
            Lane.Owner.BeginFrame();
            if (replacing)
            {
                Assert.AreEqual(PropCellResult.Accepted, Lane.Owner.ReadStagedLength(_pending, out var slot, out _));
                Lane.Owner.PrepareFrameInstall(_pending, slot);
                _payloads[slot] = _pendingPayload;
            }
            var result = packed ? Lane.Packed(_camera, _planes, Eye, _payloads, null) : Lane.Default(_camera, _planes, Eye, _payloads, null);
            Lane.Owner.CommitFrame();
            return result;
        }
    }

    // The retained 52,001-instance workload, in four cells or spread over many.
    private sealed class LargeFixture
    {
        internal const int Instances = 52001;
        internal static readonly PropModel[] Models = [new(7, 20, .1f, 100, 4, 8), new(1, 3, .1f, 100, 4, 8), new(7, 2, .1f, 100, 4, 8)];
        internal readonly PropCellLimits Limits;
        internal readonly Lane Lane;
        internal readonly int[]?[] Payloads;

        internal LargeFixture(int cells, bool packed)
        {
            Limits = new(cells, cells, Instances, Instances, 6);
            Lane = new(new(Limits, 42, 1, Models), Instances);
            if (packed) Lane.Owner.EnablePackedSelection();
            var keys = Enumerable.Range(0, cells).Select(i => new PropCellKey(i * 5 % 32, i / 32, i % 32)).ToArray();
            Lane.Owner.Publish(new(Guid.Parse("11111111-1111-1111-1111-111111111111"), 1, 1, 1), keys);
            Payloads = new int[]?[cells];
            var next = 0;
            for (var slot = 0; slot < cells; slot++)
            {
                var count = Instances / cells + (slot < Instances % cells ? 1 : 0);
                var origin = cells == 4 ? new PropPoint(slot * 3.25, -slot, .5) : new((slot % 32 - 16) * 3, 0, (slot / 32 - 16) * 3);
                var request = Stage(Lane.Owner, keys[slot], origin, Enumerable.Range(0, count).Select(i => new PropPlacement(
                    (uint)(i * 3), (i + slot) % Models.Length, new(i % 8, i % 6, i % 4), Quaternion.Identity, 1, uint.MaxValue)).ToArray());
                Assert.AreEqual(PropCellResult.Accepted, Lane.Owner.TryInstall(request));
                Payloads[slot] = Enumerable.Range(next, count).ToArray();
                next += count;
            }
        }
    }
}
