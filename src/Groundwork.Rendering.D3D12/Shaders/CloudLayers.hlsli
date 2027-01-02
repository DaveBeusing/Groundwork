// Twin of src/Groundwork.Rendering/Optics/CloudLayerField.cs. Keep both in step. The twin calculates the noise that this
// file reads from CloudColumnMap and CloudBulgeVolume.
// Positions, distances and extinction use planet radii. The includer declares CloudLayerConstants as CloudStack.
#ifndef CLOUD_LAYERS_INCLUDED
#define CLOUD_LAYERS_INCLUDED

#define CLOUD_LAYER_COUNT 3

// 160 bytes. The wind axis rides in the fourth offset components, one per layer.
struct CloudLayerConstants
{
    float4 Shell[CLOUD_LAYER_COUNT];  // base radius, thickness, extinction of a full column (0: absent), cells per radius
    float4 Shape[CLOUD_LAYER_COUNT];  // coverage, convection, streaks, anvil
    float4 Offset[CLOUD_LAYER_COUNT]; // advection in cells, wind axis component
    uint4 Common;                     // seed, lowest base radius (float), highest top radius (float), detail (float)
};

// Map of the columns around the camera, one layer in each channel. Equal areas around a centre that moves in steps, so
// the texels stay in place on the planet. Their size grows with the distance. The map ends behind the last visible cloud.
struct CloudColumnView
{
    float4 CentreFinest; // direction of the centre, distance at which the texels are twice as large as in the centre
    float4 AcrossScale;  // direction to the right, inverse of the natural logarithm at the border
};

float2 CloudBounds(CloudLayerConstants stack) { return asfloat(stack.Common.yz); }

// Zero keeps the smooth shapes and the sky light of the height alone. Shaders with detail are copies of their own, because
// even the unused code slows a march down.
#if defined(CLOUD_DETAIL)
float CloudDetail(CloudLayerConstants stack) { return asfloat(stack.Common.w); }
#else
float CloudDetail(CloudLayerConstants stack) { return 0; }
#endif

float CloudSmooth(float value) { float t = saturate(value); return t * t * (3 - 2 * t); }

uint CloudHash(int3 cell, uint seed, uint mask)
{
    uint3 wrapped = uint3(cell) & mask;
    uint hash = seed ^ wrapped.x * 0x8da6b343u ^ wrapped.y * 0xd8163841u ^ wrapped.z * 0xcb1ab31fu;
    hash = (hash ^ (hash >> 16)) * 0x7feb352du;
    hash = (hash ^ (hash >> 15)) * 0x846ca68bu;
    return hash ^ (hash >> 16);
}

float3 CloudPoint(uint hash) { return float3(hash & 1023u, (hash >> 10) & 1023u, (hash >> 20) & 1023u) / 1023.0; }

// Three independent values from one set of eight corners.
float3 CloudValues(float3 position, uint seed, uint mask)
{
    int3 cell = int3(floor(position));
    float3 f = position - floor(position);
    f = f * f * (3 - 2 * f);
    float3 sum = 0;
    [unroll] for (uint i = 0; i < 8; i++)
    {
        uint3 corner = uint3(i & 1u, (i >> 1) & 1u, i >> 2);
        float3 weight = lerp(1 - f, f, float3(corner));
        sum += CloudPoint(CloudHash(cell + int3(corner), seed, mask)) * (weight.x * weight.y * weight.z);
    }
    return sum;
}

// Inverted cellular noise: one at a cell centre, zero far from all of them. Points stay within the middle
// half of their cell, so the eight nearest cells always hold the closest point.
float CloudCells(float3 position, uint seed, uint mask)
{
    position -= 0.5;
    int3 cell = int3(floor(position));
    float3 f = position - floor(position);
    float nearest = 4;
    [unroll] for (uint i = 0; i < 8; i++)
    {
        uint3 corner = uint3(i & 1u, (i >> 1) & 1u, i >> 2);
        float3 delta = f - (float3(corner) - 0.25 + 0.5 * CloudPoint(CloudHash(cell + int3(corner), seed, mask)));
        nearest = min(nearest, dot(delta, delta));
    }
    return saturate(1 - sqrt(nearest) / 0.9);
}

// Smooth and between minus one and one, with a period of one.
float3 CloudWave(float3 phase)
{
    float3 t = abs(2 * (phase - floor(phase)) - 1);
    return 2 * t * t * (3 - 2 * t) - 1;
}

// Three times as large and turned, in whole numbers.
float3 CloudTurn(float3 cells)
{
    return float3(dot(cells, float3(1, 2, 2)), dot(cells, float3(2, 1, -2)), dot(cells, float3(2, -2, 1)));
}

// Moves the cells off their grid without a lookup. Both waves repeat after eight cells.
float3 CloudBend(float3 cells) { return cells + 0.3 * CloudWave(cells.yzx * 0.375) + 0.15 * CloudWave(cells.zxy * 0.625); }

// Share of the small cells that break up a sheet with gaps. Heaps, fibres and closed decks have none.
float CloudRelief(float4 shape, float closed) { return (1 - closed) * (1 - shape.z) * saturate(2 * (1 - shape.y)); }

// Carving takes more from heaps than from sheets, and small cells take from both. Exponent and bumps give that area back.
float CloudArea(float4 shape, float relief)
{
    float gaps = shape.x * (1 - shape.x);
    return pow(shape.x, lerp(0.7, 0.34, shape.y)) + 1.8 * gaps * gaps + 0.16 * relief * saturate(9 * shape.x);
}

float CloudWidth(float4 shape) { return lerp(0.5, 0.6, shape.y); }

// Spreads the mixed noise to an even distribution, so the coverage is the covered share of the area.
float CloudUniform(float value) { return 1 / (1 + exp(-(value - 0.5) * 12)); }

// Streaks draw the pattern out to eight times its length along the wind.
float3 CloudChart(CloudLayerConstants stack, uint layer, float3 cells)
{
    float3 wind = float3(stack.Offset[0].w, stack.Offset[1].w, stack.Offset[2].w);
    return cells - wind * (dot(cells, wind) * 0.875 * stack.Shape[layer].z) - stack.Offset[layer].xyz;
}

// Mixed noise that decides whether a cloud stands in this direction from the planet centre. The most expensive part of
// the density, and the same for every height. One pass per frame writes it into CloudColumnMap.
float CloudColumnField(CloudLayerConstants stack, uint layer, float3 direction)
{
    float4 shell = stack.Shell[layer];
    float coverage = stack.Shape[layer].x;
    float convection = stack.Shape[layer].y;
    float anvil = stack.Shape[layer].w;
    uint seed = stack.Common.x + layer * 0x9e3779b9u;
    // The column is read on the layer base, so a cloud stands upright instead of leaning with the 3D noise.
    float3 ground = CloudChart(stack, layer, direction * (shell.x * shell.w));
    // Bending the cells keeps heaps from looking like discs.
    float3 bend = CloudValues(ground * 2, seed ^ 0x510e527fu, 63u) - 0.5;
    // Noise shows the axes of its grid as rows of heaps and as straight storm walls. Bent cells hide the rows, a turn
    // hides the walls. One period of the advection moves the turned chart by 32 cells, so its noise repeats after 32.
    float cells = CloudCells(CloudBend(ground) + 0.7 * bend, seed, 63u);
    float broad = CloudValues(CloudBend(CloudTurn(ground) / 8) + 0.2 * bend, seed ^ 0x6a09e667u, 31u).x;
    // Heaps follow the cells. Sheets follow the broad field and keep the cells as a weak relief.
    // Storms gather several cells into one cluster, so a layer keeps its cell size while a storm builds up.
    // A closed deck loses its cells: rain falls from an even grey sky.
    float closed = CloudSmooth((coverage - 0.55) / 0.45);
    float share = lerp(lerp(0.38, 0.65, convection), 0.3, anvil) * (1 - 0.7 * closed * (1 - convection));
    float mixed = lerp(broad, cells, share);
    // A sheet with gaps breaks up into small cells. Without them each piece is a smooth disc with an evenly lit base and a
    // hard rim. The cells start from the height where the cloud is full, so their seams also cross its middle.
    float relief = CloudRelief(stack.Shape[layer], closed);
    [branch] if (relief > 0)
    {
        float column = CloudUniform(mixed);
        column = lerp(column, min(column, 1 - CloudArea(stack.Shape[layer], relief) + CloudWidth(stack.Shape[layer])), relief) -
            0.5 * relief * (0.7 - CloudCells(CloudBend(CloudTurn(ground)) + 0.7 * bend, seed ^ 0x1f83d9abu, 63u));
        // The map keeps the value before the spread, between zero and one.
        column = clamp(column, 0.0025, 0.9975);
        mixed = 0.5 + log(column / (1 - column)) / 12;
    }
    return mixed;
}

#define CLOUD_COLUMN_TEXELS 1024

float3 CloudColumnDirection(CloudColumnView view, float2 place)
{
    float2 across = 2 * place - 1;
    float border = length(across);
    float chord = min(view.CentreFinest.w * (exp(border / view.AcrossScale.w) - 1), 2);
    float2 level = across * (chord * sqrt(1 - 0.25 * chord * chord) / max(border, 0.000001));
    return view.CentreFinest.xyz * (1 - 0.5 * chord * chord) + view.AcrossScale.xyz * level.x +
        cross(view.CentreFinest.xyz, view.AcrossScale.xyz) * level.y;
}

float2 CloudColumnPlace(CloudColumnView view, float3 direction)
{
    float2 level = float2(dot(direction, view.AcrossScale.xyz), dot(direction, cross(view.CentreFinest.xyz, view.AcrossScale.xyz)));
    float border = log(1 + length(direction - view.CentreFinest.xyz) / view.CentreFinest.w) * view.AcrossScale.w;
    return 0.5 + level * (0.5 * border / max(length(level), 0.000001));
}

// Cellular noise with a period of sixteen cells, eight texels for each. It never changes. All bulges read it.
// Of fourteen patterns this one follows the axes least, over 24 seeds of the layers.
#define CLOUD_BULGE_PERIOD 16
#define CLOUD_BULGE_TEXELS 128
#define CLOUD_BULGE_MEAN 0.453
float CloudBulgeField(float3 cells) { return CloudCells(cells, 0x3c6ef372u, CLOUD_BULGE_PERIOD - 1); }

#if !defined(CLOUD_NOISE_PASS)
Texture2D<float4> CloudColumnMap : register(t7);
Texture3D<float> CloudBulgeVolume : register(t8);
SamplerState CloudColumnSampler : register(s0);
SamplerState CloudBulgeSampler : register(s1);

// The seed moves the pattern by whole cells.
float CloudBulges(float3 cells, uint seed)
{
    cells += float3(seed & 15u, (seed >> 4) & 15u, (seed >> 8) & 15u);
    return CloudBulgeVolume.SampleLevel(CloudBulgeSampler, frac(cells / CLOUD_BULGE_PERIOD), 0);
}

// How much of the carving a sample shows: all of it, the largest folds near the start of a way to the sun, or the mean.
#define CLOUD_CARVED 0
#define CLOUD_FOLDED 1
#define CLOUD_SMOOTH 2

float CloudLayerDensity(CloudLayerConstants stack, CloudColumnView view, uint layer, float3 position, uint carving, float level)
{
    bool lightSample = carving != CLOUD_CARVED;
    float4 shell = stack.Shell[layer];
    float coverage = stack.Shape[layer].x;
    float convection = stack.Shape[layer].y;
    float streaks = stack.Shape[layer].z;
    float anvil = stack.Shape[layer].w;
    uint seed = stack.Common.x + layer * 0x9e3779b9u;
    float radius = length(position);
    float height = (radius - shell.x) / shell.y;
    if (height <= 0 || height >= 1) return 0;
    // The column is read on the layer base, so a cloud stands upright instead of leaning with the 3D noise.
    float detail = CloudDetail(stack) * (1 - streaks);
    float3 direction = position / radius;
    // A lean that changes with the height turns upright walls into overhangs and notches. Whole numbers of waves keep the
    // period of the advection.
    // Light samples stand for a long way and do without it.
    [branch] if (detail > 0 && !lightSample)
    {
        float3 cells = CloudChart(stack, layer, position * shell.w);
        direction = normalize(direction + detail / (shell.w * radius) * (0.07 * CloudWave(cells.yzx * 2) + 0.035 * CloudWave(cells.zxy * 5)));
    }
    float column = CloudColumnMap.SampleLevel(CloudColumnSampler, CloudColumnPlace(view, direction), 0)[layer];
    float closed = CloudSmooth((coverage - 0.55) / 0.45);
    float relief = CloudRelief(stack.Shape[layer], closed);
    float excess = CloudUniform(column) - 1 + CloudArea(stack.Shape[layer], relief);
    float width = CloudWidth(stack.Shape[layer]);
    // A light sample stands for a long way. With sharp margins each sample would print the gaps of a deck once more on
    // the cloud beside them, as pale bands. A wider margin around the same middle blends the bands.
    if (lightSample) excess = 0.525 * width + (excess - 0.525 * width) / (1 + 5 * saturate(3 * closed) * level * shell.w);
    if (excess <= 0) return 0;
    // The margin of a cloud is lower than its middle: domes for heaps, a short bevel for sheets.
    float body = saturate(excess / width);
    float top = lerp(0.6 + 0.4 * body, 0.15 + 0.85 * sqrt(body), convection);
    // A shield spreads wider than its tower: the lower part needs a stronger column.
    float tower = anvil * (1 - CloudSmooth((height - 0.6) / 0.25));
    body = saturate(body - 0.3 * tower * CloudSmooth(height / 0.35));
    top = lerp(top, 0.8 + 0.2 * body, anvil * CloudSmooth(body / 0.25));
    // Margins fill up as the gaps close. A full deck must not thin out where the column is weakest.
    // The last gaps keep rounded margins, so this comes late.
    float filled = closed * closed * closed;
    // Gaps taper off and widen upwards. The taper narrows with the gaps, so a full deck keeps its depth.
    body = lerp(body, saturate(excess / (1.001 - coverage) - height), filled);
    top = lerp(top, 0.7 + 0.3 * top, filled);
    // The envelope rises slowly from the margin to the middle, so the carving moves the surface by metres.
    // Small cells need a wider margin for that.
    float envelope = saturate((top - height) / lerp(0.3, 0.7, convection * (1 - filled))) * saturate(body / (0.7 + 0.3 * relief));
    if (envelope <= 0) return 0;
    // The same rise above the base lets the carving shape the underside too.
    // The low margins of a storm are too thin for all of it.
    envelope *= lerp(1, saturate(0.35 + height / 0.25), detail * (1 - 0.5 * anvil));
    // Bulges of three sizes. The smallest soften the margin.
    float carve = 0.5;
#if defined(CLOUD_DETAIL)
    float weight = lerp(lerp(0.5, 0.85, convection), 1, streaks);
    float softness = lerp(0.5, 1, streaks);
    [branch] if (!lightSample || (carving == CLOUD_FOLDED && detail > 0))
#else
    [branch] if (!lightSample)
#endif
    {
        // Whole-number turns keep the period of the advection. Three axes and bent cells hide the noise grid.
        float3 fine = CloudChart(stack, layer, position * shell.w);
#if defined(CLOUD_DETAIL)
        float3 turned = CloudTurn(fine);
        float large = CloudBulges(CloudBend(turned), seed ^ 0xbb67ae85u);
        // The largest bulges also shade each other.
        carve += 0.9 * detail * (CLOUD_BULGE_MEAN - large);
        [branch] if (!lightSample)
        {
            // Detail has deeper folds instead of the smallest bulges. That saves a lookup and keeps the margins steady.
            float depth = lerp(1, 1.3, detail);
            float small = 0.2 * (1 - detail);
            carve = depth * (1 - 0.5 * large) + detail * (1.04 * CLOUD_BULGE_MEAN - 0.8);
            // The other bulges only take from the carving. Where the sample is solid without them or empty with all of
            // them, they change nothing.
            float solid = envelope - carve * weight;
            [branch] if (solid < softness && solid + depth * (0.3 + small) * weight > 0)
            {
                float3 second = float3(dot(fine, float3(1, 4, 8)), dot(fine, float3(4, 7, -4)), dot(fine, float3(8, -4, 1)));
                carve -= depth * 0.3 * CloudBulges(CloudBend(second), seed ^ 0x3c6ef372u);
                [branch] if (small > 0)
                {
                    float3 third = float3(dot(turned, float3(2, 3, 6)), dot(turned, float3(3, -6, 2)), dot(turned, float3(6, 2, -3)));
                    carve -= depth * small * CloudBulges(CloudBend(third), seed ^ 0xa54ff53au);
                }
            }
        }
#else
        float3 second = float3(dot(fine, float3(1, 4, 8)), dot(fine, float3(4, 7, -4)), dot(fine, float3(8, -4, 1)));
        fine = CloudTurn(fine);
        float3 third = float3(dot(fine, float3(2, 3, 6)), dot(fine, float3(3, -6, 2)), dot(fine, float3(6, 2, -3)));
        carve = 1 - (0.5 * CloudBulges(CloudBend(fine), seed ^ 0xbb67ae85u) + 0.3 * CloudBulges(CloudBend(second), seed ^ 0x3c6ef372u) +
            0.2 * CloudBulges(CloudBend(third), seed ^ 0xa54ff53au));
#endif
    }
    carve *= lerp(lerp(0.5, 0.85, convection), 1, streaks);
    // Droplets grow on the way up: a cloud is thin at its base and margin and dense in its upper middle.
    float inside = saturate((envelope - carve) / lerp(0.5, 1, streaks));
    return inside * saturate(height / 0.06) * lerp(0.5 + 0.9 * height, 1, streaks);
}

// Extinction per planet radius, summed over all layers.
float CloudLayersExtinction(CloudLayerConstants stack, CloudColumnView view, float3 position, uint carving, float level)
{
    float sum = 0;
    // A loop would make the shaders smaller, but WARP removes its device in some frames when the composites hold one.
    [unroll] for (uint layer = 0; layer < CLOUD_LAYER_COUNT; layer++)
        [branch] if (stack.Shell[layer].z > 0)
            sum += CloudLayerDensity(stack, view, layer, position, carving, level) * stack.Shell[layer].z;
    return sum;
}

uint CloudLightCarving(uint index)
{
#if defined(CLOUD_DETAIL)
    return min(index - 1, CLOUD_SMOOTH);
#else
    return index > 1 ? CLOUD_SMOOTH : CLOUD_CARVED;
#endif
}

// Optical depth towards the sun. Only the first light sample is carved; the others keep the mean of the carving, apart from the folds of the second with Detail, and
// soften the gaps of a deck.
// Short steps near the sample show the folds of its own cloud, long ones the shadow of the others.
float CloudLayersDepthToSun(CloudLayerConstants stack, CloudColumnView view, float3 position, float3 sun, float maximumDistance, uint samples)
{
    float b = dot(position, sun);
    float outer = CloudBounds(stack).y;
    float root = b * b - dot(position, position) + outer * outer;
    if (root <= 0) return 0;
    float distance = clamp(-b + sqrt(root), 0, maximumDistance);
    // Away from the sample the light crosses the columns only with the level part of its way.
    float level = sqrt(max(0, 1 - b * b / dot(position, position)));
    float sum = 0;
    float start = 0;
    [loop] for (uint index = 1; index <= samples; index++)
    {
        float share = (float)index / samples;
        float end = distance * share * share;
        sum += CloudLayersExtinction(stack, view, position + sun * (0.5 * (start + end)), CloudLightCarving(index), level * (end - start)) * (end - start);
        start = end;
    }
    return sum;
}

// Light per unit of extinction. mu is the cosine between the view ray and the sun.
float3 CloudLayersLight(CloudLayerConstants stack, float3 position, float3 sunDirection, float mu, float depthToSun, float3 sunlight,
    float3 skylight, float albedo)
{
    // Each further scattering spreads the light more and lets it reach deeper.
    float sun = 0;
    float share = 0.32;
    float reach = 1;
    float g = 0.65;
    [unroll] for (uint order = 0; order < 3; order++)
    {
        float denominator = 1 + g * g - 2 * g * mu;
        sun += share * (1 - g * g) / (denominator * sqrt(denominator)) * exp(-reach * depthToSun);
        share *= 0.6;
        reach *= 0.3;
        g *= 0.5;
    }
    // Two-stream transmission of a conservative cloud, 0.75 * (1 - 0.85) = 0.1125.
    sun += 0.3 / (1 + 0.1125 * depthToSun);
    float2 bounds = CloudBounds(stack);
    float height = saturate((length(position) - bounds.x) / (bounds.y - bounds.x));
#if defined(CLOUD_DETAIL)
    float sky = 0.4 + 0.6 * height;
    // The own cloud hides the sky as well. The way to the sun tells how much of it lies above, once the sun is up.
    float rise = dot(normalize(position), sunDirection);
    sky = lerp(sky, 0.25 + 0.75 / (1 + 0.3 * depthToSun * max(rise, 0)), CloudDetail(stack) * CloudSmooth(rise / 0.2));
    return albedo * (sunlight * sun + skylight * sky) / 12.56637061436;
#else
    return albedo * (sunlight * sun + skylight * (0.4 + 0.6 * height)) / 12.56637061436;
#endif
}
#endif
#endif
