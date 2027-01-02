using System.Numerics;

namespace Groundwork.Rendering;

/// <summary>
/// CPU reference for SceneReflection.hlsl: the finished opaque scene, prepared for its reflection in water. The color has half
/// of the width and height and smaller levels for rough water. Its alpha says how much of a texel holds any scene at all, so the
/// sky, which is drawn later, never darkens the edge of a mountain.
/// </summary>
internal sealed class SceneReflectionImage
{
    // Both textures have levels of even size. They reach over the edge of the image, where the color repeats its last pixel.
    internal const int ColorLevels = SceneReflection.MaximumLevels - 1, Tile = 1 << ColorLevels;
    // Rougher water shows a blur without a shape, which the computed sky replaces.
    internal const float FadeStart = 0.03f, FadeEnd = 0.06f;
    // Places along the blur with the same share of a normal distribution, in spreads.
    private static readonly float[] s_places = [-1.15f, -0.32f, 0.32f, 1.15f];

    private readonly SceneReflectionConstants _constants;
    private readonly float[][] _pyramid;
    private readonly Vector4[][] _colors = new Vector4[ColorLevels][];

    /// <param name="depth">Depth of the scene without water, by rows.</param>
    /// <param name="color">Linear color of the scene without water.</param>
    internal SceneReflectionImage(in SceneReflectionConstants constants, float[] depth, Vector3[] color)
    {
        _constants = constants;
        _pyramid = SceneReflection.BuildPyramid(constants, depth);
        for (var level = 0; level < ColorLevels; level++)
        {
            var (width, height) = Extent(constants.Width, constants.Height, level);
            var texels = _colors[level] = new Vector4[width * height];
            for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                var sum = Vector4.Zero;
                for (var part = 0; part < 4; part++)
                {
                    int column = 2 * x + (part & 1), row = 2 * y + (part >> 1);
                    if (level > 0)
                    {
                        sum += _colors[level - 1][row * 2 * width + column];
                        continue;
                    }
                    var index = Math.Min(row, constants.Height - 1) * constants.Width + Math.Min(column, constants.Width - 1);
                    if (depth[index] < 1)
                        sum += new Vector4(color[index], 1);
                }
                texels[y * width + x] = sum / 4;
            }
        }
    }

    internal static (int Width, int Height) Extent(int width, int height, int level) =>
        ((width + Tile - 1) / Tile * (Tile >> (level + 1)), (height + Tile - 1) / Tile * (Tile >> (level + 1)));

    /// <summary>What a pixel of water reflects.</summary>
    /// <param name="reflected">Reflection of the view at the surface with the waves that the pixel shows.</param>
    /// <param name="variance">Mean square slope of all other waves. They blur the reflection.</param>
    /// <returns>The reflected scene, with its share in w already applied. The rest is the computed sky.</returns>
    internal Vector4 Read(in WaterConstants water, float screenX, float screenY, Vector3 direction, float distance, float viewDepth,
        Vector3 normal, Vector3 reflected, float variance)
    {
        if (variance >= FadeEnd)
            return Vector4.Zero;
        var c = _constants;
        Vector3 right = water.Right / c.RayX, top = water.Top / c.RayY, forward = water.Forward;
        // A wave can turn the ray down to the next wave, which throws it up again.
        var rise = Vector3.Dot(reflected, normal);
        reflected += (MathF.Max(MathF.Abs(rise), 1e-4f) - rise) * normal;
        var start = new Vector2((screenX + 1) * c.Width / 2, (1 - screenY) * c.Height / 2);
        var origin = ToCamera(direction * distance);
        var ray = Vector3.Normalize(ToCamera(reflected));
        var up = ToCamera(normal);
        var hit = SceneReflection.Trace(c, _pyramid, start, origin, ray, up);
        if (hit.Weight == 0)
            return Vector4.Zero;

        // Waves that are too small to see spread the reflection, at a low angle much more up and down than to the sides.
        // The smallest spread of the glint is that of a calm sea, which is a clear mirror.
        var place = new Vector3((2 * hit.X / c.Width - 1) * c.RayX, (1 - 2 * hit.Y / c.Height) * c.RayY, 1);
        var way = place - origin / hit.ViewDepth;
        var pixels = c.Height / (2 * c.RayY);
        var high = MathF.Sqrt(2 * MathF.Max(variance - WaterSurface.SmoothVariance, 0)) * way.Length() * pixels;
        var wide = high * MathF.Max(-Vector3.Dot(direction, normal), 0);
        var level = Math.Clamp(MathF.Log2(MathF.Max(MathF.Max(2 * wide, 0.83f * high), 1)) - 1, 0, ColorLevels - 1);
        var upward = new Vector2(up.X, -up.Y);
        upward /= MathF.Max(upward.Length(), 1e-4f);
        // Below the foot of the thing lies water again.
        var foot = Vector3.Dot(way, up) * pixels;
        var sum = Vector4.Zero;
        foreach (var tap in s_places)
            sum += Sample(new Vector2(hit.X, hit.Y) + upward * MathF.Max(tap * high, -foot), level);
        return sum * (hit.Weight * (1 - Smooth((variance - FadeStart) / (FadeEnd - FadeStart))) / s_places.Length);

        Vector3 ToCamera(Vector3 value) => new(Vector3.Dot(value, right), Vector3.Dot(value, top), Vector3.Dot(value, forward));

        static float Smooth(float value)
        {
            value = Math.Clamp(value, 0, 1);
            return value * value * (3 - 2 * value);
        }
    }

    // Linear filter in and between the levels, as the sampler of the shader does.
    private Vector4 Sample(Vector2 pixel, float level)
    {
        var finer = Math.Min((int)level, ColorLevels - 1);
        var first = Texel(finer);
        return level == finer ? first : Vector4.Lerp(first, Texel(finer + 1), level - finer);

        Vector4 Texel(int index)
        {
            var (width, height) = Extent(_constants.Width, _constants.Height, index);
            var place = pixel / (2 << index) - new Vector2(0.5f);
            var (column, row) = (MathF.Floor(place.X), MathF.Floor(place.Y));
            var texels = _colors[index];
            return Vector4.Lerp(Vector4.Lerp(At(0, 0), At(1, 0), place.X - column), Vector4.Lerp(At(0, 1), At(1, 1), place.X - column), place.Y - row);

            Vector4 At(int x, int y) => texels[Math.Clamp((int)row + y, 0, height - 1) * width + Math.Clamp((int)column + x, 0, width - 1)];
        }
    }
}
