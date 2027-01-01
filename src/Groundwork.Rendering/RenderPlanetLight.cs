using System.Numerics;
using System.Runtime.InteropServices;

namespace Groundwork.Rendering;

/// <summary>Light that a planet sends to everything around one place, as a smooth function of the direction that a surface faces.
/// Its value multiplies the color of a surface, like <see cref="RenderSunlight.Ambient"/>. <see cref="Optics.PlanetLighting"/>
/// makes it from the lit globe.</summary>
/// <remarks>Seven rows of the constant buffer in PlanetLight.hlsli. For each channel a constant, a linear and a quadratic part.</remarks>
[StructLayout(LayoutKind.Sequential)]
public readonly record struct RenderPlanetLight
{
    private readonly Vector4 _linearRed, _linearGreen, _linearBlue; // x, y, z, 1
    private readonly Vector4 _productsRed, _productsGreen, _productsBlue; // xy, yz, zx, xx
    private readonly Vector4 _squares; // yy for each channel, and 1 if there is any light
    private const float Maximum = 64;

    /// <summary>Sums of light over directions, each times its solid angle: alone, times x, y and z, and times their products.</summary>
    /// <param name="edge">Cosine between straight down and the edge of the globe.</param>
    internal RenderPlanetLight(Vector3 sum, Vector3 x, Vector3 y, Vector3 z, Vector3 xy, Vector3 yz, Vector3 zx,
        Vector3 xx, Vector3 yy, Vector3 zz, float edge)
    {
        // The cosine of a surface toward a direction, cut off behind it, is close to 3/32 + c/2 + 15/32 c². From far away the globe
        // is almost a point, and then the cosine alone is exact, because the sum is cut off at zero.
        var narrow = MathF.Max(1 - MathF.Sqrt(MathF.Max(1 - edge, 0)) / 0.55f, 0);
        narrow *= narrow;
        float constant = 3 / 32f / MathF.PI * (1 - narrow), linear = 0.5f / MathF.PI * (1 + narrow), square = 15 / 32f / MathF.PI * (1 - narrow);
        var rest = constant * sum + square * zz;
        (x, y, z) = (linear * x, linear * y, linear * z);
        (xy, yz, zx) = (2 * square * xy, 2 * square * yz, 2 * square * zx);
        // The squares of a direction add up to 1, so the third one is not needed.
        (xx, yy) = (square * (xx - zz), square * (yy - zz));
        _linearRed = new(x.X, y.X, z.X, rest.X);
        _linearGreen = new(x.Y, y.Y, z.Y, rest.Y);
        _linearBlue = new(x.Z, y.Z, z.Z, rest.Z);
        _productsRed = new(xy.X, yz.X, zx.X, xx.X);
        _productsGreen = new(xy.Y, yz.Y, zx.Y, xx.Y);
        _productsBlue = new(xy.Z, yz.Z, zx.Z, xx.Z);
        _squares = new(yy, sum == Vector3.Zero ? 0 : 1);
    }

    internal bool IsDark => _squares.W == 0;

    internal bool IsValid => Limited(_linearRed) && Limited(_linearGreen) && Limited(_linearBlue) &&
        Limited(_productsRed) && Limited(_productsGreen) && Limited(_productsBlue) && Limited(_squares);

    /// <summary>Light on a surface that faces this unit direction.</summary>
    public Vector3 On(Vector3 normal)
    {
        var one = new Vector4(normal, 1);
        var products = new Vector4(normal.X * normal.Y, normal.Y * normal.Z, normal.Z * normal.X, normal.X * normal.X);
        var light = new Vector3(Vector4.Dot(_linearRed, one) + Vector4.Dot(_productsRed, products),
            Vector4.Dot(_linearGreen, one) + Vector4.Dot(_productsGreen, products),
            Vector4.Dot(_linearBlue, one) + Vector4.Dot(_productsBlue, products)) +
            new Vector3(_squares.X, _squares.Y, _squares.Z) * (normal.Y * normal.Y);
        return Vector3.Max(light, Vector3.Zero);
    }

    private static bool Limited(Vector4 value)
    {
        value = Vector4.Abs(value);
        return value.X <= Maximum && value.Y <= Maximum && value.Z <= Maximum && value.W <= Maximum;
    }
}
