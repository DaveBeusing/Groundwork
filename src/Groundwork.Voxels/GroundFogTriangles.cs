namespace Groundwork.Voxels;

/// <summary>Splits the ground fog scans into triangle ranges and skips triangles beside the footprint.</summary>
internal static class GroundFogTriangles
{
    // Small enough to balance unequal cores, large enough to hide the cost of a worker.
    private const int RangeTriangles = 4096;

    internal static bool UsesWorkers(int triangles) => triangles >= 2 * RangeTriangles && Environment.ProcessorCount > 1;
    internal static int RangeCount(int triangles) => (triangles + RangeTriangles - 1) / RangeTriangles;
    internal static (int First, int End) Range(int range, int triangles) =>
        (range * RangeTriangles, Math.Min(triangles, (range + 1) * RangeTriangles));

    /// <summary>The part of one mesh inside a range over all meshes. Advances <paramref name="offset"/> past the mesh.</summary>
    internal static ReadOnlySpan<VolumeTriangle> Slice(PlanetVolumeMesh mesh, int first, int end, ref int offset)
    {
        var triangles = mesh.Triangles;
        var from = Math.Clamp(first - offset, 0, triangles.Length);
        var to = Math.Clamp(end - offset, 0, triangles.Length);
        offset += triangles.Length;
        return triangles[from..to];
    }

    /// <summary>Decides without interval arithmetic that a projected triangle overlaps no footprint cell.</summary>
    /// <remarks>Only a shortcut: a triangle that it accepts also has no cell in the interval test. The exact quotient
    /// differs from its enclosure by a few units in the last place, far less than the relative margin of 1e-12.
    /// Near or below the chart horizon, and for coordinates that are not finite, it never accepts.</remarks>
    internal readonly struct Outside(double minimumU, double maximumU, double minimumV, double maximumV)
    {
        private const double Margin = 1e-12;

        internal bool Contains(double ax, double ay, double az, double bx, double by, double bz, double cx, double cy, double cz) =>
            ay >= 1 && by >= 1 && cy >= 1 && double.IsFinite(ax + ay + az + bx + by + bz + cx + cy + cz) &&
            (Beside(ax, ay, bx, by, cx, cy, minimumU, maximumU) || Beside(az, ay, bz, by, cz, cy, minimumV, maximumV));

        private static bool Beside(double a, double ay, double b, double by, double c, double cy, double minimum, double maximum) =>
            Above(a, ay, maximum) && Above(b, by, maximum) && Above(c, cy, maximum) ||
            Above(-a, ay, -minimum) && Above(-b, by, -minimum) && Above(-c, cy, -minimum);

        private static bool Above(double value, double y, double bound) => value - bound * y > Margin * (Math.Abs(value) + y);
    }
}
