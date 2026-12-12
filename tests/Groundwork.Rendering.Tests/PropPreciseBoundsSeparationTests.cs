using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace Groundwork.Rendering.Tests;

[TestClass]
public sealed class PropPreciseBoundsSeparationTests
{
    private static readonly Type BoundsType = typeof(PropPoint).Assembly.GetType("Groundwork.Rendering.PropOpticalModelBounds", true)!;
    private static readonly Type ContextType = typeof(PropPoint).Assembly.GetType("Groundwork.Rendering.PropPrecisePositionContext", true)!;
    private static readonly Type MathType = typeof(PropPoint).Assembly.GetType("Groundwork.Rendering.PropPreciseBoundsSeparation", true)!;
    private const BindingFlags Internal = BindingFlags.Static | BindingFlags.Instance | BindingFlags.NonPublic;
    private static readonly PropInstanceData Identity = new(Vector3.Zero, 0x7fff000000000000UL, 1, uint.MaxValue, 0);

    [TestMethod]
    public void ActualFrame290FirstTreeHasStrictAxisSeparationWithoutChangingItsRadius()
    {
        // Pristine log D54BD76440DBDFC6668FD2D9D3A61440E2BDEB21F2B3EE63A9F340C764E92618.
        // All numbers and packed bits below are from frame290/draw41, not invented placement.
        var bounds = Bounds(new(-1.25f, 0, -1.25f), new(1.25f, 4.2f, 1.25f));
        var cell = new PropPoint(48.70561082576421, 4126.1448025766085, 43.55752316984269);
        var camera = new PropPoint(50.001365661621094, 4128.171875, 48.118045806884766);
        var scene = new PropPoint(48, 4128, 48);
        var data = new PropInstanceData(new(4.1600776f, 0.20033063f, 2.0840669f), 0x7E9BFF4B12C800D2UL,
            1.1042969f, 0xFF286933, 2);
        const double guard = 0.0005371882564428618;
        Assert.IsTrue(Enclose(bounds, scene, cell, camera, data, out var minimum, out var maximum));
        var localCameraX = camera.X - scene.X;
        Assert.IsGreaterThan(0.9d, minimum.X - localCameraX, "The actual first overlap has an X-axis gap, not an asserted sphere-radius displacement.");
        Assert.IsTrue(Separate(bounds, scene, cell, camera, data, 0, guard));
        Assert.IsFalse(Separate(bounds, scene, cell, camera, data, 100, guard));
        var expected = Scalar(new(1.25f, 4.2f, 1.25f), scene, cell, data, 0, true);
        Contains(minimum, maximum, expected);
        // This fixture proves only a sufficient gap for this instance; other admission gates are separate.
    }

    [TestMethod]
    public void EnclosureContainsScalarShaderCornersForSignedLanesAndRsqrtExtremes()
    {
        var low = new Vector3(-1.25f, -0.5f, -1.25f);
        var high = new Vector3(1.25f, 4.2f, 1.25f);
        var bounds = Bounds(low, high);
        ulong[] rotations = [0x7fff000000000000UL, 0x00007fff00000000UL, 0x000000007fff0000UL,
            0x0000000000007fffUL, 0x8000800080008000UL, 0x7fff7fff7fff7fffUL,
            0x0000000000000001UL, 0x0001000100010001UL, 0x7E9BFF4B12C800D2UL];
        var scene = new PropPoint(100, -200, 300);
        var cell = new PropPoint(101.25, -198.5, 299.75);
        foreach (var rotation in rotations)
        {
            var data = Identity with { Rotation = rotation, Scale = 1.1042969f, Translation = new(0.25f, -0.5f, 0.75f) };
            Assert.IsTrue(Enclose(bounds, scene, cell, default, data, out var minimum, out var maximum));
            foreach (var vertex in Corners(low, high).Append((low + high) * .5f))
                foreach (var error in new[] { -Math.ScaleB(1d, -21), 0, Math.ScaleB(1d, -21) })
                    foreach (var ftz in new[] { false, true })
                        Contains(minimum, maximum, Scalar(vertex, scene, cell, data, error, ftz));
        }
    }

    [TestMethod]
    public void FtzSignedZeroAndHostCancellationRemainEnclosed()
    {
        var bounds = Bounds(new(-float.Epsilon, -0f, -float.Epsilon), new(float.Epsilon, float.Epsilon, float.Epsilon));
        var data = Identity with { Scale = float.Epsilon, Translation = new(-float.Epsilon, 0, float.Epsilon) };
        Assert.IsTrue(Enclose(bounds, default, default, default, data, out var minimum, out var maximum));
        foreach (var vertex in Corners(new(-float.Epsilon, -0f, -float.Epsilon), new(float.Epsilon)))
            foreach (var ftz in new[] { false, true }) Contains(minimum, maximum, Scalar(vertex, default, default, data, 0, ftz));
        var low = new Vector3(-4096, 0, 0); var high = new Vector3(-4095.5f, 1, 1);
        bounds = Bounds(low, high);
        var scene = new PropPoint(32767.5, -32767.5, 0);
        var cell = new PropPoint(Math.BitIncrement(32767.5), Math.BitDecrement(-32767.5), 0);
        data = Identity with { Translation = new(4096, 0, 0) };
        Assert.IsTrue(Enclose(bounds, scene, cell, default, data, out minimum, out maximum));
        foreach (var vertex in Corners(low, high)) Contains(minimum, maximum, Scalar(vertex, scene, cell, data, 0, true));
    }

    [TestMethod]
    public void IntersectionsTouchingAndPaddingNeverBecomeCertificates()
    {
        var bounds = Bounds(new(-1), new(1));
        Assert.IsFalse(Separate(bounds, default, default, default, Identity, 0, 0));
        Assert.IsFalse(Separate(bounds, default, default, new(1, 0, 0), Identity, 0, 0));
        Assert.IsFalse(Separate(bounds, default, default, new(2, 0, 0), Identity, 1, 0));
        Assert.IsFalse(Separate(bounds, default, default, new(2, 0, 0), Identity, 0, 1));
        Assert.IsTrue(Separate(bounds, default, default, new(3, 0, 0), Identity, 0, 0));
        Assert.IsFalse(Separate(bounds, default, default, new(3, 0, 0), Identity, -1, 0));
        Assert.IsFalse(Separate(bounds, default, default, new(3, 0, 0), Identity, 0, double.NaN));
        Assert.IsFalse(Separate(bounds, default, default, new(3, 0, 0), Identity, double.MaxValue, double.MaxValue));
        Assert.IsFalse(Separate(bounds, default, default, new(3, 0, 0), Identity, double.PositiveInfinity, 0));
    }

    [TestMethod]
    public void InvalidContextZeroNormAndOverflowFailClosedWithDefaultOutputs()
    {
        var bounds = Bounds(new(-1), new(1));
        foreach (var data in new[] { Identity with { Rotation = 0 }, Identity with { Scale = 0 },
            Identity with { Scale = -1 }, Identity with { Scale = float.NaN }, Identity with { Scale = float.PositiveInfinity },
            Identity with { Translation = new(float.NaN, 0, 0) }, Identity with { Translation = new(4097, 0, 0) } })
            Assert.IsFalse(Enclose(bounds, default, default, default, data, out _, out _));
        Assert.IsFalse(Enclose(bounds, new(32769, 0, 0), default, default, Identity, out _, out _));
        Assert.IsFalse(Enclose(bounds, default, new(double.PositiveInfinity, 0, 0), default, Identity, out _, out _));
        Assert.IsFalse(Enclose(bounds, default, default, new(double.NaN, 0, 0), Identity, out _, out _));
        Assert.IsFalse(Enclose(Activator.CreateInstance(BoundsType)!, default, default, default, Identity, out var minimum, out var maximum));
        Assert.AreEqual(default, minimum);
        Assert.AreEqual(default, maximum);
        var largeBounds = Bounds(new(-32768), new(32768));
        Assert.IsFalse(Enclose(largeBounds, default, default, default, Identity with { Scale = float.MaxValue }, out minimum, out maximum));
        Assert.AreEqual(default, minimum);
        Assert.AreEqual(default, maximum);
        var outside = Bounds(new(-32769), new(32769));
        Assert.IsFalse(Enclose(outside, default, default, default, Identity, out _, out _));
    }

    private static object Bounds(Vector3 minimum, Vector3 maximum)
    {
        var vertices = Corners(minimum, maximum).ToArray();
        var mesh = RenderMesh.Create(vertices, [0u, 1u, 2u]);
        object?[] arguments = [mesh, mesh, null];
        Assert.IsTrue((bool)BoundsType.GetMethod("TryCreate", Internal)!.Invoke(null, arguments)!);
        return arguments[2]!;
    }
    private static object Context(PropPoint origin) => Activator.CreateInstance(ContextType,
        BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, [origin], null)!;
    private static bool Separate(object bounds, PropPoint scene, PropPoint cell, PropPoint camera, PropInstanceData data,
        double clearance, double guard) => (bool)MathType.GetMethod("TrySeparate", Internal)!.Invoke(null,
            [bounds, Context(scene), cell, camera, data, clearance, guard])!;
    private static bool Enclose(object bounds, PropPoint scene, PropPoint cell, PropPoint camera, PropInstanceData data,
        out PropPoint minimum, out PropPoint maximum)
    {
        object?[] arguments = [bounds, Context(scene), cell, camera, data, null, null];
        var accepted = (bool)MathType.GetMethod("TryEnclose", Internal)!.Invoke(null, arguments)!;
        minimum = (PropPoint)arguments[5]!; maximum = (PropPoint)arguments[6]!;
        return accepted;
    }
    private static IEnumerable<Vector3> Corners(Vector3 minimum, Vector3 maximum)
    {
        for (int bits = 0; bits < 8; bits++) yield return new((bits & 1) == 0 ? minimum.X : maximum.X,
            (bits & 2) == 0 ? minimum.Y : maximum.Y, (bits & 4) == 0 ? minimum.Z : maximum.Z);
    }
    private static void Contains(PropPoint minimum, PropPoint maximum, Vector3 value)
    {
        Assert.IsTrue(double.IsFinite(value.X) && value.X >= minimum.X && value.X <= maximum.X, "X enclosure");
        Assert.IsTrue(double.IsFinite(value.Y) && value.Y >= minimum.Y && value.Y <= maximum.Y, "Y enclosure");
        Assert.IsTrue(double.IsFinite(value.Z) && value.Z >= minimum.Z && value.Z <= maximum.Z, "Z enclosure");
    }

    // Separate scalar FP32 operations prevent the CPU simulator from replacing the shader graph
    // with ideal Quaternion.Normalize/Vector3.Transform or a contracted multiply-add expression.
    private static Vector3 Scalar(Vector3 position, PropPoint scene, PropPoint cell, PropInstanceData data, double rsqrtError, bool ftz)
    {
        float x = unchecked((short)data.Rotation), y = unchecked((short)(data.Rotation >> 16));
        float z = unchecked((short)(data.Rotation >> 32)), w = unchecked((short)(data.Rotation >> 48));
        float norm = A(A(M(x, x, ftz), M(y, y, ftz), ftz), A(M(z, z, ftz), M(w, w, ftz), ftz), ftz);
        float inverse = F((float)((1 / Math.Sqrt(norm)) * (1 + rsqrtError)), ftz);
        x = M(x, inverse, ftz); y = M(y, inverse, ftz); z = M(z, inverse, ftz); w = M(w, inverse, ftz);
        float vx = M(position.X, data.Scale, ftz), vy = M(position.Y, data.Scale, ftz), vz = M(position.Z, data.Scale, ftz);
        var c = C(x, y, z, vx, vy, vz, ftz);
        float tx = M(2, c.X, ftz), ty = M(2, c.Y, ftz), tz = M(2, c.Z, ftz);
        float wx = M(w, tx, ftz), wy = M(w, ty, ftz), wz = M(w, tz, ftz);
        var c2 = C(x, y, z, tx, ty, tz, ftz);
        float rx = A(A(vx, wx, ftz), c2.X, ftz), ry = A(A(vy, wy, ftz), c2.Y, ftz), rz = A(A(vz, wz, ftz), c2.Z, ftz);
        return new(A(A(rx, data.Translation.X, ftz), (float)(cell.X - scene.X), ftz),
            A(A(ry, data.Translation.Y, ftz), (float)(cell.Y - scene.Y), ftz),
            A(A(rz, data.Translation.Z, ftz), (float)(cell.Z - scene.Z), ftz));
    }
    private static Vector3 C(float ax, float ay, float az, float bx, float by, float bz, bool ftz) =>
        new(S(M(ay, bz, ftz), M(az, by, ftz), ftz), S(M(az, bx, ftz), M(ax, bz, ftz), ftz), S(M(ax, by, ftz), M(ay, bx, ftz), ftz));
    [MethodImpl(MethodImplOptions.NoInlining)] private static float A(float a, float b, bool ftz) => F(F(a, ftz) + F(b, ftz), ftz);
    [MethodImpl(MethodImplOptions.NoInlining)] private static float S(float a, float b, bool ftz) => F(F(a, ftz) - F(b, ftz), ftz);
    [MethodImpl(MethodImplOptions.NoInlining)] private static float M(float a, float b, bool ftz) => F(F(a, ftz) * F(b, ftz), ftz);
    private static float F(float value, bool ftz) => ftz && float.IsSubnormal(value) ? MathF.CopySign(0, value) : value;
}
