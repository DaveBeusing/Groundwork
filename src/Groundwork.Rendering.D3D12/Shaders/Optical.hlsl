#define OPTICAL_COMPOSITE 1
#include "Sky.hlsl"
#include "OpticalComposition.hlsli"

Texture2D<float4> OpticalScene : register(t0);
Texture2D<float> OpticalDepth : register(t1);

bool OpticalSphere(float3 eye, float3 direction, float radius, out float2 roots)
{
#if defined(VOLUME_OPTICAL_SKY)
    // Keep positions on the certified unnormalised raster q. A rounded
    // normalize(q) would be a different direction and cannot grant coverage.
    float a = dot(direction, direction);
    float b = dot(eye, direction);
    float c = dot(eye, eye) - radius * radius;
    float3 perpendicular = cross(eye, direction);
    float discriminant = a * radius * radius - dot(perpendicular, perpendicular);
    roots = 0;
    if (a <= 0 || discriminant <= 0) return false;
    float d = sqrt(discriminant);
    float q = -b - (b < 0 ? -d : d);
    float other = c / q;
    roots = float2(min(q / a, other), max(q / a, other));
    return true;
#else
    return Sphere(eye, direction, radius, roots);
#endif
}

// Exact phase mean of ((1 + sin(phase))/2)^8; keep unresolved emission energy, not its peak.
float AuroraFilteredRayPower(float power, float phaseSpan)
{
    if (phaseSpan <= 0.5) return power;
    if (phaseSpan >= 6.28318530718) return 12870.0 / 65536.0;
    return lerp(power, 12870.0 / 65536.0, smoothstep(0.5, 6.28318530718, phaseSpan));
}

float AuroraRayPhaseSpan(float3 magneticPosition, float3 magneticRay, float radius, float stepSize, float pixelDiameter)
{
    if (stepSize == 0 && pixelDiameter == 0) return 0;
    float2 p = magneticPosition.xz;
    float2 d = magneticRay.xz;
    float speedSquared = dot(d, d);
    float offset = speedSquared > 0 ? clamp(-dot(p, d) / speedSquared, -stepSize * 0.5, stepSize * 0.5) : 0;
    float2 closest = p + offset * d;
    float minimumRadiusSquared = dot(closest, closest);
    float radiusFloor = radius * 0.000001;
    if (minimumRadiusSquared <= radiusFloor * radiusFloor) return 6.28318530718;
    // Constant longitude derivative numerator; a meridional ray does not inherit isotropic step blur.
    float segmentLongitude = min(6.28318530718, abs(p.x * d.y - p.y * d.x) * stepSize / minimumRadiusSquared);
    float minimumRadius = sqrt(minimumRadiusSquared);
    float pixelLongitude = minimumRadius <= pixelDiameter * 0.5 ? 6.28318530718 :
        min(6.28318530718, pixelDiameter / max(minimumRadius - pixelDiameter * 0.5, radiusFloor));
    float longitudeSlope = 532.6501 * (1 + 1.040001 * (0.15 + 0.85 * AuroraShell.z));
    return min(6.28318530718, longitudeSlope * min(6.28318530718, segmentLongitude + pixelLongitude) +
        4 * (stepSize + pixelDiameter) / AuroraShell.y);
}

float3 AuroraSource(float3 position, float3 magneticRay, float stepSize, float pixelDiameter)
{
    if (AuroraPhase.z == 0 || AuroraShell.z == 0 || AuroraShell.w == 0) return 0;
    float radius = length(position);
    float h = (radius - 1 - AuroraShell.x) / AuroraShell.y;
    if (h <= 0 || h >= 1) return 0;
    float3 q = -AuroraRotation.xyz;
    float3 direction = position / radius;
    float3 magnetic = direction + 2 * cross(q, cross(q, direction) + AuroraRotation.w * direction);
    float longitude = atan2(magnetic.z, magnetic.x);
    float phase = AuroraPhase.x;
    float seed = AuroraPhase.y;
    float centre = 0.72 + 0.07 * AuroraShell.z + 0.025 * sin(3 * longitude + 127 * phase + seed) +
        0.02 * sin(7 * longitude - 61 * phase + 2 * seed);
    float across = (abs(magnetic.y) - centre) / (0.0015 + 0.0035 * AuroraShell.z);
    float curtain = exp(-across * across);
    // Skip only source already represented as exactly zero at this sample; no interval or tail threshold.
    if (curtain == 0) return 0;
    float motion = 0.15 + 0.85 * AuroraShell.z;
    float fold = longitude + motion * (0.12 * sin(5 * longitude + 127 * phase + seed) +
        0.04 * sin(11 * longitude - 61 * phase + 2 * seed));
    float rayPhase = 313 * fold + 257 * phase + seed + 4 * h +
        1.6 * sin(67 * fold - 61 * phase + seed) + 0.65 * sin(173 * fold + 127 * phase + 2 * seed);
    float ray = 0.5 + 0.5 * sin(rayPhase);
    float squared = ray * ray;
    float fourth = squared * squared;
    float phaseSpan = AuroraRayPhaseSpan(magnetic * radius, magneticRay, radius, stepSize, pixelDiameter);
    float rays = 0.03 + 0.97 * AuroraFilteredRayPower(fourth * fourth, phaseSpan);
    float envelope = smoothstep(0, 0.15, h) * (1 - smoothstep(0.65, 1, h));
    float3 colour = lerp(float3(0.18, 1, 0.42), float3(1, 0.12, 0.32), smoothstep(0.5, 0.95, h));
    // Positions/distance normalized by planet radius: j_per_normalized_metre = j_per_metre * radius.
    return colour * (curtain * rays * envelope * AuroraShell.z * AuroraShell.w / AuroraShell.y);
}

float2 OpticalDensity(float3 position)
{
    if (length(position) >= EyeOuter.w) return 0;
#ifdef TWILIGHT_PREVIEW
    return DensityAtRadius(length(position));
#else
    return Density(position);
#endif
}

float OpticalGround(float3 eye, float3 direction)
{
    if (dot(eye, eye) <= 1.0000003 && dot(eye, direction) < 0) return 0;
    float2 hit;
    return Sphere(eye, direction, 1, hit) && hit.x >= 0 ? hit.x : 1e10;
}

void AddBoundary(float value, float farDistance, inout float boundaries[8], inout uint count)
{
    if (value > 0 && value < farDistance && count < 8) boundaries[count++] = value;
}
void AddSphereBoundaries(float3 eye, float3 ray, float radius, float farDistance,
    inout float boundaries[8], inout uint count)
{
    float2 hit;
    if (OpticalSphere(eye, ray, radius, hit))
    {
        AddBoundary(hit.x, farDistance, boundaries, count);
        AddBoundary(hit.y, farDistance, boundaries, count);
    }
}
float IntervalWeight(float3 position, float distance)
{
    float radius = length(position);
    bool atmosphere = radius < EyeOuter.w;
    bool aurora = AuroraPhase.z != 0 && AuroraShell.z > 0 &&
        radius > 1 + AuroraShell.x && radius < 1 + AuroraShell.x + AuroraShell.y;
    return atmosphere || aurora ? distance * (aurora ? 4 : 1) : 0;
}

float4 OpticalPS(SkyVertex input) : SV_Target
{
#if defined(VOLUME_OPTICAL_SKY)
    uint2 pixel = (uint2)input.Position.xy;
    precise float2 screen = (float2(pixel) + 0.5) * VolumeScreen.xy + VolumeScreen.zw;
    precise float3 ray = (VolumeForward.xyz + screen.x * VolumeRight.xyz) + screen.y * VolumeUp.xyz;
    float rayLength = sqrt(dot(ray, ray));
    float3 unitRay = ray / rayLength;
    // Both helpers contain derivatives. Evaluate them before divergent admission.
    float3 legacyLinear = LegacySkyLinear(input).rgb;
#else
    float3 ray = normalize(ForwardTan.xyz + ForwardTan.w *
        (input.Screen.x * RightAspect.w * RightAspect.xyz + input.Screen.y * UpDisk.xyz));
#endif
    // Uniform profile choice and derivatives precede ray-dependent traversal.
    float3 celestial = 0;
    if (CelestialStrength.z != 0) celestial = CelestialRadiance(ray);
    else celestial = Stars(ray) * 1.6;
#if defined(VOLUME_OPTICAL_SKY)
    float rayDiameter = length(fwidth(unitRay));
#else
    float rayDiameter = length(fwidth(ray));
#endif
#if defined(VOLUME_OPTICAL_SKY)
    float4 fallback = OpticalScene.Load(int3(pixel, 0));
    float depth = OpticalDepth.Load(int3(pixel, 0));
    uint2 tile = min(pixel * VolumeRaster.zw / VolumeRaster.xy, VolumeRaster.zw - 1);
    uint bit = tile.y * VolumeRaster.z + tile.x;
    uint word = VolumeTiles[bit >> 7][(bit >> 5) & 3];
    if (depth != 1 || (word & (1u << (bit & 31))) == 0)
        return fallback;
#endif
    float diskWidth = max(rayDiameter, 0.00001);
    float3 magneticQ = -AuroraRotation.xyz;
#if defined(VOLUME_OPTICAL_SKY)
    float3 magneticRay = unitRay + 2 * cross(magneticQ, cross(magneticQ, unitRay) + AuroraRotation.w * unitRay);
#else
    float3 magneticRay = ray + 2 * cross(magneticQ, cross(magneticQ, ray) + AuroraRotation.w * ray);
#endif
#if defined(VOLUME_OPTICAL_SKY)
    precise float3 eye = VolumeEye.xyz * VolumeEye.w;
    bool opaque = false;
    float opaqueDistance = 1e10;
    // Actual source coverage authenticates these no-hit rays; a nominal sphere
    // must not manufacture a terrain occluder or an alternate depth authority.
    float ground = 1e10;
#else
    float3 eye = EyeOuter.xyz;
    uint2 pixel = (uint2)input.Position.xy;
    float depth = OpticalDepth.Load(int3(pixel, 0));
    bool opaque = depth < 1;
    float forwardDepth = opaque ? OpticalParameters.y / (depth + OpticalParameters.x) : 1e10;
    // RH perspective depth reconstructs camera-forward metres; divide by oblique-ray cosine.
    float opaqueDistance = opaque ? max(0, forwardDepth / dot(ray, ForwardTan.xyz)) : 1e10;
    float ground = OpticalGround(eye, ray);
#endif
    float outer = max(EyeOuter.w, AuroraPhase.z != 0 ? 1 + AuroraShell.x + AuroraShell.y : 1);
    float2 outerHit;
    float farDistance = OpticalSphere(eye, ray, outer, outerHit) ? max(0, outerHit.y) : 0;
    farDistance = min(farDistance, min(ground, opaqueDistance));
    // Reference-scene admission covers the finite domain; never integrate beyond its canonical projection.
#if !defined(VOLUME_OPTICAL_SKY)
    if (AuroraPhase.w > 0) farDistance = min(farDistance, AuroraPhase.w / dot(ray, ForwardTan.xyz));
#endif
    float boundaries[8] = { 0, farDistance, 0, 0, 0, 0, 0, 0 };
    uint count = 2;
    AddSphereBoundaries(eye, ray, EyeOuter.w, farDistance, boundaries, count);
    if (AuroraPhase.z != 0)
    {
        AddSphereBoundaries(eye, ray, 1 + AuroraShell.x, farDistance, boundaries, count);
        AddSphereBoundaries(eye, ray, 1 + AuroraShell.x + AuroraShell.y, farDistance, boundaries, count);
    }
    [loop] for (uint a = 1; a < count; a++)
    {
        float value = boundaries[a];
        uint b = a;
        [loop] while (b > 0 && boundaries[b - 1] > value)
        {
            boundaries[b] = boundaries[b - 1]; b--;
        }
        boundaries[b] = value;
    }
    float totalWeight = 0;
    uint active = 0;
    [loop] for (uint interval = 0; interval + 1 < count; interval++)
    {
        float distance = boundaries[interval + 1] - boundaries[interval];
        float weight = IntervalWeight(eye + ray * (boundaries[interval] + distance * 0.5), distance);
        if (weight > 0) { totalWeight += weight; active++; }
    }
    uint budget = clamp((uint)OpticalParameters.w, 64, 128);
    uint remaining = budget - 2 * active;
    uint used = 0;
    uint activeLeft = active;
    OpticalSegment result = OpticalIdentity();
    float3 atmosphericRadiance = 0;
    float mu = dot(ray, SunEnergy.xyz);
    float phaseR = 0.0596831 * (1 + mu * mu);
    float phaseM = 0.0286479 * pow(max(1.64 - 1.6 * mu, 0.04), -1.5);
    [loop] for (uint interval = 0; interval + 1 < count; interval++)
    {
        float start = boundaries[interval];
        float distance = boundaries[interval + 1] - start;
        float weight = IntervalWeight(eye + ray * (start + distance * 0.5), distance);
        if (weight <= 0) continue;
        uint steps = min(2 + (uint)(remaining * weight / totalWeight), budget - used - 2 * (activeLeft - 1));
        activeLeft--;
        used += steps;
        float stepSize = distance / steps;
        [loop] for (uint sample = 0; sample < steps; sample++)
        {
            float sampleDistance = start + (sample + 0.5) * stepSize;
            float3 position = eye + ray * sampleDistance;
            float2 density = OpticalDensity(position);
            float3 extinction = density.x * RayleighLoss.rgb + density.y * AerosolLoss.rgb;
            float3 scattering = 0;
            float2 solar;
#if !defined(VOLUME_OPTICAL_SKY)
            if (SunEnergy.w > 0 && any(density > 0) && Sphere(position, SunEnergy.xyz, EyeOuter.w, solar) &&
                OpticalGround(position, SunEnergy.xyz) >= solar.y)
            {
                float2 solarDepth = 0;
                float sunStep = solar.y / 4;
                [unroll] for (uint lightSample = 0; lightSample < 4; lightSample++)
                    solarDepth += OpticalDensity(position + SunEnergy.xyz * ((lightSample + 0.5) * sunStep)) * sunStep;
#ifdef TWILIGHT_PREVIEW
                scattering = Transmission(solarDepth) * (density.x * RayleighInverseHeight.rgb * phaseR +
                    density.y * AerosolInverseHeight.rgb * phaseM) * SunEnergy.w;
#else
                scattering = Transmission(solarDepth) * (density.x * RayleighHeight.rgb * phaseR +
                    density.y * AerosolHeight.rgb * phaseM) * SunEnergy.w;
#endif
            }
#endif
            // Atmosphere/cloud/fog sigma and local sources enter here once, before integration.
            // The local differential diameter covers the far end of this finite segment.
            // It only filters ray modulation; the narrow curtain and optical domain are unchanged.
#if defined(VOLUME_OPTICAL_SKY)
            float physicalStep = stepSize * rayLength;
            float pixelDiameter = (sampleDistance + stepSize * 0.5) * rayLength * rayDiameter;
            OpticalSegment step = OpticalHomogeneous(extinction,
                AuroraSource(position, magneticRay, physicalStep, pixelDiameter), physicalStep);
#else
            float pixelDiameter = (sampleDistance + stepSize * 0.5) * rayDiameter;
            OpticalSegment step = OpticalHomogeneous(extinction,
                scattering + AuroraSource(position, magneticRay, stepSize, pixelDiameter), stepSize);
            atmosphericRadiance += result.transmission * OpticalHomogeneous(extinction, scattering, stepSize).radiance;
#endif
            OpticalAccumulate(result, step);
        }
    }
#if defined(VOLUME_OPTICAL_SKY)
    // The existing sky already includes its atmospheric transport. Add only
    // independently transported Aurora emission; do not attenuate it a second time.
    if (!any(result.radiance > 0)) return fallback;
    float3 radiance = legacyLinear + result.radiance;
#else
    float3 background = OpticalScene.Load(int3(pixel, 0)).rgb;
    if (!opaque)
    {
        background = 0;
        if (ground > 1e9)
        {
            float fade = exp(-8 * dot(atmosphericRadiance, float3(0.2126, 0.7152, 0.0722)));
            float sine = length(cross(ray, SunEnergy.xyz));
            float aa = diskWidth;
            float disk = mu > 0 ? 1 - smoothstep(max(0, UpDisk.w - aa), UpDisk.w + aa, sine) : 0;
            background = celestial * fade + disk * SunEnergy.w;
        }
    }
    float3 radiance = (result.radiance + result.transmission * background) * OpticalParameters.z;
#endif
    return float4(radiance / (1 + radiance), 1);
}
