// Traces new light for the listed probes, then stores it. BouncedLightProbes and BouncedLightSurface are the CPU reference.
#define BOUNCED_LIGHT_WRITE
#define BOUNCED_LIGHT_SPACE space0
#include "BouncedLight.hlsli"

// The cells with surface: bricks of the window, occupancy of the used bricks, then color and plane of every cell.
ByteAddressBuffer Surface : register(t0);
ByteAddressBuffer Entries : register(t1);
RWByteAddressBuffer Results : register(u1);

static const int WindowCells = 128;
static const uint BrickTable = 4096;
static const uint SolidCell = 1u << 24;
static const uint RockShift = 25;
static const uint Rays = 64;
static const uint BuriedRays = Rays / 8;
static const uint MaximumSteps = 160;
static const float PlaneTolerance = 0.08;
static const float Clearance = 0.2;
static const float Far = 3.4e38;
static const uint None = 0xFFFFFFFF;

bool IsInside(int3 cell)
{
    return all(uint3(cell) < uint(WindowCells));
}

uint LoadSurface(uint word)
{
    return Surface.Load(word * 4);
}

uint BrickAt(int3 cell)
{
    uint3 brick = uint3(cell) >> 3;
    return LoadSurface((brick.z * 16 + brick.y) * 16 + brick.x);
}

// The place of the two words of a cell.
uint FindCell(uint brick, int3 cell)
{
    if (brick == 0)
        return None;
    uint3 within = uint3(cell) & 7;
    uint inside = (within.z * 8 + within.y) * 8 + within.x;
    uint start = BrickTable + (brick - 1) * 32 + (inside >> 5);
    uint mask = LoadSurface(start);
    uint bit = 1u << (inside & 31);
    return (mask & bit) == 0 ? None : BouncedFirstCell + 2 * (LoadSurface(start + 16) + countbits(mask & (bit - 1)));
}

float4 UnpackPlane(uint plane)
{
    float2 flat = (float2(plane & 1023, plane >> 10 & 1023) - 511) / 511;
    float3 normal = float3(flat, 1 - abs(flat.x) - abs(flat.y));
    if (normal.z < 0)
        normal.xy = (1 - abs(flat.yx)) * float2(flat.x < 0 ? -1 : 1, flat.y < 0 ? -1 : 1);
    return float4(normalize(normal), (float(plane >> 20) - 2047) / 2047);
}

struct Hit
{
    uint Cell;
    float Distance;
    bool Behind;
    bool Lost;
};

Hit MakeHit(uint cell, float distance, bool behind, bool lost)
{
    Hit hit = { cell, distance, behind, lost };
    return hit;
}

Hit Cast(float3 start, float3 direction, float range, bool leave)
{
    float3 sign1 = float3(direction.x < 0 ? -1 : 1, direction.y < 0 ? -1 : 1, direction.z < 0 ? -1 : 1);
    float3 inverse = 1 / select(abs(direction) < 1e-6, sign1 * 1e-6, direction);
    int3 first = int3(floor(start));
    float distance = 0;
    // The cell before this one, if its surface faces the ray, and if it knows that rock lies here.
    uint previous = None;
    uint rock = None;
    [loop] for (uint n = 0; n < MaximumSteps; n++)
    {
        // A little ahead, so that a place on a border belongs to the cell behind it.
        int3 cell = int3(floor(start + direction * (distance + 0.0005)));
        if (distance >= range || !IsInside(cell))
            return MakeHit(None, distance, false, false);
        uint brick = BrickAt(cell);
        int size = brick != 0 ? 1 : 8;
        float3 side = (float3(cell & -size) + max(sign1, 0) * size - start) * inverse;
        float next = max(min(side.x, min(side.y, side.z)), distance);
        uint found = FindCell(brick, cell);
        if (found == None && rock != None)
            return MakeHit(rock, distance, false, false);
        if (found == None || (leave && all(cell == first)))
        {
            previous = None;
            rock = None;
        }
        else
        {
            uint color = LoadSurface(found);
            if ((color & SolidCell) != 0)
                return MakeHit(found, distance, false, false);
            float4 plane = UnpackPlane(LoadSurface(found + 1));
            float facing = dot(plane.xyz, direction);
            float height = dot(start - float3(cell) - 0.5, plane.xyz) - plane.w;
            float entry = height + facing * distance;
            float exit = height + facing * next;
            if (min(entry, exit) < -PlaneTolerance)
            {
                bool behind = entry < 0 && facing > 0;
                // The ray went through the surface between the two cells.
                if (behind && previous != None)
                    return MakeHit(previous, distance, false, false);
                return MakeHit(found, entry <= 0 ? distance : min(-height / facing, next), behind, false);
            }
            // A surface close to the border of its cell can leave no room behind it. The cell knows if rock follows.
            uint way = side.x <= side.y && side.x <= side.z ? (direction.x < 0 ? 0 : 3) :
                side.y <= side.z ? (direction.y < 0 ? 1 : 4) : (direction.z < 0 ? 2 : 5);
            rock = (color >> (RockShift + way) & 1) != 0 ? found : None;
            previous = facing < 0 ? found : None;
        }
        distance = next;
    }
    return MakeHit(None, distance, false, true);
}

// The way from the closest surface to the clearance before it.
float3 Away(float3 place, int reach)
{
    int3 cell = int3(floor(place));
    float best = Far;
    float3 move = 0;
    [loop] for (int z = -reach; z <= reach; z++)
        [loop] for (int y = -reach; y <= reach; y++)
            [loop] for (int x = -reach; x <= reach; x++)
            {
                int3 near = cell + int3(x, y, z);
                if (!IsInside(near))
                    continue;
                uint found = FindCell(BrickAt(near), near);
                if (found == None || (LoadSurface(found) & SolidCell) != 0)
                    continue;
                float4 plane = UnpackPlane(LoadSurface(found + 1));
                float3 away = place - float3(near) - 0.5;
                float height = dot(away, plane.xyz) - plane.w;
                // The closest point of this piece of surface.
                float3 apart = clamp(away - plane.xyz * height, -0.5, 0.5) - away;
                float distance = dot(apart, apart);
                if (distance >= best)
                    continue;
                best = distance;
                move = height < Clearance - 0.01 ? plane.xyz * (Clearance - height) : 0;
            }
    return move;
}

// Moves a probe that lies in rock or close to it into the air beside it, in parts of sixteen of a step.
int3 Place(float3 grid, uint cascade)
{
    float3 place = grid;
    // In a corner every wall moves the probe once.
    [loop] for (uint n = 0; n < 3; n++)
    {
        float3 move = Away(place, cascade == 2 ? 2 : 1);
        if (all(move == 0))
            break;
        place += move;
    }
    return clamp(int3(floor((place - grid) * 16 / float(1u << cascade) + 0.5)), -7, 7);
}

float3 LightAt(float3 place, float3 direction, uint found)
{
    uint color = LoadSurface(found);
    float3 normal = (color & SolidCell) != 0 ? -direction : UnpackPlane(LoadSurface(found + 1)).xyz;
    float3 local = place + float3(BouncedWindow) - BouncedFraction.xyz;
    float3 toLight = BouncedToLight;
    float3 direct = BouncedDirect;
    float range = Far;
    if (BouncedLampRange > 0)
    {
        toLight -= local;
        float squared = dot(toLight, toLight);
        range = sqrt(squared);
        toLight /= max(range, 0.001);
        direct *= BouncedLampRange * BouncedLampRange / (BouncedLampRange * BouncedLampRange + squared);
    }
    float3 light = 0;
    float facing = dot(normal, toLight);
    [branch] if (facing > 0 && any(direct != 0))
    {
        Hit hit = Cast(place + normal * BouncedLift, toLight, range - BouncedLift, true);
        if (hit.Cell == None && !hit.Lost)
            light = direct * facing;
    }
    [branch] if (BouncedLampPlace.w > 0)
    {
        // The same light as LampColor in Lamps.hlsli.
        float3 away = BouncedLampPlace.xyz - local;
        float squared = dot(away, away);
        float share = squared * BouncedLampPlace.w;
        float window = saturate(1 - share * share);
        float3 toLamp = away * rsqrt(max(squared, 0.000001));
        float inside = saturate(BouncedLampCone.w - BouncedLampColor.w * dot(toLamp, BouncedLampCone.xyz));
        float3 lamp = BouncedLampColor.rgb * (window * window * inside * inside / max(squared, 0.01) * saturate(dot(normal, toLamp)));
        [branch] if (any(lamp > 0))
        {
            Hit hit = Cast(place + normal * BouncedLift, toLamp, sqrt(squared) - BouncedLift, true);
            if (hit.Cell == None && !hit.Lost)
                light += lamp;
        }
    }
    light += SampleBounced(local, normal, 0);
    return light * float3(color & 255, color >> 8 & 255, color >> 16 & 255) / 255;
}

// Three numbers of nine bits with one exponent of five bits.
uint PackBounced(float3 light)
{
    light = clamp(light, 0, 65408);
    float largest = max(max(light.x, light.y), max(light.z, 1.0 / 65536));
    int exponent = int(asuint(largest) >> 23) - 126;
    float scale = asfloat(uint(136 - exponent) << 23);
    if (floor(largest * scale + 0.5) >= 512)
    {
        exponent++;
        scale *= 0.5;
    }
    uint3 steps = uint3(light * scale + 0.5);
    return steps.x | steps.y << 9 | steps.z << 18 | uint(exponent + 15) << 27;
}

int3 ProbeOf(uint entry)
{
    return BouncedFirst[entry >> 15].xyz + int3(entry & 31, entry >> 5 & 31, entry >> 10 & 31);
}

groupshared float3 RayLight[Rays];
groupshared uint RayBehind[Rays];
groupshared uint OpenDistances;
groupshared int3 Offset;

float3 Direction(uint ray)
{
    // Spread evenly over the sphere. Half of them lie above the horizon, and none on it.
    float z = 1 - (2 * float(ray) + 1) / Rays;
    float around = sqrt(1 - z * z);
    float turn = float(ray) * 2.39996323;
    return BouncedEast.xyz * (around * cos(turn)) + BouncedNorth.xyz * (around * sin(turn)) + BouncedUp.xyz * z;
}

[numthreads(64, 1, 1)]
void TraceCS(uint3 group : SV_GroupID, uint ray : SV_GroupIndex)
{
    uint entry = Entries.Load(group.x * 4);
    uint cascade = entry >> 15;
    int3 probe = ProbeOf(entry);
    float spacing = float(1u << cascade);
    float3 grid = float3(probe * int(1u << cascade) - BouncedAnchor - BouncedWindow);
    if (ray == 0)
    {
        Offset = Place(grid, cascade);
        OpenDistances = 0;
    }
    GroupMemoryBarrierWithGroupSync();
    float3 place = grid + float3(Offset) * (spacing / 16);

    float3 direction = Direction(ray);
    Hit hit = Cast(place, direction, Far, false);
    float3 light = hit.Lost || hit.Behind ? 0 : dot(direction, BouncedUp.xyz) > 0 ? BouncedSky : BouncedGround.rgb;
    [branch] if (hit.Cell != None && !hit.Behind)
        light = LightAt(place + direction * hit.Distance, direction, hit.Cell);
    RayLight[ray] = light;
    RayBehind[ray] = hit.Behind ? 1 : 0;
    [branch] if (ray < 6)
    {
        float3 along = 0;
        along[ray >> 1] = (ray & 1) == 0 ? 1 : -1;
        Hit open = Cast(place, along, 2 * spacing, false);
        uint steps = open.Cell == None ? BouncedOpen : uint(clamp(int(open.Distance / spacing * 15.5), 1, int(BouncedOpen)));
        InterlockedOr(OpenDistances, steps << 5 * ray);
    }
    GroupMemoryBarrierWithGroupSync();
    [branch] if (ray < 6)
    {
        // One side of the light for each of the first threads.
        float3 axis = ray < 2 ? BouncedEast.xyz : ray < 4 ? BouncedNorth.xyz : BouncedUp.xyz;
        float3 sum = 0;
        float weights = 0;
        [loop] for (uint n = 0; n < Rays; n++)
        {
            float weight = dot(Direction(n), axis);
            weight = max((ray & 1) == 0 ? weight : -weight, 0);
            sum += RayLight[n] * weight;
            weights += weight;
        }
        Results.Store(group.x * 32 + ray * 4, PackBounced(sum / weights));
    }
    else if (ray == 6)
        Results.Store(group.x * 32 + 24, OpenDistances);
    else if (ray == 7)
    {
        uint buried = 0;
        [loop] for (uint n = 0; n < Rays; n++)
            buried += RayBehind[n];
        uint3 offset = uint3(Offset + 8);
        Results.Store(group.x * 32 + 28, BouncedTag(probe) | (buried > BuriedRays ? 0 : BouncedUsable) |
            offset.x << 15 | offset.y << 19 | offset.z << 23);
    }
}

// A pass of its own, so that every probe reads the light of the update before.
[numthreads(64, 1, 1)]
void StoreCS(uint3 thread : SV_DispatchThreadID)
{
    if (thread.x >= BouncedProbeCount)
        return;
    uint entry = Entries.Load(thread.x * 4);
    uint address = BouncedSlot(entry >> 15, ProbeOf(entry)) * 32;
    BouncedProbes.Store4(address, Results.Load4(thread.x * 32));
    BouncedProbes.Store4(address + 16, Results.Load4(thread.x * 32 + 16));
}
