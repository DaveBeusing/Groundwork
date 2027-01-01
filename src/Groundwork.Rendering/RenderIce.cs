namespace Groundwork.Rendering;

/// <summary>Drift ice on the sea around both ends of an axis. It is a picture on the water: floes with open water between
/// them, which close towards the pole. The host decides where the water starts to freeze, so ice and climate can agree.</summary>
public sealed class RenderIce
{
    /// <summary>Longitudes with an edge of their own, evenly spread. Values between them follow a smooth line.</summary>
    public const int Longitudes = 16;
    private readonly float[] _edges;
    // Floes drift to about half of the width in front of an edge.
    private const float Drift = .5f;

    /// <param name="axis">Direction of the first pole from the planet center, with a length of one.</param>
    /// <param name="first">For each longitude, the sine of the latitude where the first floes appear around the first pole.
    /// One is no ice. See <see cref="Direction"/> for the longitudes.</param>
    /// <param name="second">The same around the opposite pole, counted as positive latitudes as well.</param>
    /// <param name="width">Growth of that sine until the ice is closed.</param>
    public RenderIce(PropPoint axis, ReadOnlySpan<float> first, ReadOnlySpan<float> second, float width)
    {
        if (!IsAxis(axis))
            throw new ArgumentOutOfRangeException(nameof(axis), axis, "The axis needs a length of one.");
        if (first.Length != Longitudes || second.Length != Longitudes)
            throw new ArgumentException($"Both poles need {Longitudes} edges.");
        if (width is not (>= 0.001f and <= 1))
            throw new ArgumentOutOfRangeException(nameof(width));
        _edges = [.. first, .. second];
        foreach (ref var edge in _edges.AsSpan())
        {
            if (edge is not (>= 0 and <= 1))
                throw new ArgumentOutOfRangeException(nameof(first), edge, "An edge is the sine of a latitude from 0 to 1.");
            // No floe in front of this edge reaches the pole.
            if (edge == 1)
                edge += Drift * width;
        }
        Axis = axis;
        Width = width;
        East = FindEast(axis);
    }

    public PropPoint Axis { get; }
    public float Width { get; }
    internal PropPoint East { get; }
    internal ReadOnlySpan<float> Edges => _edges;

    /// <summary>Direction of a place at one of the longitudes, from the planet center.</summary>
    /// <param name="sine">Sine of its latitude, negative for the second pole.</param>
    public static PropPoint Direction(PropPoint axis, int longitude, double sine)
    {
        if (!IsAxis(axis))
            throw new ArgumentOutOfRangeException(nameof(axis));
        if (sine is not (>= -1 and <= 1))
            throw new ArgumentOutOfRangeException(nameof(sine));
        var east = FindEast(axis);
        var north = Cross(axis, east);
        var (y, x) = Math.SinCos(longitude * Math.Tau / Longitudes);
        var ring = Math.Sqrt(Math.Max(0, 1 - sine * sine));
        return new(axis.X * sine + ring * (east.X * x + north.X * y), axis.Y * sine + ring * (east.Y * x + north.Y * y),
            axis.Z * sine + ring * (east.Z * x + north.Z * y));
    }

    private static bool IsAxis(PropPoint axis) => axis.IsValid && Math.Abs(axis.LengthSquared - 1) < 1e-6;

    private static PropPoint FindEast(PropPoint axis)
    {
        var east = Cross(axis, Math.Abs(axis.X) < .6 ? new(1, 0, 0) : new(0, 1, 0));
        var length = Math.Sqrt(east.LengthSquared);
        return new(east.X / length, east.Y / length, east.Z / length);
    }

    private static PropPoint Cross(PropPoint a, PropPoint b) =>
        new(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);
}
