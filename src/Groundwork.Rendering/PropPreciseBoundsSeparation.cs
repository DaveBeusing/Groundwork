namespace Groundwork.Rendering;

// A sufficient separation certificate for the authenticated scalar PropPosition.hlsli graph.
// This helper creates no authority: the caller still owns profile/publication/version guards.
internal static class PropPreciseBoundsSeparation
{
    internal static bool TrySeparate(in PropOpticalModelBounds bounds, in PropPrecisePositionContext context,
        PropPoint cellOrigin, PropPoint camera, in PropInstanceData data, double clearanceRadius, double guard)
    {
        if (!double.IsFinite(clearanceRadius) || clearanceRadius < 0 || !double.IsFinite(guard) || guard < 0 ||
            !TryEnclose(bounds, context, cellOrigin, camera, data, out var minimum, out var maximum))
            return false;
        var padding = Up(clearanceRadius + guard);
        if (!double.IsFinite(padding)) return false;
        var eyeX = I.Subtract(I.Point(camera.X), I.Point(context.SceneOrigin.X));
        var eyeY = I.Subtract(I.Point(camera.Y), I.Point(context.SceneOrigin.Y));
        var eyeZ = I.Subtract(I.Point(camera.Z), I.Point(context.SceneOrigin.Z));
        return Separated(minimum.X, maximum.X, eyeX, padding) ||
            Separated(minimum.Y, maximum.Y, eyeY, padding) ||
            Separated(minimum.Z, maximum.Z, eyeZ, padding);
    }

    private static bool Separated(double minimum, double maximum, I eye, double padding)
    {
        if (!eye.Finite) return false;
        // Both candidate gaps are rounded DOWN; only one strict axis gap is needed.
        return Down(minimum - eye.Hi) > padding || Down(eye.Lo - maximum) > padding;
    }

    internal static bool TryEnclose(in PropOpticalModelBounds bounds, in PropPrecisePositionContext context,
        PropPoint cellOrigin, PropPoint camera, in PropInstanceData data,
        out PropPoint minimum, out PropPoint maximum)
    {
        minimum = maximum = default;
        if (!bounds.Available || !PropPrecisePositionContext.InDomain(cellOrigin) ||
            !PropPrecisePositionContext.InDomain(camera) || !PropPrecisePositionContext.InDomain(context.SceneOrigin) ||
            !float.IsFinite(data.Scale) || data.Scale <= 0 || data.Rotation == 0 ||
            !PositionDomain(bounds.Minimum.X, bounds.Maximum.X) ||
            !PositionDomain(bounds.Minimum.Y, bounds.Maximum.Y) ||
            !PositionDomain(bounds.Minimum.Z, bounds.Maximum.Z) ||
            !TranslationDomain(data.Translation.X) || !TranslationDomain(data.Translation.Y) || !TranslationDomain(data.Translation.Z))
            return false;

        // The shader consumes raw signed 16-bit integers, not CPU-decoded/renormalized SNORM.
        var x = I.Point(unchecked((short)data.Rotation));
        var y = I.Point(unchecked((short)(data.Rotation >> 16)));
        var z = I.Point(unchecked((short)(data.Rotation >> 32)));
        var w = I.Point(unchecked((short)(data.Rotation >> 48)));
        var xx = I.Multiply(x, x); var yy = I.Multiply(y, y);
        var zz = I.Multiply(z, z); var ww = I.Multiply(w, w);
        var xy = I.Add(xx, yy); var zw = I.Add(zz, ww);
        var norm = I.Add(xy, zw);
        if (!I.TryReciprocalSquareRoot(norm, out var inverse)) return false;
        x = I.Multiply(x, inverse); y = I.Multiply(y, inverse);
        z = I.Multiply(z, inverse); w = I.Multiply(w, inverse);

        var scale = I.Input(data.Scale);
        var vx = I.Multiply(I.Input(bounds.Minimum.X, bounds.Maximum.X), scale);
        var vy = I.Multiply(I.Input(bounds.Minimum.Y, bounds.Maximum.Y), scale);
        var vz = I.Multiply(I.Input(bounds.Minimum.Z, bounds.Maximum.Z), scale);
        Cross(x, y, z, vx, vy, vz, out var cx, out var cy, out var cz);
        var tx = I.Multiply(I.Point(2), cx); var ty = I.Multiply(I.Point(2), cy); var tz = I.Multiply(I.Point(2), cz);
        var wx = I.Multiply(w, tx); var wy = I.Multiply(w, ty); var wz = I.Multiply(w, tz);
        Cross(x, y, z, tx, ty, tz, out var c2x, out var c2y, out var c2z);
        var firstX = I.Add(vx, wx); var firstY = I.Add(vy, wy); var firstZ = I.Add(vz, wz);
        var rotatedX = I.Add(firstX, c2x); var rotatedY = I.Add(firstY, c2y); var rotatedZ = I.Add(firstZ, c2z);
        var translatedX = I.Add(rotatedX, I.Input(data.Translation.X));
        var translatedY = I.Add(rotatedY, I.Input(data.Translation.Y));
        var translatedZ = I.Add(rotatedZ, I.Input(data.Translation.Z));
        // Actual host path: binary64 cell-scene subtraction, then conversion to float.
        // The wider real-subtraction enclosure includes that rounded host subtraction too.
        var offsetX = I.FloatOut(I.Subtract(I.Point(cellOrigin.X), I.Point(context.SceneOrigin.X)));
        var offsetY = I.FloatOut(I.Subtract(I.Point(cellOrigin.Y), I.Point(context.SceneOrigin.Y)));
        var offsetZ = I.FloatOut(I.Subtract(I.Point(cellOrigin.Z), I.Point(context.SceneOrigin.Z)));
        var resultX = I.Add(translatedX, offsetX);
        var resultY = I.Add(translatedY, offsetY);
        var resultZ = I.Add(translatedZ, offsetZ);
        if (!resultX.Finite || !resultY.Finite || !resultZ.Finite) return false;
        minimum = new(resultX.Lo, resultY.Lo, resultZ.Lo);
        maximum = new(resultX.Hi, resultY.Hi, resultZ.Hi);
        return true;
    }

    private static void Cross(I ax, I ay, I az, I bx, I by, I bz, out I x, out I y, out I z)
    {
        var p0 = I.Multiply(ay, bz); var p1 = I.Multiply(az, by);
        var p2 = I.Multiply(az, bx); var p3 = I.Multiply(ax, bz);
        var p4 = I.Multiply(ax, by); var p5 = I.Multiply(ay, bx);
        x = I.FloatSubtract(p0, p1); y = I.FloatSubtract(p2, p3); z = I.FloatSubtract(p4, p5);
    }
    private static bool PositionDomain(float minimum, float maximum) => float.IsFinite(minimum) &&
        float.IsFinite(maximum) && minimum <= maximum && Math.Abs(minimum) <= 32768 && Math.Abs(maximum) <= 32768;
    private static bool TranslationDomain(float value) => float.IsFinite(value) && Math.Abs(value) <= 4096;
    private static double Down(double value) => Math.BitDecrement(value);
    private static double Up(double value) => Math.BitIncrement(value);

    // Purpose-specific closed intervals. Every rounded double endpoint is moved outward.
    // FloatOut includes adjacent finite FP32 values and hulls possible input/output FTZ to zero.
    private readonly record struct I(double Lo, double Hi)
    {
        private static I Invalid => new(double.NaN, double.NaN);
        internal bool Finite => double.IsFinite(Lo) && double.IsFinite(Hi) && Lo <= Hi;
        internal static I Point(double value) => new(value, value);
        internal static I Input(float value) => Flush(Point(value));
        internal static I Input(float minimum, float maximum) => Flush(new(minimum, maximum));
        private static I Flush(I value)
        {
            if (!value.Finite) return Invalid;
            const double normal = 1.17549435082228750796873653722224568e-38;
            return value.Lo < normal && value.Hi > -normal ? new(Math.Min(value.Lo, 0), Math.Max(value.Hi, 0)) : value;
        }
        internal static I FloatOut(I value)
        {
            if (!value.Finite) return Invalid;
            float lo = (float)value.Lo, hi = (float)value.Hi;
            var result = Flush(new(MathF.BitDecrement(lo), MathF.BitIncrement(hi)));
            return result.Finite ? result : Invalid; // Overflow/saturation is unsupported, never certified.
        }
        internal static I Add(I a, I b) => FloatOut(Sum(Flush(a), Flush(b)));
        internal static I FloatSubtract(I a, I b) => FloatOut(Subtract(Flush(a), Flush(b)));
        internal static I Multiply(I a, I b) => FloatOut(Product(Flush(a), Flush(b)));
        private static I Sum(I a, I b) => a.Finite && b.Finite ? new(Down(a.Lo + b.Lo), Up(a.Hi + b.Hi)) : Invalid;
        internal static I Subtract(I a, I b) => a.Finite && b.Finite ? new(Down(a.Lo - b.Hi), Up(a.Hi - b.Lo)) : Invalid;
        private static I Product(I a, I b)
        {
            if (!a.Finite || !b.Finite) return Invalid;
            double p = a.Lo * b.Lo, q = a.Lo * b.Hi, r = a.Hi * b.Lo, s = a.Hi * b.Hi;
            return new(Down(Math.Min(Math.Min(p, q), Math.Min(r, s))), Up(Math.Max(Math.Max(p, q), Math.Max(r, s))));
        }
        internal static bool TryReciprocalSquareRoot(I norm, out I inverse)
        {
            inverse = Invalid;
            if (!norm.Finite || norm.Lo <= 0) return false;
            var rootLo = Down(Math.Sqrt(norm.Lo));
            var rootHi = Up(Math.Sqrt(norm.Hi));
            // Certify the sqrt guesses using directed squares, not an unchecked sqrt accuracy assumption.
            if (!double.IsFinite(rootLo) || !double.IsFinite(rootHi) || rootLo <= 0 || rootHi < rootLo ||
                Up(rootLo * rootLo) > norm.Lo || Down(rootHi * rootHi) < norm.Hi) return false;
            var reciprocal = new I(Down(1d / rootHi), Up(1d / rootLo));
            const double relativeError = 1d / 2097152; // D3D11.3 functional spec 22.10.19: 2^-21.
            var error = new I(Down(1 - relativeError), Up(1 + relativeError));
            inverse = FloatOut(Product(reciprocal, error));
            return inverse.Finite && inverse.Lo > 0;
        }
    }
}
