// The only exposure, tone curve and sRGB encode of the scene color route.
cbuffer SceneOutputConstants : register(b0)
{
    float2 InverseExtent;
    float Exposure;
    uint SmoothEdges;
};
Texture2D<float4> SceneColor : register(t0);
SamplerState LinearClamp : register(s0);

struct SceneOutputVertex
{
    float4 Position : SV_Position;
};

SceneOutputVertex SceneOutputVS(uint id : SV_VertexID)
{
    SceneOutputVertex vertex;
    float2 corner = float2((id << 1) & 2, id & 2);
    vertex.Position = float4(corner * float2(2, -2) + float2(-1, 1), 0, 1);
    return vertex;
}

// Linear up to the shoulder, so ordinary albedo keeps its value and hue. Brighter peaks approach one
// with a continuous slope and lose saturation. GpuDevice.EncodeSceneColor is the CPU reference.
float3 ToneMap(float3 color)
{
    const float shoulder = 0.8;
    const float range = 1 - shoulder;
    float peak = max(color.r, max(color.g, color.b));
    if (peak <= shoulder)
        return color;
    float mapped = 1 - range * range / (peak - shoulder + range);
    float white = 1 - 1 / (0.15 * (peak - mapped) + 1);
    return lerp(color * (mapped / peak), mapped, white);
}

float3 Encode(float3 color)
{
    // max(NaN, 0) is zero in HLSL.
    color = ToneMap(min(max(color * Exposure, 0), 65504));
    float3 curve = 1.055 * pow(max(color, 0.0031308), 1 / 2.4) - 0.055;
    return lerp(curve, color * 12.92, step(color, 0.0031308));
}

float3 Fetch(int2 pixel, int2 extent) { return Encode(SceneColor.Load(int3(clamp(pixel, 0, extent - 1), 0)).rgb); }

float3 Filtered(float2 uv) { return Encode(SceneColor.SampleLevel(LinearClamp, uv, 0).rgb); }

float Luma(float3 color) { return dot(color, float3(0.299, 0.587, 0.114)); }

float4 SceneOutputPS(SceneOutputVertex input) : SV_Target
{
    int2 pixel = int2(input.Position.xy);
    int2 extent = int2(round(1 / InverseExtent));
    float4 source = SceneColor.Load(int3(pixel, 0));
    float3 center = Encode(source.rgb);
    // The sky marks point sources with alpha two. They are not edges and must stay sharp.
    float alpha = min(source.a, 1);
    [branch] if (SmoothEdges == 0 || source.a > 1)
        return float4(center, alpha);

    // Short directional edge filter on encoded values (FXAA family). Flat regions stay exact.
    float middle = Luma(center);
    float northWest = Luma(Fetch(pixel + int2(-1, -1), extent));
    float northEast = Luma(Fetch(pixel + int2(1, -1), extent));
    float southWest = Luma(Fetch(pixel + int2(-1, 1), extent));
    float southEast = Luma(Fetch(pixel + int2(1, 1), extent));
    float low = min(middle, min(min(northWest, northEast), min(southWest, southEast)));
    float high = max(middle, max(max(northWest, northEast), max(southWest, southEast)));
    [branch] if (high - low < max(1.0 / 24, high * 0.125))
        return float4(center, alpha);

    float2 direction = float2(southWest + southEast - northWest - northEast,
        northWest + southWest - northEast - southEast);
    float bias = max((northWest + northEast + southWest + southEast) * (0.25 / 8), 1.0 / 128);
    direction = clamp(direction / (min(abs(direction.x), abs(direction.y)) + bias), -8, 8) * InverseExtent;
    float2 uv = input.Position.xy * InverseExtent;
    float3 inner = 0.5 * (Filtered(uv - direction / 6) + Filtered(uv + direction / 6));
    float3 wide = 0.5 * inner + 0.25 * (Filtered(uv - 0.5 * direction) + Filtered(uv + 0.5 * direction));
    float wideLuma = Luma(wide);
    return float4(wideLuma < low || wideLuma > high ? inner : wide, alpha);
}
