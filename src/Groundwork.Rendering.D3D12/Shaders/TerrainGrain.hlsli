#ifndef TERRAIN_GRAIN_INCLUDED
#define TERRAIN_GRAIN_INCLUDED

// Procedural fine structure of untextured terrain. See docs/architecture/terrain-grain.md.

float TerrainGrainHash(uint3 cell)
{
    uint hash = (cell.x * 0x8da6b343u) ^ (cell.y * 0xd8163841u) ^ (cell.z * 0xcb1ab31fu);
    hash = (hash ^ (hash >> 13)) * 0x5bd1e995u;
    hash = (hash ^ (hash >> 15)) * 0x5bd1e995u;
    return ((hash ^ (hash >> 14)) & 0xffffu) / 32767.5 - 1;
}

// Value noise in -1 to 1 with its exact gradient in xyz. The pattern repeats after mask + 1 cells.
float4 TerrainGrainNoise(float3 position, uint mask)
{
    float3 base = floor(position);
    float3 t = position - base;
    float3 s = t * t * t * (t * (t * 6 - 15) + 10);
    float3 slope = 30 * t * t * (t * (t - 2) + 1);
    uint3 low = (uint3)(int3)base;
    uint3 high = (low + 1) & mask;
    low &= mask;
    float a = TerrainGrainHash(low);
    float b = TerrainGrainHash(uint3(high.x, low.yz));
    float c = TerrainGrainHash(uint3(low.x, high.y, low.z));
    float d = TerrainGrainHash(uint3(high.xy, low.z));
    float e = TerrainGrainHash(uint3(low.xy, high.z));
    float f = TerrainGrainHash(uint3(high.x, low.y, high.z));
    float g = TerrainGrainHash(uint3(low.x, high.yz));
    float h = TerrainGrainHash(high);
    float3 single = float3(b, c, e) - a;
    // Products of xy, yz and zx.
    float3 pair = float3(a - b - c + d, a - c - e + g, a - b - e + f);
    float triple = -a + b + c - d + e - f - g + h;
    float3 gradient = slope * float3(single.x + pair.x * s.y + pair.z * s.z + triple * s.y * s.z,
        single.y + pair.y * s.z + pair.x * s.x + triple * s.z * s.x,
        single.z + pair.z * s.x + pair.y * s.y + triple * s.x * s.y);
    return float4(gradient, a + dot(single, s) + dot(pair, s.xyz * s.yzx) + triple * s.x * s.y * s.z);
}

// Three times a rotation. Whole numbers keep the pattern periodic along the terrain axes, and the tilt hides the
// cubes of the noise on axis-aligned walls. The matrix is symmetric, so it also turns gradients back.
float3 TurnTerrainGrain(float3 value)
{
    return float3(value.x + 2 * value.y + 2 * value.z, 2 * value.x + value.y - 2 * value.z,
        2 * value.x - 2 * value.y + value.z);
}

void AddTerrainGrain(float3 turned, float footprint, float strength, float cellsPerThreeMeters, float slope, float light,
    bool ridged, inout float4 grain)
{
    // A layer fades out before its cells become smaller than two pixels.
    float weight = strength * saturate(1.5 - 6 * footprint * cellsPerThreeMeters);
    [branch] if (weight > 0)
    {
        // 256 m hold this whole number of cells.
        float4 noise = TerrainGrainNoise(turned * cellsPerThreeMeters, (uint)(256 * cellsPerThreeMeters) - 1);
        if (ridged)
            noise = float4(noise.xyz * (noise.w < 0 ? 2 : -2), 1 - 2 * abs(noise.w));
        grain += weight * float4(slope * noise.xyz, light * noise.w);
    }
}

// Returns the brightness factor and tilts the unit normal, both by a strength from 0 to 1. Derivatives run before the layer branches.
float ApplyTerrainGrain(float3 local, float3 offset, float strength, inout float3 normal)
{
    float3 across = ddx(local);
    float3 down = ddy(local);
    float footprint = sqrt(max(dot(across, across), dot(down, down)));
    float3 turned = TurnTerrainGrain(local + offset);
    float4 grain = 0;
    AddTerrainGrain(turned, footprint, strength, 0.5, 0.20, 0.13, false, grain);
    AddTerrainGrain(turned, footprint, strength, 2, 0.08, 0.09, true, grain);
    AddTerrainGrain(turned, footprint, strength, 8, 0.20, 0.14, false, grain);
    AddTerrainGrain(turned, footprint, strength, 32, 0.16, 0.10, false, grain);
    float3 gradient = TurnTerrainGrain(grain.xyz) / 3;
    normal = normalize(normal - gradient + normal * dot(gradient, normal));
    return max(0.2, 1 + grain.w);
}
#endif
