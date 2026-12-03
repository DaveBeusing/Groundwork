using System.Numerics;
using System.Reflection;

namespace Groundwork.Rendering.Tests;

[TestClass]
public sealed class OrbitalRadiusReductionTests
{
    private const double RelativeMargin = 1e-12;
    private static readonly FieldInfo[] HorizonFields = typeof(OrbitalHorizon)
        .GetFields(BindingFlags.Instance | BindingFlags.NonPublic);

    [TestMethod]
    public void SceneCornerReductionPreservesEveryHorizonFieldAndFailure()
    {
        var accepted = 0;
        for (var index = 0; index < 128; index++)
        {
            var radius = (index % 4) switch { 0 => 20f, 1 => 600f, 2 => 100_000f, _ => 10_000_000f };
            var eye = Vector3.Normalize(new Vector3(1 + index % 7, 2 + index % 5, 3 + index % 11)) * radius;
            var view = Matrix4x4.CreateLookAt(eye, Vector3.Zero, Vector3.UnitY);
            // Public scene preparation accepts the actual inverse of slightly non-isometric views.
            if ((index & 1) != 0) view.M33 *= 0.99996f;
            var fieldOfView = (index % 3) switch { 0 => .01f, 1 => 1.05f, _ => 3.13f };
            var aspect = (index % 4) switch { 0 => .01f, 1 => 1f, 2 => 16f / 9, _ => 100f };
            var scene = new RenderScene(Matrix4x4.Identity, Vector4.One, view, fieldOfView, .01f, radius * 2);
            if (CompareScene(scene, aspect, radius * .25, radius * .35)) accepted++;
        }
        Assert.IsGreaterThan(100, accepted);

        var ordinary = new RenderScene(Matrix4x4.Identity, Vector4.One,
            Matrix4x4.CreateLookAt(new(0, 0, 600), Vector3.Zero, Vector3.UnitY), 1.05f, 1, 1_000);
        foreach (var aspect in new[] { 0f, -1f, float.NaN, float.PositiveInfinity })
            Assert.IsFalse(CompareScene(ordinary, aspect, 290, 300));
        foreach (var near in new[] { 0f, -1f, float.NaN, float.PositiveInfinity, 1000f })
            Assert.IsFalse(CompareScene(ordinary with { NearPlane = near }, 1, 290, 300));
        foreach (var fieldOfView in new[] { 0f, MathF.PI, float.NaN, float.PositiveInfinity })
            Assert.IsFalse(CompareScene(ordinary with { VerticalFieldOfView = fieldOfView }, 1, 290, 300));
        Assert.IsFalse(CompareScene(ordinary with { World = Matrix4x4.CreateScale(2) }, 1, 290, 300));
        Assert.IsFalse(CompareScene(ordinary with { View = default }, 1, 290, 300));
        var projective = ordinary.View;
        projective.M14 = .01f;
        Assert.IsFalse(CompareScene(ordinary with { View = projective }, 1, 290, 300));
        var nonfinite = ordinary.View;
        nonfinite.M11 = float.PositiveInfinity;
        CompareScene(ordinary with { View = nonfinite }, 1, 290, 300);
        CompareScene(ordinary, 1, double.NaN, 300);
        CompareScene(ordinary, 1, 290, double.PositiveInfinity);
    }

    [TestMethod]
    public void ShellReductionPreservesRadiusBitsForIndexedExpandedAndFailureInputs()
    {
        var successes = 0;
        foreach (var scale in new[] { 1e-20f, .001f, 1f, 4096f, 1e10f, 1e20f })
        foreach (var translation in new[] { Vector3.Zero, new Vector3(8192, -4096, 128), new Vector3(1e20f) })
        foreach (var expanded in new[] { false, true })
        foreach (var relief in new[] { false, true })
        {
            var mesh = Octahedron(scale, expanded, relief);
            RenderMeshInstance[] shell = [new(mesh, translation)];
            if (CompareShell(shell, translation)) successes++;
            CompareShell([new(mesh, translation), new(mesh, translation)], translation);
        }
        Assert.IsGreaterThan(30, successes);

        var ordinary = Octahedron(10, expanded: false, relief: true);
        CompareShell([], Vector3.Zero);
        CompareShell([default], Vector3.Zero);
        CompareShell([new(RenderMesh.Create([], []), Vector3.Zero)], Vector3.Zero);
        CompareShell([new(ordinary, Vector3.Zero)], new Vector3(float.NaN));
        Assert.ThrowsExactly<ArgumentException>(() =>
            new RenderMeshInstance(ordinary, new Vector3(float.PositiveInfinity)));
        CompareShell([new(ordinary, Vector3.Zero), default], Vector3.Zero);
        var degenerate = RenderMesh.Create([Vector3.UnitX, 2 * Vector3.UnitX, 3 * Vector3.UnitX], [0, 1, 2]);
        Assert.IsFalse(CompareShell([new(degenerate, Vector3.Zero)], Vector3.Zero));
        var overflow = RenderMesh.Create([new(float.MaxValue, 0, 0), new(0, 1, 0), new(0, 0, 1)], [0, 1, 2]);
        Assert.IsFalse(CompareShell([new(overflow, new(float.MaxValue, 0, 0))], Vector3.Zero));

        // The outer bound includes all supplied vertices, even ones unused by triangle indices.
        var positions = ordinary.Positions.ToArray().Concat([new Vector3(float.MaxValue * .5f)]).ToArray();
        var unreferenced = RenderMesh.Create(positions, ordinary.Indices);
        Assert.IsTrue(CompareShell([new(unreferenced, Vector3.Zero)], Vector3.Zero));
    }

    private static bool CompareScene(RenderScene scene, float aspect, double inner, double outer)
    {
        var expected = OriginalTryCreateForScene(scene, aspect, inner, outer, out var reference);
        var actual = OrbitalHorizon.TryCreateForScene(scene, aspect, inner, outer, out var candidate);
        Assert.AreEqual(expected, actual);
        foreach (var field in HorizonFields)
        {
            var before = field.GetValue(reference);
            var after = field.GetValue(candidate);
            if (before is double expectedDouble && after is double actualDouble)
                Assert.AreEqual(BitConverter.DoubleToInt64Bits(expectedDouble), BitConverter.DoubleToInt64Bits(actualDouble), field.Name);
            else if (before is Vector3 expectedVector && after is Vector3 actualVector)
            {
                Assert.AreEqual(BitConverter.SingleToInt32Bits(expectedVector.X), BitConverter.SingleToInt32Bits(actualVector.X), field.Name);
                Assert.AreEqual(BitConverter.SingleToInt32Bits(expectedVector.Y), BitConverter.SingleToInt32Bits(actualVector.Y), field.Name);
                Assert.AreEqual(BitConverter.SingleToInt32Bits(expectedVector.Z), BitConverter.SingleToInt32Bits(actualVector.Z), field.Name);
            }
            else
                Assert.Fail("Unexpected horizon state field: " + field.Name);
        }
        return actual;
    }

    private static bool CompareShell(RenderMeshInstance[] shell, Vector3 center)
    {
        var expected = OriginalTryGetClosedShellRadiusBounds(shell, center, out var expectedInner, out var expectedOuter);
        var actual = OrbitalHorizon.TryGetClosedShellRadiusBounds(shell, center, out var actualInner, out var actualOuter);
        Assert.AreEqual(expected, actual);
        Assert.AreEqual(BitConverter.DoubleToInt64Bits(expectedInner), BitConverter.DoubleToInt64Bits(actualInner));
        Assert.AreEqual(BitConverter.DoubleToInt64Bits(expectedOuter), BitConverter.DoubleToInt64Bits(actualOuter));
        return actual;
    }

    private static RenderMesh Octahedron(float scale, bool expanded, bool relief)
    {
        Vector3[] positions = [scale * Vector3.UnitX, -scale * Vector3.UnitX,
            scale * Vector3.UnitY, -scale * Vector3.UnitY,
            scale * (relief ? .4f : 1) * Vector3.UnitZ, -scale * (relief ? 1.6f : 1) * Vector3.UnitZ];
        uint[] indices = [0, 2, 4, 2, 1, 4, 1, 3, 4, 3, 0, 4, 2, 0, 5, 1, 2, 5, 3, 1, 5, 0, 3, 5];
        if (!expanded) return RenderMesh.Create(positions, indices);
        var triangles = indices.Select(index => positions[index]).ToArray();
        return RenderMesh.Create(triangles, Enumerable.Range(0, triangles.Length).Select(index => (uint)index).ToArray());
    }

    private static bool IsFinite(Vector3 value) => float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);

    // Frozen 0ae3be9 implementations retain the original sqrt-before-maximum order.
    private static bool OriginalTryCreateForScene(in RenderScene scene, float aspectRatio, double innerRadius,
        double outerRadius, out OrbitalHorizon horizon)
    {
        horizon = default;
        if (!scene.World.IsIdentity || !float.IsFinite(aspectRatio) || aspectRatio <= 0 ||
            scene.VerticalFieldOfView <= 0 || scene.VerticalFieldOfView >= MathF.PI ||
            !float.IsFinite(scene.NearPlane) || scene.NearPlane <= 0 ||
            scene.View.M14 != 0 || scene.View.M24 != 0 || scene.View.M34 != 0 || scene.View.M44 != 1 ||
            !Matrix4x4.Invert(scene.View, out var camera))
            return false;

        var eye = camera.Translation;
        var halfHeight = scene.NearPlane * Math.Tan(scene.VerticalFieldOfView * 0.5);
        var halfWidth = halfHeight * aspectRatio;
        var nearClipRay = 0d;
        for (var corner = 0; corner < 4; corner++)
        {
            var x = (corner & 1) == 0 ? -halfWidth : halfWidth;
            var y = (corner & 2) == 0 ? -halfHeight : halfHeight;
            var z = -(double)scene.NearPlane;
            var dx = x * camera.M11 + y * camera.M21 + z * camera.M31;
            var dy = x * camera.M12 + y * camera.M22 + z * camera.M32;
            var dz = x * camera.M13 + y * camera.M23 + z * camera.M33;
            nearClipRay = Math.Max(nearClipRay, Math.Sqrt(dx * dx + dy * dy + dz * dz));
        }

        // Use the farthest transformed near corner, since admitted views can differ
        // slightly from a true isometry. Round away from rejection for float transforms.
        var magnitude = Math.Max(outerRadius,
            Math.Abs((double)eye.X) + Math.Abs((double)eye.Y) + Math.Abs((double)eye.Z));
        var error = magnitude * 0.00001;
        return OrbitalHorizon.TryCreate(eye, Vector3.Zero, innerRadius - error, outerRadius + error,
            nearClipRay + error, out horizon);
    }

    private static bool OriginalTryGetClosedShellRadiusBounds(ReadOnlySpan<RenderMeshInstance> shell, Vector3 planetCenter,
        out double innerRadius, out double outerRadius)
    {
        innerRadius = 0;
        outerRadius = 0;
        if (shell.IsEmpty || !IsFinite(planetCenter))
            return false;

        var minimum = double.PositiveInfinity;
        var maximum = 0d;
        foreach (ref readonly var instance in shell)
        {
            if (instance.Mesh is null || instance.Mesh.Indices.IsEmpty)
                return false;

            var positions = instance.Mesh.Positions;
            var indices = instance.Mesh.Indices;
            foreach (var local in positions)
            {
                var vertex = local + instance.Translation;
                if (!IsFinite(vertex))
                    return false;

                var dx = (double)vertex.X - planetCenter.X;
                var dy = (double)vertex.Y - planetCenter.Y;
                var dz = (double)vertex.Z - planetCenter.Z;
                maximum = Math.Max(maximum, Math.Sqrt(dx * dx + dy * dy + dz * dz));
            }

            for (var index = 0; index < indices.Length; index += 3)
            {
                var a = positions[(int)indices[index]] + instance.Translation;
                var b = positions[(int)indices[index + 1]] + instance.Translation;
                var c = positions[(int)indices[index + 2]] + instance.Translation;
                if (!IsFinite(a) || !IsFinite(b) || !IsFinite(c))
                    return false;

                // A unit vector's minimum projection over the vertices bounds the
                // distance to the whole triangle. Its plane normal gives a tight
                // bound, but project all three vertices to remain conservative.
                var ax = (double)a.X - planetCenter.X;
                var ay = (double)a.Y - planetCenter.Y;
                var az = (double)a.Z - planetCenter.Z;
                var bx = (double)b.X - planetCenter.X;
                var by = (double)b.Y - planetCenter.Y;
                var bz = (double)b.Z - planetCenter.Z;
                var cx = (double)c.X - planetCenter.X;
                var cy = (double)c.Y - planetCenter.Y;
                var cz = (double)c.Z - planetCenter.Z;
                var x = (by - ay) * (cz - az) - (bz - az) * (cy - ay);
                var y = (bz - az) * (cx - ax) - (bx - ax) * (cz - az);
                var z = (bx - ax) * (cy - ay) - (by - ay) * (cx - ax);
                var length = Math.Sqrt(x * x + y * y + z * z);
                if (length <= 0)
                    return false;

                var direction = ax * x + ay * y + az * z >= 0 ? 1 / length : -1 / length;
                x *= direction;
                y *= direction;
                z *= direction;
                var projectionA = ax * x + ay * y + az * z;
                var projectionB = bx * x + by * y + bz * z;
                var projectionC = cx * x + cy * y + cz * z;
                var scale = Math.Max(Math.Abs(ax) + Math.Abs(ay) + Math.Abs(az), Math.Max(
                    Math.Abs(bx) + Math.Abs(by) + Math.Abs(bz), Math.Abs(cx) + Math.Abs(cy) + Math.Abs(cz)));
                minimum = Math.Min(minimum, Math.Min(projectionA, Math.Min(projectionB, projectionC)) - scale * RelativeMargin);
                if (minimum <= 0)
                    return false;
            }
        }

        innerRadius = minimum;
        outerRadius = maximum * (1 + RelativeMargin);
        return true;
    }
}
