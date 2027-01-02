using System.Numerics;

namespace Groundwork.Rendering;

/// <summary>Camera and reach of <see cref="NearLight"/>.</summary>
/// <param name="Radius">How far light travels between two surfaces, in metres.</param>
/// <param name="Thickness">How far a surface reaches behind what the camera sees of it, in metres.</param>
internal readonly record struct NearLightView(int Width, int Height, float VerticalFieldOfView, float Near, float Far, float Radius, float Thickness)
{
    // Edge of the image at a view depth of one.
    private readonly float _top = MathF.Tan(VerticalFieldOfView / 2);

    internal float RayX => _top * Width / Height;
    internal float RayY => _top;

    /// <summary>Place in camera axes: right, up and along the view. X and y are pixels with fractions.</summary>
    internal Vector3 Position(Vector2 pixel, float depth) =>
        new Vector3((2 * pixel.X / Width - 1) * RayX, (1 - 2 * pixel.Y / Height) * RayY, 1) * ViewDepth(depth);

    internal Vector2 Pixel(Vector3 position) => new((position.X / (position.Z * RayX) + 1) * 0.5f * Width, (1 - position.Y / (position.Z * RayY)) * 0.5f * Height);

    internal float ViewDepth(float depth) => (float)(Near * (double)Far / (Far - depth * ((double)Far - Near)));
}

/// <summary>What one place receives. For a white surface the light that it sends back is <c>Light + Open * sky</c>.</summary>
/// <param name="Light">Mean color of the near surfaces over all directions, by the cosine of a matte surface.</param>
/// <param name="Open">Part of the directions in which no near surface lies. It takes the place of ambient occlusion.</param>
internal readonly record struct NearLightSample(Vector3 Light, float Open);

/// <summary>CPU reference for the light between near surfaces in the image, after Therrien, Levesque and Gilet, "Screen Space
/// Indirect Lighting with Visibility Bitmask" (2023).</summary>
/// <remarks>Each slice through the eye and the place is a line in the image. The half circle of the directions above the surface is
/// cut into 32 sectors with the same share of the light of a matte surface. The search runs along the line, outwards to both sides.
/// Every surface on it covers the sectors between its front and its back, and gives its color to those that were still open.
/// A direction by the cosine picks the slice. That is exactly the share a slice has of all light, so every slice counts the same
/// and the weights of a pixel are never more than one. A result can then never be brighter than the brightest color it read,
/// for any number of slices. This keeps light that is fed back from frame to frame from growing. What lies between two steps
/// is missed, so few steps make the result darker and never brighter. See docs/architecture/near-light.md.</remarks>
internal static class NearLight
{
    internal const int Sectors = 32;
    // Neighbours whose depths differ by more than this part belong to different surfaces.
    private const float SameSurface = 0.1f;

    /// <param name="depth">Depth buffer.</param>
    /// <param name="color">Light that a pixel sends to the camera, without sky and fog.</param>
    /// <param name="random">Three values from 0 to 1 for a slice: two pick its direction and one moves steps and sectors.</param>
    internal static NearLightSample Gather(NearLightView view, Func<int, int, float> depth, Func<int, int, Vector3> color,
        int x, int y, int slices, int steps, Func<int, Vector3> random)
    {
        var center = new Vector2(x + 0.5f, y + 0.5f);
        var place = At(x, y);
        if (depth(x, y) >= 1)
            return new(Vector3.Zero, 1);
        var normal = Normal(x, y);
        var toEye = -Vector3.Normalize(place);
        var light = Vector3.Zero;
        var covered = 0;
        for (var slice = 0; slice < slices; slice++)
        {
            var chance = random(slice);
            // A direction by the cosine around the normal, and the plane through it and the eye.
            var direction = ByCosine(normal, chance.X, chance.Y);
            var aside = direction - toEye * Vector3.Dot(direction, toEye);
            if (aside.LengthSquared() < 1e-8f)
                continue;
            aside = Vector3.Normalize(aside);
            // The normal leans by this angle from the eye. It is never farther than a quarter turn for a surface in the image.
            var lean = MathF.Atan2(Vector3.Dot(normal, aside), Vector3.Dot(normal, toEye));
            lean = Math.Clamp(lean, -MathF.PI / 2, MathF.PI / 2);
            var line = view.Pixel(place + aside * (0.001f * place.Z)) - center;
            line = Vector2.Normalize(line);
            var pixels = view.Radius * view.Height / (2 * view.RayY * place.Z);
            var mask = 0u;
            for (var side = -1; side <= 1; side += 2)
            for (var step = 0; step < steps; step++)
            {
                var share = (step + chance.Z) / steps;
                var pixel = center + line * (side * MathF.Max(share * share * pixels, 1));
                var (column, row) = ((int)MathF.Floor(pixel.X), (int)MathF.Floor(pixel.Y));
                if (column < 0 || row < 0 || column >= view.Width || row >= view.Height)
                    break;
                if (depth(column, row) >= 1)
                    continue;
                var other = On(pixel, column, row);
                var toward = other - place;
                if (toward.LengthSquared() > view.Radius * view.Radius)
                    continue;
                float front = Sector(toward), back = Sector(toward + Vector3.Normalize(other) * view.Thickness);
                // Sectors count when their middle, moved by chance, is covered. The mean over many slices is then exact.
                int first = Count(MathF.Min(front, back)), last = Count(MathF.Max(front, back));
                var found = (last >= Sectors ? uint.MaxValue : (1u << last) - 1) & ~(first >= Sectors ? uint.MaxValue : (1u << first) - 1) & ~mask;
                if (found == 0)
                    continue;
                mask |= found;
                // The camera sees the other side of a surface that turns away. It covers, but its color is not known.
                if (Vector3.Dot(Normal(column, row), toward) < 0)
                    light += color(column, row) * BitOperations.PopCount(found);
            }
            covered += BitOperations.PopCount(mask);

            float Sector(Vector3 way) => Share(MathF.Atan2(Vector3.Dot(way, aside), Vector3.Dot(way, toEye)), lean);

            int Count(float share) => Math.Clamp((int)MathF.Ceiling(share * Sectors - chance.Z), 0, Sectors);
        }
        return new(light / (slices * Sectors), 1 - (float)covered / (slices * Sectors));

        Vector3 At(int column, int row) => view.Position(new(column + 0.5f, row + 0.5f), depth(column, row));

        // Depth is linear along a plane, so the mean of four pixels is exact there. At an edge the nearest pixel counts.
        Vector3 On(Vector2 pixel, int column, int row)
        {
            var corner = pixel - new Vector2(0.5f);
            var (left, top) = (Math.Clamp((int)MathF.Floor(corner.X), 0, view.Width - 2), Math.Clamp((int)MathF.Floor(corner.Y), 0, view.Height - 2));
            var part = corner - new Vector2(left, top);
            var four = new Vector4(depth(left, top), depth(left + 1, top), depth(left, top + 1), depth(left + 1, top + 1));
            var nearest = view.ViewDepth(MathF.Min(MathF.Min(four.X, four.Y), MathF.Min(four.Z, four.W)));
            var farthest = MathF.Max(MathF.Max(four.X, four.Y), MathF.Max(four.Z, four.W));
            return farthest < 1 && view.ViewDepth(farthest) - nearest < SameSurface * nearest
                ? view.Position(pixel, float.Lerp(float.Lerp(four.X, four.Y, part.X), float.Lerp(four.Z, four.W, part.X), part.Y))
                : view.Position(pixel, depth(column, row));
        }

        // The nearer neighbour on each axis lies on the same surface.
        Vector3 Normal(int column, int row)
        {
            var middle = At(column, row);
            var across = Nearer(column + 1 < view.Width ? At(column + 1, row) - middle : null, column > 0 ? middle - At(column - 1, row) : null);
            var down = Nearer(row + 1 < view.Height ? At(column, row + 1) - middle : null, row > 0 ? middle - At(column, row - 1) : null);
            var found = Vector3.Normalize(Vector3.Cross(across, down));
            return Vector3.Dot(found, middle) > 0 ? -found : found;
        }

        static Vector3 Nearer(Vector3? first, Vector3? second) =>
            second is null || (first is not null && MathF.Abs(first.Value.Z) < MathF.Abs(second.Value.Z)) ? first!.Value : second.Value;
    }

    /// <summary>Part of the light of a slice that comes from below an angle. Angles run from the eye, and a matte surface whose
    /// normal leans by <paramref name="lean"/> sees a quarter turn to both sides of it. One side of the eye has only positive angles
    /// and the other only negative ones, so an angle below the surface belongs to the end of its own side.</summary>
    internal static float Share(float angle, float lean)
    {
        // The integral of cos(x - lean) * |sin x| from zero.
        float Part(float end) => 0.25f * (MathF.Cos(lean) - MathF.Cos(2 * end - lean) + 2 * end * MathF.Sin(lean)) * MathF.Sign(end);
        var first = Part(lean - MathF.PI / 2);
        var all = Part(lean + MathF.PI / 2) - first;
        return Math.Clamp((Part(Math.Clamp(angle, lean - MathF.PI / 2, lean + MathF.PI / 2)) - first) / all, 0, 1);
    }

    private static Vector3 ByCosine(Vector3 normal, float first, float second)
    {
        var (sine, cosine) = MathF.SinCos(MathF.Tau * second);
        var flat = MathF.Sqrt(first);
        // After Duff and others, "Building an Orthonormal Basis, Revisited" (2017).
        var sign = MathF.CopySign(1, normal.Z);
        var a = -1 / (sign + normal.Z);
        var b = normal.X * normal.Y * a;
        return flat * cosine * new Vector3(1 + sign * normal.X * normal.X * a, sign * b, -sign * normal.X) +
            flat * sine * new Vector3(b, sign + normal.Y * normal.Y * a, -normal.Y) + MathF.Sqrt(1 - first) * normal;
    }
}
