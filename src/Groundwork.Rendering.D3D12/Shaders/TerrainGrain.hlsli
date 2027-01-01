#ifndef TERRAIN_GRAIN_INCLUDED
#define TERRAIN_GRAIN_INCLUDED

// Procedural fine structure of untextured terrain. See docs/architecture/terrain-grain.md.

// Three values from -1 to 1.
float3 TerrainGrainHash(uint3 cell)
{
    uint hash = (cell.x * 0x8da6b343u) ^ (cell.y * 0xd8163841u) ^ (cell.z * 0xcb1ab31fu);
    hash = (hash ^ (hash >> 13)) * 0x5bd1e995u;
    hash = (hash ^ (hash >> 15)) * 0x5bd1e995u;
    hash ^= hash >> 14;
    return (uint3(hash, hash >> 10, hash >> 20) & 1023u) / 511.5 - 1;
}

// The slope at one corner of a cell in xyz, and its plane at the sampled place in w.
float4 TerrainGrainCorner(uint3 low, uint3 corner, uint mask, float3 t)
{
    float3 slope = TerrainGrainHash((low + corner) & mask);
    return float4(slope, dot(slope, t - corner));
}

// Gradient noise of about -1 to 1 with its exact gradient in xyz. The pattern repeats after mask + 1 cells.
// Value noise would show the squares of its cells, above all where a layer folds it into ridges.
float4 TerrainGrainNoise(float3 position, uint mask)
{
    float3 base = floor(position);
    float3 t = position - base;
    float3 s = t * t * t * (t * (t * 6 - 15) + 10);
    float3 slope = 30 * t * t * (t * (t - 2) + 1);
    uint3 low = (uint3)(int3)base;
    float4 a = TerrainGrainCorner(low, uint3(0, 0, 0), mask, t);
    float4 b = TerrainGrainCorner(low, uint3(1, 0, 0), mask, t);
    float4 c = TerrainGrainCorner(low, uint3(0, 1, 0), mask, t);
    float4 d = TerrainGrainCorner(low, uint3(1, 1, 0), mask, t);
    float4 e = TerrainGrainCorner(low, uint3(0, 0, 1), mask, t);
    float4 f = TerrainGrainCorner(low, uint3(1, 0, 1), mask, t);
    float4 g = TerrainGrainCorner(low, uint3(0, 1, 1), mask, t);
    float4 h = TerrainGrainCorner(low, uint3(1, 1, 1), mask, t);
    float4 front = lerp(lerp(a, b, s.x), lerp(c, d, s.x), s.y);
    float4 back = lerp(lerp(e, f, s.x), lerp(g, h, s.x), s.y);
    float4 noise = lerp(front, back, s.z);
    noise.x += slope.x * lerp(lerp(b.w - a.w, d.w - c.w, s.y), lerp(f.w - e.w, h.w - g.w, s.y), s.z);
    noise.y += slope.y * lerp(lerp(c.w - a.w, d.w - b.w, s.x), lerp(g.w - e.w, h.w - f.w, s.x), s.z);
    noise.z += slope.z * (back.w - front.w);
    return 1.5 * noise;
}

// Three times a rotation. Whole numbers keep the pattern periodic along the terrain axes, and the tilt hides the
// cubes of the noise on axis-aligned walls. The matrix is symmetric, so it also turns gradients back.
float3 TurnTerrainGrain(float3 value)
{
    return float3(value.x + 2 * value.y + 2 * value.z, 2 * value.x + value.y - 2 * value.z,
        2 * value.x - 2 * value.y + value.z);
}

// Returns the weighted value of the layer before its ridges.
float AddTerrainGrain(float3 turned, float footprint, float strength, float cellsPerThreeMeters, float slope, float light,
    bool ridged, inout float4 grain)
{
    // A layer fades out before its cells become smaller than two pixels.
    float weight = strength * saturate(1.5 - 6 * footprint * cellsPerThreeMeters);
    float value = 0;
    [branch] if (weight > 0)
    {
        // 256 m hold this whole number of cells.
        float4 noise = TerrainGrainNoise(turned * cellsPerThreeMeters, (uint)(256 * cellsPerThreeMeters) - 1);
        value = weight * noise.w;
        if (ridged)
        {
            // Round the top of the ridge. A sharp one is a hard line through the light.
            float height = sqrt(noise.w * noise.w + 0.0225);
            noise = float4(noise.xyz * (-2 * noise.w / height), 1 - 2 * height);
        }
        grain += weight * float4(slope * noise.xyz, light * noise.w);
    }
    return value;
}

#include "TerrainRock.hlsli"

// Changes the color and tilts the unit normal, both by a strength from 0 to 1. Derivatives run before the layer branches.
void ApplyTerrainGrain(float3 local, float3 offset, float strength, bool rock, inout float3 color, inout float3 normal)
{
    float3 across = ddx(local);
    float3 down = ddy(local);
    float footprint = sqrt(max(dot(across, across), dot(down, down)));
    float3 turned = TurnTerrainGrain(local + offset);
    float4 grain = 0;
    float coarse = AddTerrainGrain(turned, footprint, strength, 0.5, 0.20, 0.13, false, grain);
    float middle = AddTerrainGrain(turned, footprint, strength, 2, 0.08, 0.09, true, grain);
    float small = AddTerrainGrain(turned, footprint, strength, 8, 0.20, 0.14, false, grain);
    AddTerrainGrain(turned, footprint, strength, 32, 0.16, 0.10, false, grain);
    grain.xyz = TurnTerrainGrain(grain.xyz) / 3;
    [branch] if (rock && strength > 0)
        grain += TerrainRock(local + offset, turned, footprint, strength, normal, float3(coarse, middle, small), color);
    float3 gradient = grain.xyz;
    normal = normalize(normal - gradient + normal * dot(gradient, normal));
    color *= max(0.2, 1 + grain.w);
}
#endif
