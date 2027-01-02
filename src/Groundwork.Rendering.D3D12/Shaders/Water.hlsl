// A sea around a planet, computed for each pixel. WaterSurface is the CPU reference and explains the steps.
#include "CloudShadow.hlsli"
#include "SceneReflection.hlsli"
#include "Lamps.hlsli"

static const uint WaveCount = 24;
// The long waves have a height that a viewer can see. The others only change the slope.
static const int TallWaves = 8;
static const int FirstTall = WaveCount - TallWaves;
// Foam follows the longer ones only.
static const int FirstBreaking = 3;
// A simple sea has fewer waves. They lie in the places of the longer ones.
static const int SimpleFirstWave = 8;
static const uint IceLongitudes = 16;

cbuffer WaterFrame : register(b0)
{
    float3 Right;
    float Radius;
    float3 Top;
    float Altitude;
    float3 Forward;
    float PixelAngle;
    float3 Up;
    float DepthScale;
    float3 Sun;
    float DepthOffset;
    float3 SunLight;
    float SlopeVariance;
    float3 Extinction;
    float FogStart;
    float3 Deep;
    float FogScale;
    float3 Zenith;
    float FogOpacity;
    float3 Horizon;
    // Radians for each meter of the longest wave, and how much more each shorter one has.
    float LongNumber;
    float3 Fog;
    float NumberRatio;
    // From the camera to the middle of a lake, and how far its surface reaches. A reach of zero is the sea.
    float3 Middle;
    float Reach;
    float4 Waves[WaveCount];
    float4 Slopes[WaveCount / 4];
    // Pole of the ice and the range in which it closes. A cover of zero is open water, below zero the edges decide.
    float3 IceAxis;
    float IceWidth;
    float3 IceEast;
    float IceCover;
    // The camera in the lattices of the floes and of the wide fields: whole cell, scale, and place within the cell.
    int3 FloeCell;
    float FloeScale;
    float3 FloePlace;
    // How strongly the waves bend the light that draws the pattern on the ground.
    float LensStrength;
    int3 FieldCell;
    float FieldScale;
    float3 FieldPlace;
    float Padding4;
    float3 IceLight;
    // How far crests rise and troughs fall at most. Zero is a smooth sphere.
    float WaveReach;
    float4 IceEdges[IceLongitudes / 2];
    float4 Heights[TallWaves / 4];
    // The camera in the lattices of the foam and of the wave groups.
    int3 FoamCell;
    float FoamScale;
    float3 FoamPlace;
    float WaveSpread;
    // Part of the open sea under whitecaps, and the height in spreads from which a crest breaks.
    float FoamShare;
    float FoamEdge;
    // Spread of the slope of ripples that are shorter than all waves.
    float Ripples;
    // One for a smooth sphere without foam.
    float Simple;
    int3 GroupCell;
    float GroupScale;
    float3 GroupPlace;
    // Part of the light on the ground that comes straight from the sun and that waves gather. Zero shows no pattern.
    float SeabedLight;
    // How far each breaking wave turns in the 0.35 seconds between two looks back: cosine and sine, for two waves each.
    float4 Turns[(TallWaves - FirstBreaking + 1) / 2];
    // The camera among the lamps. Everything else counts from the camera.
    float3 LampEye;
};
cbuffer WaterDraw : register(b1)
{
    // Zero where a later pass adds the fog in front of the water.
    float FogAmount;
    // The image that the water reflects.
    float NearPlane;
    int2 ImageSize;
};
Texture2D<float> SceneDepth : register(t0);
// The copy reads two other textures at the same place.
Texture2D<float4> OpticalColor : register(t0);
Texture2D<float> OpticalDepth : register(t1);
static const float WaterMark = 2;
Texture2D<float> MirrorDepth : register(t2);
Texture2D<float4> MirrorColor : register(t3);
SamplerState MirrorFilter : register(s1);

// Share of the direct sunlight that passes the clouds above this pixel.
static float Open = 1;

static const float Normal = 0.02;
// Suppress unstable half-vector orientations within 32 FP32 unit roundoffs (2^-19).
static const float MinimumHalfVectorLengthSquared = 1.0 / 274877906944.0;
// Flatter waves are lost in the rounding of the search, which would leave holes in the water.
static const float LeastGain = 0.01;
static const float Push = 0.6;
static const float SimplePush = 0.8;
static const float SimpleFade = 0.55;
// Crests are steeper than troughs.
static const float Skew = 0.12;
static const int WaveSteps = 10;
// The shortest step in radians of the longest wave, 1.8 m on the sea.
static const float StepRadians = 0.365;
static const int CrestSteps = 20;
// The shortest waves with a height lie within a few pixels of it.
static const int FirstMarched = 2;
static const float GroupPhase = 3.2;
static const float GroupGain = 0.45;
static const float3 FoamAlbedo = float3(0.72, 0.75, 0.76);
static const float WaterIndex = 1.33;
// Light of the sun on shallow ground. Waves from 0.4 to 1.3 m are its lenses.
static const int FirstLens = 2;
static const int LastLens = 8;
static const float SeabedDepth = 8;
static const float SeabedFocus = 3;
static const float LensPush = 1;
static const float LensBlur = 0.25;
static const float LastDepth = 0.99999994;
// The smallest spread of the glint, which is that of a calm sea.
static const float SmoothVariance = 0.0006;
static const float Pi = 3.14159265;
static const float FieldShare = 0.45;
static const float FloeEdge = 0.012;

struct WaterVertex
{
    float4 Position : SV_Position;
    float2 Screen : TEXCOORD0;
};

// The blend adds Color and keeps this part of the scene.
struct WaterPixel
{
    float4 Color : SV_Target0;
    float4 Keep : SV_Target1;
};

WaterVertex WaterVS(uint id : SV_VertexID)
{
    WaterVertex vertex;
    vertex.Screen = float2((id << 1) & 2, id & 2) * float2(2, -2) + float2(-1, 1);
    vertex.Position = float4(vertex.Screen, 0, 1);
    return vertex;
}

float Smooth(float low, float high, float value)
{
    float t = saturate((value - low) / (high - low));
    return t * t * (3 - 2 * t);
}

// Nearest crossing in front of the camera. This form stays exact close to the surface of a large planet.
bool TryHit(float3 direction, out float distance)
{
    float middle = (Radius + Altitude) * dot(Up, direction);
    float rest = Altitude * (2 * Radius + Altitude);
    float root = middle * middle - rest;
    distance = 0;
    if (Altitude >= 0)
    {
        if (!(root >= 0) || !(middle < 0))
            return false;
        distance = rest / (sqrt(root) - middle);
        float3 aside = direction * distance - Middle;
        return Reach == 0 || dot(aside, aside) <= Reach * Reach;
    }
    distance = middle > 0 ? -rest / (middle + sqrt(root)) : sqrt(root) - middle;
    return true;
}

// Distance along the ray for a view depth of one. A cleared depth has nothing behind the water.
float Behind(float depth, float rayLength)
{
    return depth < 1 ? DepthOffset / (DepthScale - depth) * rayLength : 1e30;
}

float3 SurfaceNormal(float3 direction, float distance)
{
    return normalize(Up * (Radius + Altitude) + direction * distance);
}

// Three values from 0 to 1 for a cell, after Jarzynski and Olano 2020 (pcg3d).
float3 IceHash(int3 cell)
{
    uint3 v = uint3(cell) * 1664525u + 1013904223u;
    v.x += v.y * v.z;
    v.y += v.z * v.x;
    v.z += v.x * v.y;
    v ^= v >> 16;
    v.x += v.y * v.z;
    v.y += v.z * v.x;
    v.z += v.x * v.y;
    return float3(v >> 8) * (1.0 / (1 << 24));
}

float IceNoise(int3 origin, float3 place)
{
    float3 cell = floor(place);
    float3 part = place - cell;
    part = part * part * (3 - 2 * part);
    float sum = 0;
    [unroll]
    for (int corner = 0; corner < 8; corner++)
    {
        int3 side = int3(corner & 1, corner >> 1 & 1, corner >> 2);
        float3 weight = lerp(1 - part, part, float3(side));
        sum += weight.x * weight.y * weight.z * IceHash(origin + int3(cell) + side).x;
    }
    return sum;
}

// Three slow fields from -1 to 1. They bend the crests and gather high waves in groups, so that no pattern repeats.
float3 WaveGroups(float3 direction, float distance)
{
    float3 place = GroupPlace + direction * (distance * GroupScale);
    float3 cell = floor(place);
    float3 part = place - cell;
    part = part * part * (3 - 2 * part);
    float3 sum = 0;
    [unroll]
    for (int corner = 0; corner < 8; corner++)
    {
        int3 side = int3(corner & 1, corner >> 1 & 1, corner >> 2);
        float3 weight = lerp(1 - part, part, float3(side));
        sum += weight.x * weight.y * weight.z * IceHash(GroupCell + int3(cell) + side);
    }
    return 2 * sum - 1;
}

float IceEdge(uint pole, uint longitude)
{
    uint index = pole + longitude % IceLongitudes;
    return IceEdges[index / 4][index % 4];
}

// Part of the surface that ice covers, before the fields open and close. Open water is below zero, closed ice above one.
float IceShare(float3 normal)
{
    if (IceCover > 0)
        return IceCover;
    float sine = dot(normal, IceAxis);
    float around = atan2(dot(normal, cross(IceAxis, IceEast)), dot(normal, IceEast)) * (IceLongitudes / (2 * Pi)) + IceLongitudes;
    float longitude = floor(around);
    uint pole = sine < 0 ? IceLongitudes : 0;
    float edge = lerp(IceEdge(pole, uint(longitude)), IceEdge(pole, uint(longitude) + 1), Smooth(0, 1, around - longitude));
    return (abs(sine) - edge) / IceWidth;
}

// What stays the same for the marched waves along one ray.
struct WaveRay
{
    float Rate[TallWaves - FirstMarched];
    float Phase[TallWaves - FirstMarched];
    float Rise[TallWaves - FirstMarched];
};

WaveRay FollowWaves(float3 direction, float3 groups)
{
    WaveRay ray;
    [unroll]
    for (int index = FirstMarched; index < TallWaves; index++)
    {
        float4 wave = Waves[FirstTall + index];
        float group = groups[index % 3];
        ray.Rate[index - FirstMarched] = dot(wave.xyz, direction);
        ray.Phase[index - FirstMarched] = wave.w + GroupPhase * group;
        ray.Rise[index - FirstMarched] = Heights[index / 4][index % 4] * (1 + GroupGain * group);
    }
    return ray;
}

// Height of the ray over the waves. Waves shorter than some steps are left out, or they would flicker.
float WaveGap(WaveRay ray, float middle, float gain, float at, float step)
{
    float height = 0, push = 0, kept = 0;
    [unroll]
    for (int index = TallWaves - FirstMarched - 1; index >= 0; index--)
    {
        float rate = ray.Rate[index];
        float sine = sin(ray.Phase[index] + rate * at + push);
        float weight = ray.Rise[index] * exp(-0.12 * rate * rate * step * step);
        height += weight * sine;
        kept += 0.5 * weight * weight;
        push += Push * sine;
    }
    height += Skew / WaveSpread * (height * height - kept);
    float close = min((Altitude + 0.12 * at) / (2 * WaveReach), 1);
    return (Altitude * (2 * Radius + Altitude) + at * (2 * middle + at)) / (2 * Radius) -
        gain * close * clamp(height, -WaveReach, WaveReach);
}

// Where a curve through three heights above the waves is zero. The first lies above them and the last below.
float FindCrossing(float a, float above, float b, float gap, float c, float below)
{
    float2 part = gap > 0 ? float2(b, c) : float2(a, b);
    float2 ends = gap > 0 ? float2(gap, below) : float2(above, gap);
    float straight = part.x + (part.y - part.x) * ends.x / max(ends.x - ends.y, 1e-6);
    // Only a height that falls all the way has one place for each value.
    if (!(above > gap && gap > below))
        return straight;
    float curve = (a * gap * below * (gap - below) - b * above * below * (above - below) + c * above * gap * (above - gap)) /
        ((above - gap) * (above - below) * (gap - below));
    // A sharp bend can throw the curve out of the part that holds the crossing.
    return curve >= part.x && curve <= part.y ? curve : straight;
}

// First crossing of the ray with the waves. They flatten over shallow ground, and where they would rise above the camera.
bool TryWaves(float3 direction, float behind, out float distance, out float3 groups)
{
    bool flat = TryHit(direction, distance);
    float middle = (Radius + Altitude) * dot(Up, direction);
    // A view that misses the sphere comes closest to it at this distance.
    float place = flat ? distance : max(-middle, 0);
    // A calm sea has no waves to group.
    groups = 0;
    [branch]
    if (SlopeVariance != 0)
        groups = WaveGroups(direction, place);
    if (WaveReach == 0 || (!flat && Altitude >= WaveReach))
        return flat;
    // Waves of less than two pixels lose their shape, and below half a pixel nothing is left to search. Seen at a low
    // angle, one pixel more or less would otherwise move the edge of distant water by many metres in every frame.
    float gain = Smooth(0.5, 2, WaveSpread / (place * PixelAngle));
    if (gain < LeastGain)
        return flat;
    if (flat)
        gain *= 0.25 + 0.75 * Smooth(0, 6 * WaveSpread, (behind - distance) * (-middle / (Radius + Altitude)));
    [branch]
    if (IceCover != 0)
    {
        // Ice calms the waves. Under closed ice the surface is smooth.
        gain *= 1 - Smooth(0, 1 - FieldShare, IceShare(SurfaceNormal(direction, place)));
        if (gain < LeastGain)
            return flat;
    }

    // The ray can meet the surface between the highest crest and the deepest trough.
    float reach = WaveReach * gain;
    float above = Altitude - reach, below = Altitude + reach;
    float top = above * (2 * (Radius + reach) + above);
    float bottom = below * (2 * (Radius - reach) + below);
    float rootTop = middle * middle - top;
    if (rootTop < 0 || (above > 0 && middle >= 0))
        return false;
    float near = above > 0 ? top / (sqrt(rootTop) - middle) : 0;
    float rootBottom = middle * middle - bottom;
    float far = middle < 0 && rootBottom >= 0 ? bottom / (sqrt(max(rootBottom, 0)) - middle) : sqrt(rootTop) - middle;
    // Close to the camera the waves stay below this line.
    float rise = middle / (Radius + Altitude);
    if (rise >= 0.06)
        return false;
    near = max(max(near, min(0.25, 0.5 * far)), 0.5 * Altitude / (0.06 - rise));
    if (near >= min(far, behind))
        return false;
    // Equal ratios give short steps where waves look large. Between the crests the view runs along many waves.
    float steps = clamp((far - near) * LongNumber / StepRadians, 2, above > 0 ? WaveSteps : CrestSteps);
    float ratio = pow(far / near, 1 / steps);
    float last = near, lastGap = 0;
    WaveRay waves = FollowWaves(direction, groups);
    // What lies behind the scene is not seen.
    [loop]
    for (int index = 0; index < steps && last < behind; index++)
    {
        float next = last * ratio;
        float step = next - last;
        float gap = WaveGap(waves, middle, gain, next, step);
        if (gap <= 0)
        {
            // The crossing lies between both. A line finds a third point, and a curve through all three the crossing.
            [branch]
            if (index == 0)
                lastGap = WaveGap(waves, middle, gain, near, step);
            float between = last + step * lastGap / max(lastGap - gap, 1e-6);
            distance = FindCrossing(last, lastGap, between, WaveGap(waves, middle, gain, between, step), next, gap);
            float3 aside = direction * distance - Middle;
            return Reach == 0 || dot(aside, aside) <= Reach * Reach;
        }
        last = next;
        lastGap = gap;
    }
    return false;
}

// Sum of the waves that a pixel resolves, the variance of all others, and the height in spreads.
float3 Slope(float3 direction, float distance, float3 normal, float facing, float3 groups, float strength,
    out float variance, out float height, out float3 before)
{
    float pixel = distance * PixelAngle;
    float toward = dot(direction, normal);
    float stretch = 1 / (facing * facing);
    float3 slope = 0;
    float kept = 0;
    float push = 0;
    // How the height and the push change along the view.
    float heightRate = 0, pushRate = 0;
    height = 0;
    before = 0;
    float number = LongNumber, meters = 1 / LongNumber;
    [loop]
    for (int index = WaveCount - 1; index >= 0; index--, number *= NumberRatio, meters *= 1 / NumberRatio)
    {
        // A compiler may load before it asks whether the loop goes on. Each index therefore stays inside of its array.
        uint slot = min(uint(index), WaveCount - 1);
        float4 wave = Waves[slot];
        // All further waves are shorter, and a pixel shows none of them.
        if (number * pixel > 5)
            break;
        // Along the view, across the surface, and the part of both that lies in the surface.
        float rate = dot(wave.xyz, direction), across = dot(wave.xyz, normal);
        float view = rate - across * toward;
        float square = number * number - across * across;
        float footprint = pixel * pixel * (square + view * view * stretch);
        float group = index >= FirstTall ? groups[uint(index - FirstTall) % 3] : 0;
        float fade = exp(-0.35 * footprint) * (1 + GroupGain * group);
        float weight = fade * Slopes[slot / 4][slot % 4];
        float phase = wave.w + rate * distance + push + GroupPhase * group;
        float sine, cosine;
        sincos(phase, sine, cosine);
        weight *= meters;
        slope += wave.xyz * (weight * cosine);
        push += Push * sine;
        if (index >= FirstTall)
        {
            float tall = fade * Heights[slot / 4 % (TallWaves / 4)][slot % 4];
            height += tall * sine;
            // The same wave a moment ago, three times, as far as the pixel resolves it. Its place beside the longer ones stays.
            int breaking = index - FirstTall - FirstBreaking;
            if (breaking >= 0)
            {
                uint entry = min(uint(breaking), uint(TallWaves - FirstBreaking - 1));
                float4 pair = Turns[entry / 2];
                float2 turn = entry % 2 == 0 ? pair.xy : pair.zw;
                float2 twice = float2(turn.x * turn.x - turn.y * turn.y, 2 * turn.x * turn.y);
                float2 thrice = float2(twice.x * turn.x - twice.y * turn.y, twice.x * turn.y + twice.y * turn.x);
                before += tall * (sine * float3(turn.x, twice.x, thrice.x) + cosine * float3(turn.y, twice.y, thrice.y));
            }
            // Where a tall wave turns away from the view, a pixel covers more of its back.
            float change = rate + pushRate;
            heightRate += tall * cosine * change;
            pushRate += Push * cosine * change;
            float skewed = 1 + 2 * Skew * height / max(WaveSpread, 1e-6);
            float turned = min(max(abs(toward - strength * skewed * heightRate), 0.01), facing);
            stretch = 1 / (turned * turned);
        }
        kept += weight * weight * square;
    }
    variance = Ripples + max(SlopeVariance - kept / 2, 0) * strength * strength;
    height = WaveSpread > 0 ? height / WaveSpread : 0;
    before = WaveSpread > 0 ? before / WaveSpread : 0;
    slope -= normal * dot(slope, normal);
    return slope * (strength * clamp(1 + 2 * Skew * height, 0.4, 1.8));
}

// The same for a simple sea, whose waves have no height and no groups.
float3 SimpleSlope(float3 direction, float distance, float3 normal, float facing, float strength, out float variance)
{
    float pixel = distance * PixelAngle;
    float toward = dot(direction, normal);
    float stretch = 1 / (facing * facing);
    float3 slope = 0;
    float kept = 0, push = 0;
    float number = LongNumber, meters = 1 / LongNumber;
    [unroll]
    for (int index = WaveCount - 1; index >= SimpleFirstWave; index--)
    {
        float4 wave = Waves[index];
        float rate = dot(wave.xyz, direction), across = dot(wave.xyz, normal);
        float view = rate - across * toward;
        float square = number * number - across * across;
        float weight = exp(-SimpleFade * pixel * pixel * (square + view * view * stretch)) * Slopes[index / 4][index % 4] * meters;
        float sine, cosine;
        sincos(wave.w + rate * distance + push, sine, cosine);
        slope += wave.xyz * (weight * cosine);
        push += SimplePush * sine;
        kept += weight * weight * square;
        number *= NumberRatio;
        meters *= 1 / NumberRatio;
    }
    variance = Ripples + max(SlopeVariance - kept / 2, 0) * strength * strength;
    return (slope - normal * dot(slope, normal)) * strength;
}

// Bubbles gather in bands. A pixel that holds many of them shows their mean.
float FoamBand(int factor, float3 place, float size)
{
    [branch]
    if (factor * size >= 1)
        return 0.62;
    return lerp(1 - abs(2 * IceNoise(factor * FoamCell, factor * place) - 1), 0.62, Smooth(0.3, 1, factor * size));
}

// Part of the surface below foam: whitecaps that stay behind their crest, breaking waves and the edge of the water.
float Foam(float3 direction, float distance, float facing, float height, float3 before, float bottom)
{
    if (FoamShare == 0)
        return 0;
    // Foam becomes its mean as the long waves that carry it fade along the view. Otherwise a dark band would lie before it.
    float mean = Smooth(0, 1, distance * PixelAngle * LongNumber / facing);
    if (mean == 1)
        return FoamShare;
    // Waves break where the ground rises, and have little left behind that on a wide shoal.
    float shallow = (1 - Smooth(0, 5 * WaveSpread, bottom)) * (0.5 + 0.5 * Smooth(0, 1.5 * WaveSpread, bottom));
    float shoreline = 1 - Smooth(0, 0.1 + 0.9 * WaveSpread, bottom);
    float edge = FoamEdge - 0.3 - shallow;
    // A wave breaks along a part of its crest only.
    float3 place = FoamPlace + direction * (distance * FoamScale);
    float wide = 2.4 * IceNoise(FoamCell, place) - 1.2;
    float amount = Smooth(edge, edge + 1.3, height + wide);
    // Foam stays behind its crest and fades.
    float3 behind = float3(0.78, 0.56, 0.34) * smoothstep(edge, edge + 1.3, before + wide);
    amount = max(amount, max(behind.x, max(behind.y, behind.z)));
    // The edge of the water foams as a wave runs up.
    amount = max(amount, shoreline * (0.7 + 0.2 * Smooth(-0.5, 1, height) + 0.15 * wide));
    if (amount <= 0)
        return mean * FoamShare;
    float size = distance * PixelAngle / sqrt(facing) * FoamScale;
    float pattern = 0.35 * FoamBand(5, place, size) + 0.4 * FoamBand(17, place, size) + 0.25 * FoamBand(53, place, size);
    float foam = Smooth(0.95 - 0.7 * amount, 1.25 - 0.55 * amount, pattern) * (0.45 + 0.5 * amount);
    return lerp(foam, FoamShare, mean);
}

// How much the waves above gather the light of the sun on the ground, one on average. Each wave is a lens, and the
// determinant of all lenses together says how far the light between neighboring rays is drawn together.
float GatherLight(float3 direction, float behind, float3 normal, float facing, float bottom)
{
    float pixel = behind * PixelAngle;
    float number = LongNumber * pow(NumberRatio, WaveCount - 1 - LastLens);
    float clear = (1 - Smooth(0.5 * SeabedDepth, SeabedDepth, bottom)) * Smooth(0, 0.3, bottom) *
        (1 - Smooth(0.25, 1, pixel * number / facing));
    [branch]
    if (clear <= 0)
        return 1;
    // Back from the ground to the surface, along the light that the water has bent.
    float3 side = (Sun - normal * dot(Sun, normal)) / WaterIndex;
    float3 place = direction * behind + (normal + side / sqrt(1 - dot(side, side))) * bottom;
    float3 along = normalize(Waves[WaveCount - 1].xyz - normal * dot(Waves[WaveCount - 1].xyz, normal));
    float3 aside = cross(normal, along);
    // Far below, the light of many lenses mixes and none of them stays sharp.
    float reach = SeabedFocus * (1 - exp(-bottom));
    float push = 0, first = 1, second = 1, mixed = 0, spread = 0;
    [unroll]
    for (int index = LastLens; index >= FirstLens; index--)
    {
        float4 wave = Waves[index];
        float sine = sin(wave.w + dot(wave.xyz, place) + push);
        push += LensPush * sine;
        float width = number * pixel / facing;
        float bend = reach * LensStrength * Slopes[index / 4][index % 4] / number * exp(-0.3 * width * width);
        spread += bend * number * number * (bend * number * number);
        bend *= sine;
        float x = dot(wave.xyz, along), y = dot(wave.xyz, aside);
        first -= bend * x * x;
        second -= bend * y * y;
        mixed -= bend * x * y;
        number *= NumberRatio;
    }
    // Measured over the spread of the lenses, so that the ground keeps its brightness on average. Without lenses it is one.
    float gathered = (1 + LensBlur) * exp(-0.35 * spread) / (LensBlur + abs(first * second - mixed * mixed));
    // Under a cloud more of the light comes from the sky, which no wave gathers.
    float sunny = SeabedLight * Open;
    return 1 + sunny / max(sunny + 1 - SeabedLight, 0.000001) * clear * (gathered - 1);
}

float Fresnel(float cosine, float variance)
{
    float deviation = sqrt(variance);
    return Normal + (1 - Normal) * pow(1 - cosine, 5 * exp(-2.69 * deviation)) / (1 + 22.7 * deviation * sqrt(deviation));
}

// Share of a light that the waves reflect to the camera.
float Glint(float3 light, float open, float3 direction, float3 normal, float3 surface, float variance)
{
    float height = dot(light, normal);
    if (!(height > -0.02))
        return 0;
    float3 halfVector = light - direction;
    if (!(dot(halfVector, halfVector) > MinimumHalfVectorLengthSquared))
        return 0;
    float3 middle = normalize(halfVector);
    float cosine = max(dot(middle, surface), 0.0001);
    float square = cosine * cosine;
    float density = exp((1 - 1 / square) / variance) / (Pi * variance * square * square);
    float view = max(-dot(direction, surface), 0.05);
    float fresnel = Normal + (1 - Normal) * pow(1 - saturate(dot(middle, light)), 5);
    return open * min(fresnel * density / (4 * view), 64) * Smooth(-0.02, 0.04, height);
}

struct WaterLamps
{
    // Light on even ice and on the slopes of foam, and what the waves reflect.
    float3 Ice;
    float3 Foam;
    float3 Glint;
};

WaterLamps LampsOnWater(float2 pixel, float depth, float3 direction, float distance, float3 normal, float3 surface, float variance)
{
    WaterLamps light = (WaterLamps)0;
    float3 local = LampEye + direction * distance;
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
            // A lamp below the surface lights nothing on it.
            [branch] if (any(color > 0) && dot(normal, toLight) > -0.02)
            {
                color *= LampVisibility(lamp, shadows, away, normal);
                light.Ice += color * saturate(dot(normal, toLight));
                light.Foam += color * saturate(dot(surface, toLight));
                light.Glint += color * Glint(toLight, 1, direction, normal, surface, variance);
            }
        }
    }
    return light;
}

// Noise from -1 to 1 with cells of a kilometre and of a third of it.
float IceField(float3 place)
{
    return clamp(1.3 * (IceNoise(FieldCell, place) + IceNoise(3 * FieldCell, 3 * place)) - 1.3, -1, 1);
}

float FloeBorder(float square, float nearest, float3 middle, float3 other)
{
    return (square - nearest) / (2 * max(length(middle - other), 0.001));
}

// The cover and the color of one place, in units of the lattice of the floes.
float Floe(float3 place, float share, float footprint, out float3 albedo)
{
    // Waves with a whole number of periods in each cell bend the straight borders and fit across all cells.
    place += 0.045 * sin(2 * Pi * place.yzx) + 0.02 * sin(4 * Pi * place.zxy + 1);
    float3 cell = floor(place);
    float3 inside = place - cell;
    float4 near = 9;
    float3 a = 0, b = 0, c = 0, d = 0;
    float2 kind = 0;
    [loop]
    for (int index = 0; index < 27; index++)
    {
        int3 offset = int3(index % 3, index / 3 % 3, index / 9) - 1;
        float3 hash = IceHash(FloeCell + int3(cell) + offset);
        float3 middle = float3(offset) + 0.1 + 0.8 * hash - inside;
        float square = dot(middle, middle);
        if (square < near.x)
        {
            near = float4(square, near.xyz);
            d = c;
            c = b;
            b = a;
            a = middle;
            // The digits below the place are free for other uses.
            kind = frac(hash.xy * float2(61, 53));
        }
        else if (square < near.y)
        {
            near.yzw = float3(square, near.yz);
            d = c;
            c = b;
            b = middle;
        }
        else if (square < near.z)
        {
            near.zw = float2(square, near.z);
            d = c;
            c = middle;
        }
        else if (square < near.w)
        {
            near.w = square;
            d = middle;
        }
    }

    // Distance to the closest border with one of three neighbors. Late floes are small and vanish first.
    float border = min(FloeBorder(near.y, near.x, b, a), min(FloeBorder(near.z, near.x, c, a), FloeBorder(near.w, near.x, d, a)));
    float gap = 0.012 + 0.09 * (1 - share) + max(kind.x + 0.25 - 1.25 * share, 0);
    float rim = 1 - Smooth(gap, gap + 0.16, border);
    albedo = lerp(float3(0.74, 0.80, 0.85) * (0.9 + 0.1 * kind.y), float3(0.50, 0.68, 0.77), 0.6 * rim);
    return Smooth(gap - 0.5 * footprint, gap + FloeEdge + 0.5 * footprint, border);
}

// Part of the surface that ice covers, and its radiance.
float Ice(float3 direction, float distance, float3 normal, float facing, out float3 color, out float3 albedo)
{
    color = 0;
    albedo = float3(0.70, 0.76, 0.81);
    float share = IceCover;
    if (share == 0)
        return 0;
    if (share < 0)
    {
        share = IceShare(normal);
        if (share <= -FieldShare)
            return 0;
        // Far behind the edge no field opens.
        [branch]
        if (share < 1 + FieldShare)
            share += FieldShare * IceField(FieldPlace + direction * (distance * FieldScale));
        share = saturate(share);
        if (share == 0)
            return 0;
    }

    // A pixel that holds whole floes shows their mean.
    float footprint = distance * PixelAngle * FloeScale / sqrt(facing);
    float mean = Smooth(0.2, 0.8, footprint);
    float cover = share * share * (1.6 - 0.7 * share);
    [branch]
    if (mean < 1)
    {
        float3 near;
        float floe = Floe(FloePlace + direction * (distance * FloeScale), share, footprint, near);
        cover = lerp(floe, cover, mean);
        albedo = lerp(near, albedo, mean);
    }
    color = albedo * (IceLight + SunLight * (Open * max(dot(Sun, normal), 0)));
    // The swimmer keeps a hole open.
    return cover * Smooth(1, 3, distance);
}

// Ground that the last waves have reached is darker.
float Wet(float3 direction, float behind)
{
    float middle = (Radius + Altitude) * dot(Up, direction);
    float height = (Altitude * (2 * Radius + Altitude) + behind * (2 * middle + behind)) / (2 * Radius);
    float reach = 0.7 * WaveSpread;
    if (Reach != 0 || !(height < reach))
        return 0;
    return (1 - Smooth(0.3 * reach, reach, height)) * (1 - Smooth(60, 160, behind));
}

// The scene that a pixel of water reflects, with its share in the alpha. The rest is the computed sky.
float4 Mirrored(WaterVertex input, float3 direction, float distance, float viewDepth, float3 normal, float3 reflected, float variance)
{
    [branch]
    if (variance >= MirrorFadeEnd)
        return 0;
    float2 rim = float2(length(Right), length(Top));
    float3x3 camera = float3x3(Right / rim.x, Top / rim.y, Forward);
    // A wave can turn the ray down to the next wave, which throws it up again.
    reflected = RaiseMirrorRay(reflected, normal);
    float3 origin = mul(camera, direction * distance), up = mul(camera, normal);
    MirrorView view;
    view.Edge = rim;
    view.DepthOffset = DepthOffset;
    view.DepthScale = DepthScale;
    view.Near = NearPlane;
    view.Size = ImageSize;
    MirrorHit hit = TraceMirror(view, SceneDepth, MirrorDepth, float2(0.5 + 0.5 * input.Screen.x, 0.5 - 0.5 * input.Screen.y) * ImageSize, origin,
        normalize(mul(camera, reflected)), up, up);
    [branch]
    if (hit.Weight == 0)
        return 0;
    float4 color = ReadMirror(view, MirrorColor, MirrorFilter, hit, origin, up, max(-dot(direction, normal), 0), max(variance - SmoothVariance, 0)) *
        (1 - Smooth(MirrorFadeStart, MirrorFadeEnd, variance));
    // Where a later pass adds the fog, it knows the way to the water alone. This is the rest of the way.
    float near = FogOpacity * saturate((viewDepth - FogStart) * FogScale);
    float whole = FogOpacity * saturate((hit.ViewDepth - FogStart) * FogScale);
    color.rgb = lerp(color.rgb, Fog * color.a, (1 - FogAmount) * max(whole - near, 0) / max(1 - near, 0.001));
    return color;
}

// The simple sea is a shader of its own, so it does not pay for anything that it leaves out. So is the sea that reflects the scene.
WaterPixel Above(WaterVertex input, bool simple, bool mirrors = false)
{
    float3 ray = Forward + input.Screen.x * Right + input.Screen.y * Top;
    float rayLength = length(ray);
    float3 direction = ray / rayLength;
    float depth = SceneDepth.Load(int3(input.Position.xy, 0));
    float behind = Behind(depth, rayLength);
    float distance;
    float3 groups = 0;
    bool found;
    if (simple)
        found = TryHit(direction, distance);
    else
        found = TryWaves(direction, behind, distance, groups);
    if (!found || behind <= distance)
    {
        float wet = !simple && depth < 1 ? Wet(direction, behind) : 0;
        if (wet == 0)
            discard;
        WaterPixel ground;
        ground.Color = float4(0, 0, 0, WaterMark);
        ground.Keep = float4((1 - 0.45 * wet).xxx, 1);
        return ground;
    }

    float viewDepth = distance / rayLength;
    float3 normal = SurfaceNormal(direction, distance);
    float facing = max(-dot(direction, normal), 0.0001);
    float way = behind - distance;
    float bottom = way * facing;
    // The cloud coordinates of water start at the camera.
    Open = CloudSunlight(direction * distance);
    float shore = Smooth(0, 0.12 + distance * distance * (6e-8 / DepthOffset), bottom);
    float3 white, albedo;
    float cover = Ice(direction, distance, normal, facing, white, albedo) * shore;
    float3 color = white;
    float3 keep = 0;
    float4 seen = 0;
    float3 surface = normal;
    float variance = Ripples;
    float foam = 0;
    // Closed ice hides the water, its waves and the ground below.
    [branch]
    if (cover < 1)
    {
        float height = 0;
        float3 before = 0;
        float strength = 0.3 + 0.7 * Smooth(0, 3, bottom);
        float3 slope;
        if (simple)
            slope = SimpleSlope(direction, distance, normal, facing, strength, variance);
        else
            slope = Slope(direction, distance, normal, facing, groups, strength, variance, height, before);
        surface = normalize(normal - slope);
        float cosine = clamp(-dot(direction, surface), 0.0001, 1);
        float fresnel = Fresnel(cosine, variance) * shore;

        float3 reflected = direction + 2 * cosine * surface;
        float3 sky = lerp(Horizon, Zenith, sqrt(saturate(dot(reflected, normal))));
        float3 through = depth < 1 ? exp(-Extinction * (way + bottom)) : 0;
        keep = through * (1 - fresnel);
        [branch]
        if (!simple && SeabedLight != 0 && depth < 1 && bottom < SeabedDepth)
            keep *= GatherLight(direction, behind, normal, facing, bottom);
        float3 deep = Deep;
        if (!simple)
        {
            // Crests are thin. Light passes them, most against the sun.
            float against = max(dot(direction, Sun), 0);
            deep *= 1 + clamp(height, -0.6, 2.5) * (0.35 + 0.9 * against * against * against);
        }
        // Deep water sends back light of the sun and of the sky.
        float3 sunny = SunLight * max(dot(Sun, normal), 0);
        deep *= 1 - (1 - Open) * sunny / max(sunny + IceLight, 0.000001);
        if (mirrors)
            seen = Mirrored(input, direction, distance, viewDepth, normal, reflected, variance) * (fresnel * (1 - cover));
        color = deep * (1 - through) * (1 - fresnel) + sky * fresnel +
            SunLight * Glint(Sun, Open, direction, normal, surface, variance) * shore;
        if (!simple)
        {
            foam = Foam(direction, distance, facing, height, before, bottom) * shore;
            color = lerp(color, FoamAlbedo * (IceLight + SunLight * (Open * max(dot(Sun, surface), 0))), foam);
            keep *= 1 - foam;
            seen *= 1 - foam;
        }
        color = lerp(color, white, cover);
        keep *= 1 - cover;
        // The reflected scene takes the place of the sky.
        if (mirrors)
            color -= sky * seen.a;
    }
    [branch]
    if (LampsShine())
    {
        WaterLamps lamps = LampsOnWater(input.Position.xy, viewDepth, direction, distance, normal, surface, variance);
        float3 open = lerp(lamps.Glint * shore, FoamAlbedo * lamps.Foam, foam);
        color = min(color + lerp(open, albedo * lamps.Ice, cover), LAMP_BRIGHTEST);
    }

    // The scene behind already carries the fog of its own distance, which is close to this one where it shows.
    float fog = FogAmount * FogOpacity * saturate((viewDepth - FogStart) * FogScale);
    WaterPixel pixel;
    // Only the optical target takes the alpha.
    pixel.Color = float4(color * (1 - fog) + Fog * fog * (1 - keep), WaterMark);
    // So does the reflected scene, whose way is about as long as the one over the water.
    if (mirrors)
        pixel.Color.rgb += seen.rgb - Fog * (fog * seen.a);
    pixel.Keep = float4(keep, 1);
    return pixel;
}

WaterPixel WaterPS(WaterVertex input)
{
    return Above(input, false);
}

WaterPixel WaterMirrorPS(WaterVertex input)
{
    return Above(input, false, true);
}

WaterPixel WaterSimplePS(WaterVertex input)
{
    return Above(input, true);
}

// The surface as an opaque depth. Sky, clouds, fog and rain then end at the water.
float WaterDepthPS(WaterVertex input) : SV_Depth
{
    float3 ray = Forward + input.Screen.x * Right + input.Screen.y * Top;
    float rayLength = length(ray);
    float distance;
    bool found = TryHit(ray / rayLength, distance);
    // Crests rise above the horizon of the sphere for a low camera.
    [branch]
    if (!found && Altitude < WaveReach)
    {
        float3 groups;
        found = TryWaves(ray / rayLength, 1e30, distance, groups);
    }
    if (!found)
        discard;
    return clamp(DepthScale - DepthOffset / (distance / rayLength), 0, LastDepth);
}

// The finished water and wet ground of the optical world for the replayed world, which has the fog of its distance.
float4 WaterCopyPS(WaterVertex input) : SV_Target
{
    int3 pixel = int3(input.Position.xy, 0);
    float depth = OpticalDepth.Load(pixel);
    // Nothing is loaded for the open sky.
    [branch]
    if (depth == 1)
        discard;
    float4 color = OpticalColor.Load(pixel);
    if (color.a != WaterMark)
        discard;
    float fog = FogOpacity * saturate((DepthOffset / (DepthScale - depth) - FogStart) * FogScale);
    return float4(lerp(color.rgb, Fog, fog), 1);
}

// The water between the scene and a camera below the surface.
WaterPixel UnderwaterPS(WaterVertex input)
{
    float3 ray = Forward + input.Screen.x * Right + input.Screen.y * Top;
    float rayLength = length(ray);
    float3 direction = ray / rayLength;
    float behind = Behind(SceneDepth.Load(int3(input.Position.xy, 0)), rayLength);
    float distance;
    TryHit(direction, distance);
    float3 through = exp(-Extinction * min(behind, distance));
    float3 deep = Deep * (1 + 0.8 * dot(direction, Up));
    float3 keep = through;
    float3 color = deep * (1 - through);
    if (behind > distance)
    {
        float3 normal = SurfaceNormal(direction, distance);
        float facing = max(dot(direction, normal), 0.0001);
        float variance, height;
        float3 before, slope;
        [branch]
        if (Simple != 0)
            slope = SimpleSlope(direction, distance, normal, facing, 1, variance);
        else
            slope = Slope(direction, distance, normal, facing, WaveGroups(direction, distance), 1, variance, height, before);
        float cosine = clamp(dot(direction, normalize(normal - slope)), 0.0001, 1);
        // Outside of a cone of 49 degrees the surface is a mirror.
        float outside = 1 - WaterIndex * WaterIndex * (1 - cosine * cosine);
        float fresnel = outside > 0 ? Fresnel(sqrt(max(outside, 0)), variance) : 1;
        // Ice lies on the water without air between, so it is no mirror. A little light comes through it, mostly blue.
        float3 white, albedo;
        float cover = Ice(direction, distance, normal, facing, white, albedo);
        keep = through * ((1 - fresnel) * (1 - cover));
        color = deep * (1 - keep - through * cover) + through * cover * white * float3(0.06, 0.14, 0.18);
    }
    WaterPixel pixel;
    pixel.Color = float4(color, 0);
    pixel.Keep = float4(keep, 1);
    return pixel;
}
