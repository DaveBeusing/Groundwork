using System.Numerics;

namespace Groundwork.Rendering.Optics;

/// <summary>Coarse map of the share of light that each part of a planet sends back, with its seas, ice and clouds. Immutable.</summary>
/// <remarks>Rows go from the pole at positive Y to the other one, and columns around it from positive X toward positive Z.
/// A few dozen columns are enough, because the light on an object mixes everything that it sees.</remarks>
public sealed class PlanetColors
{
    public const int MaximumColumns = 256, MaximumRows = 128;
    private readonly Vector3[] _colors;
    private readonly int _columns, _rows;

    /// <param name="colors">Linear colors from 0 to 1, row by row. Each one stands for the middle of its part.</param>
    public PlanetColors(int columns, int rows, ReadOnlySpan<Vector3> colors)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(columns);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(rows);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(columns, MaximumColumns);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(rows, MaximumRows);
        if (colors.Length != columns * rows)
            throw new ArgumentException("The map needs one color for each column in each row.", nameof(colors));
        foreach (var color in colors)
            if (!(color.X is >= 0 and <= 1 && color.Y is >= 0 and <= 1 && color.Z is >= 0 and <= 1))
                throw new ArgumentException("A planet sends back between none and all of its light.", nameof(colors));
        (_columns, _rows, _colors) = (columns, rows, colors.ToArray());
    }

    /// <summary>One color for the whole planet.</summary>
    public PlanetColors(Vector3 color) : this(1, 1, [color])
    {
    }

    /// <summary>Smooth color at a unit direction from the center.</summary>
    public Vector3 Read(Vector3 direction)
    {
        if (_colors.Length == 1)
            return _colors[0];
        var column = (MathF.Atan2(direction.Z, direction.X) / MathF.Tau + 1) * _columns - 0.5f;
        var row = Math.Clamp(MathF.Acos(Math.Clamp(direction.Y, -1, 1)) / MathF.PI * _rows - 0.5f, 0, _rows - 1);
        int left = (int)column, up = (int)row;
        var aside = column - left;
        var down = row - up;
        return Vector3.Lerp(Row(up), Row(Math.Min(up + 1, _rows - 1)), down);

        Vector3 Row(int at) => Vector3.Lerp(_colors[at * _columns + left % _columns], _colors[at * _columns + (left + 1) % _columns], aside);
    }
}
