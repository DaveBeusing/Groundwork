namespace Groundwork.Rendering;

// Internal, stack-only admission inputs from the actual identity-world draw. This is
// deliberately not a receipt and does not outlive the stream's existing snapshot gate.
internal readonly record struct PropPrecisePositionContext(PropPoint SceneOrigin)
{
    internal bool TryRadius(PropPoint cell, PropPoint camera, System.Numerics.Vector3 translation,
        double radius, double oldRadius, out double tightRadius)
    {
        tightRadius = 0;
        if (!InDomain(cell) || !InDomain(camera) || !InDomain(SceneOrigin) ||
            !InDomain(new(translation.X, translation.Y, translation.Z)) ||
            !double.IsFinite(radius) || radius < 0 || radius > 32768 ||
            oldRadius != Math.BitIncrement(4 * radius)) return false;

        // Each subtraction is enclosed before taking abs; directed sums then
        // establish D <= DUpper <= 4*SLower <= 4*S (not two rounded sums).
        var upper = UpAdd(UpAdd(AbsUpper(cell.X, SceneOrigin.X), AbsUpper(cell.Y, SceneOrigin.Y)),
            AbsUpper(cell.Z, SceneOrigin.Z));
        var lower = 1d;
        lower = DownAdd(lower, AbsLower(cell.X, camera.X));
        lower = DownAdd(lower, AbsLower(cell.Y, camera.Y));
        lower = DownAdd(lower, AbsLower(cell.Z, camera.Z));
        lower = DownAdd(lower, Math.Abs((double)translation.X));
        lower = DownAdd(lower, Math.Abs((double)translation.Y));
        lower = DownAdd(lower, Math.Abs((double)translation.Z));
        lower = Math.Max(1, DownAdd(lower, oldRadius));
        if (!double.IsFinite(upper) || !double.IsFinite(lower) || lower <= 0 || upper > 4 * lower)
            return false;
        tightRadius = Math.BitIncrement((1 + Math.ScaleB(1d, -12)) * radius);
        return true;
    }

    internal static bool InDomain(PropPoint point) => point.IsValid &&
        Math.Abs(point.X) <= 32768 && Math.Abs(point.Y) <= 32768 && Math.Abs(point.Z) <= 32768;
    private static double UpAdd(double a, double b) => Math.BitIncrement(a + b);
    private static double DownAdd(double a, double b) => Math.Max(0, Math.BitDecrement(a + b));
    private static double AbsUpper(double a, double b)
    {
        var value = a - b;
        return Math.Max(Math.Abs(Math.BitDecrement(value)), Math.Abs(Math.BitIncrement(value)));
    }
    private static double AbsLower(double a, double b)
    {
        var value = a - b;
        var low = Math.BitDecrement(value);
        var high = Math.BitIncrement(value);
        return low <= 0 && high >= 0 ? 0 : Math.Min(Math.Abs(low), Math.Abs(high));
    }
}
