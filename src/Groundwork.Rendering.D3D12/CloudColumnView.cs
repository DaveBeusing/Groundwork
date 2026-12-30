using System.Numerics;
using System.Runtime.InteropServices;
using Groundwork.Rendering.Optics;

namespace Groundwork.Rendering.D3D12;

/// <summary>Place of the column map on the planet, as in Shaders/CloudLayers.hlsli. Lengths are planet radii.</summary>
/// <param name="CentreFinest">Direction of the centre. Then the distance at which texels are twice as large as in the centre.</param>
/// <param name="AcrossScale">Direction to the right. Then the inverse of the natural logarithm at the border.</param>
[StructLayout(LayoutKind.Sequential)]
internal readonly record struct CloudColumnView(Vector4 CentreFinest, Vector4 AcrossScale)
{
    internal const int Texels = 1024;
    // Valleys and seas lie a little below the nominal radius, and the eye sees farther across them.
    private const double LowestGround = 0.99;
    private const double FinestCells = 2;
    // Steps of the centre, the altitude and the range. Between two steps the texels keep their place on the planet, so
    // the filter does not make far clouds crawl while the camera moves.
    private const double CentreSteps = 4;
    private const double FinestSteps = 4;
    private const double RangeSteps = 16;

    /// <summary>The caller validates the layers for this radius first.</summary>
    internal static CloudColumnView Create(in CloudLayers layers, float planetRadiusMeters, Vector3 eyeMeters, float lightDistanceMeters)
    {
        var smallestCell = float.MaxValue;
        for (var index = 0; index < CloudLayers.MaximumLayers; index++)
            if (layers[index].IsPresent) smallestCell = MathF.Min(smallestCell, layers[index].CellSizeMeters);
        double radius = planetRadiusMeters;
        var eye = Math.Sqrt((double)eyeMeters.X * eyeMeters.X + (double)eyeMeters.Y * eyeMeters.Y + (double)eyeMeters.Z * eyeMeters.Z) / radius;
        var top = 1 + layers.TopAltitudeMeters / radius;

        // Seen from far above, all clouds are far. Coarser texels in the centre leave more of them for the rest.
        var finest = Math.Min(FinestCells * smallestCell / radius, 1);
        var rise = Math.Log2(Math.Max(1, 0.5 * (eye - top) / finest));
        finest *= Math.Pow(2, Math.Ceiling(rise * FinestSteps) / FinestSteps);

        // The last visible cloud stands behind the horizon. Its light samples reach on towards a low sun, but not out of the layers.
        var behind = Math.Acos(LowestGround / top);
        var angle = Math.Min(Math.PI, Math.Acos(Math.Min(1, LowestGround / eye)) + behind + Math.Min(lightDistanceMeters / radius, 2 * behind));
        var range = Math.Ceiling(Math.Log(1 + 2 * Math.Sin(angle / 2) / finest) * RangeSteps) / RangeSteps;

        var step = (float)Math.Min(finest / CentreSteps, 0.25);
        var up = eyeMeters / (float)(eye * radius);
        var centre = Vector3.Normalize(new Vector3(MathF.Round(up.X / step), MathF.Round(up.Y / step), MathF.Round(up.Z / step)) * step);
        var across = Vector3.Normalize(Vector3.Cross(centre, MathF.Abs(centre.Y) < 0.7f ? Vector3.UnitY : Vector3.UnitX));
        return new(new(centre, (float)finest), new(across, (float)(1 / range)));
    }

    /// <summary>Texture coordinates of a direction from the planet centre. The shader repeats this.</summary>
    internal Vector2 Place(Vector3 direction)
    {
        var centre = new Vector3(CentreFinest.X, CentreFinest.Y, CentreFinest.Z);
        var across = new Vector3(AcrossScale.X, AcrossScale.Y, AcrossScale.Z);
        var level = new Vector2(Vector3.Dot(direction, across), Vector3.Dot(direction, Vector3.Cross(centre, across)));
        var border = MathF.Log(1 + Vector3.Distance(direction, centre) / CentreFinest.W) * AcrossScale.W;
        return new Vector2(0.5f) + level * (0.5f * border / MathF.Max(level.Length(), 1e-6f));
    }

    /// <summary>Inverse of <see cref="Place"/>.</summary>
    internal Vector3 Direction(Vector2 place)
    {
        var centre = new Vector3(CentreFinest.X, CentreFinest.Y, CentreFinest.Z);
        var across = new Vector3(AcrossScale.X, AcrossScale.Y, AcrossScale.Z);
        var offset = 2 * place - Vector2.One;
        var border = offset.Length();
        var chord = MathF.Min(CentreFinest.W * (MathF.Exp(border / AcrossScale.W) - 1), 2);
        var level = offset * (chord * MathF.Sqrt(1 - 0.25f * chord * chord) / MathF.Max(border, 1e-6f));
        return centre * (1 - 0.5f * chord * chord) + across * level.X + Vector3.Cross(centre, across) * level.Y;
    }
}
