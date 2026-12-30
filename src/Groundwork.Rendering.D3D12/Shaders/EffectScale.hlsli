// Clouds, air, aurora and fog in an image smaller than the scene. EffectDepthPS gives every small pixel the depth of one
// scene pixel, EFFECT_PASS integrates the media in front of it, and EFFECT_UPSAMPLE puts them over the full scene. A scene
// pixel only reads small pixels of its own kind: sky from sky, a surface from surfaces at a similar distance. Without such
// a neighbour it marches its own ray, so no light crosses the edge of a mountain. The background is never scaled.
#ifndef GROUNDWORK_EFFECT_SCALE
#define GROUNDWORK_EFFECT_SCALE
#if defined(EFFECT_DEPTH_PASS)
float EffectDepthPS(SkyVertex input) : SV_Target
{
    uint2 extent;
    OpticalDepth.GetDimensions(extent.x, extent.y);
    uint2 texel = (uint2)input.Position.xy;
    uint2 low = texel * extent / VolumeRaster.xy;
    uint2 high = min(((texel + 1) * extent + VolumeRaster.xy - 1) / VolumeRaster.xy, min(low + 4, extent));
    // Neighbours alternate between the nearest and the farthest depth, so both sides of an edge stay represented.
    bool farthest = ((texel.x + texel.y) & 1) != 0;
    float result = farthest ? 0 : 1;
    [loop] for (uint y = low.y; y < high.y; y++)
    [loop] for (uint x = low.x; x < high.x; x++)
    {
        float depth = OpticalDepth.Load(int3(x, y, 0));
        result = farthest ? max(result, depth) : min(result, depth);
    }
    return result;
}
#endif
#if defined(EFFECT_UPSAMPLE)
Texture2D<float4> EffectRadiance : register(t2); // exposed light and fog, luminance of the air
Texture2D<float4> EffectShare : register(t3);    // share of the background, coverage
Texture2D<float> EffectDepth : register(t4);

// Proportional to one over the distance along the view axis.
float EffectNearness(float depth)
{
    return abs(depth - (VolumeDepthProjection.z == 2 ? -VolumeDepthProjection.x : VolumeDepthProjection.x));
}

bool TryLoadEffects(uint2 pixel, float depth, out float4 light, out float4 share)
{
    uint2 extent;
    EffectDepth.GetDimensions(extent.x, extent.y);
    float2 position = (float2(pixel) + 0.5) * float2(extent) / float2(VolumeRaster.xy) - 0.5;
    int2 low = (int2)floor(position);
    float2 part = position - low;
    float nearness = EffectNearness(depth);
    light = 0;
    share = 0;
    float weights = 0;
    [unroll] for (int tap = 0; tap < 4; tap++)
    {
        int2 offset = int2(tap & 1, tap >> 1);
        int3 texel = int3(clamp(low + offset, 0, int2(extent) - 1), 0);
        float2 side = lerp(1 - part, part, offset);
        float weight = side.x * side.y;
        float other = EffectDepth.Load(texel);
        if ((other < 1) != (depth < 1)) weight = 0;
        else if (depth < 1)
            weight *= 1 - smoothstep(0.1, 0.5, abs(log(max(EffectNearness(other), 1e-20) / max(nearness, 1e-20))));
        light += weight * EffectRadiance.Load(texel);
        share += weight * EffectShare.Load(texel);
        weights += weight;
    }
    if (weights < 0.01) return false;
    light /= weights;
    share /= weights;
    return true;
}
#endif
#endif
