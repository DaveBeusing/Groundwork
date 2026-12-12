using System.Numerics;

namespace Groundwork.Rendering.D3D12.Tests;

[TestClass]
public sealed class PropSelectedGroupCountTests
{
    private static readonly PropFrustumPlane[] Frustum =
    [new(Vector3.UnitX, 64), new(-Vector3.UnitX, 64), new(Vector3.UnitY, 64),
     new(-Vector3.UnitY, 64), new(Vector3.UnitZ, 64), new(-Vector3.UnitZ, 64)];
    private static readonly PropPublication Publication = new(new Guid("240bed37-1905-48a5-b69d-f973dcb39145"), 1, 1, 1);
    private static readonly int[] InterleavedCounts = [1, 1, 1, 1, 0, 0, 2, 1];
    private static readonly int[] ReplacedCounts = [1, 1];
    private static readonly PropModel[] Models =
    [new(7, 0xf1234567, 1, 100, 10, 15), new(1, 9, 1, 100, 10, 15),
     new(1, 3, 1, 100, 10, 15), new(6, 4, 1, 100, 10, 15)];

    [TestMethod]
    public void InterleavedCellsUseCompleteMaterialIdsAndRetainEmptyGroupOffsets()
    {
        var owner = new PropCellAdmission(new(2, 2, 8, 8, 8), 42, 1, Models);
        PropCellKey first = new(7, 0, 0), second = new(-2, 0, 0);
        owner.Publish(Publication, [first, second]);
        Install(owner, first, [Place(0, 0, 0), Place(1, 1, 20), Place(2, 2, 0), Place(3, 0, 20)]);
        Install(owner, second, [Place(0, 2, 20), Place(1, 1, 0), Place(2, 0, 1)]);
        var visible = new VisibleProp[8];
        var count = owner.Select(default, Frustum, visible);
        Assert.AreEqual(7, count);
        CollectionAssert.AreEqual(InterleavedCounts, owner.SelectedGroupCounts.ToArray());
        AssertRanges(owner, visible.AsSpan(0, count), Models);
        Assert.AreEqual(second, visible[4].Id.Cell);
        Assert.AreEqual(first, visible[5].Id.Cell);
        Assert.AreEqual(0xf1234567u, visible[4].Material);

        // The same backing counts are reset, not accumulated, on the next selection.
        Assert.AreEqual(0, owner.Select(new(0, 200, 0), Frustum, visible));
        CollectionAssert.AreEqual(new int[8], owner.SelectedGroupCounts.ToArray());
        count = owner.Select(default, Frustum, visible);
        Assert.AreEqual(7, count);
        AssertRanges(owner, visible.AsSpan(0, count), Models);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void FrameCountsFollowHysteresisReplacementAbortCommitAndEmptySelection(bool measured)
    {
        PropModel[] models = [new(1, 0xf1234567, 1, 100, 10, 15)];
        var owner = new PropCellAdmission(new(1, 1, 2, 2, 2), 42, 1, models);
        owner.Publish(Publication, [default]);
        Install(owner, default, [Place(0, 0, 0)]);
        var output = new VisibleProp[2];
        Frame(12, 0, 1, commit: true);
        Frame(9, 1, 0, commit: false);
        Frame(12, 0, 1, commit: true); // Aborted near transition cannot become resident state.
        Frame(9, 1, 0, commit: true);
        Frame(12, 1, 0, commit: true);
        Frame(16, 0, 1, commit: true);

        Assert.AreEqual(PropCellResult.Accepted, owner.TryRequest(default, 2, out var request));
        Assert.AreEqual(PropCellResult.Accepted, owner.TryStage(request, default, [Place(0, 0, 0), Place(1, 0, 20)]));
        Replacement(commit: false);
        Frame(0, 1, 0, commit: true); // Resident output excludes the aborted staged reference.
        Replacement(commit: true);
        Frame(0, 1, 1, commit: true);
        owner.Publish(Publication with { CoverageGeneration = 2 }, []);
        Frame(0, 0, 0, commit: true);

        void Frame(double eyeY, int near, int far, bool commit)
        {
            owner.BeginFrame();
            var count = Select(new(0, eyeY, 0));
            Assert.AreEqual(near + far, count);
            CollectionAssert.AreEqual(new[] { near, far }, owner.SelectedGroupCounts.ToArray());
            AssertRanges(owner, output.AsSpan(0, count), models);
            if (commit) owner.CommitFrame(); else owner.AbortFrame();
        }
        int Select(PropPoint eye) => measured
            ? owner.SelectFrameMeasured(eye, Frustum, output, out _, out _)
            : owner.SelectFrame(eye, Frustum, output);
        void Replacement(bool commit)
        {
            owner.BeginFrame();
            Assert.AreEqual(PropCellResult.Accepted, owner.ReadStagedLength(request, out var slot, out _));
            owner.PrepareFrameInstall(request, slot);
            Assert.AreEqual(2, Select(default));
            CollectionAssert.AreEqual(ReplacedCounts, owner.SelectedGroupCounts.ToArray());
            AssertRanges(owner, output, models);
            if (commit) owner.CommitFrame(); else owner.AbortFrame();
        }
    }

    [TestMethod]
    public void WarmGroupCountConsumptionAddsNoArraysOrManagedAllocations()
    {
        var owner = new PropCellAdmission(new(1, 1, 4, 4, 8), 42, 1, Models);
        owner.Publish(Publication, [default]);
        Install(owner, default, [Place(0, 0, 0), Place(1, 1, 20), Place(2, 2, 0)]);
        var output = new VisibleProp[4];
        for (var index = 0; index < 64; index++) Step();
        var arrays = owner.MeasureOwnedArrayBytes();
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        for (var index = 0; index < 128; index++) Step();
        Assert.AreEqual(allocated, GC.GetAllocatedBytesForCurrentThread());
        Assert.AreEqual(arrays, owner.MeasureOwnedArrayBytes());
        AssertRanges(owner, output.AsSpan(0, 3), Models);

        void Step()
        {
            owner.BeginFrame();
            var selected = owner.SelectFrame(default, Frustum, output);
            var grouped = 0;
            foreach (var groupCount in owner.SelectedGroupCounts) grouped += groupCount;
            if (grouped != selected) throw new InvalidOperationException("Selected group counts lost a reference.");
            owner.AbortFrame();
        }
    }

    // Independent scan of the selected records checks each native draw's contiguous
    // start/count range, including the zero groups skipped by the renderer.
    private static void AssertRanges(PropCellAdmission owner, ReadOnlySpan<VisibleProp> visible, PropModel[] models)
    {
        var ordered = models.OrderBy(model => model.Model).ThenBy(model => model.Material).ToArray();
        var counts = owner.SelectedGroupCounts;
        Assert.AreEqual(ordered.Length * 2, counts.Length);
        var start = 0;
        for (var group = 0; group < counts.Length; group++)
        {
            var model = ordered[group / 2];
            var lod = (byte)(group % 2);
            var end = start;
            while (end < visible.Length && visible[end].Model == model.Model &&
                   visible[end].Material == model.Material && visible[end].Lod == lod) end++;
            Assert.AreEqual(end - start, counts[group]);
            start = end;
        }
        Assert.AreEqual(visible.Length, start);
    }

    private static PropPlacement Place(uint ordinal, int model, float y) =>
        new(ordinal, model, new(0, y, 0), Quaternion.Identity, 1, uint.MaxValue);

    private static void Install(PropCellAdmission owner, PropCellKey key, PropPlacement[] placements)
    {
        Assert.AreEqual(PropCellResult.Accepted, owner.TryRequest(key, placements.Length, out var request));
        Assert.AreEqual(PropCellResult.Accepted, owner.TryStage(request, default, placements));
        Assert.AreEqual(PropCellResult.Accepted, owner.TryInstall(request));
    }
}
