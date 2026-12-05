using System.Numerics;

namespace Groundwork.Rendering.D3D12.Tests;

[TestClass]
public sealed class PropVisibilityOracleTests
{
    private static void AssertGroupRanges(PropCellAdmission owner, ReadOnlySpan<VisibleProp> visible)
    {
        var start = 0;
        foreach (var count in owner.SelectedGroupCounts)
        {
            Assert.IsGreaterThanOrEqualTo(0, count);
            if (count == 0) continue;
            var end = start + count;
            Assert.IsLessThanOrEqualTo(visible.Length, end);
            for (var i = start + 1; i < end; i++)
                Assert.AreEqual((visible[start].Model, visible[start].Material, visible[start].Lod),
                    (visible[i].Model, visible[i].Material, visible[i].Lod));
            if (end < visible.Length)
                Assert.AreNotEqual((visible[start].Model, visible[start].Material, visible[start].Lod),
                    (visible[end].Model, visible[end].Material, visible[end].Lod));
            start = end;
        }
        Assert.AreEqual(visible.Length, start);
    }

    [TestMethod]
    public void CellObjectFitsTheExistingRetainedMemoryAllowance()
    {
        var type = typeof(PropCellAdmission).GetNestedType("Cell", System.Reflection.BindingFlags.NonPublic)!;
        for (var i = 0; i < 64; i++)
        {
            _ = GC.GetAllocatedBytesForCurrentThread();
            GC.KeepAlive(System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(type));
        }
        var before = GC.GetAllocatedBytesForCurrentThread();
        var cell = System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(type);
        var bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        GC.KeepAlive(cell);
        Assert.IsLessThanOrEqualTo(256L, bytes);
    }

    [TestMethod]
    public void LargeUniformCellRetainsSparseIdentityOrderWithoutWarmAllocations()
    {
        const int count = 52001;
        var owner = new PropCellAdmission(new(1, 1, count, count, 2), 42, 3, [new(1, 2, .1f, 100, 4, 8)]);
        var key = new PropCellKey(-4, 7, 2);
        owner.Publish(new(Guid.NewGuid(), 1, 1, 1), [key]);
        var placements = Enumerable.Range(0, count).Select(i => new PropPlacement((uint)(i * 3), 0,
            new(i % 8, i % 6, i % 4), Quaternion.Identity, 1, uint.MaxValue)).ToArray();
        owner.TryRequest(key, count, out var request);
        owner.TryStage(request, default, placements);
        owner.TryInstall(request);
        PropFrustumPlane[] planes = [new(Vector3.UnitX, 100), new(-Vector3.UnitX, 100),
            new(Vector3.UnitY, 100), new(-Vector3.UnitY, 100), new(Vector3.UnitZ, 100), new(-Vector3.UnitZ, 100)];
        var output = new VisibleProp[count];
        for (var i = 0; i < 64; i++) Step();
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 2000; i++) Step();
        Assert.AreEqual(before, GC.GetAllocatedBytesForCurrentThread());
        for (var i = 0; i < count; i++)
            Assert.AreEqual(new VisibleProp(new(42, 3, key, (uint)(i * 3)), 1, 2, 1, 0, i), output[i]);
        void Step()
        {
            owner.BeginFrame();
            owner.SelectFrameMeasured(new(0, 0, 50), planes, output, out _, out _);
            owner.AbortFrame();
        }
    }

    [TestMethod]
    public void UniformCellBulkLodPreservesExactThresholdsAcrossCommitAndAbort()
    {
        var owner = new PropCellAdmission(new(1, 1, 3, 3, 2), 42, 3, [new(1, 2, .1f, 20, 10, 12)]);
        var key = new PropCellKey(1, 2, 3);
        owner.Publish(new(Guid.NewGuid(), 1, 1, 1), [key]);
        PropPlacement[] placements = [new(1, 0, new(-1, 0, 0), Quaternion.Identity, 1, uint.MaxValue),
            new(3, 0, Vector3.Zero, Quaternion.Identity, 1, uint.MaxValue),
            new(8, 0, new(1, 0, 0), Quaternion.Identity, 1, uint.MaxValue)];
        owner.TryRequest(key, 3, out var request);
        owner.TryStage(request, default, placements);
        owner.TryInstall(request);
        PropFrustumPlane[] planes = [new(Vector3.UnitX, 100), new(-Vector3.UnitX, 100),
            new(Vector3.UnitY, 100), new(-Vector3.UnitY, 100), new(Vector3.UnitZ, 100), new(-Vector3.UnitZ, 100)];
        var near = new bool[3];
        var output = new VisibleProp[3];
        double[] positions = [0, 30, 0, 10, 10 + 1e-8, 12, 12 + 1e-8, 20, 20 + 1e-8, 30, 9.5, 11, 12.5, 1];
        for (var cut = 0; cut < positions.Length * 4; cut++)
        {
            var rejected = cut % positions.Length is 0 or 1 or 5 or 9;
            planes[0] = new(Vector3.UnitX, rejected ? -100 : 100);
            var eye = new PropPoint(0, positions[cut % positions.Length], 0);
            var pendingNear = (bool[])near.Clone();
            var expected = new List<VisibleProp>();
            for (var i = 0; i < 3; i++)
            {
                var p = placements[i];
                var distance = (double)p.Translation.X * p.Translation.X + eye.Y * eye.Y;
                var threshold = near[i] ? 12d : 10d;
                pendingNear[i] = distance <= threshold * threshold;
                if (!rejected && distance <= 400) expected.Add(new(new(42, 3, key, p.Ordinal), 1, 2, pendingNear[i] ? (byte)0 : (byte)1, 0, i));
            }
            owner.BeginFrame();
            var count = cut % 2 == 0 ? owner.SelectFrameMeasured(eye, planes, output, out _, out _) : owner.SelectFrame(eye, planes, output);
            CollectionAssert.AreEqual(expected.OrderBy(p => p.Lod).ThenBy(p => p.Id.Ordinal).ToArray(), output[..count]);
            AssertGroupRanges(owner, output.AsSpan(0, count));
            if (cut % 3 == 0) owner.AbortFrame();
            else { owner.CommitFrame(); near = pendingNear; }
        }
    }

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
            var scale = cut % 3 == 0 ? 1.00004f : cut % 3 == 1 ? .99996f : 1f;
            var normal = (cut % 2 == 0 ? Vector3.UnitX : Vector3.Normalize(new(1, .5f, -.3f))) * scale;
            PropFrustumPlane[] planes = [new(normal, offset), new(-normal, offset),
                new(Vector3.UnitY, 128), new(-Vector3.UnitY, 128), new(Vector3.UnitZ, 128), new(-Vector3.UnitZ, 128)];
            var candidateNear = (bool[])near.Clone();
            var golden = new List<VisibleProp>();
            var cellCenter = origin.RelativeTo(eye);
            var cellRadius = placements.Max(p => Math.Sqrt((double)p.Translation.X * p.Translation.X +
                (double)p.Translation.Y * p.Translation.Y + (double)p.Translation.Z * p.Translation.Z) +
                (double)p.Scale * models[p.ModelIndex].Radius);
            var cellVisible = planes.All(p => cellCenter.X * p.Normal.X + cellCenter.Y * p.Normal.Y +
                cellCenter.Z * p.Normal.Z + p.Offset >= -cellRadius * 1.0001);
            for (var i = 0; i < placements.Length; i++)
            {
                var p = placements[i];
                var m = models[p.ModelIndex];
                var center = origin.RelativeTo(eye);
                var position = new PropPoint(center.X + p.Translation.X, center.Y + p.Translation.Y, center.Z + p.Translation.Z);
                var distance = position.X * position.X + position.Y * position.Y + position.Z * position.Z;
                var threshold = (double)(near[i] ? m.NearExit : m.NearEnter);
                candidateNear[i] = distance <= threshold * threshold;
                if (!cellVisible || distance > (double)m.Range * m.Range || planes.Any(plane =>
                    position.X * plane.Normal.X + position.Y * plane.Normal.Y + position.Z * plane.Normal.Z + plane.Offset <
                    -(double)p.Scale * m.Radius * 1.0001)) continue;
                golden.Add(new(new(42, 3, key, p.Ordinal), m.Model, m.Material, candidateNear[i] ? (byte)0 : (byte)1, 0, i));
            }
            var expected = golden.OrderBy(p => p.Model).ThenBy(p => p.Material).ThenBy(p => p.Lod).ThenBy(p => p.Id.Ordinal).ToArray();
            owner.BeginFrame();
            var count = cut % 2 == 0 ? owner.SelectFrameMeasured(eye, planes, output, out _, out _) : owner.SelectFrame(eye, planes, output);
            CollectionAssert.AreEqual(expected, output[..count]);
            AssertGroupRanges(owner, output.AsSpan(0, count));
            if (cut % 3 == 0) owner.AbortFrame();
            else { owner.CommitFrame(); near = candidateNear; }
        }
    }

    [TestMethod]
    public void StagedTightBoundsMatchScalarVisibilityAtLargeRelativeCoordinates()
    {
        foreach (var scale in new[] { .99996f, 1f, 1.00004f })
        {
            var origin = new PropPoint(5e11, -4e11, 3e11);
            var model = new PropModel(1, 2, 1, 1e12f, 0, 0);
            var owner = new PropCellAdmission(new(1, 1, 4, 4, 2), 42, 3, [model]);
            var key = new PropCellKey(1, 2, 3);
            owner.Publish(new(Guid.NewGuid(), 1, 1, 1), [key]);
            PropPlacement[] first = [new(2, 0, Vector3.Zero, Quaternion.Identity, 1, uint.MaxValue)];
            PropPlacement[] second = [new(2, 0, new(-80, -1, 0), Quaternion.Identity, 2, uint.MaxValue),
                new(8, 0, new(-50, 1, 0), Quaternion.Identity, 1, uint.MaxValue)];
            var installed = Stage(first);
            Assert.AreEqual(PropCellResult.Accepted, owner.TryInstall(installed));
            var request = Stage(second);
            var normal = Vector3.Normalize(new(1, 1, 1)) * scale;
            var dot = origin.X * normal.X + origin.Y * normal.Y + origin.Z * normal.Z;
            PropFrustumPlane[] planes = [new(normal, -dot + 16), new(-normal, dot + 256),
                new(Vector3.UnitY, 1e12), new(-Vector3.UnitY, 1e12), new(Vector3.UnitZ, 1e12), new(-Vector3.UnitZ, 1e12)];
            var output = new VisibleProp[4];
            for (var pass = 0; pass < 2; pass++)
            {
                owner.BeginFrame();
                Assert.AreEqual(PropCellResult.Accepted, owner.ReadStagedLength(request, out var slot, out _));
                owner.PrepareFrameInstall(request, slot);
                Assert.AreEqual(origin, owner.ReadFrameOrigin((uint)slot));
                var count = owner.SelectFrameMeasured(default, planes, output, out _, out _);
                CollectionAssert.AreEqual(Golden(second), output[..count]);
                AssertGroupRanges(owner, output.AsSpan(0, count));
                if (pass == 0)
                {
                    owner.AbortFrame();
                    count = owner.Select(default, planes, output);
                    CollectionAssert.AreEqual(Golden(first), output[..count]);
                    AssertGroupRanges(owner, output.AsSpan(0, count));
                }
                else owner.CommitFrame();
            }
            var finalCount = owner.Select(default, planes, output);
            CollectionAssert.AreEqual(Golden(second), output[..finalCount]);
            AssertGroupRanges(owner, output.AsSpan(0, finalCount));

            PropCellRequest Stage(PropPlacement[] items)
            {
                Assert.AreEqual(PropCellResult.Accepted, owner.TryRequest(key, items.Length, out var token));
                Assert.AreEqual(PropCellResult.Accepted, owner.TryStage(token, origin, items));
                return token;
            }
            VisibleProp[] Golden(PropPlacement[] items)
            {
                var radius = items.Max(p => Math.Sqrt((double)p.Translation.X * p.Translation.X +
                    (double)p.Translation.Y * p.Translation.Y + (double)p.Translation.Z * p.Translation.Z) + (double)p.Scale);
                if (planes.Any(p => origin.X * p.Normal.X + origin.Y * p.Normal.Y + origin.Z * p.Normal.Z + p.Offset < -radius * 1.0001)) return [];
                return items.Select((p, index) => (p, index)).Where(item => !planes.Any(plane =>
                    (origin.X + item.p.Translation.X) * plane.Normal.X + (origin.Y + item.p.Translation.Y) * plane.Normal.Y +
                    (origin.Z + item.p.Translation.Z) * plane.Normal.Z + plane.Offset < -(double)item.p.Scale * 1.0001))
                    .Select(item => new VisibleProp(new(42, 3, key, item.p.Ordinal), 1, 2, 1, 0, item.index)).ToArray();
            }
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
