using System.Numerics;
using System.Runtime.CompilerServices;

namespace Groundwork.Rendering.D3D12.Tests;

[TestClass]
public sealed class PropFrameReferenceTests
{
    [TestMethod]
    public void ModelRankMapCoversAllFortyEightModelsAndBothLods()
    {
        var models = Enumerable.Range(0, 48).Select(i => new PropModel((uint)((47 - i) / 3 + 1),
            (uint)(48 - i), .1f, 100, 2, 4)).ToArray();
        var placements = Enumerable.Range(0, 96).Select(i => new PropPlacement((uint)(i * 3), i / 2,
            new(0, 0, i % 2 == 0 ? 0 : 10), Quaternion.Identity, 1, uint.MaxValue)).ToArray();
        var full = Create(); var compact = Create();
        var output = new VisibleProp[96]; var references = new PropFrameReference[96];
        PropFrustumPlane[] planes = [new(Vector3.UnitX, 100), new(-Vector3.UnitX, 100),
            new(Vector3.UnitY, 100), new(-Vector3.UnitY, 100), new(Vector3.UnitZ, 100), new(-Vector3.UnitZ, 100)];
        full.BeginFrame(); compact.BeginFrame();
        Assert.AreEqual(96, full.SelectFrameMeasured(default, planes, output, out _, out _));
        Assert.AreEqual(96, compact.SelectFrameReferencesMeasured(default, planes, references, out _, out _));
        for (var i = 0; i < 96; i++)
            Assert.AreEqual(new PropFrameReference(output[i].Model, output[i].Material, output[i].Lod,
                output[i].CellSlot, output[i].InstanceIndex), references[i]);
        CollectionAssert.AreEqual(Enumerable.Repeat(1, 96).ToArray(), compact.SelectedGroupCounts.ToArray());
        full.AbortFrame(); compact.AbortFrame();

        PropCellAdmission Create()
        {
            var owner = new PropCellAdmission(new(1, 1, 96, 96, 96), 42, 3, models);
            var key = new PropCellKey(1, 2, 3);
            owner.Publish(new(new Guid("00000000-0000-0000-0000-000000000042"), 1, 1, 1), [key]);
            Assert.AreEqual(PropCellResult.Accepted, owner.TryRequest(key, 96, out var request));
            Assert.AreEqual(PropCellResult.Accepted, owner.TryStage(request, default, placements));
            Assert.AreEqual(PropCellResult.Accepted, owner.TryInstall(request));
            return owner;
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void CompactFramesMatchIndependentPublicOwnersAcrossReplacementAbortAndSlotReuse(bool includeWholeCells)
    {
        PropModel[] models = [new(7, 3, .1f, 40, 4, 8), new(1, 4, .2f, 40, 4, 8), new(1, 2, .3f, 40, 6, 9)];
        PropCellKey[] keys = [new(9, -1, 5), new(-3, 10, 2), new(9, -2, 8)];
        var full = Create();
        var compact = Create();
        var fullOutput = new VisibleProp[32];
        var compactOutput = new PropFrameReference[32];
        var requests = new PropCellRequest[2];
        PropFrustumPlane[] planes = [new(Vector3.UnitX, 100), new(-Vector3.UnitX, 100),
            new(Vector3.UnitY, 100), new(-Vector3.UnitY, 100), new(Vector3.UnitZ, 100), new(-Vector3.UnitZ, 100)];
        for (var cut = 0; cut < 120; cut++)
        {
            if (cut % 10 == 0)
            {
                full.TryCancel(requests[0]); compact.TryCancel(requests[1]);
                requests[0] = Stage(full, 0, cut % 20 == 0 ? 3 : 5);
                requests[1] = Stage(compact, 0, cut % 20 == 0 ? 3 : 5);
            }
            if (cut % 17 == 0)
            {
                Assert.AreEqual(full.TryEvict(keys[2]), compact.TryEvict(keys[2]));
                Assert.AreEqual(PropCellResult.Accepted, full.TryInstall(Stage(full, 2, 4)));
                Assert.AreEqual(PropCellResult.Accepted, compact.TryInstall(Stage(compact, 2, 4)));
            }
            full.BeginFrame(); compact.BeginFrame();
            Prepare(full, requests[0]); Prepare(compact, requests[1]);
            var eye = new PropPoint(cut % 12 is 0 or 1 ? 4 : cut % 12 is 2 or 3 ? 8 + 1e-8 : cut % 12, 0, cut % 7);
            planes[0] = new(Vector3.UnitX, cut % 11 == 0 ? -100 : cut % 3 == 0 ? -3 : 100);
            // A new/overwritten destination must receive every selected record,
            // including adjacent uniform runs which share a group.
            if (cut % 7 == 0) compactOutput = new PropFrameReference[32];
            Array.Fill(compactOutput, new PropFrameReference(uint.MaxValue, uint.MaxValue, 255, uint.MaxValue, -1));
            if (cut % 5 == 0)
            {
                Assert.ThrowsExactly<ArgumentException>(() => compact.SelectFrameReferences(eye, planes, []));
                Assert.ThrowsExactly<ArgumentException>(() => compact.SelectFrameReferencesMeasured(eye, planes, [], out _, out _));
            }
            var count = cut % 2 == 0 ? full.SelectFrame(eye, planes, fullOutput) :
                full.SelectFrameMeasured(eye, planes, fullOutput, out _, out _);
            var actual = cut % 2 == 0 ? compact.SelectFrameReferences(eye, planes, compactOutput) :
                compact.SelectFrameReferencesMeasured(eye, planes, compactOutput, out _, out _);
            Assert.AreEqual(count, actual);
            for (var i = 0; i < count; i++)
            {
                var p = fullOutput[i];
                Assert.AreEqual(new PropFrameReference(p.Model, p.Material, p.Lod, p.CellSlot, p.InstanceIndex), compactOutput[i]);
                Assert.AreEqual(p.Id.Cell, compact.ReadFrameCellKey(compactOutput[i].CellSlot));
                Assert.AreEqual(full.ReadFrameOrigin(p.CellSlot), compact.ReadFrameOrigin(compactOutput[i].CellSlot));
            }
            CollectionAssert.AreEqual(full.SelectedGroupCounts.ToArray(), compact.SelectedGroupCounts.ToArray());
            if (cut % 3 == 0) { full.AbortFrame(); compact.AbortFrame(); }
            else { full.CommitFrame(); compact.CommitFrame(); }
        }

        PropCellAdmission Create()
        {
            var owner = new PropCellAdmission(new(3, 2, 32, 32, 6), 42, 3, models);
            owner.Publish(new(new Guid("00000000-0000-0000-0000-000000000042"), 1, 1, 1), keys);
            for (var cell = 0; cell < keys.Length; cell++)
                Assert.AreEqual(PropCellResult.Accepted, owner.TryInstall(Stage(owner, cell, 4)));
            return owner;
        }
        PropCellRequest Stage(PropCellAdmission owner, int cell, int count)
        {
            var placements = Enumerable.Range(0, count).Select(i => new PropPlacement((uint)(i * 3 + 1),
                includeWholeCells && cell != 1 ? 0 : i % 3,
                new(i * .5f, cell, -i), Quaternion.Identity, 1, uint.MaxValue)).ToArray();
            Assert.AreEqual(PropCellResult.Accepted, owner.TryRequest(keys[cell], count, out var request));
            Assert.AreEqual(PropCellResult.Accepted, owner.TryStage(request, new(cell * 5, 0, 0), placements));
            return request;
        }
        static void Prepare(PropCellAdmission owner, PropCellRequest request)
        {
            if (owner.ReadStagedLength(request, out var slot, out _) == PropCellResult.Accepted)
                owner.PrepareFrameInstall(request, slot);
        }
    }

    [TestMethod]
    public void CompactFrameSelectionUsesTwentyByteRecordsAndZeroWarmAllocations()
    {
        Assert.AreEqual(20, Unsafe.SizeOf<PropFrameReference>());
        const int count = 52001;
        var owner = new PropCellAdmission(new(1, 1, count, count, 2), 42, 3, [new(1, 2, .1f, 100, 4, 8)]);
        var key = new PropCellKey(-4, 7, 2);
        owner.Publish(new(Guid.NewGuid(), 1, 1, 1), [key]);
        var placements = Enumerable.Range(0, count).Select(i => new PropPlacement((uint)(i * 3), 0,
            new(i % 8, i % 6, i % 4), Quaternion.Identity, 1, uint.MaxValue)).ToArray();
        owner.TryRequest(key, count, out var request); owner.TryStage(request, default, placements); owner.TryInstall(request);
        PropFrustumPlane[] planes = [new(Vector3.UnitX, 100), new(-Vector3.UnitX, 100),
            new(Vector3.UnitY, 100), new(-Vector3.UnitY, 100), new(Vector3.UnitZ, 100), new(-Vector3.UnitZ, 100)];
        var output = new PropFrameReference[count];
        for (var i = 0; i < 128; i++) Step(i);
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 2000; i++) Step(i);
        Assert.AreEqual(before, GC.GetAllocatedBytesForCurrentThread());
        for (var i = 0; i < count; i++) Assert.AreEqual(new PropFrameReference(1, 2, 1, 0, i), output[i]);
        void Step(int i)
        {
            owner.BeginFrame();
            if (i % 2 == 0) owner.SelectFrameReferences(new(0, 0, 50), planes, output);
            else owner.SelectFrameReferencesMeasured(new(0, 0, 50), planes, output, out _, out _);
            owner.AbortFrame();
        }
    }
}
