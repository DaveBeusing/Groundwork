// Clouds of smoke. SmokeVolume is the CPU reference.
static const uint Balls = 8;
static const uint MostSmokes = 32;
static const uint LightCells = 24;
static const int SunSteps = 10;
static const int SkySteps = 5;
static const int MostSteps = 96;
static const uint NoiseTexels = 64;
static const float Opaque = 0.01;
static const float Endless = 1e30;

struct Cloud
{
    float3 Middle;
    float Radius;
    float3 BoxStart;
    float Extinction;
    float3 BoxSize;
    float Step;
    float3 Albedo;
    float Roughness;
    float3 NoiseOffset;
    float NoiseScale;
    float3 Up;
    float InverseSoftness;
    float4 Ball[Balls];
    float4 Strength[Balls / 4];
    float Cells;
    float3 Unused;
};
cbuffer SmokeFrame : register(b0)
{
    float3 Right;
    uint Count;
    float3 Rise;
    float NearTimesFar;
    float3 Forward;
    float Far;
    float2 Size;
    float DepthRange;
    float LampRange;
    float4 SunDirection;
    float4 SunDirect;
    float4 SunAmbient;
    float4 EyeLocal;
    float4 LightX;
    float4 LightY;
    float4 LightZ;
    float4 NearShadow;
    float4 FarShadow;
    float4 FogColorOpacity;
    float4 FogDepth;
    Cloud Clouds[MostSmokes];
};
cbuffer SmokeDraw : register(b1)
{
    uint Index;
};
Texture2D<float> SceneDepth : register(t0);
Texture2D<float> NearMap : register(t1);
Texture2D<float> FarMap : register(t2);
Texture3D<float> NoiseMap : register(t3);
Texture3D<float4> LightMap : register(t4);
Texture2D<float4> TracedLight : register(t5);
Texture2D<float4> TracedReach : register(t6);
RWTexture3D<unorm float> NoiseOutput : register(u0);
RWTexture3D<float4> LightOutput : register(u1);
SamplerState Repeat : register(s0);
SamplerState Clamp : register(s1);

// pcg3d by Jarzynski and Olano.
float3 Chance(uint3 v)
{
    v = v * 1664525u + 1013904223u;
    v.x += v.y * v.z; v.y += v.z * v.x; v.z += v.x * v.y;
    v ^= v >> 16;
    v.x += v.y * v.z; v.y += v.z * v.x; v.z += v.x * v.y;
    return (v >> 8) / 16777216.0;
}

float Billows(float3 place, int cells, uint seed)
{
    place *= cells;
    int3 cell = (int3)floor(place);
    float nearest = 4;
    [loop] for (int index = 0; index < 27; index++)
    {
        int3 other = cell + int3(index % 3, index / 3 % 3, index / 9) - 1;
        uint3 wrapped = (uint3)((other + cells) & (cells - 1));
        float3 offset = other + Chance(uint3(wrapped.xy, wrapped.z | seed << 8)) - place;
        nearest = min(nearest, dot(offset, offset));
    }
    return 1 - min(nearest, 1);
}

// Once for each device: no input at all.
[numthreads(4, 4, 4)]
void SmokeNoiseCS(uint3 texel : SV_DispatchThreadID)
{
    float3 place = (texel + 0.5) / NoiseTexels;
    NoiseOutput[texel] = saturate((0.52 * Billows(place, 4, 0) + 0.29 * Billows(place, 8, 1) + 0.19 * Billows(place, 16, 2) - 0.3) / 0.6);
}

// Part of the full extinction, and the noise there.
float2 Sample(Cloud cloud, float3 place)
{
    float empty = 1;
    [unroll] for (uint index = 0; index < Balls; index++)
    {
        float3 offset = place - cloud.Ball[index].xyz;
        empty *= 1 - cloud.Strength[index / 4][index % 4] * saturate(1 - dot(offset, offset) / (cloud.Ball[index].w * cloud.Ball[index].w));
    }
    [branch] if (empty >= 1)
        return 0;
    float noise = NoiseMap.SampleLevel(Repeat, place * cloud.NoiseScale + cloud.NoiseOffset, 0);
    noise = cloud.Roughness > 0 ? noise : 1;
    return float2(saturate(((1 - empty) * (1 - empty) - cloud.Roughness * (1 - noise)) * cloud.InverseSoftness), noise);
}

// The part of a ray between the first and the last ball, or an empty part.
float2 Cross(Cloud cloud, float3 start, float3 direction)
{
    float3 middle = cloud.Middle - start;
    middle -= direction * dot(middle, direction);
    [branch] if (dot(middle, middle) >= cloud.Radius * cloud.Radius)
        return 0;
    float2 part = float2(Endless, -Endless);
    [unroll] for (uint index = 0; index < Balls; index++)
    {
        float3 offset = cloud.Ball[index].xyz - start;
        float near = dot(offset, direction);
        offset -= direction * near;
        float chord = cloud.Ball[index].w * cloud.Ball[index].w - dot(offset, offset);
        if (chord > 0 && cloud.Strength[index / 4][index % 4] > 0)
        {
            chord = sqrt(chord);
            part = float2(min(part.x, near - chord), max(part.y, near + chord));
        }
    }
    part.x = max(part.x, 0);
    return part.x < part.y ? part : 0;
}

float Thickness(float3 start, float3 direction, int steps)
{
    float sum = 0;
    [loop] for (uint index = 0; index < Count; index++)
    {
        Cloud cloud = Clouds[index];
        float2 part = Cross(cloud, start, direction);
        float size = (part.y - part.x) / (steps * steps);
        [branch] if (size <= 0)
            continue;
        // Steps grow with the distance. What is close by decides how bright the lit side is.
        float density = 0;
        [loop] for (int at = 0; at < steps; at++)
            density += (2 * at + 1) * Sample(cloud, start + direction * (part.x + (at * (at + 1) + 0.5) * size)).x;
        sum += density * size * cloud.Extinction;
    }
    return sum;
}

// Bilinear share of the four texels around the place that see the sun.
float ReadShadow(Texture2D<float> map, float4 area, float3 receiver)
{
    float2 uv = (receiver.xy - area.xy) * area.z * float2(0.5, -0.5) + 0.5;
    if (any(uv < 0) || any(uv >= 1) || receiver.z <= 0 || receiver.z >= 1)
        return 1;
    float2 pixel = uv * 1024 - 0.5;
    int2 base = (int2)floor(pixel);
    float2 weight = pixel - base;
    float4 lit;
    [unroll] for (uint texel = 0; texel < 4; texel++)
        lit[texel] = map.Load(int3(clamp(base + int2(texel & 1, texel >> 1), 0, 1023), 0)) >= receiver.z;
    return lerp(lerp(lit.x, lit.y, weight.x), lerp(lit.z, lit.w, weight.x), weight.y);
}

// The maps reach 64 m ahead. Smoke further away stands in the sun.
float SunVisibility(float3 place)
{
    float ahead = dot(place, Forward);
    [branch] if (NearShadow.w + FarShadow.w == 0 || ahead >= 64)
        return 1;
    float3 local = place + EyeLocal.xyz;
    float3 receiver = float3(dot(local, LightX.xyz), dot(local, LightY.xyz), (dot(local, LightZ.xyz) - LightX.w) * LightY.w);
    bool near = NearShadow.w > 0 && (ahead < 24 || FarShadow.w == 0);
    float visible = near ? ReadShadow(NearMap, NearShadow, receiver) : ReadShadow(FarMap, FarShadow, receiver);
    return lerp(visible, 1, smoothstep(56, 64, ahead));
}

[numthreads(8, 8, 4)]
void SmokeLightCS(uint3 cell : SV_DispatchThreadID)
{
    Cloud cloud = Clouds[Index];
    float3 place = cloud.BoxStart + cloud.BoxSize * (cell + 0.5) / cloud.Cells;
    LightOutput[uint3(cell.xy, cell.z + Index * LightCells)] = float4(Thickness(place, SunDirection.xyz, SunSteps),
        Thickness(place, cloud.Up, SkySteps), SunVisibility(place), 0);
}

float3 ReadLight(Cloud cloud, uint index, float3 place)
{
    float3 cell = clamp((place - cloud.BoxStart) / cloud.BoxSize * cloud.Cells, 0.5, cloud.Cells - 0.5);
    return LightMap.SampleLevel(Clamp, float3(cell.xy, cell.z + index * LightCells) / float3(LightCells, LightCells, LightCells * MostSmokes), 0).rgb;
}

float Turned(float cosine, float g)
{
    float base = 1 + g * g - 2 * g * cosine;
    return (1 - g * g) / (base * sqrt(base));
}

float4 Phases(float cosine)
{
    return float4(0.7 * Turned(cosine, 0.65) + 0.3 * Turned(cosine, -0.25),
        0.7 * Turned(cosine, 0.325) + 0.3 * Turned(cosine, -0.125),
        0.7 * Turned(cosine, 0.1625) + 0.3 * Turned(cosine, -0.0625),
        0.7 * Turned(cosine, 0.08125) + 0.3 * Turned(cosine, -0.03125));
}

float3 Source(Cloud cloud, float3 shade, float noise, float4 phases, float through, float distance)
{
    float3 direct = SunDirect.rgb * shade.z;
    float depth = shade.x;
    if (LampRange > 0)
    {
        direct = SunDirect.rgb * (LampRange * LampRange / (LampRange * LampRange + distance * distance));
        depth = -log(max(through, Opaque));
    }
    // The grid is too coarse for single billows. The noise says how deep a place lies between them.
    float crease = cloud.Roughness * (1 - noise);
    depth += 4 * crease;
    float4 orders = phases * exp(-depth * float4(1, 0.4, 0.16, 0.064));
    float3 next = 0.8 * cloud.Albedo;
    float3 sum = cloud.Albedo * (orders.x + next * (orders.y + next * (orders.z + next * orders.w)));
    float sky = 0.3 + 0.7 * exp(-0.5 * shade.y);
    return direct * sum * 0.25 + SunAmbient.rgb * cloud.Albedo * (sky * (1 - 0.6 * crease));
}

// Light that the smoke sends, and the part of the light behind it that passes. Reach is the first and last place on the ray.
float4 Integrate(float3 direction, float limit, float shift, out float2 reach)
{
    float2 parts[MostSmokes];
    reach = float2(Endless, 0);
    [loop] for (uint first = 0; first < Count; first++)
    {
        float2 part = Cross(Clouds[first], 0, direction);
        if (part.y > part.x)
            reach = float2(min(reach.x, part.x), max(reach.y, part.y));
        part.y = min(part.y, limit);
        parts[first] = part;
    }
    float4 phases = Phases(LampRange > 0 ? -1 : dot(direction, SunDirection.xyz));
    float haze = dot(direction, Forward);
    float3 radiance = 0;
    float through = 1;
    float place = 0;
    int left = MostSteps;
    [loop] while (left > 0 && through > Opaque)
    {
        // The part up to the next place where a cloud begins or ends.
        float next = Endless;
        float size = Endless;
        uint active = 0;
        [loop] for (uint index = 0; index < Count; index++)
        {
            float2 part = parts[index];
            if (part.y <= place || part.x >= part.y)
                continue;
            if (part.x > place)
                next = min(next, part.x);
            else
            {
                next = min(next, part.y);
                size = min(size, Clouds[index].Step);
                active |= 1u << index;
            }
        }
        if (next == Endless)
            break;
        if (active != 0)
        {
            // One more, because a new step moves all others, and that shows most in a short part.
            int steps = clamp((int)ceil((next - place) / size) + 1, 1, left);
            left -= steps;
            float span = (next - place) / steps;
            [loop] for (int at = 0; at < steps && through > Opaque; at++)
            {
                float distance = place + (at + shift) * span;
                float extinction = 0;
                float3 source = 0;
                [loop] for (uint rest = active; rest != 0; rest &= rest - 1)
                {
                    uint index = firstbitlow(rest);
                    Cloud cloud = Clouds[index];
                    float2 density = Sample(cloud, direction * distance);
                    [branch] if (density.x > 0)
                    {
                        density.x *= cloud.Extinction;
                        extinction += density.x;
                        source += density.x * Source(cloud, ReadLight(cloud, index, direction * distance), density.y, phases, through, distance);
                    }
                }
                [branch] if (extinction > 0)
                {
                    source = lerp(source, FogColorOpacity.rgb * extinction,
                        FogColorOpacity.a * saturate((distance * haze * FogDepth.z - FogDepth.x) * FogDepth.y));
                    float passes = exp(-extinction * span);
                    radiance += source * (through * (1 - passes) / extinction);
                    through *= passes;
                }
            }
        }
        place = next;
    }
    return float4(radiance, max(through - Opaque, 0) / (1 - Opaque));
}

float4 SmokeVS(uint id : SV_VertexID) : SV_Position
{
    return float4(id == 1 ? 3 : -1, id == 2 ? 3 : -1, 0, 1);
}

float3 Direction(float2 pixel)
{
    float2 place = pixel / Size * float2(2, -2) + float2(-1, 1);
    return normalize(Forward + Right * place.x + Rise * place.y);
}

float Limit(float depth, float3 direction)
{
    // The sky has no distance.
    return depth < 1 ? NearTimesFar / (Far - depth * DepthRange) / dot(direction, Forward) : Endless;
}

float ReadDepth(int2 pixel)
{
    return SceneDepth.Load(int3(min(pixel, (int2)Size - 1), 0));
}

// Four neighbours share out the places in a step, so their mean has four times the samples.
float Shift(uint2 pixel)
{
    return float4(0.125, 0.625, 0.875, 0.375)[(pixel.x & 1) + 2 * (pixel.y & 1)];
}

struct Traced
{
    // Light and what passes.
    float4 Light : SV_Target0;
    // First place of the smoke, its whole length, and the length in front of the scene.
    float4 Reach : SV_Target1;
};

// One ray for each block of four pixels.
Traced SmokeTracePS(float4 position : SV_Position)
{
    int2 block = (int2)position.xy;
    int2 corner = 2 * block;
    float4 depths = float4(ReadDepth(corner), ReadDepth(corner + int2(1, 0)), ReadDepth(corner + int2(0, 1)), ReadDepth(corner + 1));
    // Blocks take the near and the far side in turn, so both sides of an edge find a ray close by.
    float depth = ((block.x + block.y) & 1) != 0 ? max(max(depths.x, depths.y), max(depths.z, depths.w))
        : min(min(depths.x, depths.y), min(depths.z, depths.w));
    float3 direction = Direction(corner + 1);
    float limit = Limit(depth, direction);
    float2 reach;
    Traced traced;
    traced.Light = Integrate(direction, limit, Shift((uint2)block), reach);
    float whole = max(reach.y - reach.x, 0);
    traced.Reach = whole > 0 ? float4(reach.x, whole, clamp(limit - reach.x, 0, whole), 0) : 0;
    return traced;
}

float4 SmokePS(float4 position : SV_Position) : SV_Target
{
    int2 pixel = (int2)position.xy;
    float3 direction = Direction(position.xy);
    float limit = Limit(ReadDepth(pixel), direction);
    float2 place = position.xy * 0.5 - 0.5;
    int2 corner = (int2)floor(place);
    float2 part = place - corner;
    int2 last = (int2)((Size + 1) * 0.5) - 1;
    float4 sum = 0;
    float weights = 0;
    float covered = 0;
    [unroll] for (int index = 0; index < 4; index++)
    {
        int2 side = int2(index & 1, index >> 1);
        int3 texel = int3(clamp(corner + side, 0, last), 0);
        float3 reach = TracedReach.Load(texel).xyz;
        covered += reach.y;
        // Only a ray that ended at the same place in the smoke counts.
        if (abs(clamp(limit - reach.x, 0, reach.y) - reach.z) > 0.05 * reach.y)
            continue;
        float2 near = select(side == 0, 1 - part, part);
        float weight = near.x * near.y;
        sum += weight * TracedLight.Load(texel);
        weights += weight;
    }
    [branch] if (covered == 0)
        discard;
    [branch] if (weights < 0.3)
    {
        float2 reach;
        sum = Integrate(direction, limit, Shift((uint2)pixel), reach);
        weights = 1;
    }
    sum /= weights;
    return float4(sum.rgb, 1 - sum.a);
}
