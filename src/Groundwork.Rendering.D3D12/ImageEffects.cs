using System.Numerics;
using System.Runtime.InteropServices;

namespace Groundwork.Rendering.D3D12;

/// <summary>Input of Shaders/ImageExposure.hlsl.</summary>
[StructLayout(LayoutKind.Sequential)]
internal readonly record struct ImageExposureConstants(float InverseWidth, float InverseHeight, uint SamplesX, uint SamplesY, uint Step,
    float FixedExposure, float FixedStops, float BiasStops, float Strength, float MinimumStops, float MaximumStops, float BrightShare,
    float DarkShare)
{
    // Enough samples for a 1920 x 1080 scene with one for each four pixels. A larger scene takes wider steps.
    internal const int MaximumSamples = 1 << 20;

    /// <param name="last">Settings of the last drawn frame. Null without an exposure to go on from.</param>
    internal static ImageExposureConstants Create(int width, int height, float fixedExposure, in RenderAutoExposure settings, in RenderAutoExposure? last)
    {
        var keepsLast = last is { } known && known.Cuts == settings.Cuts;
        // A clock that runs backwards, for example after loading a save, holds the exposure as well.
        var elapsed = (float)Math.Max(0, settings.Seconds - (last?.Seconds ?? 0));
        var step = Math.Max(2, (int)Math.Ceiling(Math.Sqrt((double)width * height / MaximumSamples)));
        return new(1f / width, 1f / height, (uint)Math.Max(1, width / step), (uint)Math.Max(1, height / step), (uint)step,
            fixedExposure, MathF.Log2(fixedExposure), settings.BiasStops, settings.Strength, settings.MinimumStops, settings.MaximumStops,
            Share(settings.BrightSeconds), Share(settings.DarkSeconds));

        // The same way in the same time at every frame rate.
        float Share(float seconds) =>
            !keepsLast ? 1 : elapsed == 0 ? 0 : seconds == 0 ? 1 : 1 - MathF.Exp(-elapsed / seconds);
    }
}

/// <summary>CPU reference for the image steps of <see cref="RenderImage"/>: ImageExposure.hlsl, ImageGlow.hlsl and the end of
/// SceneOutput.hlsl. Images are rows of linear color.</summary>
internal static class ImageEffects
{
    internal const int Bins = 128;
    internal const int MaximumGlowLevels = 5;
    private const float DarkestLog = -14, LogRange = 30, MaximumWeight = 1024, MiddleGrayLog = -2.4739312f, Brightest = 65504;

    internal readonly record struct Image(int Width, int Height, Vector3[] Pixels)
    {
        /// <summary>Linear filter that repeats the border.</summary>
        internal Vector3 Sample(Vector2 uv)
        {
            var (x, y) = (uv.X * Width - 0.5f, uv.Y * Height - 0.5f);
            var (left, top) = ((int)MathF.Floor(x), (int)MathF.Floor(y));
            return Vector3.Lerp(Vector3.Lerp(At(left, top), At(left + 1, top), x - left),
                Vector3.Lerp(At(left, top + 1), At(left + 1, top + 1), x - left), y - top);
        }

        private Vector3 At(int x, int y) => Pixels[Math.Clamp(y, 0, Height - 1) * Width + Math.Clamp(x, 0, Width - 1)];
    }

    private static float Luminance(Vector3 color) => Vector3.Dot(color, new(0.2126f, 0.7152f, 0.0722f));

    internal static uint[] Histogram(in Image image, in ImageExposureConstants constants)
    {
        var bins = new uint[Bins];
        for (var y = 0; y < constants.SamplesY; y++)
        for (var x = 0; x < constants.SamplesX; x++)
        {
            var uv = new Vector2((x * constants.Step + 1) * constants.InverseWidth, (y * constants.Step + 1) * constants.InverseHeight);
            var luminance = Luminance(Vector3.Clamp(image.Sample(uv), Vector3.Zero, new(Brightest)));
            var position = Math.Clamp((MathF.Log2(MathF.Max(luminance, 1e-9f)) - DarkestLog) / LogRange, 0, 1) * (Bins - 1);
            var lower = Math.Min((int)position, Bins - 2);
            var weight = MaximumWeight * (1 - 0.75f * MathF.Min((uv * 2 - Vector2.One).LengthSquared(), 1));
            var upper = (uint)MathF.Round(weight * (position - lower));
            bins[lower] += (uint)MathF.Round(weight) - upper;
            bins[lower + 1] += upper;
        }
        return bins;
    }

    /// <summary>Mean log2 brightness without the darkest and the brightest tenth.</summary>
    internal static float Measure(ReadOnlySpan<uint> bins)
    {
        uint total = 0;
        foreach (var count in bins) total += count;
        uint first = total / 10, last = total - first, passed = 0;
        var sum = 0f;
        for (var bin = 0; bin < bins.Length; bin++)
        {
            var end = passed + bins[bin];
            uint low = Math.Max(passed, first), high = Math.Min(end, last);
            if (high > low) sum += (float)(high - low) / (last - first) * bin;
            passed = end;
        }
        return DarkestLog + sum * (LogRange / (Bins - 1));
    }

    /// <summary>Moves the stops of the last frame towards the ones that suit the measured brightness.</summary>
    internal static float Adapt(float stops, float measured, in ImageExposureConstants constants)
    {
        var target = Math.Clamp(constants.BiasStops + constants.Strength * (MiddleGrayLog - measured - constants.FixedStops),
            constants.MinimumStops, constants.MaximumStops);
        var share = target < stops ? constants.BrightShare : constants.DarkShare;
        return share >= 1 ? target : stops + (target - stops) * share;
    }

    internal static (int Width, int Height, int Levels) GlowExtent(int width, int height)
    {
        (width, height) = ((width + 1) / 2, (height + 1) / 2);
        return (width, height, Math.Min(MaximumGlowLevels, BitOperations.Log2((uint)Math.Max(width, height)) + 1));
    }

    /// <summary>Part of the smaller images at one level on the way back up. Every level then has the same part of the result.</summary>
    internal static float GlowUpShare(int level, int levels) => (levels - 1f - level) / (levels - level);

    /// <summary>The spread light at half the extent of the scene.</summary>
    internal static Image Glow(in Image scene, float exposure)
    {
        var (width, height, count) = GlowExtent(scene.Width, scene.Height);
        var levels = new Image[count];
        for (var level = 0; level < count; level++)
        {
            var source = level == 0 ? scene : levels[level - 1];
            levels[level] = Draw(Math.Max(1, width >> level), Math.Max(1, height >> level), uv => Down(source, uv, level == 0 ? exposure : 0));
        }
        for (var level = count - 2; level >= 0; level--)
        {
            var (larger, smaller) = (levels[level], levels[level + 1]);
            var blurred = Draw(larger.Width, larger.Height, uv => Up(smaller, uv));
            for (var index = 0; index < larger.Pixels.Length; index++)
                larger.Pixels[index] = Vector3.Lerp(larger.Pixels[index], blurred.Pixels[index], GlowUpShare(level, count));
        }
        return levels[0];

        static Image Draw(int width, int height, Func<Vector2, Vector3> shade)
        {
            var pixels = new Vector3[width * height];
            for (var index = 0; index < pixels.Length; index++)
                pixels[index] = shade(new((index % width + 0.5f) / width, (index / width + 0.5f) / height));
            return new(width, height, pixels);
        }
    }

    private static Vector3 Down(Image source, Vector2 uv, float exposure)
    {
        var (color, total) = (Vector3.Zero, 0f);
        Add(0, 0, 0.125f);
        foreach (var (x, y) in new[] { (-1, -1), (1, -1), (-1, 1), (1, 1) })
        {
            Add(x, y, 0.125f);
            Add(2 * x, 2 * y, 0.03125f);
        }
        foreach (var (x, y) in new[] { (-2, 0), (2, 0), (0, -2), (0, 2) })
            Add(x, y, 0.0625f);
        return color / total;

        void Add(int x, int y, float part)
        {
            var tap = Vector3.Clamp(source.Sample(uv + new Vector2((float)x / source.Width, (float)y / source.Height)), Vector3.Zero, new(Brightest));
            part /= 1 + exposure * Luminance(tap);
            color += tap * part;
            total += part;
        }
    }

    private static Vector3 Up(Image source, Vector2 uv)
    {
        var color = Vector3.Zero;
        for (var y = -1; y <= 1; y++)
        for (var x = -1; x <= 1; x++)
            color += source.Sample(uv + new Vector2((float)x / source.Width, (float)y / source.Height)) *
                ((2 - Math.Abs(x)) * (2 - Math.Abs(y)) / 16f);
        return color;
    }

    /// <summary>Display value of one pixel without the edge filter and the noise.</summary>
    internal static Vector3 Display(in Image scene, in Image? glow, float glowShare, int x, int y, float exposure)
    {
        var color = scene.Pixels[y * scene.Width + x];
        if (glow is { } spread)
            color = Vector3.Lerp(color, spread.Sample(new((x + 0.5f) / scene.Width, (y + 0.5f) / scene.Height)), glowShare);
        return GpuDevice.EncodeSceneColor(color, exposure);
    }
}
