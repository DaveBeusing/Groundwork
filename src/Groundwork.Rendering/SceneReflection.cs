using System.Numerics;
using System.Runtime.InteropServices;

namespace Groundwork.Rendering;

/// <summary>Constants of the reflection trace. Positions and directions are in the axes of the camera: right, up and along the view.</summary>
[StructLayout(LayoutKind.Sequential)]
internal record struct SceneReflectionConstants
{
    // Edge of the image at a view depth of one.
    internal float RayX;
    internal float RayY;
    // 1 / view depth = (DepthScale - depth) / DepthOffset.
    internal float DepthOffset;
    internal float DepthScale;
    internal float Near;
    internal int Width;
    internal int Height;
    internal int Levels;
}

/// <summary>A place of the image that a reflection shows.</summary>
/// <param name="X">In pixels from the left edge. The middle of the first pixel is 0.5.</param>
/// <param name="Y">In pixels from the upper edge.</param>
/// <param name="Weight">Share of the image at this place. The rest is the computed sky. Zero where the image shows nothing like it.</param>
/// <param name="Steps">Cells of the pyramid that were read.</param>
/// <param name="ViewDepth">Of the thing that the image shows there, in meters along the view. Infinite for the sky.</param>
/// <param name="Found">The ray meets what the image shows there. Otherwise it ends in the sky, went behind this place, or left the
/// image at its side.</param>
internal readonly record struct SceneReflectionHit(float X, float Y, float Weight, int Steps, float ViewDepth = 0, bool Found = false,
    float Above = 0);

/// <summary>
/// CPU reference for reflections from the image on screen. A ray walks over the image through a pyramid of nearest depths.
/// A cell that lies completely behind the ray is skipped at once, however large it is. There is no noise and no state between
/// frames. A ray that leaves the image at the top or bottom leaves the computed sky. Beside the image the scene goes on like its
/// last column, and a ray that ends behind something takes that thing. Sky there would shine through a dark shore.
/// </summary>
internal static class SceneReflection
{
    internal const int MaximumLevels = 7;
    // Only rays close along an edge need more than about 60. They would leave lines of sky beside it.
    internal const int MaximumSteps = 256;
    // A ray behind a surface by less than this touches it. The image does not tell how thick things are.
    private const float ThicknessMeters = 0.3f, ThicknessPerMeter = 0.02f;
    // Reflections fade out over this share of the image at its upper and lower edge, so nothing appears at once while the camera turns.
    internal const float EdgeShare = 0.06f;
    // So far above the first row, as a sine, the scene ends.
    private const float AboveStart = 0.1f, AboveEnd = 0.6f;
    // The first row counts from this far below the horizon, as a sine.
    private const float HorizonShare = 0.1f;
    // A ray this close to the edge of a cell, in pixels, is already in the next one. Otherwise rounding could hold it there.
    private const float Nudge = 1f / 64;

    internal static SceneReflectionConstants Prepare(float verticalFieldOfView, int width, int height, float near, float far)
    {
        var tangent = MathF.Tan(verticalFieldOfView / 2);
        var span = (double)far - near;
        return new()
        {
            RayX = tangent * width / height,
            RayY = tangent,
            DepthOffset = (float)(near * (double)far / span),
            DepthScale = (float)(far / span),
            Near = near,
            Width = width,
            Height = height,
            Levels = Math.Min(MaximumLevels, 1 + BitOperations.Log2((uint)Math.Max(width, height))),
        };
    }

    /// <summary>Extent of one level. A cell of it covers 2^level pixels on each axis, fewer at the right and lower edge.</summary>
    internal static (int Width, int Height) Extent(in SceneReflectionConstants constants, int level) =>
        (((constants.Width - 1) >> level) + 1, ((constants.Height - 1) >> level) + 1);

    /// <summary>Nearest depth of every cell, for all levels.</summary>
    /// <param name="depth">The depth buffer by rows. Water starts rays but never ends one, so it is best left out with a depth of 1:
    /// a ray close above it then needs fewer steps.</param>
    internal static float[][] BuildPyramid(in SceneReflectionConstants constants, float[] depth)
    {
        var levels = new float[constants.Levels][];
        levels[0] = depth;
        for (var level = 1; level < levels.Length; level++)
        {
            var (width, height) = Extent(constants, level);
            var (finerWidth, finerHeight) = Extent(constants, level - 1);
            var finer = levels[level - 1];
            var cells = levels[level] = new float[width * height];
            for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                var (right, lower) = (Math.Min(2 * x + 1, finerWidth - 1), Math.Min(2 * y + 1, finerHeight - 1));
                cells[y * width + x] = MathF.Min(
                    MathF.Min(finer[2 * y * finerWidth + 2 * x], finer[2 * y * finerWidth + right]),
                    MathF.Min(finer[lower * finerWidth + 2 * x], finer[lower * finerWidth + right]));
            }
        }
        return levels;
    }

    /// <summary>Follows the reflection of the view ray through the middle of one pixel.</summary>
    /// <param name="surfaceDepth">Stored depth of the reflecting surface.</param>
    /// <param name="normal">Normal that turns the ray, with the slope of waves.</param>
    /// <param name="up">Normal of the surface without waves. A ray that the waves turn below it shows nothing.</param>
    internal static SceneReflectionHit Trace(in SceneReflectionConstants constants, float[][] pyramid, int x, int y,
        float surfaceDepth, Vector3 normal, Vector3 up)
    {
        var start = new Vector2(x + .5f, y + .5f);
        var origin = new Vector3((2 * start.X / constants.Width - 1) * constants.RayX, (1 - 2 * start.Y / constants.Height) * constants.RayY, 1) *
            (constants.DepthOffset / (constants.DepthScale - surfaceDepth));
        return Trace(constants, pyramid, start, origin, Vector3.Normalize(Vector3.Reflect(origin, normal)), up, up);
    }

    /// <summary>Follows one ray.</summary>
    /// <param name="start">Where the image shows the origin, in pixels.</param>
    internal static SceneReflectionHit Trace(in SceneReflectionConstants constants, float[][] pyramid, Vector2 start, Vector3 origin,
        Vector3 direction, Vector3 up, Vector3 zenith)
    {
        var c = constants;
        if (!(Vector3.Dot(direction, up) > 0))
            return default;

        // The ray ends where it leaves the image above or below, or reaches the near plane. All are linear in its length.
        var length = float.PositiveInfinity;
        Limit(c.RayY * origin.Z - origin.Y, c.RayY * direction.Z - direction.Y);
        Limit(c.RayY * origin.Z + origin.Y, c.RayY * direction.Z + direction.Y);
        Limit(origin.Z - c.Near, direction.Z);
        var endless = float.IsPositiveInfinity(length);
        var far = endless ? direction : origin + length * direction;
        // Over the image, 1 / view depth is linear. The view depth itself is not.
        var inverse = 1 / origin.Z;
        var inverseStep = (endless ? 0 : 1 / far.Z) - inverse;
        var path = Pixel(far) - start;
        // So close to the view itself, the reflection shows what lies there without the mirror.
        if (!(MathF.Max(MathF.Abs(path.X), MathF.Abs(path.Y)) > 1))
            return new(start.X, start.Y, Edge(start.X, start.Y), 0, origin.Z);
        var ahead = Nudge * new Vector2(MathF.Sign(path.X), MathF.Sign(path.Y));

        var level = 0;
        // The cell of the surface itself is no obstacle.
        var at = Leave(0, 0);
        // Only a ray that was in front of everything can meet the side of a thing that the image shows.
        var inFront = true;
        var behind = Vector2.Zero;
        var behindDepth = 0f;
        var steps = 0;
        for (; steps < MaximumSteps && at < 1; steps++)
        {
            var place = start + at * path + ahead;
            var (column, row) = ((int)MathF.Floor(place.X), (int)MathF.Floor(place.Y));
            if (row < 0 || row >= c.Height)
                break;
            var inside = column >= 0 && column < c.Width;
            column = Math.Clamp(column, 0, c.Width - 1);
            var end = MathF.Min(Leave(at, level), 1);
            var nearest = Inverse(pyramid[level][(row >> level) * Extent(c, level).Width + (column >> level)]);
            var (enters, leaves) = (inverse + at * inverseStep, inverse + end * inverseStep);
            if (nearest == 0 || MathF.Min(enters, leaves) > nearest)
            {
                // Everything in this cell lies behind the ray. An endless ray reaches 0 itself and still never meets the sky.
                inFront = true;
                at = end;
                level = Math.Min(level + 1, c.Levels - 1);
                continue;
            }
            if (level > 0)
            {
                level--;
                continue;
            }
            var surface = 1 / nearest;
            if (inFront && 1 / MathF.Max(enters, leaves) <= surface + ThicknessMeters + ThicknessPerMeter * surface)
            {
                var meets = Math.Clamp((nearest - inverse) / inverseStep, at, end);
                // The reflecting surface lies below its own ray. Only the steps of the stored depth let it look like an obstacle.
                var middle = Ray(new(column + .5f, row + .5f)) * surface;
                var ray = Ray(start + meets * path) / (inverse + meets * inverseStep);
                if (Vector3.Dot(middle - origin, up) > Vector3.Dot(ray - origin, up) / 2)
                {
                    // Within the pixel that was met, also where the ray comes in exactly at its edge.
                    var hit = Vector2.Clamp(start + meets * path, new(column + Nudge, row + Nudge), new(column + 1 - Nudge, row + 1 - Nudge));
                    return new(hit.X, hit.Y, Edge(hit.X, hit.Y), steps + 1, surface, inside);
                }
            }
            else
            {
                // The ray is behind something. It may come out again on the other side.
                if (inFront && leaves <= nearest) (behind, behindDepth) = (new(column + .5f, row + .5f), surface);
                inFront = leaves > nearest;
            }
            at = end;
        }
        // A ray that gives up is close to an edge. The thing at this edge is the best that is known.
        if (steps == MaximumSteps && inFront)
            (inFront, behind, behindDepth) = (false, start + at * path, 1 / (inverse + at * inverseStep));
        if (!inFront)
            return new(behind.X, behind.Y, Edge(behind.X, behind.Y), steps, behindDepth);
        // Blurred, the sky beside a mountain shows a part of it.
        var last = Pixel(far);
        if (endless) return new(Math.Clamp(last.X, .5f, c.Width - .5f), last.Y, Edge(last.X, last.Y), steps, float.PositiveInfinity);
        // Above the image the scene goes on like its first row and slowly ends, as long as this row is not ground.
        if (last.Y > 1 || direction.Z <= 0) return new(0, 0, 0, steps);
        // The first part keeps all of it, because a near thing in the image can also lie so far above this row for the ray.
        var above = MathF.Max(Vector3.Dot(direction - Vector3.Normalize(Ray(last)), zenith), 0);
        var weight = Trust(last.X) * (1 - Smooth((above - AboveStart) / (AboveEnd - AboveStart)));
        return weight > 0 ? new(Math.Clamp(last.X, .5f, c.Width - .5f), .5f, weight, steps, far.Z, Above: above) : new(0, 0, 0, steps);

        float Trust(float column) => Smooth(1 + Vector3.Dot(Vector3.Normalize(Ray(new(Math.Clamp(column, 0, c.Width), 0))), zenith) / HorizonShare);

        float Inverse(float depth) => depth < 1 ? (c.DepthScale - depth) / c.DepthOffset : 0;

        Vector3 Ray(Vector2 pixel) => new((2 * pixel.X / c.Width - 1) * c.RayX, (1 - 2 * pixel.Y / c.Height) * c.RayY, 1);

        Vector2 Pixel(Vector3 position) => new((position.X / (position.Z * c.RayX) + 1) * c.Width / 2,
            (1 - position.Y / (position.Z * c.RayY)) * c.Height / 2);

        void Limit(float distance, float rate)
        {
            if (rate < 0) length = MathF.Min(length, distance / -rate);
        }

        // Where the path leaves the cell of a level, as a share of the path.
        float Leave(float from, int cellLevel)
        {
            var place = start + from * path + ahead;
            return MathF.Min(Cross(place.X, start.X, path.X), Cross(place.Y, start.Y, path.Y));

            float Cross(float position, float first, float rate)
            {
                if (rate == 0) return float.PositiveInfinity;
                var cell = ((int)MathF.Floor(position) >> cellLevel) + (rate > 0 ? 1 : 0);
                return ((cell << cellLevel) - first) / rate;
            }
        }

        float Edge(float column, float row)
        {
            var share = row / c.Height;
            return MathF.Max(Smooth(MathF.Min(share, 1 - share) / EdgeShare), share < .5f ? Trust(column) : 0);
        }

        static float Smooth(float value)
        {
            value = Math.Clamp(value, 0, 1);
            return value * value * (3 - 2 * value);
        }
    }
}
