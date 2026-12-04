using System.Numerics;

namespace Groundwork.Rendering.D3D12.Tests;

[TestClass]
public sealed class PropVisibilityOracleTests
{
    [TestMethod]
    public void TightCellAcceptanceMatchesScalarOracleAcrossCutsAndAbortedLodHistory()
    {
        var random = new Random(114);
        PropModel[] models = [new(7, 3, .3f, 9000, 20, 30), new(1, 2, 1, 9000, 40, 50)];
        var key = new PropCellKey(-4, 7, 2);
        var origin = new PropPoint(1e12 - 100, -1e12 + 100, 1e12 - 100);
        var owner = new PropCellAdmission(new(1, 1, 256, 256, 4), 42, 3, models);
        owner.Publish(new(Guid.NewGuid(), 1, 1, 1), [key]);
        var placements = new PropPlacement[256];
        for (var i = 0; i < placements.Length; i++)
            placements[i] = new((uint)(i * 3), i % 2, new((float)random.NextDouble() * 40 - 20,
                (float)random.NextDouble() * 40 - 20, (float)random.NextDouble() * 40 - 20), Quaternion.Identity,
                i % 7 == 0 ? 8 : .25f, uint.MaxValue);
        Assert.AreEqual(PropCellResult.Accepted, owner.TryRequest(key, placements.Length, out var request));
        Assert.AreEqual(PropCellResult.Accepted, owner.TryStage(request, origin, placements));
        Assert.AreEqual(PropCellResult.Accepted, owner.TryInstall(request));
        var near = new bool[placements.Length];
        var output = new VisibleProp[placements.Length];
        for (var cut = 0; cut < 120; cut++)
        {
            var eye = new PropPoint(origin.X + (cut % 9) * 5, origin.Y - (cut % 5) * 8, origin.Z + (cut % 7) * 4);
            var offset = cut % 4 == 0 ? 128 : cut % 4 == 1 ? -128 : 0;
            // Both the largest accepted near-unit normals and exact-unit normals.
            var normal = cut % 2 == 0 ? 1.00004f : 1f;
            PropFrustumPlane[] planes = [new(Vector3.UnitX * normal, offset), new(-Vector3.UnitX * normal, offset),
                new(Vector3.UnitY, 128), new(-Vector3.UnitY, 128), new(Vector3.UnitZ, 128), new(-Vector3.UnitZ, 128)];
            var candidateNear = (bool[])near.Clone();
            var golden = new List<VisibleProp>();
            for (var i = 0; i < placements.Length; i++)
            {
                var p = placements[i];
                var m = models[p.ModelIndex];
                var center = origin.RelativeTo(eye);
                var position = new PropPoint(center.X + p.Translation.X, center.Y + p.Translation.Y, center.Z + p.Translation.Z);
                var distance = position.X * position.X + position.Y * position.Y + position.Z * position.Z;
                var threshold = (double)(near[i] ? m.NearExit : m.NearEnter);
                candidateNear[i] = distance <= threshold * threshold;
                if (distance > (double)m.Range * m.Range || planes.Any(plane =>
                    position.X * plane.Normal.X + position.Y * plane.Normal.Y + position.Z * plane.Normal.Z + plane.Offset <
                    -(double)p.Scale * m.Radius * 1.0001)) continue;
                golden.Add(new(new(42, 3, key, p.Ordinal), m.Model, m.Material, candidateNear[i] ? (byte)0 : (byte)1, 0, i));
            }
            var expected = golden.OrderBy(p => p.Model).ThenBy(p => p.Material).ThenBy(p => p.Lod).ThenBy(p => p.Id.Ordinal).ToArray();
            owner.BeginFrame();
            var count = cut % 2 == 0 ? owner.SelectFrameMeasured(eye, planes, output, out _, out _) : owner.SelectFrame(eye, planes, output);
            CollectionAssert.AreEqual(expected, output[..count]);
            if (cut % 3 == 0) owner.AbortFrame();
            else { owner.CommitFrame(); near = candidateNear; }
        }
    }

    [TestMethod]
    public void CompactIdentityRejectsForgedOwnerAndCellValues()
    {
        var owner = new PropCellAdmission(new(1, 1, 1, 1, 2), 42, 3, [new(1, 2, 1, 100, 10, 20)]);
        var key = new PropCellKey(1, 2, 3);
        owner.Publish(new(Guid.NewGuid(), 1, 1, 1), [key]);
        owner.TryRequest(key, 1, out var request);
        owner.TryStage(request, default, [new(5, 0, Vector3.Zero, Quaternion.Identity, 1, uint.MaxValue)]);
        owner.TryInstall(request);
        var visible = new VisibleProp(new(42, 3, key, 5), 1, 2, 0, 0, 0);
        Assert.IsTrue(owner.TryRead(visible, out _, out _));
        Assert.IsFalse(owner.TryRead(visible with { Id = visible.Id with { Seed = 43 } }, out _, out _));
        Assert.IsFalse(owner.TryRead(visible with { Id = visible.Id with { Recipe = 4 } }, out _, out _));
        Assert.IsFalse(owner.TryRead(visible with { Id = visible.Id with { Cell = new(0, 2, 3) } }, out _, out _));
        Assert.IsFalse(owner.TryRead(visible with { Id = visible.Id with { Ordinal = 6 } }, out _, out _));
    }
}
