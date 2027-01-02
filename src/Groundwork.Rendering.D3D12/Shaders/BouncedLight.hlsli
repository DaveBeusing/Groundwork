// Light that the ground around gives back. BouncedLightProbes is the CPU reference and explains the layout.
#if !defined(BOUNCED_LIGHT_SPACE)
#define BOUNCED_LIGHT_SPACE space3
#endif

cbuffer BouncedLight : register(b0, BOUNCED_LIGHT_SPACE)
{
    // Direction to the sun, or the place of a lamp if the range is not zero.
    float3 BouncedToLight;
    float BouncedLampRange;
    float3 BouncedDirect;
    // Zero without this light, also for a frame without these constants.
    float BouncedStrength;
    float3 BouncedSky;
    uint BouncedProbeCount;
    float4 BouncedGround;
    float4 BouncedUp;
    float4 BouncedEast;
    float4 BouncedNorth;
    float4 BouncedFraction;
    int3 BouncedAnchor;
    uint BouncedEpoch;
    int3 BouncedWindow;
    uint BouncedFirstCell;
    int4 BouncedFirst[3];
};

#if defined(BOUNCED_LIGHT_WRITE)
RWByteAddressBuffer BouncedProbes : register(u0, BOUNCED_LIGHT_SPACE);
#else
ByteAddressBuffer BouncedProbes : register(t0, BOUNCED_LIGHT_SPACE);
#endif

static const uint BouncedUsable = 0x80000000;
static const uint BouncedPlaceMask = 0x78007FFF;
static const uint BouncedOpen = 31;
static const float BouncedLift = 0.25;

uint BouncedSlot(uint cascade, int3 probe)
{
    uint3 place = uint3(probe) & 31;
    return ((cascade * 32 + place.z) * 32 + place.y) * 32 + place.x;
}

uint BouncedTag(int3 probe)
{
    uint3 wrap = uint3(probe >> 5) & 31;
    return wrap.x | wrap.y << 5 | wrap.z << 10 | BouncedEpoch << 27;
}

float3 UnpackBounced(uint light)
{
    return float3(light & 511, light >> 9 & 511, light >> 18 & 511) * asfloat(((light >> 27) + 103) << 23);
}

// The light for a surface that faces between the six sides. BouncedLightProbes.Toward explains it.
float3 TowardBounced(float3 above[3], float3 below[3], float3 sides)
{
    float3 squares = 0;
    float3 cosines = 0;
    float3 even = 0;
    [unroll] for (uint axis = 0; axis < 3; axis++)
    {
        float3 toward = sides[axis] < 0 ? below[axis] : above[axis];
        squares += sides[axis] * sides[axis] * toward;
        cosines += abs(sides[axis]) * toward;
        even += (above[axis] + below[axis]) / 6 + (above[axis] - below[axis]) * (sides[axis] * 0.5);
    }
    float slope = min(4 * sides.z * sides.z * (1 - sides.z * sides.z), 1);
    return lerp(squares, min(cosines, max(squares, even)), slope);
}

// Light from all sides except straight from the sun or the lamp. Light that no probe knows is the even one.
float3 SampleBounced(float3 local, float3 normal, float3 even)
{
    float3 sides = float3(dot(normal, BouncedEast.xyz), dot(normal, BouncedNorth.xyz), dot(normal, BouncedUp.xyz));
    float3 light = 0;
    float open = 1;
    [loop] for (uint cascade = 0; cascade < 3 && open > 0.01; cascade++)
    {
        float spacing = float(1u << cascade);
        // From here on in steps of this cascade, from its first probe.
        int3 first = BouncedFirst[cascade].xyz;
        float3 place = (local + BouncedFraction.xyz - float3(first * int(1u << cascade) - BouncedAnchor)) / spacing;
        float3 lifted = place + normal * BouncedLift;
        float3 near = min(lifted, 31 - lifted);
        float inside = saturate((min(near.x, min(near.y, near.z)) - 0.5) / 2.5);
        [branch] if (inside <= 0)
            continue;
        float3 corner = floor(lifted);
        float3 part = lifted - corner;
        // Light from above and below along east, north and up.
        float3 above[3] = { (float3)0, (float3)0, (float3)0 };
        float3 below[3] = { (float3)0, (float3)0, (float3)0 };
        float weights = 0;
        [loop] for (uint index = 0; index < 8; index++)
        {
            int3 neighbor = int3(index & 1, index >> 1 & 1, index >> 2);
            int3 probe = first + int3(corner) + neighbor;
            uint address = BouncedSlot(cascade, probe) * 32;
            // Two sides of the light, then the open distances and the tag.
            uint4 last = BouncedProbes.Load4(address + 16);
            uint tag = last.w;
            if ((tag & (BouncedPlaceMask | BouncedUsable)) != (BouncedTag(probe) | BouncedUsable))
                continue;
            float3 at = corner + float3(neighbor) + (float3(tag >> 15 & 15, tag >> 19 & 15, tag >> 23 & 15) - 8) / 16;
            // Outside the open space around a probe its light does not count.
            float3 away = lifted - at;
            uint3 steps = uint3(last.z >> (away.x < 0 ? 5 : 0), last.z >> (away.y < 0 ? 15 : 10), last.z >> (away.z < 0 ? 25 : 20)) & 31;
            float3 share = select(steps == BouncedOpen, 0, away * 15.5 / max(float3(steps), 1));
            float seen = saturate((1.6 - length(share)) * 2);
            // A probe behind the surface lies on the other side of a wall.
            float3 toProbe = at - place;
            float front = saturate(dot(toProbe, normal) / max(length(toProbe), 0.001) + 0.1);
            float3 linear3 = lerp(1 - part, part, float3(neighbor));
            float weight = linear3.x * linear3.y * linear3.z * seen * front;
            if (weight <= 0)
                continue;
            uint4 low = BouncedProbes.Load4(address);
            above[0] += weight * UnpackBounced(low.x);
            below[0] += weight * UnpackBounced(low.y);
            above[1] += weight * UnpackBounced(low.z);
            below[1] += weight * UnpackBounced(low.w);
            above[2] += weight * UnpackBounced(last.x);
            below[2] += weight * UnpackBounced(last.y);
            weights += weight;
        }
        if (weights <= 0)
            continue;
        float known = open * inside * saturate(weights * 20);
        light += TowardBounced(above, below, sides) * (known / weights);
        open -= known;
    }
    return light + even * open;
}

// The even light of the scene, or the light of the probes.
float3 BouncedAmbient(float3 local, float3 normal, float3 even)
{
    // A surface without a direction keeps the even light.
    [branch] if (BouncedStrength > 0 && any(normal != 0))
        even = lerp(even, SampleBounced(local, normal, even), BouncedStrength);
    return even;
}
