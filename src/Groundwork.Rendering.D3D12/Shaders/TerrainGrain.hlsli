#ifndef TERRAIN_GRAIN_INCLUDED
#define TERRAIN_GRAIN_INCLUDED

// Procedural fine structure of untextured terrain. See docs/architecture/terrain-grain.md.

static const uint3 TerrainGrainKeys = uint3(0x8da6b343u, 0xd8163841u, 0xcb1ab31fu);

// Three values from -1 to 1 for a weighted sum of cell numbers. One round is enough, because the keys are odd and large.
float3 TerrainGrainSlope(uint key)
{
    key = (key ^ (key >> 15)) * 0x2c1b3c6du;
    return (uint3(key >> 22, key >> 12, key >> 2) & 1023u) / 511.5 - 1;
}

float3 TerrainGrainHash(uint3 cell)
{
    return TerrainGrainSlope(cell.x * TerrainGrainKeys.x + cell.y * TerrainGrainKeys.y + cell.z * TerrainGrainKeys.z);
}

// Adds the slope of one corner. Near is 0.6 minus the squared distance, and nothing reaches farther than that.
void AddTerrainGrainCorner(uint key, float3 away, float near, inout float4 noise)
{
    near = max(0, near);
    float3 slope = TerrainGrainSlope(key);
    float plane = dot(slope, away);
    float square = near * near;
    float weight = square * square;
    noise += float4(weight * slope - (8 * square * near * plane) * away, weight * plane);
}

// Smooth noise of about -1 to 1 with its exact gradient in xyz. Position counts cells and lies between 0 and the period.
// Two cubic lattices, half a step apart, need four corners instead of the eight of one cube and show no squares.
// A step of 1.6 cells gives the same size of structure as gradient noise on a cube.
float4 TerrainGrainNoise(float3 position, float period)
{
    uint count = (uint)(0.625 * period);
    float4 noise = 0;
    [unroll] for (uint lattice = 0; lattice < 2; lattice++)
    {
        float3 place = 0.625 * position + 0.5 * lattice;
        float3 corner = floor(place + 0.5);
        float3 away = place - corner;
        uint3 cell = (uint3)corner;
        // Wraps the last corner to the first one. The difference is huge for all others.
        cell = min(cell, cell - count);
        uint key = dot(cell, TerrainGrainKeys) + lattice * 0x9e3779b9u;
        float near = 0.6 - dot(away, away);
        AddTerrainGrainCorner(key, away, near, noise);

        // The second corner is the next one along the longest axis.
        float3 size = abs(away);
        bool3 axis = bool3(size.x >= max(size.y, size.z), false, false);
        axis.y = !axis.x && size.y >= size.z;
        axis.z = !axis.x && !axis.y;
        float longest = axis.x ? away.x : axis.y ? away.y : away.z;
        uint from = axis.x ? cell.x : axis.y ? cell.y : cell.z;
        uint weight = axis.x ? TerrainGrainKeys.x : axis.y ? TerrainGrainKeys.y : TerrainGrainKeys.z;
        uint ahead = from == count - 1 ? 1 - count : 1;
        uint back = from == 0 ? count - 1 : 0xffffffffu;
        float turn = longest >= 0 ? 1 : -1;
        AddTerrainGrainCorner(key + (longest >= 0 ? ahead : back) * weight,
            away - float3(axis.x ? turn : 0, axis.y ? turn : 0, axis.z ? turn : 0), near + 2 * abs(longest) - 1, noise);
    }
    return noise * float4(19, 19, 19, 30.4);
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
        float4 noise = TerrainGrainNoise(turned * cellsPerThreeMeters, 256 * cellsPerThreeMeters);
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
    turned -= 256 * floor(turned / 256);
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
