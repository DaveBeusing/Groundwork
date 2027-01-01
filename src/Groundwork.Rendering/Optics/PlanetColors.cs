using System.Numerics;

namespace Groundwork.Rendering.Optics;

/// <summary>Coarse map of the share of light that each part of a planet sends back, with its seas, ice and clouds. Immutable.</summary>
/// <remarks>Rows go from the pole at positive Y to the other one, and columns around it from positive X toward positive Z.
/// A finer map is averaged to <see cref="KeptColumns"/> columns and <see cref="KeptRows"/> rows, because the light on an
/// object mixes everything that it sees.</remarks>
public sealed class PlanetColors
{
    public const int MaximumColumns = 256, MaximumRows = 128;
    internal const int KeptColumns = 16, KeptRows = 8;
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
        (_columns, _rows) = (Math.Min(columns, KeptColumns), Math.Min(rows, KeptRows));
        _colors = (_columns, _rows) == (columns, rows) ? colors.ToArray() : Average(columns, rows, colors);
    }

    /// <summary>One color for the whole planet.</summary>
    public PlanetColors(Vector3 color) : this(1, 1, [color])
    {
    }

    private Vector3[] Average(int columns, int rows, ReadOnlySpan<Vector3> colors)
    {
        var result = new Vector3[_columns * _rows];
        for (var row = 0; row < _rows; row++)
        for (var column = 0; column < _columns; column++)
        {
            double area = 0, red = 0, green = 0, blue = 0;
            // Limits of the part as places in the fine map.
            double top = (double)row * rows / _rows, bottom = (double)(row + 1) * rows / _rows;
            double left = (double)column * columns / _columns, right = (double)(column + 1) * columns / _columns;
            for (var y = (int)top; y < bottom; y++)
            {
                // Rows near a pole cover less of the globe.
                var high = Math.Cos(Math.PI * Math.Max(top, y) / rows) - Math.Cos(Math.PI * Math.Min(bottom, y + 1) / rows);
                for (var x = (int)left; x < right; x++)
                {
                    var size = high * (Math.Min(right, x + 1) - Math.Max(left, x));
                    var color = colors[y * columns + x];
                    (area, red, green, blue) = (area + size, red + size * color.X, green + size * color.Y, blue + size * color.Z);
                }
            }
            result[row * _columns + column] = new((float)(red / area), (float)(green / area), (float)(blue / area));
        }
        return result;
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
