// Clouds and air at a quarter of the width and height. ReducedCloudPS integrates them along clear rays.
// The composite reads them for clear-depth pixels only. Opaque pixels and the few clear pixels at a hard edge of the
// medium keep their own full-resolution integration, so no value crosses a terrain edge. These values grant no raster, terrain or depth coverage.
#ifndef GROUNDWORK_REDUCED_CLOUDS
#define GROUNDWORK_REDUCED_CLOUDS
static const int ReducedCloudScale = 4;

#if defined(REDUCED_CLOUD_PASS)
struct ReducedCloudOutput
{
    float4 Radiance : SV_Target0;     // light from air and clouds, luminance of the part from air
    float4 Transmission : SV_Target1; // the whole ray, mean of the part in front of the aurora
};

// The clear pixel that the texel stands for. Up to eight by eight pixels interpolate from one texel. Its centre
// is preferred. At a terrain edge the nearest clear pixel replaces it, so no ray runs through the ground.
bool ReducedCloudPixel(int2 texel, out float2 position)
{
    int2 extent = int2(VolumeRaster.xy);
    int2 centre = texel * ReducedCloudScale + ReducedCloudScale / 2;
    position = float2(centre);
    if (all(centre < extent) && OpticalDepth.Load(int3(centre, 0)) == 1 && OpticalDepth.Load(int3(centre - 1, 0)) == 1 &&
        OpticalDepth.Load(int3(centre - int2(1, 0), 0)) == 1 && OpticalDepth.Load(int3(centre - int2(0, 1), 0)) == 1)
        return true;
    float nearest = 1e10;
    [loop] for (int y = -ReducedCloudScale; y < ReducedCloudScale; y++)
    [loop] for (int x = -ReducedCloudScale; x < ReducedCloudScale; x++)
    {
        int2 pixel = centre + int2(x, y);
        float2 offset = float2(x, y) + 0.5;
        float separation = dot(offset, offset);
        if (separation >= nearest || any(pixel < 0) || any(pixel >= extent) || OpticalDepth.Load(int3(pixel, 0)) != 1) continue;
        nearest = separation;
        position = float2(pixel) + 0.5;
    }
    return nearest < 1e10;
}

float ReducedCloudWeight(float3 position, float distance)
{
    float radius = length(position);
    if (CloudIdentity.z != 0 && radius > 1 + CloudShell.x && radius < 1 + CloudShell.x + CloudShell.y) return 2 * distance;
    return radius < EyeOuter.w ? distance : 0;
}
#endif

// First forward crossing of the middle of the aurora shell. It splits the media into a part in front and a part behind.
float AuroraDistance(float3 eye, float3 ray)
{
    float2 hit;
    if (AuroraPhase.z == 0 || !OpticalSphere(eye, ray, 1 + AuroraShell.x + 0.5 * AuroraShell.y, hit)) return 1e10;
    return hit.x > 0 ? hit.x : hit.y > 0 ? hit.y : 1e10;
}

#if defined(REDUCED_CLOUD_PASS)
ReducedCloudOutput ReducedCloudPS(SkyVertex input)
{
    ReducedCloudOutput output;
    output.Radiance = 0;
    output.Transmission = 1;
    float2 position;
    if (!ReducedCloudPixel(int2(input.Position.xy), position)) return output;
    precise float2 screen = position * VolumeScreen.xy + VolumeScreen.zw;
    precise float3 ray = (VolumeForward.xyz + screen.x * VolumeRight.xyz) + screen.y * VolumeUp.xyz;
    precise float3 eye = VolumeEye.xyz * VolumeEye.w;
    float rayLength = sqrt(dot(ray, ray));
    float auroraDistance = AuroraDistance(eye, ray);
    float2 hit;
    float mu = dot(ray, SunEnergy.xyz) / rayLength;
    float phaseR, phaseM;
    AirPhases(mu, phaseR, phaseM);
    float outer = max(EyeOuter.w, CloudIdentity.z != 0 ? 1 + CloudShell.x + CloudShell.y : 1);
    float farDistance = OpticalSphere(eye, ray, outer, hit) ? max(0, hit.y) : 0;
    float boundaries[OPTICAL_BOUNDARY_COUNT];
    [unroll] for (uint boundary = 0; boundary < OPTICAL_BOUNDARY_COUNT; boundary++) boundaries[boundary] = 0;
    boundaries[1] = farDistance;
    uint count = 2;
    AddSphereBoundaries(eye, ray, EyeOuter.w, farDistance, boundaries, count);
    if (CloudIdentity.z != 0)
    {
        AddSphereBoundaries(eye, ray, 1 + CloudShell.x, farDistance, boundaries, count);
        AddSphereBoundaries(eye, ray, 1 + CloudShell.x + CloudShell.y, farDistance, boundaries, count);
    }
    AddBoundary(auroraDistance, farDistance, boundaries, count);
    SortBoundaries(boundaries, count);

    float totalWeight = 0;
    uint active = 0;
    [loop] for (uint interval = 0; interval + 1 < count; interval++)
    {
        float distance = boundaries[interval + 1] - boundaries[interval];
        float weight = ReducedCloudWeight(eye + ray * (boundaries[interval] + distance * 0.5), distance);
        if (weight > 0) { totalWeight += weight; active++; }
    }
    uint budget = clamp((uint)OpticalParameters.w, 64, 128);
    uint remaining = budget - 2 * active;
    uint used = 0;
    uint activeLeft = active;
    OpticalSegment result = OpticalIdentity();
    float3 air = 0;
    float3 toAurora = 1;
    [loop] for (uint interval = 0; interval + 1 < count; interval++)
    {
        float start = boundaries[interval];
        float distance = boundaries[interval + 1] - start;
        float weight = ReducedCloudWeight(eye + ray * (start + distance * 0.5), distance);
        if (weight <= 0) continue;
        uint steps = min(2 + (uint)(remaining * weight / totalWeight), budget - used - 2 * (activeLeft - 1));
        activeLeft--;
        used += steps;
        float stepSize = distance / steps;
        float physicalStep = stepSize * rayLength;
        [loop] for (uint sample = 0; sample < steps; sample++)
        {
            precise float3 samplePosition = eye + ray * (start + (sample + 0.5) * stepSize);
            float3 extinction, scattering, cloudSource;
            SampleCloudAndAir(samplePosition, mu, phaseR, phaseM, extinction, scattering, cloudSource);
            air += result.transmission * OpticalHomogeneous(extinction, scattering, physicalStep).radiance;
            OpticalAccumulate(result, OpticalHomogeneous(extinction, scattering + cloudSource, physicalStep));
        }
        if (start < auroraDistance) toAurora = result.transmission;
    }
    // Finite half-float storage. The composite applies exposure.
    output.Radiance = min(float4(result.radiance, dot(air, float3(0.2126, 0.7152, 0.0722))), 65504);
    output.Transmission = float4(result.transmission, dot(toAurora, 1.0 / 3));
    return output;
}
#elif defined(REDUCED_CLOUDS)
Texture2D<float4> ReducedCloudRadiance : register(t2);
Texture2D<float4> ReducedCloudTransmission : register(t3);

// Bilinear. Every texel that a clear pixel reads holds a clear ray. Returns false where the four texels differ too much
// to interpolate, such as the edge of the atmosphere against space or a hard cloud edge. The square root follows the
// display encode, which is steep in the dark. The limit is about 13 of 255 display steps.
bool TryLoadReducedClouds(uint2 pixel, out float4 radiance, out float4 transmission)
{
    int2 last = int2(VolumeRaster.xy + ReducedCloudScale - 1) / ReducedCloudScale - 1;
    float2 position = (float2(pixel) + 0.5) / ReducedCloudScale - 0.5;
    int2 low = (int2)floor(position);
    float2 share = position - low;
    radiance = 0;
    transmission = 0;
    float3 lowest = 1;
    float3 highest = 0;
    [unroll] for (int tap = 0; tap < 4; tap++)
    {
        int2 offset = int2(tap & 1, tap >> 1);
        int3 texel = int3(clamp(low + offset, 0, last), 0);
        float2 part = lerp(1 - share, share, offset);
        float4 light = ReducedCloudRadiance.Load(texel);
        float3 exposed = light.rgb * OpticalParameters.z;
        float3 shown = sqrt(exposed / (1 + exposed));
        lowest = min(lowest, shown);
        highest = max(highest, shown);
        radiance += light * (part.x * part.y);
        transmission += ReducedCloudTransmission.Load(texel) * (part.x * part.y);
    }
    return all(highest - lowest <= 0.05);
}

#if defined(VOLUME_FOREGROUND_OPTICS)
static const uint ReducedAllSamples = 128;

// Samples through air alone, for a ray that ends below the clouds and the aurora. Every other ray keeps all samples, and
// so does a low sun at either end: its light and the shadow of the planet change too fast along the ray.
uint ReducedAirSteps(float3 eye, float3 ray, float rayLength, float end)
{
    float3 last = eye + ray * end;
    float2 radius = float2(length(eye), length(last));
    float lowest = EyeOuter.w;
    if (CloudIdentity.z != 0) lowest = min(lowest, 1 + CloudShell.x);
    if (AuroraPhase.z != 0) lowest = min(lowest, 1 + AuroraShell.x);
    // A straight line inside a sphere ends inside, so both ends decide.
    if (max(radius.x, radius.y) >= lowest) return ReducedAllSamples;
    float2 sunHeight = float2(dot(eye, SunEnergy.xyz), dot(last, SunEnergy.xyz)) / radius;
    // Once the sun is deeper than this, the shadow leaves no sunlight up to 1.048 planet radii.
    bool sunlit = SunEnergy.w > 0 && max(sunHeight.x, sunHeight.y) > -0.3;
    if (sunlit && min(sunHeight.x, sunHeight.y) < 0.2) return ReducedAllSamples;
    // The number follows the change of the density with the height, weighted by the density itself.
    float low = length(eye + ray * clamp(-dot(eye, ray) / dot(ray, ray), 0, end));
    float2 change = sqrt(OpticalDensity(eye * (low / radius.x))) * (max(radius.x, radius.y) - low) *
        float2(RayleighInverseHeight.w, AerosolInverseHeight.w);
    float needed = 4 * max(change.x, change.y);
    // The sun turns along the ray. One sample more for each fortieth of the planet radius keeps up with it.
    if (sunlit) needed = max(needed, 4 + 40 * end * rayLength);
    return clamp((uint)ceil(needed), 3u, 32u);
}
#endif

#endif

#if defined(LAYERED_CLOUDS)
static const uint AuroraCellSteps = 8;

// False only if no sample within reach of the position can meet a sheet or the glow. AuroraSource describes the shape.
// The distance to the central sheet changes along the ray by its rate, and the rate by a bounded curvature.
bool AuroraWithinReach(float3 position, float3 magneticRay, float reach, float stepSize, float pixelDiameter)
{
    float radius = length(position);
    float3 q = -AuroraRotation.xyz;
    float3 direction = position / radius;
    float3 magnetic = direction + 2 * cross(q, cross(q, direction) + AuroraRotation.w * direction);
    float side = magnetic.y < 0 ? -1 : 1;
    float offset = magnetic.y * side - (0.72 + 0.07 * AuroraShell.z);
    if (abs(offset) > 0.09 + reach + 24 * (stepSize + pixelDiameter)) return false;
    float longitude = atan2(magnetic.z, magnetic.x);
    float horizontal = max(dot(magnetic.xz, magnetic.xz), 0.000001);
    float longitudeRate = (magnetic.x * magneticRay.z - magnetic.z * magneticRay.x) / (horizontal * radius);
    float latitudeRate = side * (magneticRay.y - magnetic.y * dot(magnetic, magneticRay)) / radius;
    float2 ovalSine, ovalCosine, foldSine, foldCosine;
    sincos(float2(3, 7) * longitude + float2(127, -61) * AuroraPhase.x + float2(1, 2) * AuroraPhase.y, ovalSine, ovalCosine);
    sincos(float2(29, 67) * (longitude + 2.2 * offset) + float2(181, -233) * AuroraPhase.x + float2(3, 5) * AuroraPhase.y,
        foldSine, foldCosine);
    float motion = 0.15 + 0.85 * AuroraShell.z;
    float foldSlope = motion * dot(float2(0.1305, 0.1072), foldCosine);
    float slope = 1 - 2.2 * foldSlope;
    float distance = (offset - dot(float2(0.025, 0.02), ovalSine) - motion * dot(float2(0.0045, 0.0016), foldSine)) / slope;
    float rate = abs(latitudeRate - (dot(float2(0.075, 0.14), ovalCosine) + foldSlope) * longitudeRate / slope);
    rate += 24 * (1 + longitudeRate * longitudeRate) * reach;
    // The sheets lie between -0.0243 and 0.0162 of the central one. Three widths of the widest one reach beyond them.
    float margin = rate * reach + 3 * max(0.00216, max(rate * stepSize, pixelDiameter));
    return distance > -0.0243 - margin && distance < 0.0162 + margin;
}
#endif

// Emission of the aurora shell alone up to a distance, at full resolution. The caller attenuates it by the media in front.
float3 AuroraEmission(float3 eye, float3 ray, float rayLength, float3 magneticRay, float rayDiameter, float farDistance)
{
    if (AuroraPhase.z == 0 || AuroraShell.z == 0 || AuroraShell.w == 0) return 0;
    float2 outer, inner;
    if (!OpticalSphere(eye, ray, 1 + AuroraShell.x + AuroraShell.y, outer) || outer.y <= 0) return 0;
    outer.x = max(outer.x, 0);
    // A ray meets the shell in front of the inner sphere, behind it, or both.
    if (!OpticalSphere(eye, ray, 1 + AuroraShell.x, inner)) inner = outer.y;
    outer.y = min(outer.y, farDistance);
    if (outer.y <= outer.x) return 0;
    inner = clamp(inner, outer.x, outer.y);
    float total = (inner.x - outer.x) + (outer.y - inner.y);
    if (total <= 0) return 0;
    // The common integration gives this shell a similar share of its samples.
    uint budget = clamp((uint)OpticalParameters.w, 64, 128) * 3 / 4;
    float3 emission = 0;
    [loop] for (uint side = 0; side < 2; side++)
    {
        float start = side == 0 ? outer.x : inner.y;
        float distance = (side == 0 ? inner.x : outer.y) - start;
        if (distance <= 0) continue;
        uint steps = max(2, (uint)(budget * distance / total));
        float stepSize = distance / steps;
        float physicalStep = stepSize * rayLength;
        [loop] for (uint sample = 0; sample < steps; sample++)
        {
#if defined(LAYERED_CLOUDS)
            // Most of the shell holds no sheet. One test at the centre of a cell can skip all its samples.
            if (sample % AuroraCellSteps == 0)
            {
                float reach = 0.5 * AuroraCellSteps * stepSize;
                float centre = start + sample * stepSize + reach;
                if (!AuroraWithinReach(eye + ray * centre, magneticRay, reach * rayLength, physicalStep,
                    (centre + reach) * rayLength * rayDiameter))
                {
                    sample += AuroraCellSteps - 1;
                    continue;
                }
            }
#endif
            float sampleDistance = start + (sample + 0.5) * stepSize;
            float pixelDiameter = (sampleDistance + stepSize * 0.5) * rayLength * rayDiameter;
            emission += AuroraSource(eye + ray * sampleDistance, magneticRay, physicalStep, pixelDiameter) * physicalStep;
        }
    }
    return emission;
}
#endif
