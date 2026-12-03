using System.Numerics;

namespace Groundwork.Rendering.D3D12.Tests;

[TestClass]
public sealed class PropMeasurementSelectionTests
{
    private static readonly PropFrustumPlane[] Frustum =
    [new(Vector3.UnitX, 64), new(-Vector3.UnitX, 64), new(Vector3.UnitY, 64),
     new(-Vector3.UnitY, 64), new(Vector3.UnitZ, 64), new(-Vector3.UnitZ, 64)];

    [TestMethod]
    public void MeasuredSelectionPreservesVisibilityHysteresisAndReplacementAcrossAbortAndCommit()
    {
        var baseline = Create();
        var measured = Create();
        var expected = new VisibleProp[8];
        var actual = new VisibleProp[8];
        foreach (var distance in new double[] { 12, 9, 12, 15, 16, 12, 90, 0 })
        {
            baseline.BeginFrame(); measured.BeginFrame();
            var eye = new PropPoint(0, distance, 0);
            var count = baseline.SelectFrame(eye, Frustum, expected);
            var measuredCount = measured.SelectFrameMeasured(eye, Frustum, actual, out var visibility, out var lod);
            Assert.AreEqual(count, measuredCount);
            CollectionAssert.AreEqual(expected[..count], actual[..count]);
            Assert.IsGreaterThanOrEqualTo(0d, visibility);
            Assert.IsGreaterThanOrEqualTo(0d, lod);
            baseline.CommitFrame(); measured.CommitFrame();
        }
        Replace(baseline); Replace(measured);
        foreach (var commit in new[] { false, true })
        {
            baseline.BeginFrame(); measured.BeginFrame();
            Prepare(baseline); Prepare(measured);
            var count = baseline.SelectFrame(default, Frustum, expected);
            var measuredCount = measured.SelectFrameMeasured(default, Frustum, actual, out _, out _);
            Assert.AreEqual(count, measuredCount);
            CollectionAssert.AreEqual(expected[..count], actual[..count]);
            if (commit) { baseline.CommitFrame(); measured.CommitFrame(); }
            else { baseline.AbortFrame(); measured.AbortFrame(); }
        }
    }

    [TestMethod]
    public void WarmMeasuredSelectionAllocatesNothingAndCountsActualArraysRatherThanReservations()
    {
        var owner = Create();
        var scratch = new VisibleProp[8];
        var before = owner.MeasureOwnedArrayBytes();
        Assert.IsGreaterThan(0L, before.Resident);
        Assert.AreEqual(0L, before.Pending);
        Replace(owner);
        var staged = owner.MeasureOwnedArrayBytes();
        Assert.AreEqual(before.Resident, staged.Resident);
        Assert.IsGreaterThan(0L, staged.Pending);
        for (var i = 0; i < 64; i++) Step();
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 128; i++) Step();
        Assert.AreEqual(allocated, GC.GetAllocatedBytesForCurrentThread());
        var after = owner.MeasureOwnedArrayBytes();
        Assert.AreEqual(staged.Resident, after.Resident);
        Assert.AreEqual(staged.Pending, after.Pending);
        Assert.IsGreaterThan(before.Scratch, after.Scratch);
        void Step()
        {
            owner.BeginFrame();
            owner.SelectFrameMeasured(default, Frustum, scratch, out _, out _);
            owner.AbortFrame();
        }
    }

    private static PropCellAdmission Create()
    {
        var owner = new PropCellAdmission(new(2, 2, 8, 8, 2), 42, 1, [new(1, 1, 2, 40, 10, 15)]);
        owner.Publish(new(new Guid("4601ac86-e628-46f1-8b7d-e458ce31618a"), 1, 1, 1), [default]);
        Replace(owner);
        Assert.AreEqual(PropCellResult.Accepted, owner.TryInstall(_request));
        return owner;
    }
    [ThreadStatic] private static PropCellRequest _request;
    private static void Replace(PropCellAdmission owner)
    {
        Assert.AreEqual(PropCellResult.Accepted, owner.TryRequest(default, 2, out _request));
        Assert.AreEqual(PropCellResult.Accepted, owner.TryStage(_request, default,
            [new(0, 0, Vector3.Zero, Quaternion.Identity, 1, uint.MaxValue),
             new(1, 0, new(3, 0, 0), Quaternion.Identity, 1, uint.MaxValue)]));
    }
    private static void Prepare(PropCellAdmission owner)
    {
        // Both independently created admissions have the same deterministic request identity.
        Assert.AreEqual(PropCellResult.Accepted, owner.ReadStagedLength(_request, out var slot, out _));
        owner.PrepareFrameInstall(_request, slot);
    }
}
