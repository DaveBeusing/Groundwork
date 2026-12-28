// Twin of src/Groundwork.Rendering/Optics/CloudLayerField.cs. Keep both in step.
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
    uint4 Common;                     // seed, lowest base radius (float), highest top radius (float), unused
};

float2 CloudBounds(CloudLayerConstants stack) { return asfloat(stack.Common.yz); }

float CloudSmooth(float value) { float t = saturate(value); return t * t * (3 - 2 * t); }

uint CloudHash(int3 cell, uint seed)
{
    uint3 wrapped = uint3(cell) & 63u;
    uint hash = seed ^ wrapped.x * 0x8da6b343u ^ wrapped.y * 0xd8163841u ^ wrapped.z * 0xcb1ab31fu;
    hash = (hash ^ (hash >> 16)) * 0x7feb352du;
    hash = (hash ^ (hash >> 15)) * 0x846ca68bu;
    return hash ^ (hash >> 16);
}

float3 CloudPoint(uint hash) { return float3(hash & 1023u, (hash >> 10) & 1023u, (hash >> 20) & 1023u) / 1023.0; }

// Three independent values from one set of eight corners.
float3 CloudValues(float3 position, uint seed)
{
    int3 cell = int3(floor(position));
    float3 f = position - floor(position);
    f = f * f * (3 - 2 * f);
    float3 sum = 0;
    [unroll] for (uint i = 0; i < 8; i++)
    {
        uint3 corner = uint3(i & 1u, (i >> 1) & 1u, i >> 2);
        float3 weight = lerp(1 - f, f, float3(corner));
        sum += CloudPoint(CloudHash(cell + int3(corner), seed)) * (weight.x * weight.y * weight.z);
    }
    return sum;
}

// Inverted cellular noise: one at a cell centre, zero far from all of them. Points stay within the middle
// half of their cell, so the eight nearest cells always hold the closest point.
float CloudCells(float3 position, uint seed)
{
    position -= 0.5;
    int3 cell = int3(floor(position));
    float3 f = position - floor(position);
    float nearest = 4;
    [unroll] for (uint i = 0; i < 8; i++)
    {
        uint3 corner = uint3(i & 1u, (i >> 1) & 1u, i >> 2);
        float3 delta = f - (float3(corner) - 0.25 + 0.5 * CloudPoint(CloudHash(cell + int3(corner), seed)));
        nearest = min(nearest, dot(delta, delta));
    }
    return saturate(1 - sqrt(nearest) / 0.9);
}

// Streaks draw the pattern out to eight times its length along the wind.
float3 CloudChart(CloudLayerConstants stack, uint layer, float3 cells)
{
    float3 wind = float3(stack.Offset[0].w, stack.Offset[1].w, stack.Offset[2].w);
    return cells - wind * (dot(cells, wind) * 0.875 * stack.Shape[layer].z) - stack.Offset[layer].xyz;
}

float CloudLayerDensity(CloudLayerConstants stack, uint layer, float3 position, bool lightSample)
{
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
    float3 ground = CloudChart(stack, layer, position * (shell.x / radius) * shell.w);
    // Bending the cells keeps heaps from looking like discs.
    float3 bend = CloudValues(ground * 2, seed ^ 0x510e527fu) - 0.5;
    float cells = CloudCells(ground + 0.7 * bend, seed);
    float broad = CloudValues(ground * 0.25, seed ^ 0x6a09e667u).x;
    // Heaps follow the cells. Sheets follow the broad field and keep the cells as a weak relief.
    // Storms gather several cells into one cluster, so a layer keeps its cell size while a storm builds up.
    float column = lerp(broad, cells, lerp(lerp(0.38, 0.65, convection), 0.3, anvil));
    column = 1 / (1 + exp(-(column - 0.5) * 12));
    // Carving takes more from heaps than from sheets. The exponent gives that area back.
    float excess = column - 1 + pow(coverage, lerp(0.7, 0.38, convection));
    if (excess <= 0) return 0;
    // The margin of a cloud is lower than its middle: domes for heaps, a short bevel for sheets.
    float body = saturate(excess / lerp(0.25, 0.5, convection));
    float top = lerp(0.6 + 0.4 * body, 0.25 + 0.75 * sqrt(body), convection);
    // A shield spreads wider than its tower: the lower part needs a stronger column.
    float tower = anvil * (1 - CloudSmooth((height - 0.6) / 0.25));
    body = saturate(body - 0.3 * tower * CloudSmooth(height / 0.35));
    top = lerp(top, 0.8 + 0.2 * body, anvil * CloudSmooth(body / 0.25));
    // Margins fill up as the gaps close. A full deck must not thin out where the column is weakest.
    float closed = CloudSmooth((coverage - 0.55) / 0.45);
    body = lerp(body, 1, closed);
    top = max(top, 0.6 * closed);
    float profile = saturate(height / 0.08) * saturate((top - height) / lerp(0.3, 0.5, convection)) * saturate(body / lerp(0.5, 0.8, convection));
    if (profile <= 0) return 0;
    // Heaps bulge outwards above the base and fray into wisps below it.
    float carve = 0.5;
    [branch] if (!lightSample)
    {
        float3 fine = CloudChart(stack, layer, position * shell.w);
        float billow = 0.55 * CloudCells(fine * 3, seed ^ 0xbb67ae85u) + 0.3 * CloudCells(fine * 7, seed ^ 0x3c6ef372u) +
            0.15 * CloudCells(fine * 17, seed ^ 0xa54ff53au);
        carve = lerp(billow, 1 - billow, CloudSmooth(height / 0.2));
    }
    float strength = lerp(lerp(0.5, 0.85, convection), 1, streaks);
    carve = saturate(strength * carve);
    return saturate((profile - carve) / lerp(0.25, 1, streaks));
}

// Extinction per planet radius, summed over all layers.
float CloudLayersExtinction(CloudLayerConstants stack, float3 position, bool lightSample)
{
    float sum = 0;
    [unroll] for (uint layer = 0; layer < CLOUD_LAYER_COUNT; layer++)
        [branch] if (stack.Shell[layer].z > 0)
            sum += CloudLayerDensity(stack, layer, position, lightSample) * stack.Shell[layer].z;
    return sum;
}

// Optical depth towards the sun. The light samples leave out the carving and keep its mean.
float CloudLayersDepthToSun(CloudLayerConstants stack, float3 position, float3 sun, float maximumDistance, uint samples)
{
    float b = dot(position, sun);
    float outer = CloudBounds(stack).y;
    float root = b * b - dot(position, position) + outer * outer;
    if (root <= 0) return 0;
    float stepSize = clamp(-b + sqrt(root), 0, maximumDistance) / samples;
    float sum = 0;
    [loop] for (uint index = 0; index < samples; index++)
        sum += CloudLayersExtinction(stack, position + sun * ((index + 0.5) * stepSize), true) * stepSize;
    return sum;
}

// Light per unit of extinction. mu is the cosine between the view ray and the sun.
float3 CloudLayersLight(CloudLayerConstants stack, float3 position, float mu, float depthToSun, float3 sunlight,
    float3 skylight, float albedo)
{
    float denominator = 1.4225 - 1.3 * mu;
    float direct = 0.5775 / (denominator * sqrt(denominator)) * exp(-depthToSun);
    // Two-stream transmission of a conservative cloud, 0.75 * (1 - 0.85) = 0.1125.
    float diffuse = 0.6 / (1 + 0.1125 * depthToSun);
    float2 bounds = CloudBounds(stack);
    float height = saturate((length(position) - bounds.x) / (bounds.y - bounds.x));
    return albedo * (sunlight * (direct + diffuse) + skylight * (0.4 + 0.6 * height)) / 12.56637061436;
}
#endif
