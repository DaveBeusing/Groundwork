// The constants of all flashes of a frame, and their light on the ground. LightningBolt.Illuminate is the twin.
// The includer defines LIGHTNING_REGISTER and LIGHTNING_DEPTH, the depth of the scene.
#ifndef GROUNDWORK_LIGHTNING_GROUND
#define GROUNDWORK_LIGHTNING_GROUND
struct LightningGlow
{
    float3 Middle;
    float SquaredReach;
    float3 Light;
    float Unused;
};
// Lengths are planet radii. LightningBolt.InClouds is the twin.
struct LayeredFlash
{
    float4 Start; // first end of the flash
    float4 Way;   // to the other end, inverse of its squared length
    float4 Light; // that a dense cloud beside the flash sends on
};
cbuffer LightningFrame : register(LIGHTNING_REGISTER)
{
    float4x4 LightningToClip;
    float3 LightningRight;
    float LightningNearTimesFar;
    float3 LightningRise;
    float LightningFar;
    float3 LightningForward;
    float LightningDepthRange;
    float2 LightningSize;
    // Size of a pixel at a distance of one.
    float LightningPixelTangent;
    uint LightningGlowCount;
    float3 LightningSunDirection;
    // How far a place moves with one step of the depth, for the square of its distance.
    float LightningDepthStep;
    float3 LightningSunDirect;
    float LightningFogStart;
    float3 LightningSunAmbient;
    float LightningFogScale;
    float3 LightningUp;
    float LightningFogOpacity;
    LightningGlow LightningGlows[4];
    // Light in the cloud layers.
    LayeredFlash LayeredFlashes[4];
};
static const float LightningMaximumGain = 1000;

float LightningDistance(float depth)
{
    return LightningNearTimesFar / (LightningFar - depth * LightningDepthRange);
}

float3 LightningPlace(int2 pixel, out float depth)
{
    depth = LIGHTNING_DEPTH.Load(int3(clamp(pixel, 0, (int2)LightningSize - 1), 0));
    float2 image = (pixel + 0.5) / LightningSize * float2(2, -2) + float2(-1, 1);
    return (LightningForward + LightningRight * image.x + LightningRise * image.y) * (depth < 1 ? LightningDistance(depth) : 1e8);
}

// The shorter of the two ways to the neighbours stays on the same surface at an edge.
float3 LightningSlope(float3 middle, float3 before, float3 after)
{
    float3 back = middle - before;
    float3 ahead = after - middle;
    return dot(back, back) < dot(ahead, ahead) ? back : ahead;
}

// What the flashes add to the light that ground in this pixel sent before. The caller leaves out pixels without ground.
float3 LightningGain(int2 pixel)
{
    float depth;
    float other;
    float3 place = LightningPlace(pixel, depth);
    float3 across = LightningSlope(place, LightningPlace(pixel - int2(1, 0), other), LightningPlace(pixel + int2(1, 0), other));
    float3 down = LightningSlope(place, LightningPlace(pixel - int2(0, 1), other), LightningPlace(pixel + int2(0, 1), other));
    float3 normal = cross(down, across);
    float size = length(normal);
    normal = size > 0 ? normal / size : LightningUp;
    normal *= dot(normal, place) > 0 ? -1 : 1;
    // Far away the steps of the depth are larger than a pixel, and the surface counts as level.
    float away = dot(place, LightningForward);
    float rough = LightningDepthStep * away * away / max(LightningPixelTangent * away, 1e-6);
    normal = normalize(lerp(normal, LightningUp, saturate(8 * rough)) + 1e-5 * LightningUp);
    float3 light = 0;
    [loop] for (uint index = 0; index < LightningGlowCount; index++)
    {
        LightningGlow glow = LightningGlows[index];
        float3 toward = glow.Middle - place;
        float squared = dot(toward, toward);
        float direct = max(dot(normal, toward), 0) / sqrt(max(squared, 1e-6));
        light += glow.Light * (glow.SquaredReach / (glow.SquaredReach + squared) * (0.75 * direct + 0.25 * (0.5 + 0.5 * dot(normal, LightningUp))));
    }
    float3 before = LightningSunDirect * max(dot(normal, LightningSunDirection), 0) + LightningSunAmbient;
    return min(light / max(before, 1e-4), LightningMaximumGain);
}
#endif
