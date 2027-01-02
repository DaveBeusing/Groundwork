// Map of the direct sunlight below the cloud layers. Each texel stands for a place on the lowest cloud base and holds the
// share of the light that reaches it: through all layers, and through those above the lowest one.
// CloudLayerField.SunlightThroughLayers is the twin. CloudShadow.hlsli reads the map.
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

RWTexture2D<unorm float2> CloudShadowOutput : register(u0);

float LightExit(float b, float squared, float radius)
{
    return max(0, sqrt(max(0, b * b - squared + radius * radius)) - b);
}

// Whether the image can show ground that reads this texel. CloudShadowView.Sees is the twin and explains the steps.
bool Seen(float3 position, float b, float squared, float size)
{
    float passing = squared - b * b;
    float top = CloudShadowSun.w * (1 + CloudShadowRange.y);
    float up = LightExit(b, squared, top);
    float way = max(0, passing < CloudShadowRange.z ? b - sqrt(max(0, CloudShadowRange.z - passing)) : 2 * b + up);
    float3 near = position - CloudShadowEye.xyz + CloudShadowSun.xyz * up;
    float3 far = position - CloudShadowEye.xyz - CloudShadowSun.xyz * way;
    float3 above = near + position * CloudShadowRange.y;
    float3 beyond = far + position * CloudShadowRange.y;
    bool seen = true;
    [unroll] for (uint side = 0; side < 4; side++)
    {
        float3 normal = CloudShadowSides[side].xyz;
        seen = seen && max(max(dot(normal, near), dot(normal, far)), max(dot(normal, above), dot(normal, beyond))) >= -CloudShadowEye.w - 3 * size;
    }
    return seen;
}

[numthreads(8, 8, 1)]
void CloudShadowCS(uint2 texel : SV_DispatchThreadID)
{
    uint square = texel.y / CLOUD_SHADOW_TEXELS;
    float size = CloudShadowCentre.z * (1u << square);
    uint2 inside = uint2(texel.x, texel.y % CLOUD_SHADOW_TEXELS);
    float2 place = (CloudShadowFirst(size) + inside) * size;
    // Nothing reads the middle of a square where a finer one serves. Two texels are left for the filter.
    float2 away = abs(place - CloudShadowCentre.xy);
    [branch] if (CloudShadowLevel(max(away.x, away.y) + 2 * size) < square - 0.25) return;
    float3 sun = CloudShadowSun.xyz;
    float3 position = CloudShadowDirection(place) * CloudShadowSun.w;
    float b = dot(position, sun);
    float squared = dot(position, position);
    // Mountains far behind the last square read its border, wherever they lie.
    bool border = square == CLOUD_SHADOW_LEVELS - 1 && (any(inside < 2) || any(inside >= CLOUD_SHADOW_TEXELS - 2));
    // Every other texel out of sight keeps an old value that nothing reads.
    [branch] if (!border && !Seen(position, b, squared, size)) return;
    float level = sqrt(max(0, 1 - b * b / squared));
    float depth = 0;
    // The shade ignores the detail: it would let the map jump in the wind and cost a lookup more.
    CloudLayerConstants stack = CloudStack;
    stack.Common.w = 0;
    float upper = 0;
    // The lowest layer comes last, so the sum before it serves ground above it.
    [unroll] for (uint turn = 1; turn <= CLOUD_LAYER_COUNT; turn++)
    {
        uint layer = turn % CLOUD_LAYER_COUNT;
        if (layer == 0) upper = depth;
        float4 shell = stack.Shell[layer];
        [branch] if (shell.z > 0)
        {
            float start = squared < shell.x * shell.x ? LightExit(b, squared, shell.x) : 0;
            float way = LightExit(b, squared, shell.x + shell.y) - start;
            float stride = way / clamp(ShadowSamplesPerCell * level * way * shell.w, ShadowSamples, MaximumShadowSamples);
            // The last step ends at the top, so neighbours with one sample more differ by nothing.
            [loop] for (float from = 0; way - from > 0.001 * stride && depth < DarkDepth; from += stride)
            {
                float covered = min(stride, way - from);
                depth += CloudLayerDensity(stack, CloudColumns, layer, position + sun * (start + from + 0.5 * covered),
                    CLOUD_SMOOTH, level * stride) * shell.z * covered;
            }
        }
    }
    // Light that droplets turn by a small angle still counts as direct: one minus the square of their asymmetry 0.85.
    CloudShadowOutput[texel] = exp(-0.2775 * float2(depth, upper));
}
