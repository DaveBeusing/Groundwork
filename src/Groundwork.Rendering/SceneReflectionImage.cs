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
        reflected = Raise(reflected, normal);
        var start = new Vector2((screenX + 1) * c.Width / 2, (1 - screenY) * c.Height / 2);
        var origin = ToCamera(direction * distance);
        var ray = Vector3.Normalize(ToCamera(reflected));
        var up = ToCamera(normal);
        return Read(start, origin, ray, up, up, MathF.Max(variance - WaterSurface.SmoothVariance, 0)) *
            (1 - Smooth((variance - FadeStart) / (FadeEnd - FadeStart)));

        Vector3 ToCamera(Vector3 value) => new(Vector3.Dot(value, right), Vector3.Dot(value, top), Vector3.Dot(value, forward));
    }

    /// <summary>Normal of the surface in one pixel, from the depth alone. On a plane 1 / view depth is linear over the image, so its
    /// slope gives the normal exactly. On each axis the side that bends less belongs to the same surface.</summary>
    internal Vector3 Normal(int x, int y)
    {
        var c = _constants;
        var middle = Inverse(x, y);
        var across = Slope(Inverse(x - 1, y), Inverse(x + 1, y)) * c.Width / (2 * c.RayX);
        var upward = -Slope(Inverse(x, y - 1), Inverse(x, y + 1)) * c.Height / (2 * c.RayY);
        var (rayX, rayY) = ((2 * (x + .5f) / c.Width - 1) * c.RayX, (1 - 2 * (y + .5f) / c.Height) * c.RayY);
        return Vector3.Normalize(new Vector3(-across, -upward, across * rayX + upward * rayY - middle));

        float Slope(float before, float after) => MathF.Abs(middle - before) < MathF.Abs(after - middle) ? middle - before : after - middle;

        float Inverse(int column, int row)
        {
            var depth = _pyramid[0][Math.Clamp(row, 0, c.Height - 1) * c.Width + Math.Clamp(column, 0, c.Width - 1)];
            return depth < 1 ? (c.DepthScale - depth) / c.DepthOffset : 0;
        }
    }

    /// <summary>What wet ground reflects.</summary>
    /// <param name="up">Vertical axis in the axes of the camera. Puddles are level.</param>
    /// <param name="puddle">Share of a puddle from 0 to 1.</param>
    /// <returns>The reflected scene, with its share in w already applied. The rest is the color of the sky.</returns>
    internal Vector4 ReadGround(int x, int y, Vector3 up, float puddle)
    {
        var c = _constants;
        var start = new Vector2(x + .5f, y + .5f);
        var viewDepth = c.DepthOffset / (c.DepthScale - _pyramid[0][y * c.Width + x]);
        var origin = new Vector3((2 * start.X / c.Width - 1) * c.RayX, (1 - 2 * start.Y / c.Height) * c.RayY, 1) * viewDepth;
        var normal = Vector3.Normalize(Vector3.Lerp(Normal(x, y), up, puddle));
        var rough = float.Lerp(WetGround.SoilRoughness, WetGround.PuddleRoughness, puddle);
        // On a slope a level puddle can turn its back to the eye.
        var direction = Vector3.Normalize(Raise(Vector3.Reflect(Vector3.Normalize(origin), normal), normal));
        return Read(start, origin, direction, normal, up, rough * rough * rough * rough);
    }

    /// <summary>What a mirror shows at the end of one ray. All directions are in the axes of the camera.</summary>
    /// <param name="variance">Mean square slope that blurs the reflection.</param>
    private Vector4 Read(Vector2 start, Vector3 origin, Vector3 direction, Vector3 up, Vector3 zenith, float variance)
    {
        var c = _constants;
        var hit = SceneReflection.Trace(c, _pyramid, start, origin, direction, up, zenith);
        if (hit.Weight == 0)
            return Vector4.Zero;

        // Slopes that are too small to see spread the reflection, at a low angle much more up and down than to the sides.
        var place = new Vector3((2 * hit.X / c.Width - 1) * c.RayX, (1 - 2 * hit.Y / c.Height) * c.RayY, 1);
        var way = place - origin / hit.ViewDepth;
        var pixels = c.Height / (2 * c.RayY);
        var high = MathF.Max(MathF.Sqrt(2 * variance) * way.Length(), hit.Above / 2) * pixels;
        var wide = MathF.Max(high * MathF.Max(-Vector3.Dot(Vector3.Normalize(origin), up), 0), hit.Above * pixels);
        var level = Math.Clamp(MathF.Log2(MathF.Max(MathF.Max(2 * wide, 0.83f * high), 1)) - 1, 0, ColorLevels - 1);
        var upward = new Vector2(up.X, -up.Y);
        upward /= MathF.Max(upward.Length(), 1e-4f);
        // Below the foot of the thing lies the mirror again.
        var foot = Vector3.Dot(way, up) * pixels;
        var sum = Vector4.Zero;
        foreach (var tap in s_places)
            sum += Sample(new Vector2(hit.X, hit.Y) + upward * MathF.Max(tap * high, -foot), level);
        return sum * (hit.Weight / s_places.Length);
    }

    private static Vector3 Raise(Vector3 direction, Vector3 normal)
    {
        var rise = Vector3.Dot(direction, normal);
        return direction + (MathF.Max(MathF.Abs(rise), 1e-4f) - rise) * normal;
    }

    private static float Smooth(float value)
    {
        value = Math.Clamp(value, 0, 1);
        return value * value * (3 - 2 * value);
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
