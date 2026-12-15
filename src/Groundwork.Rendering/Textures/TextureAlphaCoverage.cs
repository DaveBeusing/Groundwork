namespace Groundwork.Rendering.Textures;

/// <summary>Offline alpha-only adjustment; one histogram and bounded integer arithmetic per mip.</summary>
internal static class TextureAlphaCoverage
{
    internal static void Preserve(Span<byte> payload, TextureMip original, TextureMip mip, float cutoff)
    {
        // Match the native normalized RGBA8 comparison, including exact threshold equality.
        int passingAlpha = 0;
        while (passingAlpha < 255 && passingAlpha / 255f < cutoff) passingAlpha++;
        if (passingAlpha == 0) return; // clip(alpha - 0) accepts every texel.
        var top = payload.Slice(original.Offset, original.ByteLength);
        long topCount = original.ByteLength / 4;
        long passingTop = 0;
        for (int index = 3; index < top.Length; index += 4)
            if (top[index] >= passingAlpha) passingTop++;
        var pixels = payload.Slice(mip.Offset, mip.ByteLength);
        Span<int> histogram = stackalloc int[256];
        histogram.Clear();
        for (int index = 3; index < pixels.Length; index += 4) histogram[pixels[index]]++;
        long targetCount = mip.ByteLength / 4;
        long passing = targetCount - histogram[0];
        int threshold = passingAlpha;
        // First prefer the unchanged alpha test when multiple thresholds are equally accurate.
        long baselinePassing = 0;
        for (int value = passingAlpha; value < 256; value++) baselinePassing += histogram[value];
        long bestError = Math.Abs(baselinePassing * topCount - passingTop * targetCount);
        for (int candidate = 1; candidate <= 256; candidate++)
        {
            long error = Math.Abs(passing * topCount - passingTop * targetCount);
            if (error < bestError) { bestError = error; threshold = candidate; }
            if (candidate < 256) passing -= histogram[candidate];
        }
        if (threshold == passingAlpha) return;
        // Floor ensures adjusted alpha passes iff original alpha >= threshold. Equal-alpha ties
        // are never split into an invented spatial dither; quantization can limit exact coverage.
        for (int index = 3; index < pixels.Length; index += 4)
            pixels[index] = (byte)Math.Min(255, pixels[index] * passingAlpha / threshold);
    }
}
