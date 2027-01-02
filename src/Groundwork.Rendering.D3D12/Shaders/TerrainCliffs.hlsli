#ifndef TERRAIN_CLIFFS_INCLUDED
#define TERRAIN_CLIFFS_INCLUDED

// Ribs, ledges and broken faces of distant rock walls. See docs/architecture/terrain-grain.md.

// The noise and the broken faces repeat after this distance in metres.
static const float TerrainCliffPeriod = 2048;

struct TerrainWall
{
    float3 Up;
    float Radius;
    float Height;
};

// Noise and its gradient need a place that rises by stretch metres for each metre of height. Less than one draws
// the pattern out along the fall line.
float3 TerrainCliffPlace(TerrainWall wall, float stretch)
{
    float3 turned = TurnTerrainGrain(wall.Up * (wall.Radius + wall.Height * stretch));
    return turned - TerrainCliffPeriod * floor(turned / TerrainCliffPeriod);
}

float3 TerrainCliffSlope(TerrainWall wall, float stretch, float3 turned)
{
    float3 slope = TurnTerrainGrain(turned) / 3;
    return slope - wall.Up * (dot(slope, wall.Up) * (1 - stretch));
}

// One cell takes one metre divided by three times this scale. The period must hold 8 cells or a multiple of them.
float4 TerrainCliffNoise(TerrainWall wall, float stretch, float cellsPerThreeMeters)
{
    float4 noise = TerrainGrainNoise(TerrainCliffPlace(wall, stretch) * cellsPerThreeMeters,
        TerrainCliffPeriod * cellsPerThreeMeters);
    return float4(TerrainCliffSlope(wall, stretch, noise.xyz), noise.w);
}

// Turns smooth noise into rounded ridges with gullies between them.
float4 RidgeTerrainCliff(float4 noise, float slope, float light)
{
    float height = sqrt(noise.w * noise.w + 0.02);
    return float4(noise.xyz * (-2 * slope * noise.w / height), light * (1 - 2 * height));
}

// The tilt of the nearest point of one cubic lattice, and the squared distance to that point.
float4 TerrainFacePoint(float3 place, uint count, uint salt)
{
    float3 corner = floor(place + 0.5);
    float3 away = place - corner;
    uint3 cell = (uint3)corner;
    cell = min(cell, cell - count);
    return float4(TerrainGrainSlope(dot(cell, TerrainGrainKeys) + salt), dot(away, away));
}

// Broken rock: every cell of two nested lattices is one flat face with its own tilt and tone. The bend hides the lattice.
float4 TerrainCliffFaces(TerrainWall wall, float stretch, uint count, float3 bend)
{
    // Four whole cells keep the bent place positive.
    float3 place = TerrainCliffPlace(wall, stretch) * (count / TerrainCliffPeriod) + bend + 4;
    float4 first = TerrainFacePoint(place, count, 0);
    float4 second = TerrainFacePoint(place + 0.5, count, 0x9e3779b9u);
    float3 tilt = lerp(first.xyz, second.xyz, smoothstep(-0.06, 0.06, first.w - second.w));
    return float4(TerrainCliffSlope(wall, stretch, tilt), tilt.x);
}

// Half of a smooth structure is left when it is two pixels wide, and nothing at four thirds of a pixel.
float FadeTerrainCliff(float footprint, float size)
{
    return saturate(1.5 - 2 * footprint / size);
}

// Hard edges flicker earlier, so the broken faces are gone at two pixels.
float FadeTerrainFaces(float footprint, float size)
{
    return saturate(2 - 4 * footprint / size);
}

// Changes the color and tilts the unit normal of steep ground. Place is the canonical position in metres, and footprint
// the metres one pixel covers. A caller with its own structure of some size passes at least 3/4 of it as footprint.
void ApplyTerrainCliffs(float3 place, float radius, float footprint, float strength, inout float3 color, inout float3 normal)
{
    TerrainWall wall;
    float fromCenter = length(place);
    wall.Up = place / max(fromCenter, 0.001);
    wall.Radius = radius;
    wall.Height = fromCenter - radius;
    float level = dot(normal, wall.Up);
    strength *= 1 - smoothstep(0.55, 0.85, level);
    [branch] if (strength > 0 && footprint < 32)
    {
        // Ribs of 43 and 11 m along the fall line.
        float4 broad = TerrainCliffNoise(wall, 0.3, 1.0 / 128);
        float4 narrow = TerrainCliffNoise(wall, 0.22, 1.0 / 32);
        float4 rock = FadeTerrainCliff(footprint, 43) * RidgeTerrainCliff(broad, 0.42, 0.16) +
            FadeTerrainCliff(footprint, 11) * RidgeTerrainCliff(narrow, 0.34, 0.20);

        // Ledges between beds of 19 and 5.5 m. The ribs bend them, and a dip of six degrees tilts them.
        float steep = 1 - smoothstep(0.35, 0.75, level);
        float height = wall.Height + 7 * broad.w + 2.2 * narrow.w + dot(place, float3(0.06, -0.05, 0.062));
        float2 thick = TerrainBed(height / 19, 127);
        float2 thin = TerrainBed(height / 5.5, 511);
        // Beds weather unevenly, so no ledge runs through the whole wall.
        float open = steep * saturate(0.5 + 1.6 * broad.w);
        rock.xyz -= wall.Up * (open * (0.25 * FadeTerrainCliff(footprint, 6) * thick.y +
            0.22 * FadeTerrainCliff(footprint, 1.8) * thin.y));
        rock.w += steep * (0.15 * FadeTerrainCliff(footprint, 19) * thick.x + 0.12 * FadeTerrainCliff(footprint, 5.5) * thin.x);

        float3 bend = float3(narrow.w, broad.w, -narrow.w);
        float bumps = FadeTerrainCliff(footprint, 5.3);
        [branch] if (FadeTerrainCliff(footprint, 7) > 0)
        {
            // Bumps of 5 m also bend the broken faces of 8 and 3 m.
            float4 bump = TerrainCliffNoise(wall, 0.6, 1.0 / 16);
            bend += bump.xyz;
            rock += bumps * bump * float4(0.16, 0.16, 0.16, 0.10);
            rock += FadeTerrainFaces(footprint, 7) * TerrainCliffFaces(wall, 0.55, 80, 0.16 * bend) *
                float4(0.42, 0.42, 0.42, 0.12);
            rock += FadeTerrainFaces(footprint, 2.5) * TerrainCliffFaces(wall, 0.7, 256, 0.3 * bend) *
                float4(0.34, 0.34, 0.34, 0.13);
        }
        rock *= strength;
        normal = normalize(normal - rock.xyz + normal * dot(rock.xyz, normal));
        color *= max(0.25, 1 + rock.w);
    }
}
#endif
