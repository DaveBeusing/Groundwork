// The only exposure, tone curve and sRGB encode of the scene color route.
cbuffer SceneOutputConstants : register(b0)
{
    float2 InverseExtent;
    float Exposure;
    uint SmoothEdges;
    float2 Scale; // scene pixels per output pixel
#ifdef IMAGE_EFFECTS
    float GlowShare;
    float DitherScale;
    uint Adapts;
#endif
};
Texture2D<float4> SceneColor : register(t0);
#ifdef IMAGE_EFFECTS
Texture2D<float4> GlowColor : register(t1);
ByteAddressBuffer AdaptedExposure : register(t2);
static float3 Glow;
static float FrameExposure;
#endif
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
#ifdef IMAGE_EFFECTS
    color = ToneMap(min(max(lerp(min(max(color, 0), 65504), Glow, GlowShare) * FrameExposure, 0), 65504));
#else
    color = ToneMap(min(max(color * Exposure, 0), 65504));
#endif
    float3 curve = 1.055 * pow(max(color, 0.0031308), 1 / 2.4) - 0.055;
    return lerp(curve, color * 12.92, step(color, 0.0031308));
}

float3 Fetch(int2 pixel, int2 extent) { return Encode(SceneColor.Load(int3(clamp(pixel, 0, extent - 1), 0)).rgb); }

float3 Filtered(float2 uv) { return Encode(SceneColor.SampleLevel(LinearClamp, uv, 0).rgb); }

float Luma(float3 color) { return dot(color, float3(0.299, 0.587, 0.114)); }

// Enlarges a smaller scene on encoded values, so bright pixels do not spread. Catmull-Rom keeps detail sharper than
// the linear filter. The four nearest texels bound the result, because its negative lobes would ring at edges.
float4 Enlarged(float2 position)
{
    int2 extent = int2(round(1 / InverseExtent));
    float2 scene = position * Scale;
    float2 center = floor(scene - 0.5) + 0.5;
    float2 f = scene - center;
    int2 corner = int2(floor(center)); // -1 before the first texel center
    float4 sources[4];
    float3 colors[4];
    float marker = 0;
    [unroll] for (int index = 0; index < 4; index++)
    {
        sources[index] = SceneColor.Load(int3(clamp(corner + int2(index & 1, index >> 1), 0, extent - 1), 0));
        colors[index] = Encode(sources[index].rgb);
        marker = max(marker, sources[index].a);
    }
    float4 weights = float4((1 - f.x) * (1 - f.y), f.x * (1 - f.y), (1 - f.x) * f.y, f.x * f.y);
    float alpha = dot(weights, min(float4(sources[0].a, sources[1].a, sources[2].a, sources[3].a), 1));
    float3 low = min(min(colors[0], colors[1]), min(colors[2], colors[3]));
    float3 high = max(max(colors[0], colors[1]), max(colors[2], colors[3]));
    [branch] if (all(high - low < 1.0 / 512))
        return float4(colors[0] * weights.x + colors[1] * weights.y + colors[2] * weights.z + colors[3] * weights.w, alpha);

    float2 w0 = f * (-0.5 + f * (1 - 0.5 * f));
    float2 w1 = 1 + f * f * (-2.5 + 1.5 * f);
    float2 w2 = f * (0.5 + f * (2 - 1.5 * f));
    float2 w3 = f * f * (-0.5 + 0.5 * f);
    float2 inner = w1 + w2;
    float2 offset = w2 / inner;
    float2 uvInner = (center + offset) * InverseExtent;
    float2 uvBefore = (center - 1) * InverseExtent;
    float2 uvAfter = (center + 2) * InverseExtent;
    // The inner tap needs only the four loaded texels. Blending them after encoding keeps a bright edge in place.
    // The four corner taps have almost no weight.
    float3 middle = lerp(lerp(colors[0], colors[1], offset.x), lerp(colors[2], colors[3], offset.x), offset.y);
    float3 color = middle * (inner.x * inner.y) +
        Filtered(float2(uvInner.x, uvBefore.y)) * (inner.x * w0.y) + Filtered(float2(uvInner.x, uvAfter.y)) * (inner.x * w3.y) +
        Filtered(float2(uvBefore.x, uvInner.y)) * (w0.x * inner.y) + Filtered(float2(uvAfter.x, uvInner.y)) * (w3.x * inner.y);
    float weight = inner.x * inner.y + inner.x * (w0.y + w3.y) + inner.y * (w0.x + w3.x);
    color = clamp(color / weight, low, high);
    [branch] if (SmoothEdges == 0 || marker > 1)
        return float4(color, alpha);

    // The same edge filter as below. The four nearest texels are its corners.
    float northWest = Luma(colors[0]), northEast = Luma(colors[1]), southWest = Luma(colors[2]), southEast = Luma(colors[3]);
    float darkest = min(min(northWest, northEast), min(southWest, southEast));
    float brightest = max(max(northWest, northEast), max(southWest, southEast));
    [branch] if (brightest - darkest < max(1.0 / 24, brightest * 0.125))
        return float4(color, alpha);
    float2 direction = float2(southWest + southEast - northWest - northEast, northWest + southWest - northEast - southEast);
    float bias = max((northWest + northEast + southWest + southEast) * (0.25 / 8), 1.0 / 128);
    direction = clamp(direction / (min(abs(direction.x), abs(direction.y)) + bias), -8, 8) * InverseExtent;
    float2 uv = scene * InverseExtent;
    float3 narrow = 0.5 * (Filtered(uv - direction / 6) + Filtered(uv + direction / 6));
    float3 wide = 0.5 * narrow + 0.25 * (Filtered(uv - 0.5 * direction) + Filtered(uv + 0.5 * direction));
    float wideLuma = Luma(wide);
    return float4(wideLuma < darkest || wideLuma > brightest ? narrow : wide, alpha);
}

float4 SceneOutputPS(SceneOutputVertex input) : SV_Target
{
    [branch] if (any(Scale != 1))
        return Enlarged(input.Position.xy);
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

#ifdef IMAGE_EFFECTS
// The steps of RenderImage around the same pass. ImageEffects.cs is the twin.
float4 SceneOutputImagePS(SceneOutputVertex input) : SV_Target
{
    Glow = 0;
    [branch] if (GlowShare > 0)
        Glow = GlowColor.SampleLevel(LinearClamp, input.Position.xy * Scale * InverseExtent, 0).rgb;
    FrameExposure = Adapts != 0 ? asfloat(AdaptedExposure.Load(4)) : Exposure;
    float4 color = SceneOutputPS(input);
    // Less than half a step to either side, so values on a step stay there. Each channel gets noise of its own.
    float3 noise = frac(52.9829189 * frac(dot(floor(input.Position.xy), float2(0.06711056, 0.00583715)) + float3(0, 0.37, 0.71)));
    color.rgb = saturate(color.rgb + (noise - 0.5) * DitherScale);
    return color;
}
#endif
