using System.Numerics;
using System.Reflection;
using System.Reflection.Emit;

namespace Groundwork.Rendering.D3D12.Tests;

[TestClass]
public sealed class FrustumSupportSelectionTests
{
    private const float Allowance = 16f / 16_777_216f;
    private static readonly Type PackedMeshType = typeof(GpuDevice).GetNestedType("PackedMesh", BindingFlags.NonPublic)!;
    private static readonly ConstructorInfo PackedMeshConstructor = PackedMeshType
        .GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).Single();
    private static readonly Func<object, GpuDevice.MeshClipPlane[], bool> Classify = CreateClassifier();

    [TestMethod]
    public void CpuFrustumSupportSelectionMatchesScalarForAllSignsAndScales()
    {
        var comparisons = 0;
        var rejected = 0;
        var retained = 0;
        float[] scales = [float.Epsilon, BitConverter.Int32BitsToSingle(0x00800000), 1e-20f,
            .001f, 1, 1e10f, 1e30f, float.MaxValue / 16];
        foreach (var scale in scales)
        for (var index = 0; index < 64; index++)
        {
            var center = new Vector3(index % 7 - 3, index % 11 - 5, index % 5 - 2) * scale;
            var extent = new Vector3(.125f + index % 3, .25f + index % 5, .5f) * scale;
            var mesh = Spec.Create(center - extent, center + extent);
            var packed = Pack(mesh);
            Compare(mesh, packed, []);
            for (var signs = 0; signs < 8; signs++)
            {
                var plane = Plane(new Vector4(
                    (signs & 1) == 0 ? .3125f : -.3125f,
                    (signs & 2) == 0 ? .6875f : -.6875f,
                    (signs & 4) == 0 ? 1.25f : -1.25f,
                    (index % 9 - 4) * scale));
                Observe([plane]);
                // Include later-plane rejection and mixed coefficient signs, rather
                // than testing only a single axis-aligned near plane.
                Observe([Plane(new(0, 0, 0, 1)), plane,
                    Plane(new(-.75f, .5f, -.125f, scale)),
                    Plane(new(.25f, -.875f, .625f, -scale))]);
            }

            void Observe(GpuDevice.MeshClipPlane[] planes)
            {
                if (Compare(mesh, packed, planes)) rejected++;
                else retained++;
                comparisons++;
            }
        }
        Assert.IsGreaterThan(8_000, comparisons);
        Assert.IsGreaterThan(100, rejected);
        Assert.IsGreaterThan(100, retained);
    }

    [TestMethod]
    public void CpuFrustumSupportSelectionPreservesNonfiniteAndSignedZeroSeams()
    {
        float[] exceptional = [0f, -0f, float.Epsilon, -float.Epsilon, 1, -1,
            float.MaxValue, float.MinValue, float.PositiveInfinity, float.NegativeInfinity,
            BitConverter.Int32BitsToSingle(0x7fc01234), BitConverter.Int32BitsToSingle(unchecked((int)0xffc05678))];
        Spec[] meshes =
        [
            Spec.Create(new(-2, -.5f, -3), new(.25f, 1, 4)),
            Spec.Create(new(-float.Epsilon, -0f, 0), new(float.Epsilon, 0, float.Epsilon)),
            Spec.Create(new(-float.MaxValue / 8), new(float.MaxValue / 8)),
        ];
        foreach (var mesh in meshes)
        {
            var packed = Pack(mesh);
            foreach (var value in exceptional)
            for (var lane = 0; lane < 4; lane++)
            {
                var coefficients = new Vector4(.3125f, -.6875f, 1.25f, -.25f);
                coefficients[lane] = value;
                Compare(mesh, packed, [Plane(coefficients)]);
                var scale = Vector4.One;
                scale[lane] = value;
                Compare(mesh, packed, [new(new(0, 0, 0, -1), scale)]);
            }
        }

        // These are deliberate private-predicate probes. Public mesh publication
        // continues to reject nonfinite positions before PackedMesh construction.
        foreach (var value in exceptional)
        {
            var mesh = new Spec(new(value, -1, -2), new(value, 2, 3), new(value, 1, 1, 1));
            var packed = Pack(mesh);
            Compare(mesh, packed, [Plane(new(1, -.5f, .25f, -1))]);
            Compare(mesh, packed, [Plane(new(-1, .5f, -.25f, 1))]);
        }
    }

    [TestMethod]
    public void CpuFrustumSupportSelectionKeepsOriginalRoundingAllowanceBoundaries()
    {
        var origin = new Spec(Vector3.Zero, Vector3.Zero, Vector4.One);
        var packedOrigin = Pack(origin);
        foreach (var offset in Adjacent(-Allowance, 64))
            Compare(origin, packedOrigin, [new(new(0, 0, 0, offset), new(0, 0, 0, 1))]);
        Assert.IsFalse(Classify(packedOrigin, [new(new(0, 0, 0, -Allowance), new(0, 0, 0, 1))]));
        Assert.IsTrue(Classify(packedOrigin, [new(new(0, 0, 0, MathF.BitDecrement(-Allowance)), new(0, 0, 0, 1))]));

        var mesh = Spec.Create(new(-.35f, -.7f, -1.125f), new(.75f, .4f, 1.25f));
        var packed = Pack(mesh);
        for (var signs = 0; signs < 8; signs++)
        {
            var coefficients = new Vector4((signs & 1) == 0 ? .3125f : -.3125f,
                (signs & 2) == 0 ? .6875f : -.6875f,
                (signs & 4) == 0 ? 1.25f : -1.25f, 0);
            var support = ScalarSupport(coefficients, mesh);
            var cancellation = -Vector4.Dot(coefficients, support);
            foreach (var offset in Adjacent(cancellation, 128))
            {
                coefficients.W = offset;
                Compare(mesh, packed, [new(coefficients, new(0, 0, 0, 1))]);
            }
        }
    }

    [TestMethod]
    public void SimdSupportSelectionPreservesOperandBitsAndHomogeneousOne()
    {
        float[] values = [0f, -0f, float.Epsilon, -float.Epsilon, 1, -1,
            float.PositiveInfinity, float.NegativeInfinity,
            BitConverter.Int32BitsToSingle(0x7fc01234), BitConverter.Int32BitsToSingle(unchecked((int)0xffc05678))];
        var mesh = new Spec(new(-3.25f, 0f, -float.Epsilon), new(15.75f, -0f, float.Epsilon), Vector4.One);
        foreach (var value in values)
        for (var lane = 0; lane < 4; lane++)
        {
            var coefficients = new Vector4(-1, 1, -1, 1);
            coefficients[lane] = value;
            var expected = ScalarSupport(coefficients, mesh);
            var actual = Vector4.ConditionalSelect(Vector4.GreaterThanOrEqual(coefficients, Vector4.Zero),
                new Vector4(mesh.Maximum, 1), new Vector4(mesh.Minimum, 1));
            for (var component = 0; component < 4; component++)
                Assert.AreEqual(BitConverter.SingleToInt32Bits(expected[component]),
                    BitConverter.SingleToInt32Bits(actual[component]));
        }
    }

    private static bool Compare(Spec mesh, object packed, GpuDevice.MeshClipPlane[] planes)
    {
        var expected = OriginalScalarPredicate(mesh, planes);
        var actual = Classify(packed, planes);
        Assert.AreEqual(expected, actual, $"Bounds {mesh.Minimum}..{mesh.Maximum}, planes {planes.Length}.");
        return actual;
    }

    // Frozen c621ea1 predicate: only field access is adapted to the test input.
    // Keep its support choice, Dot and rounding-expression order unchanged.
    private static bool OriginalScalarPredicate(Spec mesh, ReadOnlySpan<GpuDevice.MeshClipPlane> planes)
    {
        foreach (ref readonly var plane in planes)
        {
            var coefficients = plane.Coefficients;
            var furthest = new Vector4(
                coefficients.X >= 0 ? mesh.Maximum.X : mesh.Minimum.X,
                coefficients.Y >= 0 ? mesh.Maximum.Y : mesh.Minimum.Y,
                coefficients.Z >= 0 ? mesh.Maximum.Z : mesh.Minimum.Z, 1);
            var distance = Vector4.Dot(coefficients, furthest);
            if (distance < 0 && float.IsFinite(distance))
            {
                var error = MathF.Max(1, Vector4.Dot(plane.ErrorScale, mesh.ClipErrorMagnitude)) * (16f / 16_777_216f);
                if (distance < -error)
                    return true;
            }
        }
        return false;
    }

    private static Vector4 ScalarSupport(Vector4 coefficients, Spec mesh) => new(
        coefficients.X >= 0 ? mesh.Maximum.X : mesh.Minimum.X,
        coefficients.Y >= 0 ? mesh.Maximum.Y : mesh.Minimum.Y,
        coefficients.Z >= 0 ? mesh.Maximum.Z : mesh.Minimum.Z, 1);

    private static GpuDevice.MeshClipPlane Plane(Vector4 coefficients) => new(coefficients, Vector4.Abs(coefficients));

    private static IEnumerable<float> Adjacent(float value, int steps)
    {
        yield return value;
        var lower = value;
        var upper = value;
        for (var index = 0; index < steps; index++)
        {
            lower = MathF.BitDecrement(lower);
            upper = MathF.BitIncrement(upper);
            yield return lower;
            yield return upper;
        }
    }

    private static object Pack(Spec mesh)
    {
        var parameters = PackedMeshConstructor.GetParameters();
        var values = new object?[parameters.Length];
        for (var index = 0; index < parameters.Length; index++)
        {
            var parameter = parameters[index];
            values[index] = parameter.Name switch
            {
                "Minimum" => mesh.Minimum,
                "Maximum" => mesh.Maximum,
                "Center" => (mesh.Minimum + mesh.Maximum) * .5f,
                "Extent" => (mesh.Maximum - mesh.Minimum) * .5f,
                "ClipErrorMagnitude" => mesh.ClipErrorMagnitude,
                "DrawCount" => 3u,
                _ => parameter.ParameterType.IsValueType ? Activator.CreateInstance(parameter.ParameterType) : null,
            };
        }
        return PackedMeshConstructor.Invoke(values);
    }

    private static Func<object, GpuDevice.MeshClipPlane[], bool> CreateClassifier()
    {
        var predicate = typeof(GpuDevice).GetMethod("IsOutsideMeshFrustum", BindingFlags.Static | BindingFlags.NonPublic)!;
        var planesType = typeof(GpuDevice.MeshClipPlane[]);
        var spanConstructor = typeof(ReadOnlySpan<GpuDevice.MeshClipPlane>).GetConstructor([planesType])!;
        var method = new DynamicMethod("CallActualFrustumSupportPredicate", typeof(bool),
            [typeof(object), planesType], typeof(GpuDevice).Module, skipVisibility: true);
        var il = method.GetILGenerator();
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Unbox, PackedMeshType);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Newobj, spanConstructor);
        il.Emit(OpCodes.Call, predicate);
        il.Emit(OpCodes.Ret);
        return method.CreateDelegate<Func<object, GpuDevice.MeshClipPlane[], bool>>();
    }

    private readonly record struct Spec(Vector3 Minimum, Vector3 Maximum, Vector4 ClipErrorMagnitude)
    {
        internal static Spec Create(Vector3 minimum, Vector3 maximum) =>
            new(minimum, maximum, new(Vector3.Max(Vector3.Abs(minimum), Vector3.Abs(maximum)), 1));
    }
}
