using System.Numerics;

namespace Groundwork.Rendering.Tests;

[TestClass]
public sealed class OrbitalCaptureIdentityTests
{
    [TestMethod]
    public void IdentityBindsOrderingTopologyTranslationAndOptionalAppearance()
    {
        var mesh = RenderMesh.Create([Vector3.Zero, Vector3.UnitX, Vector3.UnitY], [0, 1, 2]);
        var copy = RenderMesh.Create([Vector3.Zero, Vector3.UnitX, Vector3.UnitY], [0, 1, 2]);
        RenderMeshInstance[] source = [new(mesh, Vector3.Zero)];
        var expected = OrbitalCaptureIdentity.ComputeGeometrySha256(source);
        Assert.AreEqual(64, expected.Length);
        Assert.AreEqual(expected, OrbitalCaptureIdentity.ComputeGeometrySha256([new(copy, Vector3.Zero)]));
        Assert.AreNotEqual(expected, OrbitalCaptureIdentity.ComputeGeometrySha256([new(mesh, Vector3.UnitX)]));
        var reversed = RenderMesh.Create([Vector3.Zero, Vector3.UnitX, Vector3.UnitY], [0, 2, 1]);
        Assert.AreNotEqual(expected, OrbitalCaptureIdentity.ComputeGeometrySha256([new(reversed, Vector3.Zero)]));
        RenderMeshInstance a = new(mesh, Vector3.Zero), b = new(mesh, Vector3.UnitY);
        Assert.AreNotEqual(OrbitalCaptureIdentity.ComputeGeometrySha256([a, b]), OrbitalCaptureIdentity.ComputeGeometrySha256([b, a]));
        var colored = RenderMesh.Create([Vector3.Zero, Vector3.UnitX, Vector3.UnitY], [0, 1, 2], [uint.MaxValue, uint.MaxValue, uint.MaxValue]);
        Assert.AreNotEqual(expected, OrbitalCaptureIdentity.ComputeGeometrySha256([new(colored, Vector3.Zero)]));
        Assert.AreEqual(OrbitalCaptureIdentity.ComputePositionIndexSha256(source),
            OrbitalCaptureIdentity.ComputePositionIndexSha256([new(colored, Vector3.Zero)]));
        Assert.AreNotEqual(expected, OrbitalCaptureIdentity.ComputePositionIndexSha256(source), "Domains remain distinct.");
    }

    [TestMethod]
    public void OrientedTriangleIdentityNormalizesOnlyIndexSharingAndCyclicCorners()
    {
        Vector3[] positions = [Vector3.Zero, Vector3.UnitX, Vector3.UnitY, new(1, 1, 0)];
        var indexed = RenderMesh.Create(positions, [0, 1, 2, 1, 3, 2]);
        var expanded = RenderMesh.Create([positions[1], positions[2], positions[0], positions[2], positions[1], positions[3]],
            [0, 1, 2, 3, 4, 5]);
        var translation = new Vector3(1.25f, -2, 3);
        var expected = OrbitalCaptureIdentity.ComputeTrianglePositionsSha256([new(indexed, translation)]);
        Assert.AreEqual(expected, OrbitalCaptureIdentity.ComputeTrianglePositionsSha256([new(expanded, translation)]));
        Assert.AreNotEqual(OrbitalCaptureIdentity.ComputePositionIndexSha256([new(indexed, translation)]),
            OrbitalCaptureIdentity.ComputePositionIndexSha256([new(expanded, translation)]));
        var reversed = RenderMesh.Create(positions, [0, 2, 1, 1, 2, 3]);
        var reordered = RenderMesh.Create(positions, [1, 3, 2, 0, 1, 2]);
        Assert.AreNotEqual(expected, OrbitalCaptureIdentity.ComputeTrianglePositionsSha256([new(reversed, translation)]));
        Assert.AreNotEqual(expected, OrbitalCaptureIdentity.ComputeTrianglePositionsSha256([new(reordered, translation)]));
        positions[3] = new(1.125f, 1, 0);
        var changed = RenderMesh.Create(positions, [0, 1, 2, 1, 3, 2]);
        Assert.AreNotEqual(expected, OrbitalCaptureIdentity.ComputeTrianglePositionsSha256([new(changed, translation)]));
        var a = new RenderMeshInstance(indexed, Vector3.Zero);
        var b = new RenderMeshInstance(indexed, Vector3.UnitY);
        Assert.AreNotEqual(OrbitalCaptureIdentity.ComputeTrianglePositionsSha256([a, b]),
            OrbitalCaptureIdentity.ComputeTrianglePositionsSha256([b, a]));
        var first = RenderMesh.Create([Vector3.Zero, Vector3.UnitX, Vector3.UnitY], [0, 1, 2]);
        var second = RenderMesh.Create([Vector3.UnitX, new(1, 1, 0), Vector3.UnitY], [0, 1, 2]);
        Assert.AreNotEqual(OrbitalCaptureIdentity.ComputeTrianglePositionsSha256([new(indexed, Vector3.Zero)]),
            OrbitalCaptureIdentity.ComputeTrianglePositionsSha256([new(first, Vector3.Zero), new(second, Vector3.Zero)]));
    }

    [TestMethod]
    public void TriangleIdentityUsesActualBinary32TranslatedPositions()
    {
        Vector3[] source = [new(16_777_216, 0, 0), new(16_777_216, 1, 0), new(16_777_216, 0, 1)];
        var mesh = RenderMesh.Create(source, [0, 1, 2]);
        var translation = Vector3.UnitX;
        var baked = RenderMesh.Create(source.Select(position => position + translation).ToArray(), [0, 1, 2]);
        Assert.AreEqual(OrbitalCaptureIdentity.ComputeTrianglePositionsSha256([new(mesh, translation)]),
            OrbitalCaptureIdentity.ComputeTrianglePositionsSha256([new(baked, Vector3.Zero)]));
        var overflow = RenderMesh.Create([new(float.MaxValue, 0, 0), Vector3.UnitX, Vector3.UnitY], [0, 1, 2]);
        Assert.ThrowsExactly<ArgumentException>(() => OrbitalCaptureIdentity.ComputeTrianglePositionsSha256(
            [new(overflow, new(float.MaxValue, 0, 0))]));
    }

    [TestMethod]
    public void IdentityBoundsRejectMissingOrUnboundedGroups()
    {
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => OrbitalCaptureIdentity.ComputeGeometrySha256([]));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => OrbitalCaptureIdentity.ComputeGeometrySha256(new RenderMeshInstance[129]));
        Assert.ThrowsExactly<ArgumentNullException>(() => OrbitalCaptureIdentity.ComputeGeometrySha256(new RenderMeshInstance[1]));
    }
}
