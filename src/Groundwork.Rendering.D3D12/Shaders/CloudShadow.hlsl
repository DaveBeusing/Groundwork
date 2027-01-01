// Map of the direct sunlight below the cloud layers. Each texel stands for a place on the lowest cloud base and holds the
// share of the light that reaches it. CloudLayerField.SunlightThroughLayers is the twin. CloudShadow.hlsli reads the map.
#define OPTICAL_COMPOSITE 1
#define CLOUD_SHADOW_WRITE 1
#include "Sky.hlsl"
#include "CloudShadow.hlsli"

// At least for the height of a layer. A low sun crosses many cells and needs more.
static const float ShadowSamples = 12;
static const float MaximumShadowSamples = 40;
static const float ShadowSamplesPerCell = 16;
// Less than one step of the map passes here.
static const float DarkDepth = 24;

RWTexture2D<unorm float> CloudShadowOutput : register(u0);

float LightExit(float b, float squared, float radius)
{
    return max(0, sqrt(max(0, b * b - squared + radius * radius)) - b);
}

[numthreads(8, 8, 1)]
void CloudShadowCS(uint2 texel : SV_DispatchThreadID)
{
    uint square = texel.y / CLOUD_SHADOW_TEXELS;
    float size = CloudShadowCentre.z * (1u << square);
    float2 place = (CloudShadowFirst(size) + float2(texel.x, texel.y % CLOUD_SHADOW_TEXELS)) * size;
    // Nothing reads the middle of a square where a finer one serves. Two texels are left for the filter.
    float2 away = abs(place - CloudShadowCentre.xy);
    [branch] if (CloudShadowLevel(max(away.x, away.y) + 2 * size) < square - 0.25) return;
    float3 sun = CloudShadowSun.xyz;
    float3 position = CloudShadowDirection(place) * CloudShadowSun.w;
    float b = dot(position, sun);
    float squared = dot(position, position);
    float level = sqrt(max(0, 1 - b * b / squared));
    float depth = 0;
    [unroll] for (uint layer = 0; layer < CLOUD_LAYER_COUNT; layer++)
    {
        float4 shell = CloudStack.Shell[layer];
        [branch] if (shell.z > 0)
        {
            float start = squared < shell.x * shell.x ? LightExit(b, squared, shell.x) : 0;
            float way = LightExit(b, squared, shell.x + shell.y) - start;
            float stride = way / clamp(ShadowSamplesPerCell * level * way * shell.w, ShadowSamples, MaximumShadowSamples);
            // The last step ends at the top, so neighbours with one sample more differ by nothing.
            [loop] for (float from = 0; way - from > 0.001 * stride && depth < DarkDepth; from += stride)
            {
                float covered = min(stride, way - from);
                depth += CloudLayerDensity(CloudStack, CloudColumns, layer, position + sun * (start + from + 0.5 * covered),
                    true, level * stride) * shell.z * covered;
            }
        }
    }
    // Light that droplets turn by a small angle still counts as direct: one minus the square of their asymmetry 0.85.
    CloudShadowOutput[texel] = exp(-0.2775 * depth);
}
