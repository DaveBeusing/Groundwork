// Less light from the sky in corners and gaps, from the scene depth alone. The class AmbientOcclusion is the CPU reference
// and explains the steps.
cbuffer OcclusionFrame : register(b0)
{
    float2 Ray;
    float DepthOffset;
    float DepthScale;
    float3 Sun;
    float Strength;
    float AmbientLight;
    float DirectLight;
    float Radius;
    float RadiusPixels;
    float MaximumPixels;
    float FogStart;
    float FogScale;
    float FogOpacity;
    int2 Size;
    float2 InverseSize;
    float EyeRange; // 0 for the sun
};
Texture2D<float> SceneDepth : register(t0);
Texture2D<float2> Visibility : register(t1); // And the view depth it belongs to.
SamplerState Nearest : register(s0);

static const uint Samples = 8;
static const float FadeStart = 40;
static const float FadeEnd = 80;
static const float Gain = 3.5;
static const float SunlitShare = 0.5;
static const float Bias = 0.01;
static const float BiasPerMeter = 0.002;
static const float EdgeMeters = 0.05;
static const float EdgePerMeter = 0.02;
static const float FarthestDepth = 1e4; // A target with 16 bits holds this.
static const float OtherDepth = 0.01; // Weight of a value at another depth. It counts only without one at the same depth.
static const float Tau = 6.28318531;
static const float Pattern[16] = { 0, 8, 2, 10, 12, 4, 14, 6, 3, 11, 1, 9, 15, 7, 13, 5 };
// Five turns with eight steps. The distance from the middle grows with the power of 1.5.
static const float2 Spiral[Samples] =
{
    float2(1, 0) * 0.015625,
    float2(-0.70710678, -0.70710678) * 0.0811898816,
    float2(0, 1) * 0.174692811,
    float2(0.70710678, -0.70710678) * 0.28937905,
    float2(-1, 0) * 0.421875,
    float2(0.70710678, 0.70710678) * 0.570044886,
    float2(0, -1) * 0.732377603,
    float2(-0.70710678, 0.70710678) * 0.907730472,
};

float4 OcclusionVS(uint id : SV_VertexID) : SV_Position
{
    return float4(float2((id << 1) & 2, id & 2) * float2(2, -2) + float2(-1, 1), 0, 1);
}

float ViewDepth(float depth)
{
    return depth < 1 ? DepthOffset / (DepthScale - depth) : 1e6;
}

float3 Position(int2 pixel)
{
    pixel = clamp(pixel, 0, Size - 1);
    float2 screen = (2 * (pixel + 0.5) * InverseSize - 1) * float2(1, -1);
    return float3(screen * Ray, 1) * ViewDepth(SceneDepth.Load(int3(pixel, 0)));
}

// Outside of the image lies the edge pixel again. Its difference is zero in every axis and says nothing.
float3 Nearer(float3 first, float3 second)
{
    return !any(second) || (any(first) && abs(first.z) < abs(second.z)) ? first : second;
}

float Smooth(float value)
{
    return value * value * (3 - 2 * value);
}

// The target has half the width and height. Each value belongs to the upper left pixel of its four.
float2 OcclusionPS(float4 position : SV_Position) : SV_Target
{
    int2 place = int2(position.xy);
    int2 pixel = 2 * place;
    float3 middle = Position(pixel);
    if (!(middle.z < FadeEnd))
        return float2(1, min(middle.z, FarthestDepth));
    float3 across = Nearer(Position(pixel + int2(1, 0)) - middle, middle - Position(pixel - int2(1, 0)));
    float3 down = Nearer(Position(pixel + int2(0, 1)) - middle, middle - Position(pixel - int2(0, 1)));
    float3 normal = cross(across, down);
    normal *= (dot(normal, middle) > 0 ? -1 : 1) / max(length(normal), 1e-20);

    float turnSin, turnCos;
    sincos(Pattern[(place.y & 3) * 4 + (place.x & 3)] * (Tau / 16), turnSin, turnCos);
    float pixels = min(RadiusPixels / middle.z, MaximumPixels);
    float bias = Bias + BiasPerMeter * middle.z;
    float sum = 0;
    [unroll]
    for (uint index = 0; index < Samples; index++)
    {
        float2 arm = Spiral[index] * pixels;
        float2 offset = float2(arm.x * turnCos - arm.y * turnSin, arm.x * turnSin + arm.y * turnCos);
        float3 toward = Position(int2(floor(pixel + 0.5 + offset))) - middle;
        float squared = dot(toward, toward);
        sum += max(1 - squared / (Radius * Radius), 0) * max(dot(toward, normal) - bias, 0) / sqrt(squared + 1e-4);
    }
    float direct = DirectLight * saturate(dot(normal, Sun));
    if (EyeRange > 0)
        direct *= EyeRange * EyeRange / (EyeRange * EyeRange + dot(middle, middle));
    float ambient = AmbientLight / max(AmbientLight + direct, 1e-6);
    float fog = FogOpacity * saturate((middle.z - FogStart) * FogScale);
    float visibility = 1 - saturate(sum * (Gain / Samples)) * Strength * lerp(SunlitShare, 1, ambient) *
        (1 - Smooth(saturate((middle.z - FadeStart) / (FadeEnd - FadeStart)))) * (1 - fog);
    return float2(visibility, middle.z);
}

// The blend multiplies the scene with this. Scene color alpha carries the point source mark of the sky and stays.
float4 OcclusionApplyPS(float4 position : SV_Position) : SV_Target
{
    int2 pixel = int2(position.xy);
    float middle = ViewDepth(SceneDepth.Load(int3(pixel, 0)));
    if (!(middle < FadeEnd))
        discard;
    float weights = 0, sum = 0;
    int2 places = (Size + 1) >> 1;
    float2 texel = 1.0 / places;
    // At the edge of the image, the pattern moves inwards and stays complete.
    int2 first = min(max((pixel >> 1) + (pixel & 1) - 1, 1), places - 3);
    // Each gather at the corner of four pixels takes all of them, so four gathers cover the pattern.
    [unroll]
    for (int corner = 0; corner < 4; corner++)
    {
        float2 place = (first + int2(corner & 1, corner >> 1) * 2) * texel;
        float4 weight = max(1 - abs(Visibility.GatherGreen(Nearest, place) - middle) / (EdgeMeters + EdgePerMeter * middle), OtherDepth);
        weights += dot(weight, 1);
        sum += dot(weight, Visibility.GatherRed(Nearest, place));
    }
    return float4((sum / weights).xxx, 1);
}
