// Shade of the cloud layers on the ground. CloudShadow.hlsl writes the map. Without a request every value is zero, and the
// light keeps its exact old value.
#ifndef CLOUD_SHADOW_INCLUDED
#define CLOUD_SHADOW_INCLUDED

// Nested squares below each other in one texture, each with texels twice as large as the one before.
#define CLOUD_SHADOW_TEXELS 256
#define CLOUD_SHADOW_LEVELS 5

// Lengths are planet radii. CloudShadowConstants.cs is the twin.
cbuffer CloudShadow : register(b3)
{
    float4 CloudShadowX; // from local coordinates to the axes of the sky, offset
    float4 CloudShadowY;
    float4 CloudShadowZ;
    float4 CloudShadowSun;    // direction, radius of the lowest base
    float4 CloudShadowCentre; // place on the chart, size of the finest texels (a power of two), share of the way to the next size
    float4 CloudShadowAxis;   // index of the axis in the middle of the chart, its sign, share of the middle layer in the depth of the upper two
    float4 CloudShadowLight;  // share of sunlight in a color that holds its light already, strength
    float4 CloudShadowTops;   // radius of the top of each layer
    float4 CloudShadowThin;   // inverse thickness of each layer, zero without a layer
#if defined(CLOUD_SHADOW_WRITE)
    // CloudShadowView in CloudShadowConstants.cs: what the image can show.
    float4 CloudShadowEye;    // the camera, how far outside of the image ground still counts
    float4 CloudShadowSides[4]; // inner normals of the planes through the eye
    float4 CloudShadowRange;  // radius of the lowest ground, height of all layers as a share of the lowest base, square of the first
#else
    // RenderPlanetLight.cs, read by PlanetLight.hlsli.
    float4 PlanetLightLinear[3];
    float4 PlanetLightProducts[3];
    float4 PlanetLightSquares;
#endif
};

// A stereographic chart around one of the six axes of the planet. It does not move with the camera.
float2 CloudShadowPlace(float3 direction)
{
    float3 turned = CloudShadowAxis.x == 0 ? direction.yzx : CloudShadowAxis.x == 1 ? direction.zxy : direction;
    return turned.xy * (2 / (1 + turned.z * CloudShadowAxis.y));
}

float3 CloudShadowDirection(float2 place)
{
    float square = 0.25 * dot(place, place);
    float3 turned = float3(place, CloudShadowAxis.y * (1 - square)) / (1 + square);
    return CloudShadowAxis.x == 0 ? turned.zxy : CloudShadowAxis.x == 1 ? turned.yzx : turned;
}

// Which square serves a distance from the centre. Its last quarter fades into the next one.
float CloudShadowLevel(float distance)
{
    return max(log2(max(distance, 0.000000001) / (CloudShadowCentre.z * (CLOUD_SHADOW_TEXELS / 4 - 1))), CloudShadowCentre.w);
}

// The first texel of a square, counted on the grid of its size. Powers of two keep the division exact.
float2 CloudShadowFirst(float texel) { return floor(CloudShadowCentre.xy / texel + 0.5) - CLOUD_SHADOW_TEXELS / 2; }

#if !defined(CLOUD_SHADOW_WRITE)
// Light through all layers, and through the upper two alone.
Texture2D<float2> CloudShadowMap : register(t0, space2);

float2 CloudShadowSquare(float2 place, uint level)
{
    float size = CloudShadowCentre.z * (1u << level);
    float2 texel = clamp(place / size - CloudShadowFirst(size), 0, CLOUD_SHADOW_TEXELS - 1.001);
    int3 at = int3(int2(texel) + int2(0, level * CLOUD_SHADOW_TEXELS), 0);
    float2 weight = frac(texel);
    float4 rows = lerp(float4(CloudShadowMap.Load(at), CloudShadowMap.Load(at + int3(0, 1, 0))),
        float4(CloudShadowMap.Load(at + int3(1, 0, 0)), CloudShadowMap.Load(at + int3(1, 1, 0))), weight.x);
    return lerp(rows.xy, rows.zw, weight.y);
}

// Share of the direct sunlight that passes the clouds.
float CloudSunlight(float3 local)
{
    [branch] if (CloudShadowLight.w <= 0) return 1;
    float4 place = float4(local, 1);
    float3 position = float3(dot(place, CloudShadowX), dot(place, CloudShadowY), dot(place, CloudShadowZ));
    float radius = length(position);
    float base = CloudShadowSun.w;
    // Ground above the base looks back along its light. Light that passes over the base takes its lowest place.
    float b = dot(position, CloudShadowSun.xyz);
    float way = sqrt(max(0, b * b - dot(position, position) + base * base)) - b;
    float2 chart = CloudShadowPlace(normalize(position + CloudShadowSun.xyz * way));
    float2 away = abs(chart - CloudShadowCentre.xy);
    float level = min(CloudShadowLevel(max(away.x, away.y)), CLOUD_SHADOW_LEVELS - 1);
    float next = saturate(4 * frac(level) - 3);
    float2 light = CloudShadowSquare(chart, uint(level));
    [branch] if (next > 0) light = lerp(light, CloudShadowSquare(chart, uint(level) + 1), next);
    [branch] if (radius > base)
    {
        // The part of each layer that is left overhead. Clouds end at any height, so their shade fades evenly.
        float3 above = saturate((CloudShadowTops.xyz - radius) * CloudShadowThin.xyz);
        float lowest = min(light.x / max(light.y, 1.0 / 65535), 1);
        light.x = (1 - above.x * (1 - lowest)) * (1 - lerp(above.z, above.y, CloudShadowAxis.z) * (1 - light.y));
    }
    return 1 - CloudShadowLight.w * (1 - light.x);
}
#endif
#endif
