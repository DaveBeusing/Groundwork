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
static const float GroundPieceSeam = 0.15;
static const float GroundPieceRelief = 0.2;
// The depth fades out between these distances in metres and these cosines of the view, where it costs much and shows little.
static const float2 GroundReliefRange = float2(5, 8);
static const float2 GroundReliefFlat = float2(0.1, 0.25);
// Heights end at twice the spread of the texture, above and below the surface.
static const float GroundReliefLimit = 2;

// Red and green hold the slope, blue the lightness, alpha the height.
Texture2DArray<float4> GroundLayers : register(t1, space2);
SamplerState GroundSampler : register(s0, space2);
cbuffer GroundSet : register(b0, space2)
{
    // Change of each color channel at the full lightness, then the slope at the full red or green.
    float4 GroundTone[GroundKinds];
    // Strength of the coarse structure, the repeats in one period, how many times larger the far copy is, and one for scattered pieces.
    float4 GroundShape[GroundKinds];
    // Mean of slope and lightness that rounding left in the smallest mip, then the spread of the height in metres.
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

// Where the piece of a texture around one corner of the grid reads it, with its own shift and turn.
float2 PlaceGroundPiece(uint kind, uint axis, float2 uv, float2 corner, float count, out float2x2 rotation)
{
    // The pattern repeats after one period, like the texture. Two rows shift by one corner.
    float turns = floor(corner.y / count);
    float2 own = float2(corner.x + turns * count * 0.5, corner.y - turns * count);
    own.x -= count * floor(own.x / count);
    float3 chance = TerrainGrainHash(uint3((uint2)own, kind + GroundKinds * axis));
    float2 turn;
    sincos(3.14159265 * chance.z, turn.y, turn.x);
    rotation = float2x2(turn.x, -turn.y, turn.y, turn.x);
    float2 middle = float2(corner.x + 0.5 * corner.y, corner.y) / GroundPieces;
    return mul(rotation, uv - middle) + chance.xy;
}

// Slope in xy, lightness in z, height in w.
float4 GroundPiece(uint kind, uint axis, float2 uv, float2 dx, float2 dy, float2 corner, float count)
{
    float2x2 rotation;
    float2 place = PlaceGroundPiece(kind, axis, uv, corner, count, rotation);
    float4 texel = GroundLayers.SampleGrad(GroundSampler, float3(place, kind), mul(rotation, dx), mul(rotation, dy));
    float3 value = GroundSigned(texel.rgb) - GroundMean[kind].xyz;
    return float4(mul(value.xy, rotation), value.z, texel.a);
}

// The corners of the two strongest pieces. Returns the lead of the first one, from zero to one.
// Arrays with an index from the pixel would be slow, so this only selects.
float FindGroundPieces(float2 uv, out float2 first, out float2 second)
{
    float2 place = GroundPieces * uv;
    place.x -= 0.5 * place.y;
    float2 corner = floor(place);
    float2 inside = place - corner;
    float upper = inside.x + inside.y < 1 ? 0 : 1;
    // Weights of this or the opposite corner, of the next one across and of the next one down.
    float3 weights = upper > 0 ? float3(inside.x + inside.y - 1, 1 - inside.y, 1 - inside.x) : float3(1 - inside.x - inside.y, inside.xy);
    float low = min(weights.x, min(weights.y, weights.z));
    float high = max(weights.x, max(weights.y, weights.z));
    float2 least = weights.x == low ? upper.xx : weights.y <= weights.z ? float2(1, 0) : float2(0, 1);
    float2 most = weights.x > max(weights.y, weights.z) ? upper.xx : weights.y >= weights.z ? float2(1, 0) : float2(0, 1);
    first = corner + most;
    second = corner + 1 + upper - most - least;
    // The third corner leaves both others, so its piece never appears at once.
    return (2 * high + low - 1) / max(1 - 3 * low, 1e-6);
}

static const float GroundPieceReach = GroundPieceSeam + GroundPieceRelief;

// The line between two pieces follows the height of the texture, so stones stay whole.
float ShareGroundPieces(float lead, float one, float other)
{
    return 0.5 + 0.5 * clamp((lead + (one - other) * GroundPieceRelief) / GroundPieceSeam, -1, 1);
}

// Two pieces at most.
float4 ScatterGround(uint kind, uint axis, float2 uv, float2 dx, float2 dy, float repeats)
{
    float2 first, second;
    float lead = FindGroundPieces(uv, first, second);
    float4 one = GroundPiece(kind, axis, uv, dx, dy, first, GroundPieces * repeats);
    [branch] if (lead < GroundPieceReach)
    {
        float4 other = GroundPiece(kind, axis, uv, dx, dy, second, GroundPieces * repeats);
        float share = ShareGroundPieces(lead, one.w, other.w);
        // The mean is zero, so the length of both shares keeps the contrast. A plain mix would turn flat.
        one = float4(lerp(other.xyz, one.xyz, share) / sqrt(share * share + (1 - share) * (1 - share)), lerp(other.w, one.w, share));
    }
    return one;
}

// One kind near the eye, seen along one axis. All rays of a pixel keep the two pieces that it shows without depth.
struct GroundRelief
{
    uint Kind;
    uint Axis;
    float Scale;
    float Level;
    float Spread; // In metres, faded.
    bool Scattered;
    float2 Uv;
    float2 One; // Place of the pixel in its first piece.
    float2x2 OneTurn;
    float2 First; // Corners of both pieces.
    float2 Second;
};

// Places in the texture and the lead of the first piece as a fraction. Its two parts change almost evenly along a ray, but the lead does not.
struct GroundReliefRay
{
    float2 One;
    float2 OneWay;
    bool Mixed; // Without it the whole ray stays in the first piece, and the rest is not used.
    float2 Other;
    float2 OtherWay;
    float2 Lead;
    float2 LeadWay;
};

float2 GroundPlane(uint axis, float3 value)
{
    return axis == 0 ? value.yz : axis == 1 ? value.zx : value.xy;
}

float2 PlaceGroundReliefPiece(GroundRelief relief, float2 corner, out float2x2 rotation)
{
    return PlaceGroundPiece(relief.Kind, relief.Axis, relief.Uv, corner, GroundPieces * round(relief.Scale * GroundPeriod), rotation);
}

void FindGroundReliefPieces(inout GroundRelief relief, float3 position)
{
    relief.Uv = GroundPlane(relief.Axis, position * relief.Scale);
    relief.One = relief.Uv;
    relief.OneTurn = float2x2(1, 0, 0, 1);
    relief.First = 0;
    relief.Second = 0;
    relief.Scattered = GroundShape[relief.Kind].w > 0;
    [branch] if (relief.Scattered)
    {
        FindGroundPieces(relief.Uv, relief.First, relief.Second);
        relief.One = PlaceGroundReliefPiece(relief, relief.First, relief.OneTurn);
    }
}

// The same lead as in FindGroundPieces, as a fraction, at a place that lies some way from the pixel.
float2 LeadGroundRelief(GroundRelief relief, float2 away)
{
    float2 uv = relief.Uv + away;
    float2 sides = GroundPieces * float2(uv.x - 0.5 * uv.y, uv.y);
    float2 one = sides - relief.First;
    float2 other = sides - relief.Second;
    // The weight of a corner falls evenly to zero at its six neighbours.
    float first = max(1 - max(abs(one.x + one.y), max(abs(one.x), abs(one.y))), 0);
    float second = max(1 - max(abs(other.x + other.y), max(abs(other.x), abs(other.y))), 0);
    return float2(first - second, max(first + second - 2 * max(1 - first - second, 0), 0.01));
}

// A ray that starts away from the pixel. The way is that for each metre of height, and the span its whole height.
GroundReliefRay FollowGroundRelief(GroundRelief relief, float3 away, float3 way, float span)
{
    float2 start = GroundPlane(relief.Axis, away * relief.Scale);
    float2 along = GroundPlane(relief.Axis, way * relief.Scale);
    GroundReliefRay ray;
    ray.One = relief.One + mul(relief.OneTurn, start);
    ray.OneWay = mul(relief.OneTurn, along);
    ray.Mixed = false;
    ray.Other = 0;
    ray.OtherWay = 0;
    ray.Lead = 1;
    ray.LeadWay = 0;
    [branch] if (relief.Scattered)
    {
        ray.Lead = LeadGroundRelief(relief, start);
        float2 last = LeadGroundRelief(relief, start + span * along);
        ray.LeadWay = (last - ray.Lead) / max(span, 1e-6);
        // Between both ends the lead is never smaller than at one of them.
        ray.Mixed = ray.Lead.x < GroundPieceReach * ray.Lead.y || last.x < GroundPieceReach * last.y;
        [branch] if (ray.Mixed)
        {
            float2x2 rotation;
            ray.Other = PlaceGroundReliefPiece(relief, relief.Second, rotation) + mul(rotation, start);
            ray.OtherWay = mul(rotation, along);
        }
    }
    return ray;
}

// Height in metres above the surface, which is the middle of the texture. GroundReliefReference is the CPU reference.
// Mixed is a literal, so a ray in one piece has a loop without the other one.
float GroundReliefHeight(GroundRelief relief, GroundReliefRay ray, float along, bool mixed)
{
    float height = 0;
    if (mixed)
    {
        float2 parts = ray.Lead + along * ray.LeadWay;
        float lead = parts.x / parts.y;
        float one = 0, other = 0;
        [branch] if (lead > -GroundPieceReach)
            one = GroundLayers.SampleLevel(GroundSampler, float3(ray.One + along * ray.OneWay, relief.Kind), relief.Level).a;
        [branch] if (lead < GroundPieceReach)
            other = GroundLayers.SampleLevel(GroundSampler, float3(ray.Other + along * ray.OtherWay, relief.Kind), relief.Level).a;
        height = abs(lead) >= GroundPieceReach ? one + other : lerp(other, one, ShareGroundPieces(lead, one, other));
    }
    else
        height = GroundLayers.SampleLevel(GroundSampler, float3(ray.One + along * ray.OneWay, relief.Kind), relief.Level).a;
    // The texture holds high and deep places compressed. At the limit the root is 1 / sqrt(1 + limit^2).
    const float root = rsqrt(1 + GroundReliefLimit * GroundReliefLimit);
    float part = clamp((height * 255 - 128) / 127, -GroundReliefLimit * root, GroundReliefLimit * root);
    return relief.Spread * part * rsqrt(1 - part * part);
}

float MarchGroundRelief(GroundRelief relief, GroundReliefRay ray, float limit, float steps, bool mixed)
{
    float fall = 2 * limit / steps;
    float high = limit;
    float above = limit - GroundReliefHeight(relief, ray, 0, mixed);
    // Rounding may miss the deepest ground.
    float met = -limit;
    [loop] for (uint index = 1; index < steps + 1; index++)
    {
        float low = max(limit - index * fall, -limit);
        float below = low - GroundReliefHeight(relief, ray, limit - low, mixed);
        [branch] if (below <= 0)
        {
            // A straight line between both heights meets the ray here.
            met = high - (high - low) * above / max(above - below, 1e-9);
            break;
        }
        high = low;
        above = below;
    }
    return met;
}

// Returns the height where the view ray meets the relief. The ray passes the pixel at height zero, moves by the way for
// each metre down and runs from the highest to the lowest height, so a texture at its middle height moves nothing.
float MeetGroundRelief(GroundRelief relief, float3 way, float facing)
{
    float limit = GroundReliefLimit * relief.Spread;
    GroundReliefRay ray = FollowGroundRelief(relief, -limit * way, way, 2 * limit);
    // A whole number of equal steps would jump with the angle and draw rings around the eye. So the last step is shorter.
    float steps = 4 + 8 * (1 - facing);
    float met;
    [branch] if (ray.Mixed)
        met = MarchGroundRelief(relief, ray, limit, steps, true);
    else
        met = MarchGroundRelief(relief, ray, limit, steps, false);
    return met;
}

// How far the relief rises above a ray toward the sun at most. The ray starts at the height and ends at the limit.
float CoverGroundRelief(GroundRelief relief, GroundReliefRay ray, float limit, float height, bool mixed)
{
    const uint steps = 5;
    float covered = 0;
    [loop] for (uint index = 1; index <= steps; index++)
    {
        // Short steps first, because near stones matter most.
        float part = index / (float)steps;
        float along = (limit - height) * part * part;
        covered = max(covered, GroundReliefHeight(relief, ray, along, mixed) - height - along);
    }
    return covered;
}

// Share of the sunlight that the relief leaves, from a short way toward the sun. Away leads from the pixel to the met place.
float ShadeGroundRelief(GroundRelief relief, float3 normal, float3 toLight, float3 away, float height)
{
    float limit = GroundReliefLimit * relief.Spread;
    float rise = dot(normal, toLight);
    // A very low sun would need a long way. Its shadows are cut instead.
    float3 way = (toLight - rise * normal) / max(rise, 0.15);
    GroundReliefRay ray = FollowGroundRelief(relief, away, way, limit - height);
    float covered;
    [branch] if (ray.Mixed)
        covered = CoverGroundRelief(relief, ray, limit, height, true);
    else
        covered = CoverGroundRelief(relief, ray, limit, height, false);
    return 1 - saturate(covered / max(0.25 * limit, 1e-9));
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
        [branch] if (scattered > 0)
            value = ScatterGround(kind, axis, uv, dx, dy, repeats);
        [branch] if (scattered < 1)
        {
            float4 plain = GroundLayers.SampleGrad(GroundSampler, float3(uv, kind), dx, dy);
            plain.xyz = GroundSigned(plain.rgb) - GroundMean[kind].xyz;
            value = lerp(plain, value, scattered);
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

// The eye is the point that the projection cannot show: x, y and w of its clip position are zero.
float3 GroundEye()
{
    float4 x = float4(WorldViewProjection[0].x, WorldViewProjection[1].x, WorldViewProjection[2].x, WorldViewProjection[3].x);
    float4 y = float4(WorldViewProjection[0].y, WorldViewProjection[1].y, WorldViewProjection[2].y, WorldViewProjection[3].y);
    float4 w = float4(WorldViewProjection[0].w, WorldViewProjection[1].w, WorldViewProjection[2].w, WorldViewProjection[3].w);
    float3 across = cross(y.xyz, w.xyz);
    return -(x.w * across + y.w * cross(w.xyz, x.xyz) + w.w * cross(x.xyz, y.xyz)) / dot(x.xyz, across);
}

// Gives ground near the eye its depth. The surface itself, its depth in the image and its shadow map stay flat.
void ApplyGroundRelief(uint kind, float strength, float3 axes, float3 eye, float3 toLight, bool sun, float3 normal, float sharp,
    inout float3 position, inout float visibility)
{
    float distance = length(eye);
    float3 view = -eye / max(distance, 1e-4);
    float facing = -dot(view, normal);
    // It also ends where another projection or another kind takes over, and where pieces or the larger copy change the texture.
    float side = max(axes.x, max(axes.y, axes.z));
    float scale = GroundShape[kind].y / GroundPeriod;
    float texel = log2(max(sharp * scale, 1e-9));
    strength *= saturate((GroundReliefRange.y - distance) / (GroundReliefRange.y - GroundReliefRange.x)) *
        saturate((facing - GroundReliefFlat.x) / (GroundReliefFlat.y - GroundReliefFlat.x)) * saturate(4 * side - 2);
    if (GroundShape[kind].z > 1) strength *= saturate(-5.5 - texel);
    if (GroundShape[kind].w > 0) strength *= saturate(-3 - texel);
    [branch] if (strength <= 0)
        return;
    float3 size;
    GroundLayers.GetDimensions(size.x, size.y, size.z);
    GroundRelief relief;
    relief.Kind = kind;
    relief.Axis = axes.x >= axes.y && axes.x >= axes.z ? 0 : axes.y >= axes.z ? 1 : 2;
    relief.Scale = scale;
    relief.Level = max(texel + log2(size.x), 0);
    relief.Spread = strength * GroundMean[kind].w;
    FindGroundReliefPieces(relief, position);
    float3 way = (view + facing * normal) / facing;
    float height = MeetGroundRelief(relief, way, facing);
    position -= height * way;
    [branch] if (sun && dot(normal, toLight) > 0)
        visibility *= lerp(1, ShadeGroundRelief(relief, normal, toLight, -height * way, height), strength);
}

// Changes the color and tilts the unit normal. The relief also takes sunlight away. Rock adds its beds, cracks and veins. Derivatives run before the branches.
void ApplyGround(float3 local, float3 offset, float3 low, float3 high, bool rock, float3 toLight, bool sun,
    inout float3 color, inout float3 normal, inout float visibility)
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

    // At most two projections. The weight of the second one ends before it changes places with the third, and up to
    // 30 degrees from an axis there is only one.
    float3 axes = normal * normal;
    axes *= axes;
    axes -= min(axes.x, min(axes.y, axes.z));
    float sum = axes.x + axes.y + axes.z;
    axes = sum > 1e-6 ? axes / sum : float3(1, 0, 0);
    axes = max(axes - 0.1, 0);
    axes /= axes.x + axes.y + axes.z;

    [branch] if (GroundMean[first].w > 0)
        ApplyGroundRelief(first, saturate(total) * saturate(4 - 8 * share), axes, GroundEye() - local, toLight, sun, normal, sharp, position, visibility);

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
