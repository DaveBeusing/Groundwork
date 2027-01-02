// Light of the lamps near a pixel. RenderLampGrid.cs writes the buffer and holds the CPU reference.
#ifndef LAMPS_INCLUDED
#define LAMPS_INCLUDED

// A frame without lamps has an empty view, which reads as zero.
ByteAddressBuffer Lamps : register(t2, space2);
// A row for each lamp with a shadow and a square for each face of the cube around it. RenderLampShadow.cs is the twin.
Texture2D<float> LampShadows : register(t3, space2);

#define LAMP_COLUMNS 16
#define LAMP_ROWS 9
#define LAMP_SLICES 24
#define LAMP_MASK_WORDS 8
#define LAMP_MASKS 32
#define LAMP_FIRST (LAMP_MASKS + (LAMP_COLUMNS + LAMP_ROWS + LAMP_SLICES) * LAMP_MASK_WORDS * 4)
#define LAMP_BYTES 48
#define LAMP_SHADOWS (LAMP_FIRST + 256 * LAMP_BYTES)
// White in every exposure, and small enough for the half floats of the scene.
#define LAMP_BRIGHTEST 4096
#define LAMP_SHADOW_EDGE 512
#define LAMP_SHADOW_SCALE (1 - 4.0 / LAMP_SHADOW_EDGE)

bool LampsShine() { return Lamps.Load(0) != 0; }

// Light on a surface that stands square to it, and the way to the lamp.
float3 LampColor(uint lamp, float3 local, out float3 away, out float3 toLight)
{
    uint at = LAMP_FIRST + lamp * LAMP_BYTES;
    float4 place = asfloat(Lamps.Load4(at));
    float4 color = asfloat(Lamps.Load4(at + 16));
    float4 cone = asfloat(Lamps.Load4(at + 32));
    away = place.xyz - local;
    float squared = dot(away, away);
    float share = squared * place.w;
    float window = saturate(1 - share * share);
    toLight = away * rsqrt(max(squared, 0.000001));
    float inside = saturate(cone.w - color.w * dot(toLight, cone.xyz));
    return color.rgb * (window * window * inside * inside / max(squared, 0.01));
}

// Share of the light that reaches a point whose way to the lamp is given.
float LampVisibility(uint lamp, uint4 lamps, float3 away, float3 normal)
{
    bool4 rows = lamps == lamp;
    if (!any(rows))
        return 1;
    uint row = rows.x ? 0 : rows.y ? 1 : rows.z ? 2 : 3;
    float3 place = -away;
    float3 size = abs(place);
    // The filter takes texels up to one and a half away on both axes. A plane does not shade itself when it is lifted along its
    // normal by that reach times the parts of the normal across the axis of the face. The two largest parts serve every face,
    // also where the lift leads to the next one. RenderLampShadow.Lift is the twin.
    float texel = 2 * max(max(size.x, size.y), size.z) / (LAMP_SHADOW_EDGE * LAMP_SHADOW_SCALE);
    float3 parts = abs(normal);
    place += normal * (texel * 1.7 * (parts.x + parts.y + parts.z - min(parts.x, min(parts.y, parts.z))) + 0.002);
    size = abs(place);
    uint axis = size.x >= size.y && size.x >= size.z ? 0 : size.y >= size.z ? 1 : 2;
    float3 turned = axis == 0 ? place.xyz : axis == 1 ? place.yzx : place.zxy;
    float reach = max(abs(turned.x), 0.000001);
    float depth = asfloat(Lamps.Load(LAMP_SHADOWS + 16 + row * 4)) + asfloat(Lamps.Load(LAMP_SHADOWS + 32 + row * 4)) / reach;
    float2 pixel = (turned.yz * (LAMP_SHADOW_SCALE / reach) * float2(0.5, -0.5) + 0.5) * LAMP_SHADOW_EDGE;
    // Three by three texels with the weights of a quadratic spline, which add up to one.
    float2 first = floor(pixel);
    float2 part = pixel - first;
    float3 across = float3(0.5 * (1 - part.x) * (1 - part.x), 0.5 + part.x - part.x * part.x, 0.5 * part.x * part.x);
    float3 down = float3(0.5 * (1 - part.y) * (1 - part.y), 0.5 + part.y - part.y * part.y, 0.5 * part.y * part.y);
    int2 corner = int2(first) - 1 + int2((axis * 2 + (turned.x < 0 ? 1 : 0)) * LAMP_SHADOW_EDGE, row * LAMP_SHADOW_EDGE);
    float light = 0;
    [unroll] for (int y = 0; y < 3; y++)
    {
        float3 depths = float3(LampShadows.Load(int3(corner + int2(0, y), 0)), LampShadows.Load(int3(corner + int2(1, y), 0)),
            LampShadows.Load(int3(corner + int2(2, y), 0)));
        light += down[y] * dot(across, step(depth, depths));
    }
    return light;
}

// The first words of the three sets that hold the lamps of a cell.
uint3 LampSets(float2 pixel, float depth)
{
    float2 slices = asfloat(Lamps.Load2(4));
    float2 tiles = asfloat(Lamps.Load2(16));
    uint column = (uint)clamp(pixel.x * tiles.x, 0, LAMP_COLUMNS - 1);
    uint row = LAMP_COLUMNS + (uint)clamp(pixel.y * tiles.y, 0, LAMP_ROWS - 1);
    uint slice = LAMP_COLUMNS + LAMP_ROWS +
        (depth <= 0.5 ? 0 : (uint)clamp(log2(depth) * slices.x + slices.y, 0, LAMP_SLICES - 1));
    return LAMP_MASKS + uint3(column, row, slice) * (LAMP_MASK_WORDS * 4);
}

uint LampBits(uint3 sets, uint word)
{
    return Lamps.Load(sets.x + word * 4) & Lamps.Load(sets.y + word * 4) & Lamps.Load(sets.z + word * 4);
}

// The lamps in the rows of the atlas. It is a number that no lamp has, when none casts a shadow.
uint4 LampShadowRows() { return Lamps.Load(12) != 0 ? Lamps.Load4(LAMP_SHADOWS) : 0xffffffff; }

// The normal of the face places the shadow. Without LAMP_BRDF the result is the light, which the caller multiplies by the color of the surface. With it the result
// is the reflected light.
float3 LampLight(float2 pixel, float depth, float3 local, float3 normal, float3 geometricNormal
#if defined(LAMP_BRDF)
    , float3 view, float3 baseColor, float metallic, float roughness
#endif
)
{
    float3 light = 0;
    [branch] if (LampsShine())
    {
        uint4 shadows = LampShadowRows();
        uint3 sets = LampSets(pixel, depth);
        [loop] for (uint word = 0; word < LAMP_MASK_WORDS; word++)
        {
            uint bits = LampBits(sets, word);
            [loop] while (bits != 0)
            {
                uint lamp = word * 32 + firstbitlow(bits);
                bits &= bits - 1;
                float3 away, toLight;
                float3 color = LampColor(lamp, local, away, toLight);
                float normalLight = saturate(dot(normal, toLight));
#if defined(LAMP_BRDF)
                float normalView = saturate(dot(normal, view));
                // A mapped normal must not show a lamp behind the face.
                [branch] if (normalLight > 0 && normalView > 0 && any(color > 0) && dot(geometricNormal, toLight) > 0 && dot(geometricNormal, view) > 0)
                    light += LampVisibility(lamp, shadows, away, geometricNormal) *
                        EvaluateDirectBrdf(normal, view, normalLight, normalView, baseColor, metallic, roughness, toLight) *
                        color * normalLight;
#else
                [branch] if (normalLight > 0 && any(color > 0))
                    light += color * (normalLight * LampVisibility(lamp, shadows, away, geometricNormal));
#endif
            }
        }
    }
    return min(light, LAMP_BRIGHTEST);
}
#endif
