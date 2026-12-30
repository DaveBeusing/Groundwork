#define OPTICAL_COMPOSITE 1
#include "Sky.hlsl"
#include "OpticalComposition.hlsli"
#if defined(VOLUME_FOREGROUND_OPTICS)
#include "VolumeForeground.hlsli"
#endif

// The scene color route blends sky media over the linear target. It needs no copy of that target.
#if defined(SCENE_COLOR_OUTPUT) && !defined(VOLUME_FOREGROUND_OPTICS)
#define VOLUME_DIRECT_OUTPUT 1
#endif
#if !defined(VOLUME_DIRECT_OUTPUT)
Texture2D<float4> OpticalScene : register(t0);
#endif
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

#if defined(VOLUME_FOREGROUND_OPTICS)
#include "GroundFog.hlsli"
#endif

// Seeded value noise along a closed circle of a power-of-two cell count, 3*u*u per cell. Its mean is one,
// so an octave below the footprint fades to one and keeps the average emission.
float AuroraCell(uint cell, uint seed)
{
    uint hash = seed ^ cell * 0x8da6b343u;
    hash = (hash ^ (hash >> 16)) * 0x7feb352du;
    hash = (hash ^ (hash >> 15)) * 0x846ca68bu;
    float value = ((hash ^ (hash >> 16)) >> 8) / 16777215.0;
    return 3 * value * value;
}
float AuroraOctave(float turns, uint cells, uint seed, float spanTurns, float strength)
{
    float weight = strength * (1 - smoothstep(0.5, 1.5, spanTurns * cells));
    float position = frac(turns) * cells;
    uint cell = (uint)position;
    float f = position - cell;
    f = f * f * (3 - 2 * f);
    return lerp(1, lerp(AuroraCell(cell & (cells - 1), seed), AuroraCell((cell + 1) & (cells - 1), seed), f), weight);
}

// Optics/AuroraField.TrySampleSegment is the CPU reference. Three thin folded sheets follow the magnetic oval.
// A sheet thinner than the step or the pixel widens at constant integrated emission. Its rays are read where
// the view ray meets the sheet, so the step length neither skips the sheet nor smears the rays.
// AuroraWithinReach bounds this shape. Change both together.
float3 AuroraSource(float3 position, float3 magneticRay, float stepSize, float pixelDiameter)
{
    if (AuroraPhase.z == 0 || AuroraShell.z == 0 || AuroraShell.w == 0) return 0;
    float radius = length(position);
    float h = (radius - 1 - AuroraShell.x) / AuroraShell.y;
    if (h <= 0 || h >= 1) return 0;
    float3 q = -AuroraRotation.xyz;
    float3 direction = position / radius;
    float3 magnetic = direction + 2 * cross(q, cross(q, direction) + AuroraRotation.w * direction);
    float side = magnetic.y < 0 ? -1 : 1;
    float offset = magnetic.y * side - (0.72 + 0.07 * AuroraShell.z);
    // Folds, sheet offsets and three widths stay within 0.09. The rate across a sheet is below eight.
    if (abs(offset) > 0.09 + 24 * (stepSize + pixelDiameter)) return 0;
    float longitude = atan2(magnetic.z, magnetic.x);
    float horizontal = max(dot(magnetic.xz, magnetic.xz), 0.000001);
    float rise = dot(magnetic, magneticRay);
    float longitudeRate = (magnetic.x * magneticRay.z - magnetic.z * magneticRay.x) / (horizontal * radius);
    float latitudeRate = side * (magneticRay.y - magnetic.y * rise) / radius;
    float phase = AuroraPhase.x;
    float seed = AuroraPhase.y;
    float2 ovalSine, ovalCosine, foldSine, foldCosine;
    sincos(float2(3, 7) * longitude + float2(127, -61) * phase + float2(1, 2) * seed, ovalSine, ovalCosine);
    // The shear leans the folds. It keeps slope above 0.47.
    sincos(float2(29, 67) * (longitude + 2.2 * offset) + float2(181, -233) * phase + float2(3, 5) * seed, foldSine, foldCosine);
    float motion = 0.15 + 0.85 * AuroraShell.z;
    float foldSlope = motion * dot(float2(0.1305, 0.1072), foldCosine);
    float slope = 1 - 2.2 * foldSlope;
    float distance = (offset - dot(float2(0.025, 0.02), ovalSine) - motion * dot(float2(0.0045, 0.0016), foldSine)) / slope;
    float rate = latitudeRate - (dot(float2(0.075, 0.14), ovalCosine) + foldSlope) * longitudeRate / slope;
    float pixel = pixelDiameter / radius;
    float footprint = max(abs(rate) * stepSize, pixel);
    float drift = phase / 6.28318530718;
    float2 shiftWave;
    sincos(5 * longitude + seed, shiftWave.x, shiftWave.y);
    float3 emission = 0;
    [loop] for (uint sheet = 0; sheet < 3; sheet++)
    {
        // shift * (1 + 0.35 * sin(5 * longitude + seed + 2 * sheet)), expanded to one shared sincos.
        float shift = sheet == 0 ? 0 : sheet == 1 ? 0.012 + dot(float2(-0.001747817, 0.003819049), shiftWave) :
            -0.018 + dot(float2(0.004117955, 0.004767856), shiftWave);
        float width = sheet == 0 ? 0.0009 : sheet == 1 ? 0.00144 : 0.00216;
        float filtered = max(width, footprint);
        float across = distance - shift;
        float relative = across / filtered;
        [branch] if (abs(relative) < 3)
        {
            // Subtracting exp(-9) ends the profile continuously at three widths.
            float curtain = max(0, exp(-relative * relative) - 0.0001234098) * width / filtered;
            float limit = width * width * 10000;
            float grazing = limit / (rate * rate + limit);
            float toSheet = -across * rate / (rate * rate + limit);
            float turns = (longitude + longitudeRate * toSheet) / 6.28318530718 + 0.5;
            float level = h + rise / AuroraShell.y * toSheet;
            // The crossing is linearized. A quarter of its distance filters the remaining curvature.
            float span = (abs(longitudeRate) * (stepSize * grazing + 0.25 * abs(toSheet)) + pixel / sqrt(horizontal)) / 6.28318530718;
            uint sheetSeed = asuint(seed) + sheet * 0x9e3779b9u;
            float patch = AuroraOctave(turns + drift, 64, sheetSeed, span, 0.85);
            float bundle = AuroraOctave(turns - drift, 512, sheetSeed ^ 0x51ed27u, span, 0.45);
            float broad = AuroraOctave(turns + drift, 2048, sheetSeed ^ 0x2c1b3cu, span, 0.55);
            float fine = AuroraOctave(turns - drift, 8192, sheetSeed ^ 0x297a2du, span, 0.45);
            // Bright rays start lower and reach higher.
            float tall = saturate(0.1 + 0.25 * patch + 0.15 * bundle + 0.15 * broad);
            float border = 0.10 - 0.05 * saturate(0.5 * patch);
            float envelope = smoothstep(border - 0.05, border + 0.06, level) *
                exp(-max(level - border, 0) * (8 - 5.4 * tall)) * (1 - smoothstep(0.5, 1, level));
            float strength = (sheet == 0 ? 1.8 : sheet == 1 ? 0.9 : 0.54) * curtain * patch * bundle * broad * fine * envelope;
            emission += strength * lerp(float3(0.12, 1, 0.40), float3(0.80, 0.13, 0.38), smoothstep(0.2, 0.85, level));
        }
    }
    float glowDistance = distance / 0.006;
    if (abs(glowDistance) < 3)
        emission += float3(0.12, 1, 0.40) * (0.05 * exp(-glowDistance * glowDistance - 3 * h) *
            smoothstep(0, 0.2, h) * (1 - smoothstep(0.5, 1, h)));
    // Positions/distance normalized by planet radius: j_per_normalized_metre = j_per_metre * radius.
    // One common divisor bounds the source without shifting its hue.
    float peak = max(emission.r, max(emission.g, emission.b));
    return emission / max(peak, 1) * (AuroraShell.z * AuroraShell.w / AuroraShell.y);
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

#if defined(VOLUME_OPTICAL_SKY) && !defined(VOLUME_CLOUD_OPTICS)
#define OPTICAL_BOUNDARY_COUNT 8
#elif defined(LAYERED_CLOUDS)
// Start, end, atmosphere, split and three shells with two crossings of both spheres.
#define OPTICAL_BOUNDARY_COUNT 17
#else
#if defined(VOLUME_FOREGROUND_OPTICS)
#define OPTICAL_BOUNDARY_COUNT 14
#else
#define OPTICAL_BOUNDARY_COUNT 12
#endif

float CloudValue(int3 cell, uint seed)
{
    uint3 wrapped = uint3(cell) & 63u;
    uint hash = seed ^ wrapped.x * 0x8da6b343u ^ wrapped.y * 0xd8163841u ^ wrapped.z * 0xcb1ab31fu;
    hash = (hash ^ (hash >> 16)) * 0x7feb352du;
    hash = (hash ^ (hash >> 15)) * 0x846ca68bu;
    return ((hash ^ (hash >> 16)) >> 8) / 16777215.0;
}
float CloudNoise(float3 position, uint seed)
{
    int3 cell = (int3)floor(position);
    float3 f = frac(position);
    f = f * f * (3 - 2 * f);
    float low = lerp(lerp(CloudValue(cell, seed), CloudValue(cell + int3(1,0,0), seed), f.x),
        lerp(CloudValue(cell + int3(0,1,0), seed), CloudValue(cell + int3(1,1,0), seed), f.x), f.y);
    float high = lerp(lerp(CloudValue(cell + int3(0,0,1), seed), CloudValue(cell + int3(1,0,1), seed), f.x),
        lerp(CloudValue(cell + int3(0,1,1), seed), CloudValue(cell + int3(1,1,1), seed), f.x), f.y);
    return lerp(low, high, f.z);
}
float CloudFormationDensity(uint formation, float height, float shape, float detail)
{
    float field = formation == 1 ? 0.65 + 0.25 * shape + 0.10 * detail : 0.80 * shape + 0.20 * detail;
    float coverage = saturate((field - (1 - CloudShell.w)) / CloudShell.w);
    float envelope = smoothstep(0, 0.15, height) * (1 - smoothstep(0.75, 1, height));
    if (formation == 2)
    {
        field = 0.70 * shape + 0.30 * detail;
        float vertical = sin(3.14159265359 * height);
        envelope = smoothstep(0, 0.08, height) * (1 - smoothstep(0.88, 1, height)) * vertical * vertical;
    }
    else if (formation == 3)
    {
        field = saturate(field + 0.18 * smoothstep(0.45, 0.80, height));
        envelope = smoothstep(0, 0.08, height) * (1 - smoothstep(0.85, 1, height)) *
            (0.65 + 0.35 * smoothstep(0, 0.60, height));
    }
    coverage = saturate((field - (1 - CloudShell.w)) / CloudShell.w);
    return coverage * envelope;
}
float CloudDensity(float3 position, bool lightSample)
{
    if (CloudIdentity.z == 0 || CloudShell.w == 0) return 0;
    float height = (length(position) - 1 - CloudShell.x) / CloudShell.y;
    if (height <= 0 || height >= 1) return 0;
    float3 chart = position * CloudShell.z;
    if (CloudIdentity.y == 4) chart *= float3(1, 1 + CloudBlendWeights.z, 1 + 2 * CloudBlendWeights.z);
    float3 cell = frac((chart - CloudOffset.xyz) / 64) * 64;
    if (CloudIdentity.y == 2) cell *= float3(1, 2, 3);
    float shape = CloudNoise(cell, CloudIdentity.x);
    float detail = 0.5;
    [branch] if (!lightSample || (CloudIdentity.w & 256u) == 0)
        detail = CloudNoise(4 * cell, CloudIdentity.x ^ 0x9e3779b9u);
    if (CloudIdentity.y != 4) return CloudFormationDensity(CloudIdentity.y, height, shape, detail);
    float4 density = float4(CloudFormationDensity(0, height, shape, detail),
        CloudFormationDensity(1, height, shape, detail), CloudFormationDensity(2, height, shape, detail),
        CloudFormationDensity(3, height, shape, detail));
    return saturate(dot(CloudBlendWeights, density));
}
// A finite cloud-only light estimate; opaque planet shadow is checked separately.
// This is bounded midpoint quadrature, not an empty-space certificate or complete terrain shadow.
float3 CloudLightTransmission(float3 position)
{
    float2 hit;
    if (!Sphere(position, SunEnergy.xyz, 1 + CloudShell.x + CloudShell.y, hit)) return 1;
    float distance = min(max(0, hit.y), CloudSky.w);
    uint count = min(CloudIdentity.w & 255u, 8u);
    float stepSize = distance / max(count, 1u);
    float column = 0;
    [loop] for (uint sample = 0; sample < count; sample++)
        column += CloudDensity(position + SunEnergy.xyz * ((sample + 0.5) * stepSize), true) * stepSize;
    return exp(-CloudExtinction.rgb * column);
}
float3 CloudLitSource(float3 position, float cloudDensity, float mu, float3 sunlight)
{
    float3 source = cloudDensity * CloudSource.rgb;
    if (cloudDensity <= 0 || CloudIdentity.w == 0) return source;
    float denominator = max(1.4225 - 1.3 * mu, 0.1225);
    float phase = 0.5775 / (12.56637061436 * denominator * sqrt(denominator));
    float3 sun = 0;
    if (any(sunlight > 0) && any(CloudSun.rgb > 0))
        sun = CloudSun.rgb * sunlight * CloudLightTransmission(position) * phase;
    return source + cloudDensity * CloudExtinction.rgb * CloudSun.w * (sun + CloudSky.rgb / 12.56637061436);
}
#endif

void AddBoundary(float value, float farDistance, inout float boundaries[OPTICAL_BOUNDARY_COUNT], inout uint count)
{
    if (value > 0 && value < farDistance && count < OPTICAL_BOUNDARY_COUNT) boundaries[count++] = value;
}
void AddSphereBoundaries(float3 eye, float3 ray, float radius, float farDistance,
    inout float boundaries[OPTICAL_BOUNDARY_COUNT], inout uint count)
{
    float2 hit;
    if (OpticalSphere(eye, ray, radius, hit))
    {
        AddBoundary(hit.x, farDistance, boundaries, count);
        AddBoundary(hit.y, farDistance, boundaries, count);
    }
}
#if !defined(LAYERED_CLOUDS)
float IntervalWeight(float3 position, float distance)
{
    float radius = length(position);
    bool atmosphere = radius < EyeOuter.w;
    bool aurora = AuroraPhase.z != 0 && AuroraShell.z > 0 &&
        radius > 1 + AuroraShell.x && radius < 1 + AuroraShell.x + AuroraShell.y;
#if defined(VOLUME_OPTICAL_SKY) && !defined(VOLUME_CLOUD_OPTICS)
    return atmosphere || aurora ? distance * (aurora ? 4 : 1) : 0;
#else
    bool cloud = CloudIdentity.z != 0 && radius > 1 + CloudShell.x && radius < 1 + CloudShell.x + CloudShell.y;
    return atmosphere || aurora || cloud ? distance * (aurora ? 4 : cloud ? 2 : 1) : 0;
#endif
}
#endif

void SortBoundaries(inout float boundaries[OPTICAL_BOUNDARY_COUNT], uint count)
{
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
}

void AirPhases(float mu, out float phaseR, out float phaseM)
{
    phaseR = 0.0596831 * (1 + mu * mu);
    phaseM = 0.0286479 * pow(max(1.64 - 1.6 * mu, 0.04), -1.5);
}

#if !defined(VOLUME_OPTICAL_SKY) || defined(VOLUME_CLOUD_OPTICS)
// Direct sunlight at the position behind the air, and the light that the air there scatters towards the eye.
float3 SunlitAir(float3 position, float2 density, bool cloudLit, float cloudOuter, float phaseR, float phaseM, out float3 scattering)
{
    scattering = 0;
    float2 solar;
    float3 sunlight = 0;
    if (((SunEnergy.w > 0 && any(density > 0)) || cloudLit) &&
        Sphere(position, SunEnergy.xyz, cloudOuter, solar) &&
        OpticalGround(position, SunEnergy.xyz) >= solar.y)
    {
        float2 solarDepth = 0;
        float sunStep = solar.y / 4;
        [unroll] for (uint lightSample = 0; lightSample < 4; lightSample++)
            solarDepth += OpticalDensity(position + SunEnergy.xyz * ((lightSample + 0.5) * sunStep)) * sunStep;
        sunlight = Transmission(solarDepth);
#ifdef TWILIGHT_PREVIEW
        scattering = sunlight * (density.x * RayleighInverseHeight.rgb * phaseR +
            density.y * AerosolInverseHeight.rgb * phaseM) * SunEnergy.w;
#else
        scattering = sunlight * (density.x * RayleighHeight.rgb * phaseR +
            density.y * AerosolHeight.rgb * phaseM) * SunEnergy.w;
#endif
    }
    return sunlight;
}
#if !defined(LAYERED_CLOUDS)
// Local coefficients of clouds and air: total extinction, light scattered by air, light from clouds.
void SampleCloudAndAir(float3 position, float mu, float phaseR, float phaseM,
    out float3 extinction, out float3 scattering, out float3 cloudSource)
{
    float2 density = OpticalDensity(position);
    extinction = density.x * RayleighLoss.rgb + density.y * AerosolLoss.rgb;
    float cloudDensity = CloudDensity(position, false);
    float3 sunlight = SunlitAir(position, density, cloudDensity > 0 && CloudIdentity.w > 0 && any(CloudSun.rgb > 0),
        CloudIdentity.w > 0 && cloudDensity > 0 ? max(EyeOuter.w, 1 + CloudShell.x + CloudShell.y) : EyeOuter.w,
        phaseR, phaseM, scattering);
    extinction += cloudDensity * CloudExtinction.rgb;
    cloudSource = CloudLitSource(position, cloudDensity, mu, sunlight);
}
#endif
#endif

#if defined(VOLUME_OPTICAL_SKY)
bool VolumeTileCertified(uint2 tile)
{
    uint bit = tile.y * VolumeRaster.z + tile.x;
    // Keep root-CBV accesses at fixed offsets; select the certified word locally.
    uint group = bit >> 7;
    uint4 words = group == 0 ? VolumeTiles[0] : group == 1 ? VolumeTiles[1] :
        group == 2 ? VolumeTiles[2] : group == 3 ? VolumeTiles[3] : VolumeTiles[4];
    uint component = (bit >> 5) & 3;
    uint word = component == 0 ? words.x : component == 1 ? words.y : component == 2 ? words.z : words.w;
    return (word & (1u << (bit & 31))) != 0;
}

// Presentation fallback only: do not expand the certified domain, filter depth,
// or sample another pixel's colour. Both endpoints already include their tone map.
float VolumeSkyTransitionWeight(uint2 pixel, uint2 tile)
{
    uint2 extent = VolumeRaster.xy;
    uint2 grid = VolumeRaster.zw;
    uint minimumTileExtent = min(extent.x / grid.x, extent.y / grid.y);
    // At tiny resolutions no nonzero inward band fits. Preserve the old composite.
    if (minimumTileExtent < 3) return 1;
    float radius = (float)min(16u, (minimumTileExtent - 1u) / 2u);
    // Exact half-open integer partition used by floor(pixel * grid / extent).
    uint2 low = (tile * extent + grid - 1u) / grid;
    uint2 high = ((tile + 1u) * extent + grid - 1u) / grid;
    float2 fromLow = (float2(pixel) + 0.5) - float2(low);
    float2 fromHigh = float2(high) - (float2(pixel) + 0.5);
    float distance = radius + 0.5;
    // Every more distant rectangle is at least one minimum tile extent away.
    // Out-of-frame tiles are not holes: the viewport must not acquire a vignette.
    [unroll] for (int dy = -1; dy <= 1; dy++)
    [unroll] for (int dx = -1; dx <= 1; dx++)
    {
        int2 neighbour = int2(tile) + int2(dx, dy);
        if (any(neighbour < 0) || any(neighbour >= int2(grid))) continue;
        if (VolumeTileCertified(uint2(neighbour))) continue;
        float2 separation = float2(dx < 0 ? fromLow.x : dx > 0 ? fromHigh.x : 0,
            dy < 0 ? fromLow.y : dy > 0 ? fromHigh.y : 0);
        // L-infinity distance also gives exact legacy at a diagonally touching pixel.
        distance = min(distance, max(separation.x, separation.y));
    }
    return smoothstep(0, radius, max(0, distance - 0.5));
}
#if defined(VOLUME_FOREGROUND_OPTICS)
// CPU interval construction biases every plane inward for BOTH the inverse
// raster ray and the actual native ray graph. The strict comparison is the
// certificate; the subsequent pixel-distance fade is presentation only.
float VolumePrefixTransitionWeight(float2 screen)
{
    float weight = 1;
    uint minimumTileExtent = min(VolumeRaster.x / VolumeRaster.z, VolumeRaster.y / VolumeRaster.w);
    // Match the existing mask's band. A wider supplementary fade would allow
    // the old grid weight to dominate inside a finer certificate, retaining its
    // staircase especially in small native previews.
    float radius = minimumTileExtent < 3 ? 0 : (float)min(16u, (minimumTileExtent - 1u) / 2u);
    [unroll] for (uint i = 0; i < 6; i++)
    {
        float4 plane = VolumePrefixPlanes[i];
        if (!all(isfinite(plane)) || !(plane.w > 0)) return 0;
        precise float value = (plane.x * screen.x + plane.y * screen.y) + plane.z;
        if (!isfinite(value) || !(value > plane.w)) return 0;
        // L-infinity distance in logical pixels; no derivatives, depth filtering,
        // neighbour sampling or new integration lane can grant coverage here.
        float gradient = abs(plane.x * VolumeScreen.x) + abs(plane.y * VolumeScreen.y);
        if (!isfinite(gradient)) return 0;
        if (gradient > 0 && radius > 0)
            weight = min(weight, smoothstep(0, radius, (value - plane.w) / gradient));
    }
    return weight;
}

// The caller vouches for clear depth above the horizon of the planet radius. The renderer proves nothing here.
// Rays below it could only leave through ground that is not drawn, so they keep their own proof.
float VolumeDeclaredSkyWeight(float3 eye, float3 unitRay)
{
    if (VolumeForward.w <= 0) return 0;
    float radius = length(eye);
    float horizon = radius > 1 ? -sqrt(1 - 1 / (radius * radius)) : 0;
    return smoothstep(horizon, horizon + 0.03, dot(eye, unitRay) / radius);
}
#endif
#endif

#if !defined(VOLUME_OPTICAL_SKY) || defined(VOLUME_CLOUD_OPTICS)
// Below this share the brightest star stays under half a display step on black, up to an exposure of two at normal strength.
static const float SkyHiddenShare = 1.0 / 524288;

// Stars and the solar disk behind all media. Bright air hides the stars. passed is the light that comes through the media.
float3 SkyBackground(float3 ray, float mu, float diskWidth, float3 celestial, float celestialPixelRadius, float airLuminance, float3 passed)
{
    float fade = exp(-8 * airLuminance);
    float sine = length(cross(ray, SunEnergy.xyz));
    float aa = diskWidth;
    float disk = mu > 0 ? 1 - smoothstep(max(0, UpDisk.w - aa), UpDisk.w + aa, sine) : 0;
    // The catalogue needs no derivatives. Evaluate it only where its light comes through clouds and air.
    [branch] if (CelestialStrength.z != 0)
    {
        [branch] if (any(CelestialStrength.xy > 0) && fade * max(passed.r, max(passed.g, passed.b)) > SkyHiddenShare)
            celestial = CelestialRadiance(ray, celestialPixelRadius).rgb;
    }
    return celestial * fade + disk * SunEnergy.w;
}
#endif

#if defined(LAYERED_CLOUDS)
#include "LayeredClouds.hlsli"
#endif
#if defined(REDUCED_CLOUD_PASS) || defined(REDUCED_CLOUDS) || defined(LAYERED_CLOUDS)
#include "ReducedClouds.hlsli"
#endif
#if defined(TEMPORAL_CLOUD_TRACE) || defined(TEMPORAL_CLOUD_RESOLVE) || defined(TEMPORAL_CLOUDS)
#include "TemporalClouds.hlsli"
#endif

#if defined(EFFECT_DEPTH_PASS) || defined(EFFECT_UPSAMPLE)
#include "EffectScale.hlsli"
#endif

#if defined(EFFECT_PASS)
float4 OpticalPS(SkyVertex input, out float4 effectShare : SV_Target1) : SV_Target0
#else
float4 OpticalPS(SkyVertex input) : SV_Target
#endif
{
#if defined(EFFECT_PASS)
    effectShare = 0;
#endif
#if defined(VOLUME_OPTICAL_SKY)
    uint2 pixel = (uint2)input.Position.xy;
    precise float2 screen = (float2(pixel) + 0.5) * VolumeScreen.xy + VolumeScreen.zw;
    precise float3 ray = (VolumeForward.xyz + screen.x * VolumeRight.xyz) + screen.y * VolumeUp.xyz;
    float rayLength = sqrt(dot(ray, ray));
    float3 unitRay = ray / rayLength;
    // Both helpers contain derivatives. Evaluate them before divergent admission.
#if !defined(VOLUME_CLOUD_OPTICS) && !defined(VOLUME_DIRECT_OUTPUT)
    float3 legacyLinear = LegacySkyLinear(input).rgb;
#endif
#else
    float3 ray = normalize(ForwardTan.xyz + ForwardTan.w *
        (input.Screen.x * RightAspect.w * RightAspect.xyz + input.Screen.y * UpDisk.xyz));
#endif
    // Unit direction is for lighting only; exact unnormalised q retains raster authority.
#if defined(VOLUME_OPTICAL_SKY)
    float3 sourceRay = unitRay;
#else
    float3 sourceRay = ray;
#endif
    // Uniform profile choice and derivatives precede ray-dependent traversal.
    float celestialPixelRadius = CelestialPixelRadius(sourceRay);
    float3 celestial = 0;
    if (CelestialStrength.z == 0) celestial = Stars(sourceRay) * 1.6;
#if defined(VOLUME_OPTICAL_SKY)
    float rayDiameter = length(fwidth(unitRay));
#else
    float rayDiameter = length(fwidth(ray));
#endif
#if defined(VOLUME_OPTICAL_SKY)
#if !defined(VOLUME_FOREGROUND_OPTICS) && !defined(VOLUME_DIRECT_OUTPUT)
    float4 fallback = OpticalScene.Load(int3(pixel, 0));
#endif
    float depth = OpticalDepth.Load(int3(pixel, 0));
#if defined(EFFECT_UPSAMPLE)
    float4 scaledLight, scaledShare;
    [branch] if (TryLoadEffects(pixel, depth, scaledLight, scaledShare))
    {
        float3 behind = 0;
        [branch] if (depth < 1) behind = OpticalScene.Load(int3(pixel, 0)).rgb;
        else behind = SkyBackground(sourceRay, dot(sourceRay, SunEnergy.xyz), max(rayDiameter, 0.00001), celestial,
            celestialPixelRadius, scaledLight.a, scaledShare.rgb);
        return float4(min(max(scaledLight.rgb + scaledShare.rgb * behind * OpticalParameters.z, 0), 65504), scaledShare.a);
    }
#endif
    uint2 tile = min(pixel * VolumeRaster.zw / VolumeRaster.xy, VolumeRaster.zw - 1);
    // Evaluate the bounded mask neighbourhood before divergent opaque admission.
    // Keep the existing integration lane mask unchanged; edge presentation does
    // not introduce another early return into the volume traversal.
    float transition = VolumeSkyTransitionWeight(pixel, tile);
#if defined(VOLUME_FOREGROUND_OPTICS)
    // No RGBA fallback texture is sampled: discard preserves the actual original
    // legacy backbuffer, including exact display endpoints and unsupported pixels.
    // Sky bits authorize clear-depth samples only. Opaque samples must earn the
    // independent exact-D32/full-fine-prefix proof below, including its own fade.
    if (depth == 1)
    {
        float oldWeight = VolumeTileCertified(tile) ? transition : 0;
        transition = max(max(oldWeight, VolumePrefixTransitionWeight(screen)),
            VolumeDeclaredSkyWeight(VolumeEye.xyz * VolumeEye.w, unitRay));
#if !defined(SCENE_COLOR_OUTPUT)
        if (transition <= 0) discard;
#endif
    }
#elif defined(VOLUME_DIRECT_OUTPUT)
    // Discard keeps the opaque and uncertified pixels that are already in the target.
    if (depth != 1 || !VolumeTileCertified(tile) || transition <= 0)
    {
        discard;
        return 0;
    }
#else
    if (depth != 1 || !VolumeTileCertified(tile))
        return fallback;
#endif
#endif
#if !defined(VOLUME_OPTICAL_SKY)
    // Negative exposure is emitted solely by the internal offscreen replay fixture.
    // Run only after uniform celestial helpers and ray-footprint derivatives.
    // Unsupported pixels preserve the original UNORM RGBA by issuing no write.
    if (OpticalParameters.z < 0)
    {
        uint replayWidth, replayHeight;
        OpticalScene.GetDimensions(replayWidth, replayHeight);
        if (input.Position.x < replayWidth / 2) discard;
    }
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
#if defined(VOLUME_FOREGROUND_OPTICS)
    bool opaque = depth < 1;
    float opaqueDistance;
    float foregroundWeight;
#if defined(SCENE_COLOR_OUTPUT)
    if (!TryForegroundOpaqueDistance(depth, eye, ray, opaqueDistance, foregroundWeight)) transition = 0;
    else if (opaque) transition = foregroundWeight;
    // Outside the proof only the fog in front of the kept scene color is known. The two
    // results cross-fade, so the fog has no edge where the proof ends.
    float4 unprovedFog = 0;
    [branch] if (transition < 1)
        unprovedFog = GroundFogCoverage(GroundFogInFront(depth, eye, ray, rayLength), 1 - transition);
    [branch] if (transition <= 0)
    {
        if (!any(unprovedFog > 0)) discard;
#if defined(EFFECT_PASS)
        effectShare.a = unprovedFog.a;
        return float4(unprovedFog.rgb, 0);
#endif
        return unprovedFog;
    }
#else
    if (!TryForegroundOpaqueDistance(depth, eye, ray, opaqueDistance, foregroundWeight)) discard;
    if (opaque) transition = foregroundWeight;
#endif
#else
    bool opaque = false;
    float opaqueDistance = 1e10;
#endif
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
#if defined(LAYERED_CLOUDS)
    outer = max(outer, LayeredOuterRadius());
#elif !defined(VOLUME_OPTICAL_SKY) || defined(VOLUME_CLOUD_OPTICS)
    if (CloudIdentity.z != 0) outer = max(outer, 1 + CloudShell.x + CloudShell.y);
#endif
#if defined(VOLUME_FOREGROUND_OPTICS)
    if (GroundFogRadial.w > 0) outer = max(outer, 1 + GroundFogRadial.y);
#endif
    float2 outerHit;
#if defined(VOLUME_FOREGROUND_OPTICS)
    float farDistance;
    if (!TryForegroundSphereExit(eye, ray, outer, farDistance)) discard;
#else
    float farDistance = OpticalSphere(eye, ray, outer, outerHit) ? max(0, outerHit.y) : 0;
#endif
#if defined(REDUCED_CLOUDS) || defined(LAYERED_CLOUDS)
    // Scene color output only. Aurora, fog, stars and the solar disk are integrated apart from clouds and air here.
    float4 media, passed;
#if defined(LAYERED_CLOUDS)
    // No equal steps through dense layers: this march serves every pixel.
    float auroraEnd = min(farDistance, opaqueDistance);
#if defined(TEMPORAL_CLOUDS)
    // Clear pixels read clouds and air of the last four frames, where they are known.
    [branch] if (opaque || !TryLoadTemporalClouds(pixel, media, passed))
#endif
    PackLayeredMedia(MarchLayeredClouds(eye, ray, rayLength, auroraEnd, AuroraDistance(eye, ray)), media, passed);
#else
    float auroraEnd = farDistance;
    // Clear pixels read clouds and air from the reduced pass. Opaque pixels and hard edges of the medium do not.
    [branch] if (TryLoadReducedClouds(pixel, media, passed) && !opaque)
#endif
    {
        float3 toAurora = min(passed.rgb * passed.a / max(dot(passed.rgb, 1.0 / 3), 0.000001), 1);
        float3 light = media.rgb + toAurora * AuroraEmission(eye, ray, rayLength, magneticRay, rayDiameter, auroraEnd);
#if !defined(EFFECT_PASS)
        if (!opaque)
            light += passed.rgb * SkyBackground(sourceRay, dot(sourceRay, SunEnergy.xyz), diskWidth, celestial,
                celestialPixelRadius, media.a, passed.rgb);
#if defined(VOLUME_FOREGROUND_OPTICS)
        else
            light += passed.rgb * OpticalScene.Load(int3(pixel, 0)).rgb;
#endif
#endif
#if defined(VOLUME_FOREGROUND_OPTICS)
        // The fog is at most some hundred metres deep and lies in front of the other media.
        OpticalSegment groundFog = GroundFogInFront(depth, eye, ray, rayLength);
        light = groundFog.radiance + groundFog.transmission * light;
#endif
        light *= OpticalParameters.z;
#if defined(VOLUME_FOREGROUND_OPTICS)
        if (!all(isfinite(light)) || any(light < 0)) discard;
#if defined(EFFECT_PASS)
        effectShare = float4(groundFog.transmission * passed.rgb * transition, transition + unprovedFog.a);
        return float4(min(max(light, 0), 65504) * transition + unprovedFog.rgb, media.a);
#endif
        return float4(min(max(light, 0), 65504) * transition, transition) + unprovedFog;
#else
        return float4(min(max(light, 0), 65504) * transition, transition);
#endif
    }
#endif
#if !defined(LAYERED_CLOUDS)
    farDistance = min(farDistance, min(ground, opaqueDistance));
    // Reference-scene admission covers the finite domain; never integrate beyond its canonical projection.
#if !defined(VOLUME_OPTICAL_SKY)
    if (AuroraPhase.w > 0) farDistance = min(farDistance, AuroraPhase.w / dot(ray, ForwardTan.xyz));
#endif
    float boundaries[OPTICAL_BOUNDARY_COUNT];
    [unroll] for (uint boundary = 0; boundary < OPTICAL_BOUNDARY_COUNT; boundary++) boundaries[boundary] = 0;
    boundaries[1] = farDistance;
    uint count = 2;
    AddSphereBoundaries(eye, ray, EyeOuter.w, farDistance, boundaries, count);
    if (AuroraPhase.z != 0)
    {
        AddSphereBoundaries(eye, ray, 1 + AuroraShell.x, farDistance, boundaries, count);
        AddSphereBoundaries(eye, ray, 1 + AuroraShell.x + AuroraShell.y, farDistance, boundaries, count);
    }
#if !defined(VOLUME_OPTICAL_SKY) || defined(VOLUME_CLOUD_OPTICS)
    if (CloudIdentity.z != 0)
    {
        AddSphereBoundaries(eye, ray, 1 + CloudShell.x, farDistance, boundaries, count);
        AddSphereBoundaries(eye, ray, 1 + CloudShell.x + CloudShell.y, farDistance, boundaries, count);
    }
#endif
#if defined(VOLUME_FOREGROUND_OPTICS)
    float2 fogRange;
    bool fogOnRay = TryGroundFogRange(eye, ray, farDistance, fogRange);
    if (fogOnRay)
    {
        AddBoundary(fogRange.x, farDistance, boundaries, count);
        AddBoundary(fogRange.y, farDistance, boundaries, count);
    }
#endif
    SortBoundaries(boundaries, count);
    float totalWeight = 0;
    uint active = 0;
    [loop] for (uint interval = 0; interval + 1 < count; interval++)
    {
        float distance = boundaries[interval + 1] - boundaries[interval];
        float weight = IntervalWeight(eye + ray * (boundaries[interval] + distance * 0.5), distance);
#if defined(VOLUME_FOREGROUND_OPTICS)
        float middle = boundaries[interval] + distance * 0.5;
        // Fog-only intervals must receive quadrature even outside the other shells.
        if (fogOnRay && middle > fogRange.x && middle < fogRange.y && weight <= 0) weight = distance;
#endif
        if (weight > 0) { totalWeight += weight; active++; }
    }
#if defined(VOLUME_FOREGROUND_OPTICS)
    // The fog range is some metres on a ray of kilometres. Its length alone earns no
    // useful share, so it also receives an eighth of the unchanged 64/128 samples.
    float fogWeight = fogOnRay ? totalWeight / (7 * (fogRange.y - fogRange.x)) : 0;
    if (fogOnRay) totalWeight *= 8.0 / 7;
#endif
    uint budget = clamp((uint)OpticalParameters.w, 64, 128);
#if defined(VOLUME_FOREGROUND_OPTICS)
    // An opaque hit lies inside the fine terrain box, while a sky ray crosses every shell.
    // A quarter of the samples resolves this short prefix. At least 32 cover all intervals.
    if (opaque) budget = max(budget / 4, 32);
#endif
    uint remaining = budget - 2 * active;
    uint used = 0;
    uint activeLeft = active;
    OpticalSegment result = OpticalIdentity();
    float3 atmosphericRadiance = 0;
    float mu = dot(sourceRay, SunEnergy.xyz);
    float phaseR, phaseM;
    AirPhases(mu, phaseR, phaseM);
    [loop] for (uint interval = 0; interval + 1 < count; interval++)
    {
        float start = boundaries[interval];
        float distance = boundaries[interval + 1] - start;
        float weight = IntervalWeight(eye + ray * (start + distance * 0.5), distance);
#if defined(VOLUME_FOREGROUND_OPTICS)
        float middle = start + distance * 0.5;
        bool fog = fogOnRay && middle > fogRange.x && middle < fogRange.y;
        if (fog) weight = (weight > 0 ? weight : distance) + distance * fogWeight;
#endif
        if (weight <= 0) continue;
        uint steps = min(2 + (uint)(remaining * weight / totalWeight), budget - used - 2 * (activeLeft - 1));
        activeLeft--;
        used += steps;
        float stepSize = distance / steps;
        [loop] for (uint sample = 0; sample < steps; sample++)
        {
#if defined(VOLUME_FOREGROUND_OPTICS)
            precise float sampleDistance = clamp(start + (sample + 0.5) * stepSize, 0, farDistance);
            precise float3 position = eye + ray * sampleDistance;
#else
            float sampleDistance = start + (sample + 0.5) * stepSize;
#if defined(VOLUME_OPTICAL_SKY)
            // Coverage bounds require one multiply/add transport, without reassociation.
            precise float3 position = eye + ray * sampleDistance;
#else
            float3 position = eye + ray * sampleDistance;
#endif
#endif
#if !defined(VOLUME_OPTICAL_SKY) || defined(VOLUME_CLOUD_OPTICS)
            float3 extinction, scattering, cloudSource;
            SampleCloudAndAir(position, mu, phaseR, phaseM, extinction, scattering, cloudSource);
#else
            float2 density = OpticalDensity(position);
            float3 extinction = density.x * RayleighLoss.rgb + density.y * AerosolLoss.rgb;
#endif
            // Atmosphere/cloud/fog sigma and local sources enter here once, before integration.
            // The local differential diameter covers the far end of this finite segment.
            // It only widens unresolved Aurora sheets and rays; the optical domain is unchanged.
#if defined(VOLUME_OPTICAL_SKY) && !defined(VOLUME_CLOUD_OPTICS)
            float physicalStep = stepSize * rayLength;
            float pixelDiameter = (sampleDistance + stepSize * 0.5) * rayLength * rayDiameter;
            OpticalSegment step = OpticalHomogeneous(extinction,
                AuroraSource(position, magneticRay, physicalStep, pixelDiameter), physicalStep);
#else
#if defined(VOLUME_FOREGROUND_OPTICS)
            // Interval arithmetic is expensive. The density is zero outside the fog range.
            [branch] if (fog)
            {
                float fogDensity = GroundFogDensity(position);
                extinction += fogDensity * GroundFogExtinction.rgb;
                cloudSource += fogDensity * GroundFogSource.rgb;
            }
#endif
#if defined(VOLUME_OPTICAL_SKY)
            float physicalStep = stepSize * rayLength;
            float pixelDiameter = (sampleDistance + stepSize * 0.5) * rayLength * rayDiameter;
#else
            float physicalStep = stepSize;
            float pixelDiameter = (sampleDistance + stepSize * 0.5) * rayDiameter;
#endif
            OpticalSegment step = OpticalHomogeneous(extinction,
                scattering + cloudSource + AuroraSource(position, magneticRay, physicalStep, pixelDiameter), physicalStep);
            atmosphericRadiance += result.transmission * OpticalHomogeneous(extinction, scattering, physicalStep).radiance;
#endif
            OpticalAccumulate(result, step);
        }
    }
#if defined(VOLUME_OPTICAL_SKY) && !defined(VOLUME_CLOUD_OPTICS)
    // The existing sky already includes its atmospheric transport. Add only
    // independently transported Aurora emission; do not attenuate it a second time.
#if defined(VOLUME_DIRECT_OUTPUT)
    float3 radiance = result.radiance;
#else
    if (!any(result.radiance > 0)) return fallback;
    float3 radiance = legacyLinear + result.radiance;
#endif
#else
#if defined(VOLUME_DIRECT_OUTPUT)
    float3 background = 0;
#else
    float3 background = OpticalScene.Load(int3(pixel, 0)).rgb;
#endif
    if (!opaque)
    {
        background = 0;
        if (ground > 1e9)
        {
            background = SkyBackground(sourceRay, mu, diskWidth, celestial, celestialPixelRadius,
                dot(atmosphericRadiance, float3(0.2126, 0.7152, 0.0722)), result.transmission);
        }
    }
#if defined(VOLUME_OPTICAL_SKY)
    // Authenticated volume admission requires positive exposure. Keep its old
    // compiled transport unchanged by the reference-only negative replay seam.
    float3 radiance = (result.radiance + result.transmission * background) * OpticalParameters.z;
#else
    float3 radiance = (result.radiance + result.transmission * background) * abs(OpticalParameters.z);
#endif
#endif
#if defined(SCENE_COLOR_OUTPUT)
#if defined(VOLUME_FOREGROUND_OPTICS)
    if (!all(isfinite(radiance)) || any(radiance < 0)) discard;
#endif
    // Premultiplied linear radiance. The scene output owns the only exposure and tone mapping.
    // max(NaN, 0) is zero in HLSL. Keep half-float storage finite.
    radiance = min(max(radiance, 0), 65504) * transition;
#if defined(VOLUME_FOREGROUND_OPTICS)
    return float4(radiance, transition) + unprovedFog;
#elif defined(VOLUME_CLOUD_OPTICS)
    return float4(radiance, transition);
#else
    // The target already holds the matching sky. Zero coverage adds the emission to it.
    return float4(radiance, 0);
#endif
#else
    float4 display = float4(radiance / (1 + radiance), 1);
#if defined(VOLUME_OPTICAL_SKY)
#if defined(VOLUME_FOREGROUND_OPTICS)
    if (!all(isfinite(radiance)) || any(radiance < 0)) discard;
    // Presentation-space boundary only; this is not physical HDR blending.
    return float4(display.rgb * transition, transition);
#else
    // Preserve the exact old optical endpoint in the interior, and the saved
    // RGBA8 endpoint at zero weight. No inverse or second tone map is performed.
    if (transition == 0) return fallback;
    if (transition < 1) return lerp(fallback, display, transition);
#endif
#endif
    return display;
#endif
#endif
}
