// Measures the brightness of the linear scene color and moves the exposure towards it. ImageEffects.cs is the twin.
cbuffer ImageExposureConstants : register(b0)
{
    float2 InverseExtent;
    uint2 Samples;
    uint Step; // scene pixels between two samples
    float FixedExposure;
    float FixedStops; // log2 of the fixed exposure
    float BiasStops;
    float Strength;
    float MinimumStops;
    float MaximumStops;
    float BrightShare; // part of the way to go in this frame
    float DarkShare;
};
Texture2D<float4> SceneColor : register(t0);
SamplerState LinearClamp : register(s0);
// Stops, exposure, measured log2 brightness, unused. The histogram follows.
RWByteAddressBuffer Exposure : register(u0);

static const uint Bins = 128;
static const uint HistogramOffset = 16;
static const float DarkestLog = -14;
static const float LogRange = 30;
static const float MaximumWeight = 1024;
static const float MiddleGrayLog = -2.4739312; // log2(0.18)

groupshared uint GroupBins[Bins];

[numthreads(16, 16, 1)]
void ImageHistogramCS(uint3 id : SV_DispatchThreadID, uint index : SV_GroupIndex)
{
    if (index < Bins)
        GroupBins[index] = 0;
    GroupMemoryBarrierWithGroupSync();
    if (all(id.xy < Samples))
    {
        // The corner of four pixels, so the filter returns their mean.
        float2 uv = (id.xy * Step + 1) * InverseExtent;
        // max(NaN, 0) is zero in HLSL.
        float3 color = min(max(SceneColor.SampleLevel(LinearClamp, uv, 0).rgb, 0), 65504);
        float luminance = dot(color, float3(0.2126, 0.7152, 0.0722));
        float position = saturate((log2(max(luminance, 1e-9)) - DarkestLog) / LogRange) * (Bins - 1);
        uint lower = min(uint(position), Bins - 2);
        // The middle of the image counts four times as much as its border.
        float2 offset = uv * 2 - 1;
        float weight = MaximumWeight * (1 - 0.75 * min(dot(offset, offset), 1));
        uint upper = uint(round(weight * (position - lower)));
        InterlockedAdd(GroupBins[lower], uint(round(weight)) - upper);
        InterlockedAdd(GroupBins[lower + 1], upper);
    }
    GroupMemoryBarrierWithGroupSync();
    [branch] if (index < Bins && GroupBins[index] != 0)
    {
        uint ignored;
        Exposure.InterlockedAdd(HistogramOffset + 4 * index, GroupBins[index], ignored);
    }
}

[numthreads(1, 1, 1)]
void ImageExposureCS()
{
    uint counts[Bins];
    uint total = 0;
    uint bin;
    [loop] for (bin = 0; bin < Bins; bin++)
    {
        counts[bin] = Exposure.Load(HistogramOffset + 4 * bin);
        total += counts[bin];
        // The next frame starts from an empty histogram.
        Exposure.Store(HistogramOffset + 4 * bin, 0);
    }
    // Leaves out the darkest and the brightest tenth.
    uint first = total / 10;
    uint last = total - first;
    uint passed = 0;
    float sum = 0;
    [loop] for (bin = 0; bin < Bins; bin++)
    {
        uint end = passed + counts[bin];
        uint low = max(passed, first);
        uint high = min(end, last);
        if (high > low)
            sum += float(high - low) / float(last - first) * bin;
        passed = end;
    }
    float measured = DarkestLog + sum * (LogRange / (Bins - 1));
    float target = clamp(BiasStops + Strength * (MiddleGrayLog - measured - FixedStops), MinimumStops, MaximumStops);
    float stops = asfloat(Exposure.Load(0));
    float share = target < stops ? BrightShare : DarkShare;
    stops = share >= 1 ? target : stops + (target - stops) * share;
    Exposure.Store4(0, asuint(float4(stops, FixedExposure * exp2(stops), measured, 0)));
}
