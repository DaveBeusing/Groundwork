using System.Numerics;

namespace Groundwork.Rendering.D3D12.Tests;

[TestClass]
public sealed class AtlasPropColorTests
{
    [TestMethod]
    public void PreservedColorRevisionChangesOnlyAfterAResidentReplacementOrLodChange()
    {
        PropCellKey key = new(0, 0, 0);
        PropPoint origin = new(100, 0, 0);
        PropPlacement placement = new(7, 0, Vector3.Zero, Quaternion.Identity, 1, 0xff224466);
        PropFrustumPlane[] frustum =
        [
            new(Vector3.UnitX, 64), new(-Vector3.UnitX, 64),
            new(Vector3.UnitY, 64), new(-Vector3.UnitY, 64),
            new(Vector3.UnitZ, 64), new(-Vector3.UnitZ, 64),
        ];
        var owner = new PropCellAdmission(new(1, 1, 1, 1, 2), 42, 1, [new(1, 3, 2, 40, 10, 15)]);
        owner.Publish(new(Guid.NewGuid(), 1, 1, 1), [key]);
        Assert.AreEqual(PropCellResult.Accepted, owner.TryRequest(key, 1, out var initialCell));
        Assert.AreEqual(PropCellResult.Accepted, owner.TryStage(initialCell, origin, [placement]));
        Assert.AreEqual(PropCellResult.Accepted, owner.TryInstall(initialCell));
        var scratch = new VisibleProp[1];

        Prepare(12, lod: 1);
        owner.CommitFrame();
        var initial = owner.ResidentColorRevision;
        Prepare(9, lod: 0);
        owner.AbortFrame();
        Assert.AreEqual(initial, owner.ResidentColorRevision);
        Prepare(12, lod: 1);
        owner.CommitFrame();
        Assert.AreEqual(initial, owner.ResidentColorRevision);

        Prepare(9, lod: 0);
        owner.CommitFrame();
        var near = owner.ResidentColorRevision;
        Assert.AreNotEqual(initial, near);
        Prepare(12, lod: 0);
        owner.CommitFrame();
        Assert.AreEqual(near, owner.ResidentColorRevision);

        Assert.AreEqual(PropCellResult.Accepted, owner.TryRequest(key, 1, out var request));
        Assert.AreEqual(PropCellResult.Accepted, owner.TryStage(request, origin, [placement with { Tint = 0xff432100 }]));
        owner.BeginFrame();
        Assert.AreEqual(PropCellResult.Accepted, owner.ReadStagedLength(request, out var slot, out _));
        owner.PrepareFrameInstall(request, slot);
        Assert.AreEqual(1, owner.SelectFrame(origin, frustum, scratch));
        owner.CommitFrame();
        Assert.AreNotEqual(near, owner.ResidentColorRevision);

        void Prepare(double distance, byte lod)
        {
            owner.BeginFrame();
            Assert.AreEqual(1, owner.SelectFrame(origin with { Y = distance }, frustum, scratch));
            Assert.AreEqual(lod, scratch[0].Lod);
        }
    }
}
