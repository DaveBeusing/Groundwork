using System.Numerics;
using System.Runtime.InteropServices;

namespace Groundwork.Rendering;

/// <summary>Root constants of AmbientOcclusion.hlsl.</summary>
[StructLayout(LayoutKind.Sequential)]
internal record struct AmbientOcclusionConstants
{
    // Edge of the image at a view depth of one.
    internal float RayX;
    internal float RayY;
    // View depth = DepthOffset / (DepthScale - depth).
    internal float DepthOffset;
    internal float DepthScale;
    // In the axes of the camera: right, up and along the view.
    internal Vector3 Sun;
    internal float Strength;
    internal float AmbientLight;
    internal float DirectLight;
    internal float Radius;
    // Pixels of the radius at a view depth of one, and the most that are searched.
    internal float RadiusPixels;
    internal float MaximumPixels;
    internal float FogStart;
    internal float FogScale;
    internal float FogOpacity;
    internal int Width;
    internal int Height;
    internal float InverseWidth;
    internal float InverseHeight;
    // Distance at which a light at the eye has lost half, or zero for the sun.
    internal float EyeRange;
}

/// <summary>
/// CPU reference for AmbientOcclusion.hlsl. The first pass takes eight depth samples on a spiral around every second pixel of
/// every second row and adds up how far they rise above its surface. The spiral turns from value to value in a pattern of 4 x 4, and the second pass
/// takes the mean of exactly one such pattern. So there is no noise left and no state between frames.
/// </summary>
internal static class AmbientOcclusion
{
    internal const int Samples = 8;
    // The effect ends here. Farther away the radius is small in the image and the stored depth is coarse.
    internal const float FadeStart = 40, FadeEnd = 80;
    private const float Turns = 5;
    private const float Gain = 3.5f;
    // Direct sunlight is not occluded. Without its shadow in the image, half of the effect stays on surfaces that face the sun.
    private const float SunlitShare = 0.5f;
    private const float Bias = 0.01f, BiasPerMeter = 0.002f;
    private const float EdgeMeters = 0.05f, EdgePerMeter = 0.02f;
    private const float FarthestDepth = 1e4f, OtherDepth = .01f;
    private static readonly int[] Pattern = [0, 8, 2, 10, 12, 4, 14, 6, 3, 11, 1, 9, 15, 7, 13, 5];

    /// <param name="fog">Fog that the scene color already holds.</param>
    internal static AmbientOcclusionConstants Prepare(in RenderAmbientOcclusion occlusion, in Matrix4x4 view, float verticalFieldOfView,
        int width, int height, float near, float far, RenderSunlight? sunlight, RenderFog? fog)
    {
        var tangent = MathF.Tan(verticalFieldOfView / 2);
        var span = (double)far - near;
        var sun = sunlight is { } light ? Vector3.TransformNormal(light.Direction, view) : default;
        return new()
        {
            RayX = tangent * width / height,
            RayY = tangent,
            DepthOffset = (float)(near * (double)far / span),
            DepthScale = (float)(far / span),
            Sun = new(sun.X, sun.Y, -sun.Z),
            Strength = occlusion.Strength,
            AmbientLight = sunlight is { } sky ? Luminance(sky.Ambient) : 1,
            DirectLight = sunlight is { } direct ? Luminance(direct.Direct) : 0,
            Radius = occlusion.RadiusMeters,
            RadiusPixels = occlusion.RadiusMeters * height / (2 * tangent),
            MaximumPixels = 0.2f * height,
            FogStart = fog?.StartDepthMeters ?? 0,
            FogScale = fog is { } range ? 1 / (range.EndDepthMeters - range.StartDepthMeters) : 0,
            FogOpacity = fog?.MaxOpacity ?? 0,
            Width = width,
            Height = height,
            InverseWidth = 1f / width,
            InverseHeight = 1f / height,
            EyeRange = sunlight?.EyeRangeMeters ?? 0,
        };
    }

    /// <summary>Extent of the first pass.</summary>
    internal static (int Width, int Height) Reduced(int width, int height) => ((width + 1) / 2, (height + 1) / 2);

    /// <summary>First pass: the part of the scene color that stays at one place, before the filter. The place covers four pixels
    /// and uses the upper left one.</summary>
    internal static float Visibility(in AmbientOcclusionConstants constants, Func<int, int, float> depth, int placeX, int placeY)
    {
        var c = constants;
        var (x, y) = (2 * placeX, 2 * placeY);
        var middle = Position(x, y);
        if (!(middle.Z < FadeEnd))
            return 1;
        // The nearer neighbour on each axis lies on the same surface.
        var across = Nearer(Position(x + 1, y) - middle, middle - Position(x - 1, y));
        var down = Nearer(Position(x, y + 1) - middle, middle - Position(x, y - 1));
        var normal = Vector3.Cross(across, down);
        normal *= (Vector3.Dot(normal, middle) > 0 ? -1 : 1) / MathF.Max(normal.Length(), 1e-20f);

        var (sin, cos) = MathF.SinCos(Pattern[(placeY & 3) * 4 + (placeX & 3)] * (MathF.Tau / 16));
        var pixels = MathF.Min(c.RadiusPixels / middle.Z, c.MaximumPixels);
        var bias = Bias + BiasPerMeter * middle.Z;
        float sum = 0;
        for (var index = 0; index < Samples; index++)
        {
            var share = (index + .5f) / Samples;
            var (spiralSin, spiralCos) = MathF.SinCos(index * (Turns * MathF.Tau / Samples));
            var reach = share * MathF.Sqrt(share) * pixels;
            var offset = new Vector2(spiralCos * cos - spiralSin * sin, spiralCos * sin + spiralSin * cos) * reach;
            var toward = Position((int)MathF.Floor(x + .5f + offset.X), (int)MathF.Floor(y + .5f + offset.Y)) - middle;
            var squared = toward.LengthSquared();
            sum += MathF.Max(1 - squared / (c.Radius * c.Radius), 0) * MathF.Max(Vector3.Dot(toward, normal) - bias, 0) /
                MathF.Sqrt(squared + 1e-4f);
        }
        var direct = c.DirectLight * Math.Clamp(Vector3.Dot(normal, c.Sun), 0, 1);
        if (c.EyeRange > 0)
            direct *= c.EyeRange * c.EyeRange / (c.EyeRange * c.EyeRange + middle.LengthSquared());
        var ambient = c.AmbientLight / MathF.Max(c.AmbientLight + direct, 1e-6f);
        var fog = c.FogOpacity * Math.Clamp((middle.Z - c.FogStart) * c.FogScale, 0, 1);
        return 1 - Math.Clamp(sum * (Gain / Samples), 0, 1) * c.Strength * (SunlitShare + (1 - SunlitShare) * ambient) *
            (1 - Smooth(Math.Clamp((middle.Z - FadeStart) / (FadeEnd - FadeStart), 0, 1))) * (1 - fog);

        // A cleared depth lies far behind every surface.
        float ViewDepth(int px, int py)
        {
            var value = depth(Math.Clamp(px, 0, c.Width - 1), Math.Clamp(py, 0, c.Height - 1));
            return value < 1 ? c.DepthOffset / (c.DepthScale - value) : 1e6f;
        }

        Vector3 Position(int px, int py)
        {
            px = Math.Clamp(px, 0, c.Width - 1);
            py = Math.Clamp(py, 0, c.Height - 1);
            return new Vector3((2 * (px + .5f) * c.InverseWidth - 1) * c.RayX, (1 - 2 * (py + .5f) * c.InverseHeight) * c.RayY, 1) *
                ViewDepth(px, py);
        }

        // Outside of the image lies the edge pixel again. Its difference is zero in every axis and says nothing.
        static Vector3 Nearer(Vector3 first, Vector3 second) => second == Vector3.Zero ||
            (first != Vector3.Zero && MathF.Abs(first.Z) < MathF.Abs(second.Z)) ? first : second;
    }

    /// <summary>Second pass: the mean over 4 x 4 places at about the same depth.</summary>
    internal static float Filter(in AmbientOcclusionConstants constants, Func<int, int, float> depth, Func<int, int, float> visibility,
        int x, int y)
    {
        var c = constants;
        var middle = ViewDepth(x, y);
        if (!(middle < FadeEnd))
            return 1;
        float weights = 0, sum = 0;
        var (width, height) = Reduced(c.Width, c.Height);
        // At the edge of the image, the pattern moves inwards and stays complete.
        var firstX = Math.Min(Math.Max(x / 2 + (x & 1) - 2, 0), width - 4);
        var firstY = Math.Min(Math.Max(y / 2 + (y & 1) - 2, 0), height - 4);
        for (var row = firstY; row < firstY + 4; row++)
        for (var column = firstX; column < firstX + 4; column++)
        {
            var (px, py) = (Math.Clamp(column, 0, width - 1), Math.Clamp(row, 0, height - 1));
            var other = (float)(Half)MathF.Min(ViewDepth(2 * px, 2 * py), FarthestDepth);
            var weight = MathF.Max(1 - MathF.Abs(other - middle) / (EdgeMeters + EdgePerMeter * middle), OtherDepth);
            weights += weight;
            sum += weight * visibility(px, py);
        }
        return sum / weights;

        float ViewDepth(int px, int py)
        {
            var value = depth(px, py);
            return value < 1 ? c.DepthOffset / (c.DepthScale - value) : 1e6f;
        }
    }

    private static float Smooth(float value) => value * value * (3 - 2 * value);

    private static float Luminance(Vector3 color) => Vector3.Dot(color, new(.2126f, .7152f, .0722f));
}
