using System.Numerics;

namespace Groundwork.Rendering;

/// <summary>Where the color of a pixel comes from while the last complete image is shown for a later camera.</summary>
internal enum HeldImageSource : byte
{
    /// <summary>The held image shows the surface of this pixel.</summary>
    Surface,
    /// <summary>The pixel looks past everything in the held image. The sky is drawn fresh.</summary>
    Sky,
    /// <summary>A nearer surface covered this place in the held image. The color is taken from the surface beside it.</summary>
    Uncovered,
    /// <summary>The held image ends before this place. The color is taken from its edge.</summary>
    Outside,
}

/// <param name="Pixel">Place in the held image with the color of this pixel, in pixels.</param>
internal readonly record struct HeldImageSample(HeldImageSource Source, Vector2 Pixel);

/// <summary>A camera in the same local frame as the one it is compared with. The view looks along negative Z.</summary>
internal readonly record struct HeldImageCamera(Matrix4x4 View, float VerticalFieldOfView, int Width, int Height)
{
    internal Vector2 Slope => new Vector2((float)Width / Height, 1) * MathF.Tan(VerticalFieldOfView / 2);
}

/// <summary>CPU reference that shows the last complete image for a later camera. It moves each pixel by the depth of the held image.</summary>
/// <remarks>
/// Each pixel of the new image follows its ray through the depth of the held one. On screen that ray is a straight line, and equal
/// steps in inverse distance are close to equal steps in pixels. The ray ends where it passes behind a surface. If it is then far behind
/// that surface, the held image did not see the place.
/// </remarks>
internal readonly struct HeldImageMotion
{
    private const int Refinements = 14;
    /// <summary>How far behind a surface, as a share of its distance, a ray still counts as touching it.</summary>
    private const float Thickness = .02f;

    private readonly HeldImageCamera _held, _now;
    private readonly Matrix4x4 _turn;
    private readonly Vector3 _eye;
    private readonly float _nearest;

    /// <param name="nearest">Distance before which no ray looks for a surface, in metres.</param>
    internal HeldImageMotion(in HeldImageCamera held, in HeldImageCamera now, float nearest)
    {
        if (held.Width < 1 || held.Height < 1 || now.Width < 1 || now.Height < 1 || !(nearest > 0) || !float.IsFinite(nearest) ||
            !Matrix4x4.Invert(now.View, out var world))
            throw new ArgumentException("A held image needs two cameras with an extent and a nearest distance.");
        (_held, _now, _nearest) = (held, now, nearest);
        _turn = world * held.View;
        _eye = _turn.Translation;
    }

    /// <param name="distance">Distance of each pixel of the held image along its view direction. Infinity is the sky.</param>
    /// <param name="steps">Places on the ray at which the depth is read before the crossing is refined.</param>
    internal HeldImageSample Sample(Func<int, int, float> distance, int x, int y, int steps)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(steps, 1);
        var slope = _now.Slope;
        var ray = Vector3.TransformNormal(new(((x + .5f) / _now.Width * 2 - 1) * slope.X, (1 - (y + .5f) / _now.Height * 2) * slope.Y, -1), _turn);
        var first = 1 / _nearest;
        var (previous, behind, entered, unseen) = (first, false, false, false);
        var (beside, smallest) = (default(Vector2), float.PositiveInfinity);
        for (var step = 0; step <= steps; step++)
        {
            var inverse = first * (steps - step) / steps;
            if (!TryProject(ray, inverse, out var pixel, out var reached))
            {
                (previous, behind, entered) = (inverse, false, false);
                continue;
            }
            var surface = Read(distance, pixel);
            if (reached > surface)
            {
                (previous, behind, entered, unseen) = (inverse, false, true, false);
                continue;
            }
            // The ray came from outside the image and is already behind what is seen at its edge.
            if (!entered && step > 0)
                (behind, entered, unseen) = (true, true, true);
            if (!behind)
            {
                behind = true;
                var (before, after) = (previous, inverse);
                for (var turn = 0; turn < Refinements; turn++)
                {
                    var middle = (before + after) / 2;
                    if (TryProject(ray, middle, out var place, out var depth) && depth <= Read(distance, place))
                        after = middle;
                    else
                        before = middle;
                }
                TryProject(ray, after, out pixel, out reached);
                surface = Read(distance, pixel);
                if (surface == 0)
                    return new(HeldImageSource.Sky, pixel);
                if (surface - reached <= Thickness * surface + Slant(distance, ray, before, pixel))
                    return new(HeldImageSource.Surface, pixel);
            }
            var missing = unseen ? HeldImageSource.Outside : HeldImageSource.Uncovered;
            // Behind a surface the place itself is unknown. The surface that is closest to the ray continues it best.
            if (surface == 0)
                return new(missing, smallest < float.PositiveInfinity ? beside : pixel);
            if (surface - reached < smallest)
                (smallest, beside) = (surface - reached, pixel);
            previous = inverse;
        }
        if (behind)
            return new(unseen ? HeldImageSource.Outside : HeldImageSource.Uncovered, beside);
        TryProject(ray, 0, out var edge, out _);
        return new(HeldImageSource.Outside, Vector2.Clamp(edge, Vector2.Zero, new(_held.Width - 1, _held.Height - 1)));
    }

    // The point at 1/inverse along the ray. Everything is scaled by the inverse distance, so zero is the end of the ray.
    private bool TryProject(Vector3 ray, float inverse, out Vector2 pixel, out float reached)
    {
        var point = ray + _eye * inverse;
        (pixel, reached) = (default, 0);
        if (point.Z >= -1e-6f)
            return false;
        var place = new Vector2(point.X, point.Y) / (-point.Z * _held.Slope);
        pixel = new((place.X + 1) * _held.Width / 2 - .5f, (1 - place.Y) * _held.Height / 2 - .5f);
        reached = inverse / -point.Z;
        return pixel.X >= -.5f && pixel.Y >= -.5f && pixel.X < _held.Width - .5f && pixel.Y < _held.Height - .5f;
    }

    // Inverse distance is linear in pixels on a flat surface. Ground at a low angle therefore goes on with the change of the pixels
    // on both sides of
    // the crossing. The edge of a nearer surface jumps, and at least one side of it does not.
    private float Slant(Func<int, int, float> distance, Vector3 ray, float before, Vector2 pixel)
    {
        if (!TryProject(ray, before, out var last, out _))
            return 0;
        var (from, to) = (Round(last), Round(pixel));
        if (from == to)
            return Math.Abs(Read(distance, Inside(to + Vector2.One)) - Read(distance, Inside(to - Vector2.One)));
        var along = to - from;
        return 2 * Math.Min(Math.Abs(Read(distance, Inside(to + along)) - Read(distance, to)),
            Math.Abs(Read(distance, from) - Read(distance, Inside(from - along))));
    }

    private Vector2 Inside(Vector2 pixel) => Vector2.Clamp(pixel, Vector2.Zero, new(_held.Width - 1, _held.Height - 1));

    private static Vector2 Round(Vector2 pixel) => new(MathF.Floor(pixel.X + .5f), MathF.Floor(pixel.Y + .5f));

    private static float Read(Func<int, int, float> distance, Vector2 pixel) =>
        1 / distance((int)MathF.Floor(pixel.X + .5f), (int)MathF.Floor(pixel.Y + .5f));
}

/// <summary>Shares of an image without a color of their own in the held image.</summary>
/// <param name="LargestHole">Share of the largest connected area that is uncovered or outside.</param>
internal readonly record struct HeldImageCoverage(float Uncovered, float Outside, float LargestHole, float LargestUncovered)
{
    internal static HeldImageCoverage Measure(ReadOnlySpan<HeldImageSource> sources, int width)
    {
        if (width < 1 || sources.Length == 0 || sources.Length % width != 0)
            throw new ArgumentException("The image is not a full rectangle.", nameof(sources));
        var (uncovered, outside) = (0, 0);
        foreach (var source in sources)
        {
            if (source == HeldImageSource.Uncovered) uncovered++;
            if (source == HeldImageSource.Outside) outside++;
        }
        float all = sources.Length;
        return new(uncovered / all, outside / all, Largest(sources, width, true) / all, Largest(sources, width, false) / all);
    }

    private static int Largest(ReadOnlySpan<HeldImageSource> sources, int width, bool outside)
    {
        var seen = new bool[sources.Length];
        var open = new Stack<int>();
        var largest = 0;
        for (var start = 0; start < sources.Length; start++)
        {
            Visit(sources, start);
            var size = 0;
            while (open.TryPop(out var index))
            {
                size++;
                if (index % width > 0) Visit(sources, index - 1);
                if (index % width < width - 1) Visit(sources, index + 1);
                if (index >= width) Visit(sources, index - width);
                if (index + width < sources.Length) Visit(sources, index + width);
            }
            largest = Math.Max(largest, size);
        }
        return largest;

        void Visit(ReadOnlySpan<HeldImageSource> all, int index)
        {
            if (seen[index] || all[index] != HeldImageSource.Uncovered && !(outside && all[index] == HeldImageSource.Outside))
                return;
            seen[index] = true;
            open.Push(index);
        }
    }
}
