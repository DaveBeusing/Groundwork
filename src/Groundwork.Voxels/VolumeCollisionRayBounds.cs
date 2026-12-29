namespace Groundwork.Voxels;

// One finite ray in plan-local cells, used to skip whole triangle ranges it cannot reach.
internal readonly struct VolumeCollisionRayBounds(CollisionVector start, CollisionVector delta)
{
    // Far above the rounding of a well-conditioned intersection in the bounded plan-local domain.
    internal const double Margin = 1d / 64;
    private readonly CollisionVector _start = start;
    private readonly CollisionVector _inverse = new(1 / delta.X, 1 / delta.Y, 1 / delta.Z);

    // The caller has proved a finite translated domain. NaN from 0 * infinity never rejects.
    internal bool Misses(in VolumeCollisionBlock bounds, CollisionVector offset)
    {
        double enter = 0, exit = 1;
        Clip(bounds.Minimum.X + offset.X, bounds.Maximum.X + offset.X, _start.X, _inverse.X, ref enter, ref exit);
        Clip(bounds.Minimum.Y + offset.Y, bounds.Maximum.Y + offset.Y, _start.Y, _inverse.Y, ref enter, ref exit);
        Clip(bounds.Minimum.Z + offset.Z, bounds.Maximum.Z + offset.Z, _start.Z, _inverse.Z, ref enter, ref exit);
        return enter > exit;
    }

    private static void Clip(double low, double high, double start, double inverse, ref double enter, ref double exit)
    {
        var first = (low - Margin - start) * inverse;
        var second = (high + Margin - start) * inverse;
        enter = Math.Max(enter, Math.Min(first, second));
        exit = Math.Min(exit, Math.Max(first, second));
    }
}
