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
    public void IdentityBoundsRejectMissingOrUnboundedGroups()
    {
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => OrbitalCaptureIdentity.ComputeGeometrySha256([]));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => OrbitalCaptureIdentity.ComputeGeometrySha256(new RenderMeshInstance[129]));
        Assert.ThrowsExactly<ArgumentNullException>(() => OrbitalCaptureIdentity.ComputeGeometrySha256(new RenderMeshInstance[1]));
    }
}
