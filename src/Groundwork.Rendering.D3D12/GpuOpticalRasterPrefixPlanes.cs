using System.Numerics;

namespace Groundwork.Rendering.D3D12;

// Six independent sufficient inequalities. Zero is an explicitly disabled profile.
internal readonly record struct OpticalRasterPrefixPlanes(Vector4 UpperX, Vector4 LowerX,
    Vector4 UpperY, Vector4 LowerY, Vector4 UpperZ, Vector4 LowerZ)
{
    internal bool IsValid => Valid(UpperX) && Valid(LowerX) && Valid(UpperY) &&
        Valid(LowerY) && Valid(UpperZ) && Valid(LowerZ);
    private static bool Valid(Vector4 p) => float.IsFinite(p.X) && float.IsFinite(p.Y) &&
        float.IsFinite(p.Z) && float.IsFinite(p.W) && p.W > 0;
}

internal static partial class GpuOpticalRasterCoverage
{
    private static bool TryCreatePrefixPlanes(V eye, V forward, V right, V up,
        PropPoint fineMin, PropPoint fineMax, V origin, Matrix4x4 clip, double farError,
        double outerRadius, float radius, long nx, long ny, long nz, long supportLength,
        int width, int height, in OpticalRasterRays rays, out OpticalRasterPrefixPlanes planes)
    {
        planes = default;
        if (!eye.StrictlyInside(fineMin, fineMax)) return false;
        var minimum = new V(fineMin);
        var maximum = new V(fineMax);
        // The supplement is only for the existing inside-support covered-prefix profile.
        var originalRemaining = (I)outerRadius * (I)supportLength - Dot(eye, nx, ny, nz);
        if (!originalRemaining.Finite || originalRemaining.Lo <= 0) return false;
        // Unlike the tile test, this profile requires the entire fine box to be
        // far-safe. It never substitutes a radial distance for the actual W-Z plane.
        var local = new V(new I(fineMin.X, fineMax.X), new I(fineMin.Y, fineMax.Y),
            new I(fineMin.Z, fineMax.Z)) - origin;
        var far = local.X * ((I)clip.M14 - (I)clip.M13) +
            local.Y * ((I)clip.M24 - (I)clip.M23) +
            local.Z * ((I)clip.M34 - (I)clip.M33) + ((I)clip.M44 - (I)clip.M43);
        if (!far.Finite || far.Lo <= farError) return false;

        var pf = new V(rays.Forward); var pr = new V(rays.Right); var pu = new V(rays.Up);
        var sx = new I(-1, 1); var sy = new I(-1, 1);
        var fsx = I.FloatAdd(I.FloatMultiply(new I(.5, width - .5), (I)rays.ScreenScale.X), (I)rays.ScreenBias.X);
        var fsy = I.FloatAdd(I.FloatMultiply(new I(.5, height - .5), (I)rays.ScreenScale.Y), (I)rays.ScreenBias.Y);
        // ComponentRoundoff below is proven for the canonical [-1,1] screen.
        // Enforce that precondition on the complete native screen graph too.
        if (!fsx.Bounded(1) || !fsy.Bounded(1)) return false;
        // Screen rounding error: evaluate the correlated difference, not two
        // unrelated full-screen intervals. FloatOut encloses fused/unfused and FTZ.
        var dx = ScreenError(width, rays.ScreenScale.X, rays.ScreenBias.X, (I)2 / (I)width);
        var dy = ScreenError(height, rays.ScreenScale.Y, rays.ScreenBias.Y, (I)(-2) / (I)height);
        var qError = new V(
            (I)ComponentRoundoff(rays.Forward.X, rays.Right.X, rays.Up.X),
            (I)ComponentRoundoff(rays.Forward.Y, rays.Right.Y, rays.Up.Y),
            (I)ComponentRoundoff(rays.Forward.Z, rays.Right.Z, rays.Up.Z));
        var idealDelta = (forward - pf) + (right - pr) * sx + (up - pu) * sy + pr * dx + pu * dy;
        var delta = new V(MaximumMagnitude(idealDelta.X).Hull(qError.X),
            MaximumMagnitude(idealDelta.Y).Hull(qError.Y), MaximumMagnitude(idealDelta.Z).Hull(qError.Z));
        var qMagnitude = new V(MaximumMagnitude(pf.X) + MaximumMagnitude(pr.X) * MaximumMagnitude(fsx) + MaximumMagnitude(pu.X) * MaximumMagnitude(fsy) + MaximumMagnitude(delta.X),
            MaximumMagnitude(pf.Y) + MaximumMagnitude(pr.Y) * MaximumMagnitude(fsx) + MaximumMagnitude(pu.Y) * MaximumMagnitude(fsy) + MaximumMagnitude(delta.Y),
            MaximumMagnitude(pf.Z) + MaximumMagnitude(pr.Z) * MaximumMagnitude(fsx) + MaximumMagnitude(pu.Z) * MaximumMagnitude(fsy) + MaximumMagnitude(delta.Z));
        // Same self-consistent native-position envelope as the global sphere miss:
        // any rounded sample inside R had its exact counterpart within R+inflation.
        I g = (I)Math.ScaleB(8, -24), r = (I)radius;
        I Error(I e, I q) => (g * ((I)outerRadius / r + (I)2 * MaximumMagnitude(e / r)) +
            (I)Math.ScaleB(16, -126) * ((I)1 + q)) / ((I)1 - g);
        var inflation = (Error(eye.X, qMagnitude.X) + Error(eye.Y, qMagnitude.Y) + Error(eye.Z, qMagnitude.Z)) * r;
        var n = new V((I)nx, (I)ny, (I)nz);
        var remaining = ((I)outerRadius + inflation) * (I)supportLength - Dot(eye, nx, ny, nz);
        if (!remaining.Finite || remaining.Lo <= 0) return false;
        // Shrink fine support for the same final multiply/add sample-position graph.
        I PositionError(I lo, I hi, I e, I q) => r * (g *
            ((I)Math.Max(MaximumMagnitude(lo / r).Hi, MaximumMagnitude(hi / r).Hi) +
                (I)2 * MaximumMagnitude(e / r)) + (I)Math.ScaleB(16, -126) * ((I)1 + q));
        var pe = new V(PositionError(minimum.X, maximum.X, eye.X, qMagnitude.X),
            PositionError(minimum.Y, maximum.Y, eye.Y, qMagnitude.Y),
            PositionError(minimum.Z, maximum.Z, eye.Z, qMagnitude.Z));
        minimum += new V((I)pe.X.Hi, (I)pe.Y.Hi, (I)pe.Z.Hi);
        maximum -= new V((I)pe.X.Hi, (I)pe.Y.Hi, (I)pe.Z.Hi);
        if (!(eye.X.Lo > minimum.X.Hi && eye.X.Hi < maximum.X.Lo &&
            eye.Y.Lo > minimum.Y.Hi && eye.Y.Hi < maximum.Y.Lo &&
            eye.Z.Lo > minimum.Z.Hi && eye.Z.Hi < maximum.Z.Lo)) return false;
        // These are interval coefficients, retaining r/eye uncertainty for BOTH
        // signs of q_i. Replacing r by its upper endpoint alone is not safe.
        var ex = new V(remaining, (I)0, (I)0);
        var ey = new V((I)0, remaining, (I)0);
        var ez = new V((I)0, (I)0, remaining);
        if (!Pack(n * (maximum.X - eye.X) - ex, out var ux) ||
            !Pack(n * (eye.X - minimum.X) + ex, out var lx) ||
            !Pack(n * (maximum.Y - eye.Y) - ey, out var uy) ||
            !Pack(n * (eye.Y - minimum.Y) + ey, out var ly) ||
            !Pack(n * (maximum.Z - eye.Z) - ez, out var uz) ||
            !Pack(n * (eye.Z - minimum.Z) + ez, out var lz)) return false;
        planes = new(ux, lx, uy, ly, uz, lz);
        return planes.IsValid;

        bool Pack(V coefficient, out Vector4 packed)
        {
            packed = default;
            var a = Dot(coefficient, pr); var b = Dot(coefficient, pu); var c = Dot(coefficient, pf);
            var scale = Math.Max(MaximumMagnitude(a).Hi, Math.Max(MaximumMagnitude(b).Hi, MaximumMagnitude(c).Hi));
            if (!(scale > 0) || !double.IsFinite(scale)) return false;
            a /= (I)scale; b /= (I)scale; c /= (I)scale;
            float pa = (float)a.Middle, pb = (float)b.Middle, pc = (float)c.Middle;
            var uncertainty = MaximumMagnitude(a - (I)pa) * MaximumMagnitude(fsx) +
                MaximumMagnitude(b - (I)pb) * MaximumMagnitude(fsy) + MaximumMagnitude(c - (I)pc);
            var rayError = Dot(new V(MaximumMagnitude(coefficient.X), MaximumMagnitude(coefficient.Y),
                MaximumMagnitude(coefficient.Z)), new V(MaximumMagnitude(delta.X), MaximumMagnitude(delta.Y),
                MaximumMagnitude(delta.Z))) / (I)scale;
            // Four precise mul/add operations including FMA expansion and FTZ.
            var evaluation = (I)Math.ScaleB(16, -24) * ((I)Math.Abs(pa) * MaximumMagnitude(fsx) +
                (I)Math.Abs(pb) * MaximumMagnitude(fsy) + (I)Math.Abs(pc)) + (I)Math.ScaleB(32, -126);
            float error = PackUp((uncertainty + rayError + evaluation).Hi);
            packed = new(pa, pb, pc, error);
            return float.IsFinite(error) && error > 0;
        }
    }

    private static I ScreenError(int extent, float scale, float bias, I exactScale)
    {
        var pixels = new I(.5, extent - .5);
        var coefficient = pixels * ((I)scale - exactScale);
        var magnitude = MaximumMagnitude(pixels * (I)scale) + (I)Math.Abs(bias);
        var rounding = (I)Math.ScaleB(8, -24) * magnitude + (I)Math.ScaleB(16, -126);
        var error = MaximumMagnitude(coefficient) + rounding;
        return new I(-error.Hi, error.Hi);
    }
}
