#ifndef TERRAIN_ROCK_INCLUDED
#define TERRAIN_ROCK_INCLUDED

// Beds, cracks and mineral veins of untextured rock. See docs/architecture/terrain-grain.md.

// Beds lie across the canonical X axis with a dip of 19 degrees. Quarters keep the pattern periodic along every axis.
static const float3 TerrainBedding = float3(1, 0.25, -0.25);

// The tone of a bed from -1 to 1 in x and its slope in y. Each bed ends in a narrow step, which looks like a ledge.
float2 TerrainBed(float height, uint mask)
{
    float base = floor(height);
    uint bed = (uint)(int)base;
    float from = TerrainGrainHash(uint3(bed & mask, 7, 13)).x;
    float to = TerrainGrainHash(uint3((bed + 1) & mask, 7, 13)).x;
    float t = saturate((height - base - 0.7) / 0.3);
    return float2(lerp(from, to, t * t * (3 - 2 * t)), (to - from) * 20 * t * (1 - t));
}

// Returns a gradient in xyz and a change of brightness in w. Layers holds the values of the three coarse grain layers.
float4 TerrainRock(float3 place, float3 turned, float footprint, float strength, float3 normal, float3 layers,
    inout float3 color)
{
    float4 rock = 0;
    float3 bedding = normalize(TerrainBedding);
    // Ground along a bed shows neither its edge nor open cracks.
    float across = strength * (1 - smoothstep(0.55, 0.9, abs(dot(normal, bedding))));
    float height = dot(place, TerrainBedding);
    // Beds of 50 and 12 cm, bent by the coarse grain. They fade like the grain. A ledge takes less than a third of its bed,
    // so its slope has to fade earlier than the tone, or it flickers on walls at a grazing angle.
    float2 weight = across * saturate(1.5 - footprint * float2(4, 16));
    float2 ledge = across * saturate(1.5 - footprint * float2(12, 48));
    [branch] if (weight.x > 0)
    {
        float2 thick = TerrainBed(2 * height + 0.55 * layers.x, 127);
        float2 thin = TerrainBed(8 * height + 1.3 * layers.x, 511);
        rock.xyz = bedding * (ledge.x * 0.22 * thick.y + ledge.y * 0.11 * thin.y);
        rock.w = weight.x * 0.20 * thick.x + weight.y * 0.13 * thin.x;
    }

    // Strong colors are mineral in gray host rock.
    float high = max(color.r, max(color.g, color.b));
    float low = min(color.r, min(color.g, color.b));
    float mineral = strength * smoothstep(0.45, 0.75, (high - low) / max(high, 0.0001));
    float open = across * smoothstep(0, 0.25, layers.x) * saturate(1.5 - 12 * footprint);
    [branch] if (open > 0 || mineral > 0)
    {
        // Cracks and veins follow the zero surface of a slow noise. Its slope turns the value into a distance in metres.
        float4 noise = TerrainGrainNoise(0.25 * turned, 64);
        float3 slope = TurnTerrainGrain(noise.xyz) / 3;
        float value = noise.w + 0.045 * layers.y;
        float steep = length(slope);
        float away = abs(value) / (0.75 * max(0.25, steep));
        float width = 0.012 + 0.035 * max(0, layers.x);
        rock.w -= 0.45 * open * (1 - smoothstep(0.3 * width, width + footprint, away));
        rock.xyz -= slope * (0.5 * open * sign(value) * (1 - smoothstep(0, 2 * width, away)) / max(steep, 0.0001));

        float vein = 1 - smoothstep(0, 0.4, abs(0.9 * value + 0.35 * layers.x + 0.25 * layers.y));
        float speck = 0.85 * smoothstep(-0.15, 0.6, 0.7 * layers.y + 0.8 * layers.z);
        // Far away the pattern turns into its mean, so the color of the wall stays.
        float share = lerp(0.57, max(vein, speck), saturate(1.5 - 6 * footprint));
        // Weathered ore stains the rock around it, so the host keeps nearly half of the color and no edge is hard.
        float3 host = lerp(float3(0.95, 1, 1.05) * dot(color, float3(0.2126, 0.7152, 0.0722)), color, 0.45);
        color = lerp(color, lerp(host, 1.12 * color, share), mineral);
        rock.w += 0.06 * share * mineral;
    }
    return rock;
}
#endif
