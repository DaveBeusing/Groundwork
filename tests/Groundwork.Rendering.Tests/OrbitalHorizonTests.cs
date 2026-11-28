using System.Numerics;

namespace Groundwork.Rendering.Tests;

[TestClass]
public sealed class OrbitalHorizonTests
{
    [TestMethod]
    public void KeepsFrontLimbAndHighReliefWhileRejectingFarGroup()
    {
        Assert.IsTrue(OrbitalHorizon.TryCreate(new Vector3(30, 0, 0), Vector3.Zero, 10, 14, 2, out var horizon));

        Assert.IsTrue(horizon.IsOccluded(Bounds(new(-13, -1, -1), new(-9, 1, 1))));
        Assert.IsFalse(horizon.IsOccluded(Bounds(new(9, -1, -1), new(13, 1, 1))));
        Assert.IsFalse(horizon.IsOccluded(Bounds(new(2, 8, -1), new(5, 10, 1))));
        Assert.IsFalse(horizon.IsOccluded(Bounds(new(-14, -1, -1), new(-10, 17, 1))));
        Assert.IsFalse(horizon.IsOccluded(default));
    }

    [TestMethod]
    public void RecomputesCameraAndBoundsAfterCutAndRebase()
    {
        var origin = new Vector3(8192, -4096, 128);
        Assert.IsTrue(OrbitalHorizon.TryCreate(origin + new Vector3(30, 0, 0), origin, 10, 13, 1, out var east));
        Assert.IsTrue(OrbitalHorizon.TryCreate(origin - new Vector3(30, 0, 0), origin, 10, 13, 1, out var west));

        var rebased = Bounds(new(-13, -1, -1), new(-9, 1, 1), origin);
        Assert.IsTrue(east.IsOccluded(rebased));
        Assert.IsFalse(west.IsOccluded(rebased));
    }

    [TestMethod]
    public void InvalidBoundsAndUnprovenOccludersFailOpen()
    {
        Assert.IsFalse(OrbitalMeshBounds.TryCreate([], Vector3.Zero, out var empty));
        Assert.IsFalse(empty.IsValid);
        Assert.IsFalse(OrbitalMeshBounds.TryCreate([new Vector3(float.NaN)], Vector3.Zero, out _));
        Assert.IsFalse(OrbitalMeshBounds.TryCreate([new Vector3(float.MaxValue)], new Vector3(float.MaxValue), out _));
        Assert.IsFalse(default(OrbitalHorizon).IsOccluded(Bounds(new(-13, 0, 0), new(-12, 1, 1))));

        Assert.IsFalse(OrbitalHorizon.TryCreate(new Vector3(30, 0, 0), Vector3.Zero, double.NaN, 13, 1, out _));
        Assert.IsFalse(OrbitalHorizon.TryCreate(new Vector3(30, 0, 0), Vector3.Zero, 10, 9, 1, out _));
        Assert.IsFalse(OrbitalHorizon.TryCreate(new Vector3(14, 0, 0), Vector3.Zero, 10, 13, 1, out _));
        Assert.IsFalse(OrbitalHorizon.TryCreate(new Vector3(11, 0, 0), Vector3.Zero, 10, 13, 0, out _));
        Assert.IsFalse(OrbitalHorizon.TryCreate(Vector3.Zero, Vector3.Zero, 10, 13, 1, out _));
    }

    [TestMethod]
    public void ClosedShellBoundsUseTriangleInteriorsAndAccountForRelief()
    {
        var vertices = new[]
        {
            10 * Vector3.UnitX, -10 * Vector3.UnitX,
            10 * Vector3.UnitY, -10 * Vector3.UnitY,
            4 * Vector3.UnitZ, -16 * Vector3.UnitZ
        };
        var mesh = RenderMesh.Create(vertices,
            [0, 2, 4, 2, 1, 4, 1, 3, 4, 3, 0, 4, 2, 0, 5, 1, 2, 5, 3, 1, 5, 0, 3, 5]);
        var translation = new Vector3(4096, -8192, 128);

        Assert.IsTrue(OrbitalHorizon.TryGetClosedShellRadiusBounds(
            [new RenderMeshInstance(mesh, translation)], translation, out var inner, out var outer));
        Assert.AreEqual(1 / Math.Sqrt(2 * 0.01 + 0.0625), inner, 1e-8);
        Assert.AreEqual(16, outer, 1e-8);

        var degenerate = RenderMesh.Create([Vector3.UnitX, 2 * Vector3.UnitX, 3 * Vector3.UnitX], [0, 1, 2]);
        Assert.IsFalse(OrbitalHorizon.TryGetClosedShellRadiusBounds(
            [new RenderMeshInstance(degenerate, Vector3.Zero)], Vector3.Zero, out _, out _));
    }

    [TestMethod]
    public void RejectedGroupsHaveRayOcclusionThroughoutBounds()
    {
        var views = new[]
        {
            new Vector3(30, 0, 0), new Vector3(-25, 20, 3), new Vector3(5, 15, -35),
            new Vector3(11, 0, 0), new Vector3(0, 0, 1200)
        };
        var rejected = 0;

        foreach (var eye in views)
        {
            Assert.IsTrue(OrbitalHorizon.TryCreate(eye, Vector3.Zero, 9.5, 10, 0.25, out var horizon));
            for (var x = -15; x <= 15; x += 2)
            for (var y = -15; y <= 15; y += 2)
            for (var z = -15; z <= 15; z += 2)
            {
                var min = new Vector3(x, y, z);
                var max = min + Vector3.One;
                if (!horizon.IsOccluded(Bounds(min, max)))
                    continue;

                rejected++;
                // Independent segment/sphere test at corners, faces and interior.
                for (var dx = 0; dx <= 2; dx++)
                for (var dy = 0; dy <= 2; dy++)
                for (var dz = 0; dz <= 2; dz++)
                {
                    var point = min + new Vector3(dx, dy, dz) * 0.5f;
                    Assert.IsTrue(RayInterceptsBeforePoint(eye, point, 9.5));
                }
            }
        }

        Assert.IsGreaterThan(100, rejected);
    }

    [TestMethod]
    public void SceneUsesActualInverseViewForNearPlaneExtent()
    {
        const float scale = 0.99996f;
        const float eye = 10_000_000f;
        var view = Matrix4x4.Identity;
        view.M33 = scale;
        view.M43 = -eye * scale;
        var scene = new RenderScene(Matrix4x4.Identity, Vector4.One, view, 0.00001f, 9_999_480f, eye * 2);
        Assert.IsTrue(new RenderFrame(1, Vector4.Zero, scene).IsValid);
        Assert.IsFalse(OrbitalHorizon.TryCreateForScene(scene, 1, 290, 300, out _));

        var ordinaryEye = new Vector3(0, 0, 600);
        var ordinary = new RenderScene(Matrix4x4.Identity, Vector4.One,
            Matrix4x4.CreateLookAt(ordinaryEye, Vector3.Zero, Vector3.UnitY), 1.05f, 1, 1_000);
        Assert.IsTrue(OrbitalHorizon.TryCreateForScene(ordinary, 16f / 9, 290, 300, out var horizon));
        Assert.IsTrue(horizon.IsOccluded(Bounds(new(-1, -1, -302), new(1, 1, -298))));
    }

    private static OrbitalMeshBounds Bounds(Vector3 min, Vector3 max, Vector3 translation = default)
    {
        Assert.IsTrue(OrbitalMeshBounds.TryCreate([min, max], translation, out var result));
        return result;
    }

    private static bool RayInterceptsBeforePoint(Vector3 eye, Vector3 point, double radius)
    {
        var ray = Vector3.Normalize(point - eye);
        var projection = -(double)Vector3.Dot(ray, eye);
        var discriminant = projection * projection - (Vector3.Dot(eye, eye) - radius * radius);
        if (discriminant <= 0)
            return false;

        var entrance = projection - Math.Sqrt(discriminant);
        return entrance > 0.25 && entrance < Vector3.Distance(eye, point);
    }
}
