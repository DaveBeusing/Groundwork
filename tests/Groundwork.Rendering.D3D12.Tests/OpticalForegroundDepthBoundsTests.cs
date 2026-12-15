using System.Numerics;
using System.Runtime.InteropServices;

namespace Groundwork.Rendering.D3D12.Tests;

[TestClass]
public sealed class OpticalForegroundDepthBoundsTests
{
    private static readonly PropPoint Minimum = new(-64, -64, -64);
    private static readonly PropPoint Maximum = new(64, 64, 64);

    private static OpticalRasterRays Rays(Matrix4x4 view, Matrix4x4 projection,
        PropPoint origin, int width, int height, float radius)
    {
        Span<uint> coverage = stackalloc uint[GpuOpticalRasterCoverage.WordCount];
        Assert.IsTrue(GpuOpticalRasterCoverage.TryCreate(view, projection, origin,
            Minimum, Maximum, 10, width, height, coverage, out var rays, radius));
        return rays;
    }

    private static bool Bounds(in OpticalRasterRays rays, in Matrix4x4 projection,
        out VolumeForegroundDepthConstants result, PropPoint origin = default,
        int width = 319, int height = 179, float radius = 10) =>
        GpuOpticalRasterCoverage.TryCreateForegroundDepthBounds(rays, origin, projection,
            radius, Minimum, Maximum, width, height, out result);

    [TestMethod]
    public void AbiIsExactlyFiveVectorsAndMarkerIsOnlySetOnSuccess()
    {
        Assert.AreEqual(80, Marshal.SizeOf<VolumeForegroundDepthConstants>());
        Assert.AreEqual(0, Marshal.OffsetOf<VolumeForegroundDepthConstants>("Origin").ToInt32());
        Assert.AreEqual(16, Marshal.OffsetOf<VolumeForegroundDepthConstants>("Direction").ToInt32());
        Assert.AreEqual(32, Marshal.OffsetOf<VolumeForegroundDepthConstants>("Projection").ToInt32());
        Assert.AreEqual(48, Marshal.OffsetOf<VolumeForegroundDepthConstants>("FineMinimum").ToInt32());
        Assert.AreEqual(64, Marshal.OffsetOf<VolumeForegroundDepthConstants>("FineMaximum").ToInt32());
        var projection = Matrix4x4.CreatePerspectiveFieldOfView(1, 1.7f, .08f, 100);
        var view = Matrix4x4.CreateLookAt(new(0, 0, 9), new(0, 0, 10), Vector3.UnitY);
        var rays = Rays(view, projection, default, 319, 179, 10);
        Assert.IsTrue(Bounds(rays, projection, out var result));
        // M34=-1 means the asymptotic ratio is positive -M33.
        Assert.AreEqual(-projection.M33, result.Projection.X);
        Assert.AreEqual(1f, result.Projection.Z);
        Assert.IsGreaterThanOrEqualTo(rays.FarClipError, (double)result.FineMaximum.W);
        Assert.IsFalse(Bounds(rays with { FarClipError = double.NaN }, projection, out _));
        Assert.IsFalse(Bounds(rays with { FarClipError = -1 }, projection, out _));
        Assert.IsGreaterThanOrEqualTo(Minimum.X / 10, (double)result.FineMinimum.X);
        Assert.IsLessThanOrEqualTo(Maximum.X / 10, (double)result.FineMaximum.X);
        Assert.IsFalse(Bounds(rays, projection, out result, radius: 0));
        Assert.AreEqual(default, result);
    }

    [TestMethod]
    public void RepresentedStoredDepthEndpointsAreEnclosedForRigidAndRebasedViews()
    {
        var projection = Matrix4x4.CreatePerspectiveFieldOfView(1.1f, 1.7f, .08f, 100);
        foreach (var direction in new[] { Vector3.UnitZ, Vector3.Normalize(new Vector3(1, .6f, .8f)) })
        foreach (var origin in new[] { default(PropPoint), new PropPoint(12, -8, 24) })
        {
            var eye = new Vector3(0, 0, 9);
            var localEye = eye - new Vector3((float)origin.X, (float)origin.Y, (float)origin.Z);
            var view = Matrix4x4.CreateLookAt(localEye, localEye + direction, Vector3.UnitY);
            var rays = Rays(view, projection, origin, 319, 179, 10);
            Assert.IsTrue(Bounds(rays, projection, out var constants, origin));
            foreach (int x in new[] { 0, 159, 318 })
            foreach (int y in new[] { 0, 89, 178 })
            foreach (float stored in new[] { 0f, .25f, .9f, .999f, 1f })
            {
                // Independent full-matrix expression at concrete shader F32 Eye/q.
                // This checks the represented depth plane, not an unsnapped surface.
                float sx = (x + .5f) * rays.ScreenScale.X + rays.ScreenBias.X;
                float sy = (y + .5f) * rays.ScreenScale.Y + rays.ScreenBias.Y;
                var q = (rays.Forward + sx * rays.Right) + sy * rays.Up;
                var convertedEye = rays.Eye * (1f / 10);
                double ex = (double)convertedEye.X * 10 - origin.X;
                double ey = (double)convertedEye.Y * 10 - origin.Y;
                double ez = (double)convertedEye.Z * 10 - origin.Z;
                var m = rays.ClipUniform;
                double ze = ex * m.M13 + ey * m.M23 + ez * m.M33 + m.M43;
                double we = ex * m.M14 + ey * m.M24 + ez * m.M34 + m.M44;
                double zq = (double)q.X * m.M13 + (double)q.Y * m.M23 + (double)q.Z * m.M33;
                double wq = (double)q.X * m.M14 + (double)q.Y * m.M24 + (double)q.Z * m.M34;
                double expected = (ze - stored * we) / (stored * wq - zq);
                var interval = Reconstruct(constants, stored);
                Assert.IsTrue(interval.Lo <= expected && expected <= interval.Hi,
                    $"Stored {stored}, pixel {x},{y}: {expected:R} outside {interval}");
                Assert.IsGreaterThan(0.0, we + expected * wq);
            }
        }
    }

    [TestMethod]
    public void IdealInverseCombinedRayIntersectsTheSameRepresentedDepthPlane()
    {
        var projection = Matrix4x4.CreatePerspectiveFieldOfView(1.1f, 1.7f, .08f, 100);
        PropPoint origin = new(12, -8, 24);
        var view = Matrix4x4.CreateLookAt(new(-12, 8, -15), new(-11, 8.6f, -14.2f), Vector3.UnitY);
        var rays = Rays(view, projection, origin, 319, 179, 10);
        Assert.IsTrue(Bounds(rays, projection, out var constants, origin));
        var m = rays.ClipUniform;
        var eye = Solve(m, 0, 0, 0, eye: true);
        foreach (double sx in new[] { -318.0 / 319, 0, 318.0 / 319 })
        foreach (double sy in new[] { -178.0 / 179, 0, 178.0 / 179 })
        foreach (float stored in new[] { 0f, .9f, 1f })
        {
            var q = Solve(m, sx, sy, 0, eye: false);
            var hit = Solve(m, sx, sy, stored, eye: false, hit: true);
            double expected = Math.Abs(q.X) > Math.Abs(q.Z) ? (hit.X - eye.X) / q.X : (hit.Z - eye.Z) / q.Z;
            var interval = Reconstruct(constants, stored);
            Assert.IsTrue(interval.Lo <= expected && expected <= interval.Hi);
        }
    }

    // Independent pivoted 3x3 elimination. For hit: clipX=sx*W, clipY=sy*W,
    // clipZ=d*W. For ray basis/eye: invert world->(clipX,clipY,clipW).
    private static (double X, double Y, double Z) Solve(Matrix4x4 m, double sx, double sy,
        double depth, bool eye, bool hit = false)
    {
        Span<double> a = stackalloc double[12];
        a[0] = m.M11; a[1] = m.M21; a[2] = m.M31;
        a[4] = m.M12; a[5] = m.M22; a[6] = m.M32;
        a[8] = m.M14; a[9] = m.M24; a[10] = m.M34;
        a[3] = eye ? -m.M41 : sx; a[7] = eye ? -m.M42 : sy; a[11] = eye ? -m.M44 : 1;
        if (hit)
        {
            for (int c = 0; c < 3; c++)
            {
                a[c] -= sx * a[8 + c];
                a[4 + c] -= sy * a[8 + c];
            }
            a[8] = m.M13 - depth * m.M14;
            a[9] = m.M23 - depth * m.M24;
            a[10] = m.M33 - depth * m.M34;
            a[3] = sx * m.M44 - m.M41;
            a[7] = sy * m.M44 - m.M42;
            a[11] = depth * m.M44 - m.M43;
        }
        for (int pivot = 0; pivot < 3; pivot++)
        {
            int row = pivot;
            for (int r = pivot + 1; r < 3; r++)
                if (Math.Abs(a[r * 4 + pivot]) > Math.Abs(a[row * 4 + pivot])) row = r;
            for (int c = 0; c < 4; c++)
                (a[pivot * 4 + c], a[row * 4 + c]) = (a[row * 4 + c], a[pivot * 4 + c]);
            double divisor = a[pivot * 4 + pivot];
            for (int c = pivot; c < 4; c++) a[pivot * 4 + c] /= divisor;
            for (int r = 0; r < 3; r++)
            {
                if (r == pivot) continue;
                double scale = a[r * 4 + pivot];
                for (int c = pivot; c < 4; c++) a[r * 4 + c] -= scale * a[pivot * 4 + c];
            }
        }
        return (a[3], a[7], a[11]);
    }

    [TestMethod]
    public void ObliqueAffineCorrelationKeepsWDirectionNarrow()
    {
        var projection = Matrix4x4.CreatePerspectiveFieldOfView(1.4f, 2, .08f, 100);
        var view = Matrix4x4.CreateLookAt(new(0, 0, 9), new(1, .7f, 10), Vector3.UnitY);
        var rays = Rays(view, projection, default, 319, 179, 10);
        Assert.IsTrue(Bounds(rays, projection, out var result));
        Assert.IsTrue(result.Direction.Z > .9999f && result.Direction.W < 1.0001f);
        // A component-AABB loses cancellation of Right/Up projected onto W.
        var m = rays.ClipUniform;
        double broadHalfWidth = Math.Abs(m.M14) * (Math.Abs(rays.Right.X) + Math.Abs(rays.Up.X)) +
            Math.Abs(m.M24) * (Math.Abs(rays.Right.Y) + Math.Abs(rays.Up.Y)) +
            Math.Abs(m.M34) * (Math.Abs(rays.Right.Z) + Math.Abs(rays.Up.Z));
        Assert.IsGreaterThan(.1, broadHalfWidth);
        Assert.IsLessThan(.00001f, result.Direction.Y - result.Direction.X,
            "Residual direction must retain the positive -M33 cancellation.");
    }

    [TestMethod]
    public void StoredDepthBelowOneCanStillLieInsideTheFarClipRoundingLedger()
    {
        var projection = Matrix4x4.CreatePerspectiveFieldOfView(1, 1.7f, .08f, 100);
        var rays = Rays(Matrix4x4.CreateLookAt(new(0, 0, 9), new(0, 0, 10), Vector3.UnitY),
            projection, default, 319, 179, 10);
        Assert.IsTrue(Bounds(rays, projection, out var c));
        float stored = MathF.BitDecrement(1f);
        var hit = Solve(rays.ClipUniform, 0, 0, stored, eye: false, hit: true);
        var m = rays.ClipUniform;
        double actualFar = hit.X * ((double)m.M14 - m.M13) +
            hit.Y * ((double)m.M24 - m.M23) + hit.Z * ((double)m.M34 - m.M33) +
            ((double)m.M44 - m.M43);
        Assert.IsGreaterThan(0.0, actualFar, "This is a represented hit inside the far plane, not depth one.");
        Assert.IsLessThan((double)c.FineMaximum.W, actualFar,
            "Positive W-Z alone must not replace the source vertex rounding ledger.");
        var parameter = Reconstruct(c, stored);
        var oneMinusK = Range.Add(new(1, 1), new(-c.Projection.X, -c.Projection.X));
        var farOrigin = Range.Add(Range.Multiply(oneMinusK, new(c.Origin.Z, c.Origin.W)),
            Range.Negate(new(c.Origin.X, c.Origin.Y)));
        var farDirection = Range.Add(Range.Multiply(oneMinusK, new(c.Direction.Z, c.Direction.W)),
            Range.Negate(new(c.Direction.X, c.Direction.Y)));
        var prefixFar = Range.Add(farOrigin, Range.Multiply(new(0, parameter.Hi), farDirection));
        Assert.IsLessThanOrEqualTo((double)c.FineMaximum.W, prefixFar.Lo,
            "An uncertain far-prefix endpoint must fail the strict ledger comparison.");
    }

    [TestMethod]
    public void FinalRoundedPositionErrorsBoundThinTerminalSamplesAtLargeRadius()
    {
        bool observedCrossing = false;
        Span<uint> words = stackalloc uint[GpuOpticalRasterCoverage.WordCount];
        foreach (float radius in new[] { 16384f, 32768f })
        {
            PropPoint origin = new(0, 0, radius - 8);
            var projection = Matrix4x4.CreatePerspectiveFieldOfView(1, 1, .0001f, 100);
            var view = Matrix4x4.CreateLookAt(Vector3.Zero, Vector3.UnitZ, Vector3.UnitY);
            PropPoint minimum = new(-32, -32, radius - 12), maximum = new(32, 32, radius);
            Assert.IsTrue(GpuOpticalRasterCoverage.TryCreate(view, projection, origin, minimum, maximum,
                radius, 319, 179, words, out var rays, radius));
            Assert.IsTrue(GpuOpticalRasterCoverage.TryCreateForegroundDepthBounds(rays, origin, projection,
                radius, minimum, maximum, 319, 179, out var c));
            var eye = rays.Eye * (1f / radius);
            var q = rays.Forward;
            var m = rays.ClipUniform;
            foreach (float metres in new[] { .0001f, .001f, .002f, .003f, .01f, .08f })
            {
                float t = metres / radius;
                float product = q.Z * t;
                float rounded = eye.Z + product;
                double ideal = (double)eye.Z + (double)q.Z * t;
                double localIdeal = ideal * radius - origin.Z;
                double localRounded = (double)rounded * radius - origin.Z;
                double we = localIdeal * m.M34 + m.M44;
                double ze = localIdeal * m.M33 + m.M43;
                if (!(we > 0)) continue;
                float stored = MathF.BitIncrement((float)(ze / we));
                if (!(stored >= 0 && stored < 1)) continue;
                double d = (double)stored - c.Projection.X;
                double residualAxis = (double)m.M33 - (double)c.Projection.X * m.M34;
                double displacement = localRounded - localIdeal;
                double errorR = displacement * residualAxis;
                double errorW = displacement * m.M34;
                Assert.IsLessThanOrEqualTo((double)c.Projection.W, Math.Abs(errorR));
                Assert.IsLessThanOrEqualTo((double)c.FineMinimum.W, Math.Abs(errorW));
                double idealN = ze - stored * we;
                double roundedN = localRounded * ((double)m.M33 - stored * m.M34) + m.M43 - stored * m.M44;
                double errorBound = c.Projection.W + Math.Abs(d) * c.FineMinimum.W;
                Assert.IsLessThanOrEqualTo(errorBound, Math.Abs(roundedN - idealN));
                // A terminal interval can be arbitrarily thin: its midpoint may
                // be this sample although the exact sample is before D32.
                if (idealN <= 0 && roundedN > 0)
                {
                    observedCrossing = true;
                    Assert.IsGreaterThan(-errorBound, idealN,
                        "The corrected endpoint must clip or reject a sample in this rounding band.");
                }
            }
        }
        Assert.IsTrue(observedCrossing, "Exercise a genuine final-position crossing, not merely a positive error budget.");
    }

    [TestMethod]
    public void InvalidProfilesAndCollapsedInwardBoxesFailClosed()
    {
        var projection = Matrix4x4.CreatePerspectiveFieldOfView(1, 1.7f, .08f, 100);
        var rays = Rays(Matrix4x4.CreateLookAt(new(0, 0, 9), new(0, 0, 10), Vector3.UnitY),
            projection, default, 319, 179, 10);
        foreach (float radius in new[] { float.NaN, float.PositiveInfinity, 0, -1, 32769 })
            Assert.IsFalse(Bounds(rays, projection, out _, radius: radius));
        Assert.IsFalse(Bounds(rays, Matrix4x4.Identity, out _));
        Assert.IsFalse(Bounds(rays, projection, out _, width: 16385));
        Assert.IsFalse(Bounds(rays with { Eye = new(float.NaN, 0, 0) }, projection, out _));
        Assert.IsFalse(Bounds(rays with { ClipUniform = default }, projection, out _));
        Assert.IsFalse(Bounds(rays with { Forward = -rays.Forward }, projection, out _));
        Assert.IsFalse(GpuOpticalRasterCoverage.TryCreateForegroundDepthBounds(rays, default,
            projection, 10, new(1, 1, 1), new(Math.BitIncrement(1), 2, 2), 319, 179, out var failed));
        Assert.AreEqual(default, failed);
    }

    [TestMethod]
    public void MaximumScreenExtentAndWarmCallsAllocateNothing()
    {
        var projection = Matrix4x4.CreatePerspectiveFieldOfView(1, 1, .08f, 100);
        var rays = Rays(Matrix4x4.CreateLookAt(new(0, 0, 9), new(0, 0, 10), Vector3.UnitY),
            projection, default, 16384, 16384, 10);
        for (int i = 0; i < 32; i++) Assert.IsTrue(Bounds(rays, projection, out _, width: 16384, height: 16384));
        long before = GC.GetAllocatedBytesForCurrentThread();
        bool success = true;
        for (int i = 0; i < 100; i++) success &= Bounds(rays, projection, out _, width: 16384, height: 16384);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.IsTrue(success);
        Assert.AreEqual(0L, allocated);
    }

    // Independent interval oracle on the packed inputs, evaluated in binary64.
    // Padding below is directed binary64 rounding, not a metre/ULP acceptance reserve.
    private readonly record struct Range(double Lo, double Hi)
    {
        internal static Range Add(Range a, Range b) => new(Math.BitDecrement(a.Lo + b.Lo), Math.BitIncrement(a.Hi + b.Hi));
        internal static Range Negate(Range a) => new(-a.Hi, -a.Lo);
        internal static Range Multiply(Range a, Range b)
        {
            double p = a.Lo * b.Lo, q = a.Lo * b.Hi, r = a.Hi * b.Lo, s = a.Hi * b.Hi;
            return new(Math.BitDecrement(Math.Min(Math.Min(p, q), Math.Min(r, s))),
                Math.BitIncrement(Math.Max(Math.Max(p, q), Math.Max(r, s))));
        }
    }

    private static Range Reconstruct(VolumeForegroundDepthConstants c, float stored)
    {
        var delta = Range.Add(new(stored, stored), new(-c.Projection.X, -c.Projection.X));
        var numerator = Range.Add(new(c.Origin.X, c.Origin.Y),
            Range.Negate(Range.Multiply(delta, new(c.Origin.Z, c.Origin.W))));
        var denominator = Range.Add(Range.Multiply(delta, new(c.Direction.Z, c.Direction.W)),
            Range.Negate(new(c.Direction.X, c.Direction.Y)));
        Assert.IsTrue(denominator.Hi < 0 || denominator.Lo > 0);
        return Range.Multiply(numerator,
            new(Math.BitDecrement(1 / denominator.Hi), Math.BitIncrement(1 / denominator.Lo)));
    }
}
