// Drops that breaking waves throw up. WaterSpray places the clouds on the CPU.
#include "CloudShadow.hlsli"

static const uint MaximumPuffs = 512;

cbuffer SprayFrame : register(b0)
{
    float4x4 ToClip;
    // The part of the sky, then the part of the sun without a cloud in front of it.
    float3 SkyLight;
    // Size of a pixel at a distance of one.
    float PixelTangent;
    float3 Sunlight;
    float Padding;
    // Position and radius, then opacity, age, seed and the height of the middle over the water.
    float4 Puffs[2 * MaximumPuffs];
};

struct SprayVertex
{
    float4 Position : SV_Position;
    float2 Corner : TEXCOORD0;
    nointerpolation float4 Color : COLOR0;
    // Age, seed, height over the water in radii, and how much of the single drops a pixel can show.
    nointerpolation float4 Shape : TEXCOORD1;
};

float Smooth(float low, float high, float value)
{
    float t = saturate((value - low) / (high - low));
    return t * t * (3 - 2 * t);
}

SprayVertex SprayVS(uint id : SV_VertexID)
{
    SprayVertex vertex;
    float4 place = Puffs[2 * (id / 3)];
    float4 puff = Puffs[2 * (id / 3) + 1];
    uint corner = id % 3;
    // A triangle around the disc with radius one. The up axis of the picture is close enough to that of the sea.
    vertex.Corner = corner == 1 ? float2(0, 2) : float2(corner == 0 ? -1.7320508 : 1.7320508, -1);
    vertex.Position = mul(float4(place.xyz, 1), ToClip);
    float pixels = place.w / (PixelTangent * max(vertex.Position.w, 0.01));
    vertex.Shape = float4(puff.y, puff.z, puff.w / place.w, Smooth(25, 70, pixels));
    // A cloud of drops is small, so its middle answers for all of it. These coordinates start at the camera as those of water.
    vertex.Color = float4(SkyLight + Sunlight * CloudSunlight(place.xyz), 1) * puff.x;
    vertex.Position.xy += vertex.Corner * place.w * float2(length(float3(ToClip[0].x, ToClip[1].x, ToClip[2].x)),
        length(float3(ToClip[0].y, ToClip[1].y, ToClip[2].y)));
    return vertex;
}

float Hash(float2 cell)
{
    float3 p = frac(float3(cell.xyx) * 0.1031);
    p += dot(p, p.yzx + 33.33);
    return frac((p.x + p.y) * p.z);
}

float Noise(float2 place)
{
    float2 cell = floor(place);
    float2 part = place - cell;
    part = part * part * (3 - 2 * part);
    return lerp(lerp(Hash(cell), Hash(cell + float2(1, 0)), part.x),
        lerp(Hash(cell + float2(0, 1)), Hash(cell + 1), part.x), part.y);
}

// Fine drops, one in most cells. A cell is longer along the way of the drops.
float Drops(float2 place)
{
    float2 cell = floor(place);
    float size = Hash(cell + 7.3);
    float2 aside = place - cell - 0.25 - 0.5 * float2(Hash(cell), Hash(cell + 31.7));
    float radius = 0.06 + 0.16 * size * size * size;
    return saturate(1.5 - 1.5 * dot(aside, aside) / (radius * radius));
}

float4 SprayPS(SprayVertex input) : SV_Target
{
    float age = input.Shape.x;
    float inside = saturate(1 - dot(input.Corner, input.Corner));
    // The cloud fades towards the water, or the surface would cut it along a line.
    float water = Smooth(0.05, 0.9, input.Shape.z + input.Corner.y);
    // Much of the triangle lies outside of the disc or below the water.
    if (inside * water <= 0)
        discard;
    // Each cloud is turned in its own way, so the lattice of the noise does not show.
    float2 turn;
    sincos(6.2831853 * input.Shape.y, turn.x, turn.y);
    float2 place = float2(dot(input.Corner, turn), dot(input.Corner, float2(turn.y, -turn.x))) + 100 * input.Shape.y;
    // Noise bends the coarse noise into torn shreds.
    float2 bent = place + 0.5 * float2(Noise(2.7 * place + 5), Noise(2.7 * place + 17));
    float mist = 0.55 * Noise(1.9 * bent) + 0.3 * Noise(4.7 * bent) + 0.15 * Noise(12 * bent);
    float dense = Smooth(0.3 + 0.2 * age, 0.95, mist + 0.25 * inside);
    // The mist thins out first, and the drops fly on. Drops that a pixel cannot show become mist.
    float drops = max(Drops(15 * bent), 0.8 * Drops(31 * place));
    float cover = inside * dense * (0.9 - 0.5 * age) + lerp(0.05, drops, input.Shape.w) * inside * Smooth(0.35, 0.65, mist) * 0.6;
    return input.Color * (water * saturate(cover));
}
