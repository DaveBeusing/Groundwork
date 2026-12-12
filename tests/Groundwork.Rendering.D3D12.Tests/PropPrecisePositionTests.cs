using System.Numerics;
using Groundwork.Rendering;

namespace Groundwork.Rendering.D3D12.Tests;

[TestClass]
public sealed class PropPrecisePositionTests
{
    private const float MinNormal = 1.1754943508222875E-38f;
    [TestMethod]
    public void DirectedOriginConditionIsRequiredEvenInsideFiniteCube()
    {
        var context = new PropPrecisePositionContext(new(-32768, 0, 0));
        var cell = new PropPoint(32768, 0, 0);
        var old = Math.BitIncrement(4d);
        // S~5 but D=65536: separate coordinate caps alone do not prove this cut.
        Assert.IsFalse(context.TryRadius(cell, cell, Vector3.Zero, 1, old, out _));
        Assert.IsTrue(context.TryRadius(cell, default, Vector3.Zero, 1, old, out var tight));
        Assert.IsLessThan(old, tight);
        Assert.IsGreaterThan(1d, tight);
    }

    [TestMethod]
    public void ExplicitDomainsAndUnchangedOldGuardRadiusAreMandatory()
    {
        var context = new PropPrecisePositionContext(default);
        var old = Math.BitIncrement(4d);
        Assert.IsTrue(context.TryRadius(default, default, Vector3.Zero, 1, old, out _));
        Assert.IsFalse(context.TryRadius(new(Math.BitIncrement(32768d), 0, 0), default, Vector3.Zero, 1, old, out _));
        Assert.IsFalse(context.TryRadius(default, new(double.NaN, 0, 0), Vector3.Zero, 1, old, out _));
        Assert.IsFalse(context.TryRadius(default, default, new(float.PositiveInfinity, 0, 0), 1, old, out _));
        Assert.IsFalse(context.TryRadius(default, default, Vector3.Zero, Math.BitIncrement(32768d), old, out _));
        Assert.IsFalse(context.TryRadius(default, default, Vector3.Zero, 1, 4, out _));
        Assert.IsFalse(new PropPrecisePositionContext(new(32769, 0, 0))
            .TryRadius(default, default, Vector3.Zero, 1, old, out _));
        Assert.IsTrue(context.TryRadius(default, default, Vector3.Zero, 0, Math.BitIncrement(0), out var zero));
        Assert.AreEqual(Math.BitIncrement(0), zero);
    }

    [TestMethod]
    public void ScalarRotationEnclosesExtremalPackedQuaternionsWithInputAndOutputFtz()
    {
        int[] values = [-32768, -1, 0, 1, 32767];
        float[] scales = [float.Epsilon, float.BitDecrement(MinNormal), MinNormal, 1, 32768];
        Vector3[] vertices = [new(1, 0, 0), new(.5f, -.5f, .5f), new(float.Epsilon, 0, 0)];
        foreach (var x in values) foreach (var y in values)
        foreach (var z in values) foreach (var w in values)
        {
            if ((x | y | z | w) == 0) continue;
            var sum = Add(Add(Mul(x, x), Mul(y, y)), Add(Mul(z, z), Mul(w, w)));
            foreach (var direction in new[] { -1d, 1d })
            {
                // Exercise both ends of the admitted rsqrt error interval.
                var inverse = (float)((1 + direction * Math.ScaleB(1d, -21)) / Math.Sqrt(sum));
                var q = new Vector3(Mul(x, inverse), Mul(y, inverse), Mul(z, inverse));
                var qw = Mul(w, inverse);
                foreach (var scale in scales) foreach (var vertex in vertices)
                {
                    var v = new Vector3(Mul(vertex.X, scale), Mul(vertex.Y, scale), Mul(vertex.Z, scale));
                    var c = Cross(q, v);
                    var t = new Vector3(Mul(2, c.X), Mul(2, c.Y), Mul(2, c.Z));
                    var c2 = Cross(q, t);
                    var output = new Vector3(Add(Add(v.X, Mul(qw, t.X)), c2.X),
                        Add(Add(v.Y, Mul(qw, t.Y)), c2.Y), Add(Add(v.Z, Mul(qw, t.Z)), c2.Z));
                    var length = Math.Sqrt((double)output.X * output.X + (double)output.Y * output.Y + (double)output.Z * output.Z);
                    var bound = (1 + Math.ScaleB(1d, -14)) * scale + 1024 * Math.ScaleB(1d, -126);
                    Assert.IsTrue(double.IsFinite(length) && length <= bound,
                        $"Packed ({x},{y},{z},{w}), scale {scale:R}, vertex {vertex}, rsqrt side {direction}");
                }
            }
        }
    }

    private static float Ftz(float x) => MathF.Abs(x) < MinNormal ? MathF.CopySign(0, x) : x;
    private static float Mul(float a, float b) => Ftz(Ftz(a) * Ftz(b));
    private static float Add(float a, float b) => Ftz(Ftz(a) + Ftz(b));
    private static float Sub(float a, float b) => Ftz(Ftz(a) - Ftz(b));
    private static Vector3 Cross(Vector3 a, Vector3 b) => new(
        Sub(Mul(a.Y, b.Z), Mul(a.Z, b.Y)), Sub(Mul(a.Z, b.X), Mul(a.X, b.Z)), Sub(Mul(a.X, b.Y), Mul(a.Y, b.X)));
}
