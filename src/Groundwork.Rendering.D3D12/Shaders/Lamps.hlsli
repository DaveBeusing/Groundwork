// Light of the lamps near a pixel. RenderLampGrid.cs writes the buffer and holds the CPU reference.
#ifndef LAMPS_INCLUDED
#define LAMPS_INCLUDED

// A frame without lamps has an empty view, which reads as zero.
ByteAddressBuffer Lamps : register(t2, space2);

#define LAMP_COLUMNS 16
#define LAMP_ROWS 9
#define LAMP_SLICES 24
#define LAMP_MASK_WORDS 8
#define LAMP_MASKS 32
#define LAMP_FIRST (LAMP_MASKS + (LAMP_COLUMNS + LAMP_ROWS + LAMP_SLICES) * LAMP_MASK_WORDS * 4)
#define LAMP_BYTES 48

bool LampsShine() { return Lamps.Load(0) != 0; }

// Light on a surface that stands square to it, and the way to the lamp.
float3 LampColor(uint lamp, float3 local, out float3 toLight)
{
    uint at = LAMP_FIRST + lamp * LAMP_BYTES;
    float4 place = asfloat(Lamps.Load4(at));
    float4 color = asfloat(Lamps.Load4(at + 16));
    float4 cone = asfloat(Lamps.Load4(at + 32));
    float3 away = place.xyz - local;
    float squared = dot(away, away);
    float share = squared * place.w;
    float window = saturate(1 - share * share);
    toLight = away * rsqrt(max(squared, 0.000001));
    float inside = saturate(cone.w - color.w * dot(toLight, cone.xyz));
    return color.rgb * (window * window * inside * inside / max(squared, 0.01));
}

// Without LAMP_BRDF the result is the light, which the caller multiplies by the color of the surface. With it the result
// is the reflected light.
float3 LampLight(float2 pixel, float depth, float3 local, float3 normal
#if defined(LAMP_BRDF)
    , float3 geometricNormal, float3 view, float3 baseColor, float metallic, float roughness
#endif
)
{
    float3 light = 0;
    [branch] if (LampsShine())
    {
        float2 slices = asfloat(Lamps.Load2(4));
        float2 tiles = asfloat(Lamps.Load2(16));
        uint column = (uint)clamp(pixel.x * tiles.x, 0, LAMP_COLUMNS - 1);
        uint row = LAMP_COLUMNS + (uint)clamp(pixel.y * tiles.y, 0, LAMP_ROWS - 1);
        uint slice = LAMP_COLUMNS + LAMP_ROWS +
            (depth <= 0.5 ? 0 : (uint)clamp(log2(depth) * slices.x + slices.y, 0, LAMP_SLICES - 1));
        uint3 sets = LAMP_MASKS + uint3(column, row, slice) * (LAMP_MASK_WORDS * 4);
        [loop] for (uint word = 0; word < LAMP_MASK_WORDS; word++)
        {
            uint bits = Lamps.Load(sets.x + word * 4) & Lamps.Load(sets.y + word * 4) & Lamps.Load(sets.z + word * 4);
            [loop] while (bits != 0)
            {
                uint lamp = word * 32 + firstbitlow(bits);
                bits &= bits - 1;
                float3 toLight;
                float3 color = LampColor(lamp, local, toLight);
                float normalLight = saturate(dot(normal, toLight));
#if defined(LAMP_BRDF)
                float normalView = saturate(dot(normal, view));
                // A mapped normal must not show a lamp behind the face.
                [branch] if (normalLight > 0 && normalView > 0 && any(color > 0) && dot(geometricNormal, toLight) > 0 && dot(geometricNormal, view) > 0)
                    light += EvaluateDirectBrdf(normal, view, normalLight, normalView, baseColor, metallic, roughness, toLight) *
                        color * normalLight;
#else
                light += color * normalLight;
#endif
            }
        }
    }
    // White in every exposure, and small enough for the half floats of the scene.
    return min(light, 4096);
}
#endif
