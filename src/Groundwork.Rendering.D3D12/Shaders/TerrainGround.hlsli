#ifndef TERRAIN_GROUND_INCLUDED
#define TERRAIN_GROUND_INCLUDED

// Textured ground kinds of terrain without a material. See docs/architecture/terrain-ground-textures.md.
static const uint GroundKinds = 6;
static const uint GroundSteps = 16;
static const float GroundPeriod = 256;
// Height difference over which one texture gives way to the other where two kinds meet.
static const float GroundSeam = 0.2;
// Scattered textures show pieces on a grid of triangles with this many corners along one repeat.
static const float GroundPieces = 2;
// Difference of two weights at which their pieces change over, and how much the height of the texture moves that line.
static const float GroundPieceSeam = 0.25;
static const float GroundPieceRelief = 0.25;

// Red and green hold the slope, blue the lightness, alpha the height.
Texture2DArray<float4> GroundLayers : register(t1, space2);
SamplerState GroundSampler : register(s0, space2);
cbuffer GroundSet : register(b0, space2)
{
    // Change of each color channel at the full lightness, then the slope at the full red or green.
    float4 GroundTone[GroundKinds];
    // Strength of the coarse structure, the repeats in one period, how many times larger the far copy is, and one for scattered pieces.
    float4 GroundShape[GroundKinds];
    // Mean of slope and lightness that rounding left in the smallest mip.
    float4 GroundMean[GroundKinds];
};

// A byte names two kinds and the share of the second one in sixteenths. 255 names none. Interpolated weights
// of a triangle can therefore hold all kinds. First kind in the high digit, second in the low one.
static const uint GroundPairs[15] =
{
    0x01, 0x02, 0x03, 0x04, 0x05, 0x12, 0x13, 0x14, 0x15, 0x23, 0x24, 0x25, 0x34, 0x35, 0x45,
};

void DecodeGround(float opacity, out float3 low, out float3 high)
{
    low = high = 0;
    uint code = (uint)(opacity * 255 + 0.5);
    uint pair = code / (GroundSteps + 1);
    if (pair >= 15)
        return;
    uint first = GroundPairs[pair] >> 4;
    uint second = GroundPairs[pair] & 15;
    float share = (code % (GroundSteps + 1)) / (float)GroundSteps;
    low = float3(first == uint3(0, 1, 2)) * (1 - share) + float3(second == uint3(0, 1, 2)) * share;
    high = float3(first == uint3(3, 4, 5)) * (1 - share) + float3(second == uint3(3, 4, 5)) * share;
}

// 128 is an exact zero.
float3 GroundSigned(float3 value)
{
    return (value * 255 - 128) / 127;
}

// The piece of a texture around one corner of the grid, with its own shift and turn. Slope in xy, lightness in z, height in w.
float4 GroundPiece(uint kind, uint axis, float2 uv, float2 dx, float2 dy, float2 corner, float count)
{
    // The pattern repeats after one period, like the texture. Two rows shift by one corner.
    float turns = floor(corner.y / count);
    float2 own = float2(corner.x + turns * count * 0.5, corner.y - turns * count);
    own.x -= count * floor(own.x / count);
    float3 chance = TerrainGrainHash(uint3((uint2)own, kind + GroundKinds * axis));
    float2 turn;
    sincos(3.14159265 * chance.z, turn.y, turn.x);
    float2x2 rotation = float2x2(turn.x, -turn.y, turn.y, turn.x);
    float2 middle = float2(corner.x + 0.5 * corner.y, corner.y) / GroundPieces;
    float4 texel = GroundLayers.SampleGrad(GroundSampler, float3(mul(rotation, uv - middle) + chance.xy, kind),
        mul(rotation, dx), mul(rotation, dy));
    float3 value = GroundSigned(texel.rgb) - GroundMean[kind].xyz;
    return float4(mul(value.xy, rotation), value.z, texel.a);
}

// Two pieces at most. The line between them follows the height of the texture, so stones stay whole.
float4 ScatterGround(uint kind, uint axis, float2 uv, float2 dx, float2 dy, float repeats)
{
    float count = GroundPieces * repeats;
    float2 place = GroundPieces * uv;
    place.x -= 0.5 * place.y;
    float2 corner = floor(place);
    float2 inside = place - corner;
    float upper = inside.x + inside.y < 1 ? 0 : 1;
    float3 weights = upper > 0 ? float3(inside.x + inside.y - 1, 1 - inside.y, 1 - inside.x) : float3(1 - inside.x - inside.y, inside.xy);
    float2 corners[3] = { corner + upper, corner + float2(1, 0), corner + float2(0, 1) };
    uint least = weights.x <= weights.y && weights.x <= weights.z ? 0 : weights.y <= weights.z ? 1 : 2;
    uint first = least == 0 ? 1 : 0;
    uint second = least == 2 ? 1 : 2;
    // The third corner leaves both others, so its piece never appears at once.
    float2 near = float2(weights[first], weights[second]) - weights[least];
    float lead = (near.x - near.y) / max(near.x + near.y, 1e-6);

    const float reach = GroundPieceSeam + GroundPieceRelief;
    float4 one = 0, other = 0;
    [branch] if (lead > -reach)
        one = GroundPiece(kind, axis, uv, dx, dy, corners[first], count);
    [branch] if (lead < reach)
        other = GroundPiece(kind, axis, uv, dx, dy, corners[second], count);
    [branch] if (abs(lead) >= reach)
        return one + other;
    float share = 0.5 + 0.5 * clamp((lead + (one.w - other.w) * GroundPieceRelief) / GroundPieceSeam, -1, 1);
    // The mean is zero, so the length of both shares keeps the contrast. A plain mix would turn flat.
    return float4(lerp(other.xyz, one.xyz, share) / sqrt(share * share + (1 - share) * (1 - share)), lerp(other.w, one.w, share));
}

// One texture, seen along one axis. Adds its slope along the terrain axes, its lightness and its height.
void AddGroundPlane(uint kind, uint axis, float weight, float3 position, float3 across, float3 down, float scattered, float repeats,
    inout float4 slopeLight, inout float height)
{
    [branch] if (weight > 0)
    {
        float2 uv = axis == 0 ? position.yz : axis == 1 ? position.zx : position.xy;
        float2 dx = axis == 0 ? across.yz : axis == 1 ? across.zx : across.xy;
        float2 dy = axis == 0 ? down.yz : axis == 1 ? down.zx : down.xy;
        float4 value = 0;
        [branch] if (scattered < 1)
        {
            value = GroundLayers.SampleGrad(GroundSampler, float3(uv, kind), dx, dy);
            value.xyz = GroundSigned(value.rgb) - GroundMean[kind].xyz;
        }
        [branch] if (scattered > 0)
        {
            value = lerp(value, ScatterGround(kind, axis, uv, dx, dy, repeats), scattered);
            value.xyz /= sqrt(scattered * scattered + (1 - scattered) * (1 - scattered)); // As between two pieces.
        }
        float3 slope = axis == 0 ? float3(0, value.xy) : axis == 1 ? float3(value.y, 0, value.x) : float3(value.xy, 0);
        slopeLight += weight * float4(slope, value.z);
        height += weight * value.w;
    }
}

void AddGroundCopy(uint kind, float scale, float3 axes, float3 position, float3 across, float3 down, float footprint,
    inout float4 slopeLight, inout float height)
{
    // Pieces of a few pixels look the same everywhere, so small ones give way to the plain texture.
    float scattered = GroundShape[kind].w > 0 ? saturate(-3 - log2(max(footprint * scale, 1e-9))) : 0;
    float repeats = round(scale * GroundPeriod);
    position *= scale;
    across *= scale;
    down *= scale;
    AddGroundPlane(kind, 0, axes.x, position, across, down, scattered, repeats, slopeLight, height);
    AddGroundPlane(kind, 1, axes.y, position, across, down, scattered, repeats, slopeLight, height);
    AddGroundPlane(kind, 2, axes.z, position, across, down, scattered, repeats, slopeLight, height);
}

// Returns slope and color change of one kind in xyz, and its height. The footprint is the size of a pixel in metres.
void ReadGround(uint kind, float3 axes, float3 position, float3 across, float3 down, float footprint,
    out float3 slope, out float3 tone, out float height)
{
    float scale = GroundShape[kind].y / GroundPeriod;
    // Where a pixel covers more than about a hundredth of the texture, a larger copy replaces it before it turns flat.
    float larger = GroundShape[kind].z;
    float far = larger > 1 ? saturate(log2(max(footprint * scale, 1e-9)) + 6.5) : 0;
    float4 slopeLight = 0;
    height = 0;
    [branch] if (far < 1)
        AddGroundCopy(kind, scale, axes * (1 - far), position, across, down, footprint, slopeLight, height);
    [branch] if (far > 0)
        AddGroundCopy(kind, scale / larger, axes * far, position, across, down, footprint, slopeLight, height);
    slope = slopeLight.xyz * GroundTone[kind].w;
    tone = slopeLight.w * GroundTone[kind].rgb;
}

// Changes the color and tilts the unit normal. Rock adds its beds, cracks and veins. Derivatives run before the branches.
void ApplyGround(float3 local, float3 offset, float3 low, float3 high, bool rock, inout float3 color, inout float3 normal)
{
    float3 across = ddx(local);
    float3 down = ddy(local);
    float2 pixel = float2(length(across), length(down));
    float footprint = max(pixel.x, pixel.y);
    // The anisotropic filter keeps the texture sharp up to this size.
    float sharp = max(min(pixel.x, pixel.y), footprint / 4);
    float3 position = local + offset;
    float total = dot(low + high, 1);
    // Vertices without a kind keep the plain color, and their neighbours blend into it.
    [branch] if (total <= 0)
        return;

    // The third kind leaves both others, so no texture appears at once where three kinds meet.
    float weights[GroundKinds] = { low.x, low.y, low.z, high.x, high.y, high.z };
    uint first = 0;
    uint second = 1;
    float3 best = float3(-1, -1, 0);
    float structure = 0;
    [unroll] for (uint kind = 0; kind < GroundKinds; kind++)
    {
        float weight = weights[kind];
        structure += weight * GroundShape[kind].x;
        if (weight > best.x)
        {
            best = float3(weight, best.xy);
            second = first;
            first = kind;
        }
        else if (weight > best.y)
        {
            best = float3(best.x, weight, best.y);
            second = kind;
        }
        else
            best.z = max(best.z, weight);
    }
    best.xy -= max(best.z, 0);
    float share = best.y > 0 ? best.y / (best.x + best.y) : 0;

    // At most two projections. The weight of the second one ends before it changes places with the third.
    float3 axes = normal * normal;
    axes *= axes;
    axes -= min(axes.x, min(axes.y, axes.z));
    float sum = axes.x + axes.y + axes.z;
    axes = sum > 1e-6 ? axes / sum : float3(1, 0, 0);

    float3 slope, tone;
    float height;
    ReadGround(first, axes, position, across, down, sharp, slope, tone, height);
    [branch] if (share > 0)
    {
        float3 otherSlope, otherTone;
        float otherHeight;
        ReadGround(second, axes, position, across, down, sharp, otherSlope, otherTone, otherHeight);
        // Stones stay above the grass between them. Factors with the shares keep both ends of the blend exact.
        float top = max(height + 1 - share, otherHeight + share) - GroundSeam;
        float keep = max(height + 1 - share - top, 0) * (1 - share);
        float take = max(otherHeight + share - top, 0) * share;
        float blend = take / (keep + take);
        slope = lerp(slope, otherSlope, blend);
        tone = lerp(tone, otherTone, blend);
    }

    // Coarse structure from the grain hides that a texture repeats.
    float3 turned = TurnTerrainGrain(position);
    // The noise takes places within its period.
    turned -= GroundPeriod * floor(turned / GroundPeriod);
    float4 grain = 0;
    AddTerrainGrain(turned, footprint, structure, 0.0625, 0, 0.14, false, grain);
    float coarse = AddTerrainGrain(turned, footprint, structure, 0.5, 0.08, 0.10, false, grain);
    grain.xyz = TurnTerrainGrain(grain.xyz) / 3;
    [branch] if (rock && low.z > 0)
    {
        // Beds and veins bend with the grain. The texture replaces the light and slope of its fine layers.
        float4 unused = 0;
        float middle = AddTerrainGrain(turned, footprint, low.z, 2, 0, 0, false, unused);
        float small = AddTerrainGrain(turned, footprint, low.z, 8, 0, 0, false, unused);
        coarse *= low.z / max(structure, 0.001);
        grain += TerrainRock(position, turned, footprint, low.z, normal, float3(coarse, middle, small), color);
    }

    float3 gradient = slope * total + grain.xyz;
    normal = normalize(normal - gradient + normal * dot(gradient, normal));
    color *= max(0.1, (1 + tone * total) * (1 + grain.w));
}
#endif
