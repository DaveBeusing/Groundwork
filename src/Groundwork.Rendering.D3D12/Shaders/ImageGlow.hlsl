// Spreads the light of the linear scene color over five smaller images. ImageEffects.cs is the twin.
cbuffer ImageGlowConstants : register(b0)
{
    float2 InverseSource;
    float2 InverseTarget;
    float FixedExposure;
    uint Adapts;
};
Texture2D<float4> Source : register(t0);
ByteAddressBuffer Exposure : register(t2);
SamplerState LinearClamp : register(s0);

float3 Tap(float2 uv) { return min(max(Source.SampleLevel(LinearClamp, uv, 0).rgb, 0), 65504); }

// Adds one of thirteen taps, which together cover 36 pixels. With an exposure a bright tap counts less, so a single bright
// pixel does not flash while it moves.
void Add(inout float4 sum, float2 uv, float part, float exposure)
{
    float3 color = Tap(uv);
    part /= 1 + exposure * dot(color, float3(0.2126, 0.7152, 0.0722));
    sum += float4(color, 1) * part;
}

float4 Down(float2 uv, float exposure)
{
    float2 s = InverseSource;
    float4 sum = 0;
    Add(sum, uv, 0.125, exposure);
    [unroll] for (int index = 0; index < 4; index++)
    {
        float2 corner = float2((index & 1) * 2 - 1, (index >> 1) * 2 - 1);
        float2 edge = index < 2 ? float2(corner.x, 0) : float2(0, (index & 1) * 2 - 1);
        Add(sum, uv + corner * s, 0.125, exposure);
        Add(sum, uv + 2 * corner * s, 0.03125, exposure);
        Add(sum, uv + 2 * edge * s, 0.0625, exposure);
    }
    return float4(sum.rgb / sum.a, 1);
}

float4 ImageGlowFirstPS(float4 position : SV_Position) : SV_Target
{
    return Down(position.xy * InverseTarget, Adapts != 0 ? asfloat(Exposure.Load(4)) : FixedExposure);
}

float4 ImageGlowDownPS(float4 position : SV_Position) : SV_Target { return Down(position.xy * InverseTarget, 0); }

// The blend state mixes the larger image with this one.
float4 ImageGlowUpPS(float4 position : SV_Position) : SV_Target
{
    float2 uv = position.xy * InverseTarget;
    float3 color = 0;
    [unroll] for (int y = -1; y <= 1; y++)
    [unroll] for (int x = -1; x <= 1; x++)
        color += Tap(uv + float2(x, y) * InverseSource) * ((2 - abs(x)) * (2 - abs(y)) / 16.0);
    return float4(color, 1);
}
