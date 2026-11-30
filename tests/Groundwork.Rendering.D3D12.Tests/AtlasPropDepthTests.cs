using System.Numerics;

namespace Groundwork.Rendering.D3D12.Tests;

[TestClass]
public sealed class AtlasPropDepthTests
{
    [TestMethod]
    public void PropDepthGuardUsesViewAndRejectsGeometryNearTheFarPlane()
    {
        var origin = new PropPoint(10_000, 20_000, 30_000);
        var eye = new Vector3(0, 0, 5);
        var scene = new RenderScene(Matrix4x4.Identity, Vector4.One,
            Matrix4x4.CreateLookTo(eye, -Vector3.UnitZ, Vector3.UnitY), 1, .1f, 20)
        {
            PropOrigin = origin,
            PropEye = new(origin.X, origin.Y, origin.Z + eye.Z),
        };

        Assert.IsTrue(GpuDevice.IsPropDepthBeforeFusedSky(scene, 320, 180, 4));
        Assert.IsFalse(GpuDevice.IsPropDepthBeforeFusedSky(scene, 320, 180, 20));
        Assert.IsFalse(GpuDevice.IsPropDepthBeforeFusedSky(scene, 320, 180, double.MaxValue));

        var fartherView = Matrix4x4.CreateLookTo(new(0, 0, 23), -Vector3.UnitZ, Vector3.UnitY);
        Assert.IsFalse(GpuDevice.IsPropDepthBeforeFusedSky(scene with { View = fartherView }, 320, 180, 4));
    }

    [TestMethod]
    public void PropDepthBoundIncludesOnlyAcceptedRadiiAndNeverShrinks()
    {
        var admission = new PropCellAdmission(new(2, 2, 4, 4, 4), 1, 1,
            [new(1, 1, 2, 10, 1, 2), new(2, 1, 1, 22, 1, 2)]);
        PropCellKey first = new(0, 0, 0);
        PropCellKey second = new(1, 0, 0);
        admission.Publish(new(Guid.NewGuid(), 1, 1, 1), [first, second]);
        Assert.AreEqual(22d, admission.MaximumModelRange);

        Assert.AreEqual(PropCellResult.Accepted, admission.TryRequest(first, 2, out var firstRequest));
        var oversized = new PropPlacement(0, 0, Vector3.Zero, Quaternion.Identity, 1e20f, uint.MaxValue);
        Assert.AreEqual(PropCellResult.Invalid, admission.TryStage(firstRequest, default, [oversized, oversized]));
        Assert.AreEqual(0d, admission.MaximumAcceptedScaledRadius);

        var larger = oversized with { Scale = 3 };
        Assert.AreEqual(PropCellResult.Accepted, admission.TryStage(firstRequest, default, [larger]));
        Assert.AreEqual(6d, admission.MaximumAcceptedScaledRadius);
        Assert.AreEqual(PropCellResult.Accepted, admission.TryRequest(second, 1, out var secondRequest));
        Assert.AreEqual(PropCellResult.Accepted, admission.TryStage(secondRequest, default, [larger with { Scale = 1 }]));
        Assert.AreEqual(6d, admission.MaximumAcceptedScaledRadius);
    }
}
