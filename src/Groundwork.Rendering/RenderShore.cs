using System.Numerics;

namespace Groundwork.Rendering;

/// <summary>Height of the ground around the camera, so that waves spray where they break on a coast. It is a square grid on
/// a plane that touches the sea. The map is immutable, and the host makes a new one after the camera has moved far enough.</summary>
public sealed class RenderShore
{
    public const int MaximumWidth = 128;
    private readonly float[] _heights;

    /// <param name="center">Middle of the grid, relative to the planet center.</param>
    /// <param name="east">Unit axis of the rows. The plane stands on the line from the planet center.</param>
    /// <param name="width">Places along each side.</param>
    /// <param name="spacingMeters">Distance between two places.</param>
    /// <param name="heightMeters">Height over the sea at <see cref="Place"/>, row after row to the north.</param>
    public RenderShore(PropPoint center, Vector3 east, int width, float spacingMeters, ReadOnlySpan<float> heightMeters)
    {
        if (width is < 2 or > MaximumWidth)
            throw new ArgumentOutOfRangeException(nameof(width));
        if (spacingMeters is not (>= 0.25f and <= 64))
            throw new ArgumentOutOfRangeException(nameof(spacingMeters));
        ArgumentOutOfRangeException.ThrowIfNotEqual(heightMeters.Length, width * width, nameof(heightMeters));
        foreach (var height in heightMeters)
            if (!float.IsFinite(height))
                throw new ArgumentOutOfRangeException(nameof(heightMeters), height, "A height must be finite.");
        (Center, East, North, Width, SpacingMeters) = (center, east, FindNorth(center, east), width, spacingMeters);
        _heights = heightMeters.ToArray();
    }

    public PropPoint Center { get; }
    public Vector3 East { get; }
    public Vector3 North { get; }
    public int Width { get; }
    public float SpacingMeters { get; }

    /// <summary>The place whose height the grid holds at a column and a row, relative to the planet center.</summary>
    public static PropPoint Place(PropPoint center, Vector3 east, int width, float spacingMeters, int column, int row)
    {
        var north = FindNorth(center, east);
        double x = (column - 0.5 * (width - 1)) * spacingMeters, y = (row - 0.5 * (width - 1)) * spacingMeters;
        return new(center.X + x * east.X + y * north.X, center.Y + x * east.Y + y * north.Y, center.Z + x * east.Z + y * north.Z);
    }

    /// <summary>Height of the ground at a place beside the center, or null outside of the grid.</summary>
    internal float? Height(Vector3 fromCenter)
    {
        var x = Vector3.Dot(fromCenter, East) / SpacingMeters + 0.5f * (Width - 1);
        var y = Vector3.Dot(fromCenter, North) / SpacingMeters + 0.5f * (Width - 1);
        if (!(x >= 0 && y >= 0 && x < Width - 1 && y < Width - 1))
            return null;
        int column = (int)x, row = (int)y, index = row * Width + column;
        return float.Lerp(float.Lerp(_heights[index], _heights[index + 1], x - column),
            float.Lerp(_heights[index + Width], _heights[index + Width + 1], x - column), y - row);
    }

    private static Vector3 FindNorth(PropPoint center, Vector3 east)
    {
        var length = Math.Sqrt(center.LengthSquared);
        if (!center.IsValid || !(length > 1))
            throw new ArgumentOutOfRangeException(nameof(center));
        var up = new Vector3((float)(center.X / length), (float)(center.Y / length), (float)(center.Z / length));
        if (!(MathF.Abs(east.LengthSquared() - 1) < 1e-4f) || !(MathF.Abs(Vector3.Dot(up, east)) < 1e-3f))
            throw new ArgumentOutOfRangeException(nameof(east), east, "The axis needs a length of one and lies along the sea.");
        return Vector3.Normalize(Vector3.Cross(up, east));
    }
}
