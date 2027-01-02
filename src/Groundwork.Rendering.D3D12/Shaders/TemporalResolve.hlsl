// Mean of many frames that sample the scene at different places inside the pixel. The class TemporalAntialiasing is the CPU
// reference and explains the steps.
cbuffer TemporalResolveFrame : register(b0)
{
    float4 AcrossRow;
    float4 DownRow;
    float4 DepthRow;
    float DepthScale;
    float InverseDepthOffset;
    float Exposure;
    uint UsesHistory;
    int2 Size;
    float2 InverseSize;
};
Texture2D<float4> SceneColor : register(t0);
Texture2D<float> SceneDepth : register(t1);
Texture2D<float4> History : register(t2);
SamplerState LinearClamp : register(s0);

static const float NewShare = 0.1;
static const float MaximumColor = 65504;

float4 TemporalVS(uint id : SV_VertexID) : SV_Position
{
    return float4(float2((id << 1) & 2, id & 2) * float2(2, -2) + float2(-1, 1), 0, 1);
}

// max(NaN, 0) is zero in HLSL, so an invalid value cannot stay in the history.
float3 Shown(float3 color)
{
    float3 exposed = min(max(color, 0), MaximumColor) * Exposure;
    return exposed / (1 + max(exposed.r, max(exposed.g, exposed.b)));
}

float3 Linear(float3 shown)
{
    return min(shown / (max(1 - max(shown.r, max(shown.g, shown.b)), 1e-6) * Exposure), MaximumColor);
}

float3 Sampled(float2 place) { return History.SampleLevel(LinearClamp, place * InverseSize, 0).rgb; }

float3 LastImage(float2 place)
{
    float2 center = floor(place - 0.5) + 0.5;
    float2 f = place - center;
    float2 w0 = f * (-0.5 + f * (1 - 0.5 * f));
    float2 w1 = 1 + f * f * (-2.5 + 1.5 * f);
    float2 w2 = f * (0.5 + f * (2 - 1.5 * f));
    float2 w3 = f * f * (-0.5 + 0.5 * f);
    float2 inner = w1 + w2;
    float2 middle = center + w2 / inner;
    float2 before = center - 1;
    float2 after = center + 2;
    float3 value = Sampled(middle) * (inner.x * inner.y) +
        Sampled(float2(middle.x, before.y)) * (inner.x * w0.y) + Sampled(float2(middle.x, after.y)) * (inner.x * w3.y) +
        Sampled(float2(before.x, middle.y)) * (w0.x * inner.y) + Sampled(float2(after.x, middle.y)) * (w3.x * inner.y);
    return value / (inner.x * inner.y + inner.x * (w0.y + w3.y) + inner.y * (w0.x + w3.x));
}

float4 TemporalResolvePS(float4 position : SV_Position) : SV_Target
{
    int2 pixel = int2(position.xy);
    float4 source = SceneColor.Load(int3(pixel, 0));
    source.rgb = min(max(source.rgb, 0), MaximumColor);
    [branch] if (UsesHistory == 0 || source.a > 1)
        return source;
    float3 sum = 0;
    float3 squares = 0;
    float3 low = 2;
    float3 high = -1;
    float nearest = 1;
    [unroll] for (int y = -1; y <= 1; y++)
    [unroll] for (int x = -1; x <= 1; x++)
    {
        int3 texel = int3(clamp(pixel + int2(x, y), 0, Size - 1), 0);
        float3 value = Shown(SceneColor.Load(texel).rgb);
        sum += value;
        squares += value * value;
        low = min(low, value);
        high = max(high, value);
        nearest = min(nearest, SceneDepth.Load(texel));
    }
    float4 point4 = float4(float2(pixel) + 0.5, 1, nearest < 1 ? (DepthScale - nearest) * InverseDepthOffset : 0);
    float distance = dot(DepthRow, point4);
    float2 place = float2(dot(AcrossRow, point4), dot(DownRow, point4)) / distance;
    [branch] if (!(distance > 0 && all(place >= 0) && all(place <= float2(Size))))
        return source;

    float3 mean = sum / 9;
    float3 deviation = sqrt(max(squares / 9 - mean * mean, 0));
    float3 old = Shown(LastImage(place));
    old = min(max(old, max(low, mean - deviation)), min(high, mean + deviation));
    return float4(Linear(lerp(old, Shown(source.rgb), NewShare)), source.a);
}
