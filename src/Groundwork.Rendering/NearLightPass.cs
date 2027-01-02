using System.Numerics;
using System.Runtime.InteropServices;

namespace Groundwork.Rendering;

/// <summary>Root constants of NearLight.hlsl. Places and directions are in the axes of the camera: right, up and along the view.</summary>
[StructLayout(LayoutKind.Sequential)]
internal record struct NearLightConstants
{
    // Edge of the image at a view depth of one.
    internal float RayX;
    internal float RayY;
    // View depth = DepthOffset / (DepthScale - depth).
    internal float DepthOffset;
    internal float DepthScale;
    internal Vector3 Sun;
    internal float Strength;
    internal Vector3 Ambient;
    internal float Radius;
    internal Vector3 Direct;
    internal float Thickness;
    // Pixels of the radius at a view depth of one, and the most that are searched.
    internal float RadiusPixels;
    internal float MaximumPixels;
    internal float FogStart;
    internal float FogScale;
    internal float FogOpacity;
    internal int Width;
    internal int Height;
    // Range of a lamp at the eye, which takes the place of the sun. Zero is the sun.
    internal float EyeRange;
    // From a place to the shadow maps: across, up and depth. The areas hold the middle, the inverse half width and whether they count.
    internal Vector4 ShadowX;
    internal Vector4 ShadowY;
    internal Vector4 ShadowZ;
    internal Vector4 NearArea;
    internal Vector4 FarArea;
}

/// <summary>
/// CPU twin of NearLight.hlsl. The first pass searches one slice of <see cref="NearLight"/> for every second pixel of every second
/// row. The slices of 4 x 4 places differ, and the second pass takes the mean of exactly one such pattern. So there is no noise
/// left and no state between frames.
/// The color of a pixel is the color of its surface times the light that it got. The pass knows the light of sun and sky, so it
/// can tell by which factor the light from near surfaces changes the color, without the color of the surface itself.
/// </summary>
internal static class NearLightPass
{
    internal const int Steps = 8;
    // A wrong guess of the light in the dark must not blow up.
    private const float MostLight = 8;
    private const float EdgeMeters = 0.05f, EdgePerMeter = 0.02f, FarthestDepth = 1e4f, OtherDepth = 0.01f;
    internal const float FadeStart = AmbientOcclusion.FadeStart, FadeEnd = AmbientOcclusion.FadeEnd;

    /// <param name="fog">Fog that the scene color already holds.</param>
    internal static NearLightConstants Prepare(in RenderNearLight light, in Matrix4x4 view, float verticalFieldOfView,
        int width, int height, float near, float far, RenderSunlight? sunlight, RenderFog? fog)
    {
        var tangent = MathF.Tan(verticalFieldOfView / 2);
        var span = (double)far - near;
        return new()
        {
            RayX = tangent * width / height,
            RayY = tangent,
            DepthOffset = (float)(near * (double)far / span),
            DepthScale = (float)(far / span),
            Sun = sunlight is { EyeRangeMeters: 0 } sun ? CameraAxes(sun.Direction, view) : default,
            Strength = light.Strength,
            Ambient = sunlight is { } sky ? sky.Ambient : Vector3.One,
            Radius = light.RadiusMeters,
            Direct = sunlight is { } direct ? direct.Direct : default,
            Thickness = light.ThicknessMeters,
            RadiusPixels = light.RadiusMeters * height / (2 * tangent),
            MaximumPixels = 0.3f * height,
            FogStart = fog?.StartDepthMeters ?? 0,
            FogScale = fog is { } range ? 1 / (range.EndDepthMeters - range.StartDepthMeters) : 0,
            FogOpacity = fog?.MaxOpacity ?? 0,
            Width = width,
            Height = height,
            EyeRange = sunlight?.EyeRangeMeters ?? 0,
        };
    }

    internal static Vector3 CameraAxes(Vector3 direction, in Matrix4x4 view) =>
        Vector3.TransformNormal(direction, view) * new Vector3(1, 1, -1);

    /// <summary>One axis of the shadow maps for places in the axes of the camera: (axis . place - start) * scale.</summary>
    internal static Vector4 ShadowAxis(Vector3 axis, float start, float scale, in Matrix4x4 view)
    {
        var turned = Vector3.TransformNormal(axis, view);
        return new(turned.X * scale, turned.Y * scale, -turned.Z * scale, (-Vector3.Dot(turned, view.Translation) - start) * scale);
    }

    /// <summary>First pass: the factor for the scene color at one place, before the filter.</summary>
    /// <param name="sunlight">Share of the sun that reaches a place with a normal, from the shadow maps. Null is all of it.</param>
    internal static Vector3 Factor(in NearLightConstants constants, Func<int, int, float> depth, Func<int, int, Vector3> color,
        int placeX, int placeY, Func<Vector3, Vector3, float>? sunlight = null)
    {
        var found = Gather(constants, depth, color, placeX, placeY, out var middle, out var normal);
        if (!(middle.Z < FadeEnd))
            return Vector3.One;
        var c = constants;
        var toLight = c.Sun;
        var direct = c.Direct;
        if (c.EyeRange > 0)
        {
            var squared = middle.LengthSquared();
            toLight = -middle / MathF.Sqrt(MathF.Max(squared, 1e-6f));
            direct *= c.EyeRange * c.EyeRange / (c.EyeRange * c.EyeRange + squared);
        }
        var facing = Math.Clamp(Vector3.Dot(normal, toLight), 0, 1);
        if (facing > 0 && sunlight is not null)
            facing *= sunlight(middle, normal);
        direct *= facing;
        // No surface shows more light than it gets. So its own color tells of light that the pass does not know, such as a plant at night.
        var before = Vector3.Max(Vector3.Max(c.Ambient + direct, color(2 * placeX, 2 * placeY)), new(1e-6f));
        var factor = Vector3.Min(Vector3.One + (new Vector3(found.X, found.Y, found.Z) - c.Ambient * (1 - found.W)) / before, new(MostLight));
        var away = Math.Clamp((middle.Z - FadeStart) / (FadeEnd - FadeStart), 0, 1);
        var fog = c.FogOpacity * Math.Clamp((middle.Z - c.FogStart) * c.FogScale, 0, 1);
        return Vector3.One + (factor - Vector3.One) * (c.Strength * (1 - away * away * (3 - 2 * away)) * (1 - fog));
    }

    /// <summary>Second pass: the mean over 4 x 4 places at about the same depth.</summary>
    internal static Vector3 Filter(in NearLightConstants constants, Func<int, int, float> depth, Func<int, int, Vector3> factor, int x, int y)
    {
        var c = constants;
        var middle = ViewDepth(x, y);
        if (!(middle < FadeEnd))
            return Vector3.One;
        var weights = 0f;
        var sum = Vector3.Zero;
        var (width, height) = AmbientOcclusion.Reduced(c.Width, c.Height);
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
            sum += weight * factor(px, py);
        }
        return sum / weights;

        float ViewDepth(int px, int py)
        {
            var value = depth(px, py);
            return value < 1 ? c.DepthOffset / (c.DepthScale - value) : 1e6f;
        }
    }

    /// <summary>What one slice finds: the light of the near surfaces, and the open part in W.</summary>
    internal static Vector4 Gather(in NearLightConstants constants, Func<int, int, float> depth, Func<int, int, Vector3> color,
        int placeX, int placeY, out Vector3 middle, out Vector3 normal, int steps = Steps)
    {
        normal = default;
        var c = constants;
        var (x, y) = (2 * placeX, 2 * placeY);
        var start = Load(x, y);
        middle = Position(new(x + .5f, y + .5f), start);
        if (!(middle.Z < FadeEnd))
            return Vector4.UnitW;
        // The nearer neighbour on each axis lies on the same surface.
        var across = Nearer(Pixel(x + 1, y) - middle, middle - Pixel(x - 1, y));
        var down = Nearer(Pixel(x, y + 1) - middle, middle - Pixel(x, y - 1));
        normal = Vector3.Cross(across, down);
        normal *= (Vector3.Dot(normal, middle) > 0 ? -1 : 1) / MathF.Max(normal.Length(), 1e-20f);

        var chance = Chance(placeX, placeY);
        var toEye = -Vector3.Normalize(middle);
        var direction = ByCosine(normal, chance.X, chance.Y);
        var aside = direction - toEye * Vector3.Dot(direction, toEye);
        aside /= MathF.Max(aside.Length(), 1e-6f);
        float sine = Vector3.Dot(normal, aside), cosine = MathF.Max(Vector3.Dot(normal, toEye), 0);
        var lean = MathF.Atan2(sine, cosine);
        var size = MathF.Max(MathF.Sqrt(sine * sine + cosine * cosine), 1e-6f);
        (sine, cosine) = (sine / size, cosine / size);
        // Share of the light that comes from below an angle: NearLight.Share, without the angle functions that cancel out.
        var (first, last) = (Part(sine, -cosine, lean - MathF.PI / 2), Part(-sine, cosine, lean + MathF.PI / 2));

        // Where the slice lies in the image.
        var ahead = middle + aside * (.001f * middle.Z);
        var line = Screen(ahead) - new Vector2(x + .5f, y + .5f);
        line /= MathF.Max(line.Length(), 1e-20f);
        var pixels = MathF.Min(c.RadiusPixels / middle.Z, c.MaximumPixels);
        var mask = 0u;
        var light = Vector3.Zero;
        for (var side = -1; side <= 1; side += 2)
        {
            var (before, beforeDepth) = (-1f, 0f);
            for (var step = 0; step < steps; step++)
            {
                var share = (step + chance.Z) / steps;
                var pixel = new Vector2(x + .5f, y + .5f) + line * (side * MathF.Max(share * share * pixels, 1.5f));
                if (pixel.X < 0 || pixel.Y < 0 || pixel.X >= c.Width || pixel.Y >= c.Height)
                    break;
                // The four pixels around the place, as one gather reads them.
                var corner = Vector2.Clamp(pixel - new Vector2(.5f), Vector2.Zero, new(c.Width - 1.001f, c.Height - 1.001f));
                var (left, top) = ((int)corner.X, (int)corner.Y);
                var part = corner - new Vector2(left, top);
                float a = Load(left, top), b = Load(left + 1, top), d = Load(left, top + 1), e = Load(left + 1, top + 1);
                float nearest = MathF.Min(MathF.Min(a, b), MathF.Min(d, e)), farthest = MathF.Max(MathF.Max(a, b), MathF.Max(d, e));
                var whole = farthest < 1 && ViewDepth(farthest) < 1.1f * ViewDepth(nearest);
                var value = whole ? float.Lerp(float.Lerp(a, b, part.X), float.Lerp(d, e, part.X), part.Y)
                    : part.Y < .5f ? part.X < .5f ? a : b : part.X < .5f ? d : e;
                if (!(value < 1)) { before = -1; continue; }
                var other = Position(pixel, value);
                var toward = other - middle;
                if (toward.LengthSquared() > c.Radius * c.Radius) { before = -1; continue; }
                float front = Share(toward), back = Share(toward + Vector3.Normalize(other) * c.Thickness);
                float low = MathF.Min(front, back), high = MathF.Max(front, back);
                // The surface goes on between two steps unless its depth jumps by more than it is thick.
                var rises = false;
                if (before >= 0 && MathF.Abs(other.Z - beforeDepth) < c.Thickness)
                    (rises, low, high) = (side * (front - before) < 0, MathF.Min(low, before), MathF.Max(high, before));
                (before, beforeDepth) = (front, other.Z);
                var found = Below(Count(high)) & ~Below(Count(low)) & ~mask;
                mask |= found;
                // The camera sees the other side of a surface that turns away, and its color is not known. Depth is linear along a
                // plane, so the plane of the four pixels goes on to the middle. It faces the middle if it lies behind it there.
                var slope = new Vector2(b - a + e - d, d - a + e - b) * .5f;
                if (rises || !whole || value + Vector2.Dot(slope, new Vector2(x + .5f, y + .5f) - pixel) > start)
                    light += color((int)pixel.X, (int)pixel.Y) * BitOperations.PopCount(found);
            }
        }
        return new(light / 32, 1 - BitOperations.PopCount(mask) / 32f);

        static uint Below(int count) => count >= 32 ? uint.MaxValue : (1u << count) - 1;

        int Count(float share) => Math.Clamp((int)MathF.Ceiling(share * 32 - chance.Z), 0, 32);

        float Share(Vector3 way)
        {
            float u = Vector3.Dot(way, toEye), v = Vector3.Dot(way, aside);
            var length = MathF.Max(MathF.Sqrt(u * u + v * v), 1e-20f);
            (u, v) = (u / length, v / length);
            // Behind the surface the light ends at the edge of its own side.
            if (u * cosine + v * sine <= 0)
                return v > 0 ? 1 : 0;
            return Math.Clamp((Part(u, v, MathF.Atan2(v, u)) - first) / (last - first), 0, 1);
        }

        // u and v are the cosine and the sine of the angle from the eye.
        float Part(float u, float v, float angle) =>
            .5f * MathF.Sign(angle) * (v * (v * cosine - u * sine) + angle * sine);

        float Load(int px, int py) => depth(Math.Clamp(px, 0, c.Width - 1), Math.Clamp(py, 0, c.Height - 1));
        float ViewDepth(float value) => value < 1 ? c.DepthOffset / (c.DepthScale - value) : 1e6f;
        Vector3 Position(Vector2 pixel, float value) =>
            new Vector3((2 * pixel.X / c.Width - 1) * c.RayX, (1 - 2 * pixel.Y / c.Height) * c.RayY, 1) * ViewDepth(value);
        Vector3 Pixel(int px, int py)
        {
            px = Math.Clamp(px, 0, c.Width - 1);
            py = Math.Clamp(py, 0, c.Height - 1);
            return Position(new(px + .5f, py + .5f), Load(px, py));
        }
        Vector2 Screen(Vector3 at) =>
            new((at.X / (at.Z * c.RayX) + 1) * .5f * c.Width, (1 - at.Y / (at.Z * c.RayY)) * .5f * c.Height);

        static Vector3 Nearer(Vector3 first, Vector3 second) => second == Vector3.Zero ||
            (first != Vector3.Zero && MathF.Abs(first.Z) < MathF.Abs(second.Z)) ? first : second;
    }

    /// <summary>Three values for the slice of a place. The 16 places of a pattern share the directions evenly.</summary>
    internal static Vector3 Chance(int placeX, int placeY)
    {
        var index = AmbientOcclusion.Pattern[(placeY & 3) * 4 + (placeX & 3)];
        return new((index + .5f) / 16, (Reverse(index) + .5f) / 16, ((index * 5 & 15) + .5f) / 16);

        static int Reverse(int value) => (value & 1) << 3 | (value & 2) << 1 | (value & 4) >> 1 | value >> 3;
    }

    private static Vector3 ByCosine(Vector3 normal, float first, float second)
    {
        var (sine, cosine) = MathF.SinCos(MathF.Tau * second);
        var flat = MathF.Sqrt(first);
        // After Duff and others, "Building an Orthonormal Basis, Revisited" (2017).
        var sign = normal.Z < 0 ? -1f : 1;
        var a = -1 / (sign + normal.Z);
        var b = normal.X * normal.Y * a;
        return flat * cosine * new Vector3(1 + sign * normal.X * normal.X * a, sign * b, -sign * normal.X) +
            flat * sine * new Vector3(b, sign + normal.Y * normal.Y * a, -normal.Y) + MathF.Sqrt(1 - first) * normal;
    }
}
