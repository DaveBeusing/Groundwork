#if defined(LAYERED_CLOUDS)
#include "CloudLayers.hlsli"
#endif
cbuffer Atmosphere : register(b0)
{
    float4 EyeOuter;
    float4 ForwardTan;
    float4 RightAspect;
    float4 UpDisk;
    float4 SunEnergy;
#if defined(TWILIGHT_PREVIEW)
    float4 RayleighInverseHeight;
    float4 AerosolInverseHeight;
#else
    float4 RayleighHeight;
    float4 AerosolHeight;
#endif
    float4 RayleighLoss;
    float4 AerosolLoss;
    uint4 Star;
    float4 CelestialRotation;
    float4 CelestialStrength;
    float4 AuroraRotation;
    float4 AuroraShell;
    float4 AuroraPhase;
#ifdef OPTICAL_COMPOSITE
    float4 OpticalParameters;
#if defined(VOLUME_OPTICAL_SKY)
    // Separate volume profile: exact raster rays and bounded tile mask follow
    // the original 256-byte optical constant ABI within its own aligned slice.
    float4 VolumeEye;
    float4 VolumeForward; // w: the caller declares that clear depth above the horizon is sky
    float4 VolumeRight;
    float4 VolumeUp;
    float4 VolumeScreen;
    uint4 VolumeRaster;
    uint4 VolumeTiles[5];
#endif
#if !defined(VOLUME_OPTICAL_SKY) || defined(VOLUME_CLOUD_OPTICS)
    // Reference extension at256; authenticated Volume cloud extension after padded raster constants at432.
#if defined(LAYERED_CLOUDS)
    CloudColumnView CloudColumns;
    uint4 CloudFlashes; // number of flashes that light the layers, and the ground behind them
    float4 CloudFormationUnused;
#else
    float4 CloudShell; // base/radius, thickness/radius, radius/feature, coverage
    float4 CloudOffset; // bounded wind displacement in feature cells
    float4 CloudExtinction;
    float4 CloudSource;
#endif
    uint4 CloudIdentity; // seed, shape, enabled, low8 bits light samples, bit8 shape-only light density (zero disables lighting)
    float4 CloudSun; // scene-linear incoming sun RGB, single scattering albedo
    float4 CloudSky; // incoming isotropic sky RGB, maximum light distance/radius
    float4 CloudBlendWeights; // normalised formation weights when identity.shape==4
#endif
#if defined(VOLUME_FOREGROUND_OPTICS)
    // Fixed 128-byte local fog field at560, bound to prepared current terrain.
    float4 GroundFogRadial;
    float4 GroundFogExtinction;
    float4 GroundFogSource;
    float4 GroundFogChart;
    float4 GroundFogHeights0;
    float4 GroundFogHeights1;
    float4 GroundFogHeights2;
    float4 GroundFogHeights3;
    // Directed depth residuals48 + inward fine bounds32 at688, ending at768.
    float4 VolumeDepthOrigin;
    float4 VolumeDepthDirection;
    float4 VolumeDepthProjection;
    float4 VolumeFineMinimum;
    float4 VolumeFineMaximum;
    // Supplementary conservative clear-depth prefix planes at768, ending at864.
    // The existing tile mask and opaque-depth authority remain independent.
    float4 VolumePrefixPlanes[6];
#elif defined(LAYERED_CLOUDS)
    float4 VolumeForegroundUnused[10];
    float4 VolumeDepthProjection; // at720, as above. The third value is 2 over an orbital globe and zero without foreground.
    float4 VolumeForegroundTail[8];
#endif
#if defined(LAYERED_CLOUDS)
    // At864, ending at1024. The formation values above are then unused.
    CloudLayerConstants CloudStack;
#endif
#endif
};

struct SkyVertex
{
    float4 Position : SV_Position;
    float2 Screen : TEXCOORD0;
};

SkyVertex SkyVS(uint id : SV_VertexID)
{
    SkyVertex vertex;
    vertex.Screen = float2(id == 1 ? 3 : -1, id == 2 ? 3 : -1);
#if defined(TWILIGHT_PREVIEW)
    vertex.Position = float4(vertex.Screen, 1, 1);
#else
    vertex.Position = float4(vertex.Screen, 0, 1);
#endif
    return vertex;
}

// Stable roots for a normalized ray, with no interval for a tangent.
bool Sphere(float3 eye, float3 ray, float radius, out float2 roots)
{
    float b = dot(eye, ray);
    float c = dot(eye, eye) - radius * radius;
    float distance = length(cross(eye, ray));
    float discriminant = (radius - distance) * (radius + distance);
    roots = 0;
    if (discriminant <= 0)
        return false;
    float d = sqrt(discriminant);
    float q = -b - (b < 0 ? -d : d);
    float other = c / q;
    roots = float2(min(q, other), max(q, other));
    return true;
}

#if defined(TWILIGHT_PREVIEW) && !defined(SKY_LOOKUP)
// Match Sphere's root arithmetic while reusing the Direct eye-ray impact.
bool SphereWithImpact(float3 eye, float3 ray, float radius, float impact, out float2 roots)
{
    float b = dot(eye, ray);
    float c = dot(eye, eye) - radius * radius;
    float discriminant = (radius - impact) * (radius + impact);
    roots = 0;
    if (discriminant <= 0)
        return false;
    float d = sqrt(discriminant);
    float q = -b - (b < 0 ? -d : d);
    float other = c / q;
    roots = float2(min(q, other), max(q, other));
    return true;
}
#endif

#if defined(TWILIGHT_PREVIEW)
#ifdef SKY_LOOKUP
float Ground(float3 eye, float3 ray)
#else
float Ground(float3 eye, float3 ray, float impact)
#endif
{
    float b = dot(eye, ray);
    // The stable root q = -b-d is negative for b >= 0, so the original
    // minimum-root test cannot report a forward ground intersection.
    if (b >= 0)
        return 1e10;
    float2 hit;
    if (dot(eye, eye) <= 1.0000003 && b < 0)
        return 0;
#ifdef SKY_LOOKUP
    return Sphere(eye, ray, 1, hit) && hit.x >= 0 && hit.y > 0 ? hit.x : 1e10;
#else
    return SphereWithImpact(eye, ray, 1, impact, hit) && hit.x >= 0 && hit.y > 0 ? hit.x : 1e10;
#endif
}

float2 DensityAtRadius(float radius)
{
    float height = max(radius - 1, 0);
    return exp(-min(height * float2(RayleighInverseHeight.w, AerosolInverseHeight.w), 80));
}
#else
float Ground(float3 eye, float3 ray)
{
    float2 hit;
    if (dot(eye, eye) <= 1.0000003 && dot(eye, ray) < 0)
        return 0;
    return Sphere(eye, ray, 1, hit) && hit.x >= 0 && hit.y > 0 ? hit.x : 1e10;
}

float2 Density(float3 samplePosition)
{
    float height = max(length(samplePosition) - 1, 0);
    return exp(-min(height / float2(RayleighHeight.w, AerosolHeight.w), 80));
}
#endif

float3 Transmission(float2 depth)
{
    return exp(-min(depth.x * RayleighLoss.rgb + depth.y * AerosolLoss.rgb, 80));
}

#if defined(TWILIGHT_PREVIEW)
#if !defined(SKY_LOOKUP)
float DirectAerosolPhase(float mu)
{
    // Keep the existing phase and forward clamp. Cubing the bounded argument
    // before rsqrt keeps the complete phase outside the integration loop.
    float x = max(1.64 - 1.6 * mu, 0.04);
    return 0.0286479 * rsqrt(x * x * x);
}
#endif

float SolarVisibility(float radius, float alongSun)
{
    float horizon = sqrt(max((radius - 1) * (radius + 1), 0));
    // Approximate a finite solar disk's penumbra instead of switching the whole
    // atmosphere sample when its centre crosses the planet's tangent.
    float elevation = (alongSun + horizon) / radius;
    return smoothstep(-UpDisk.w, UpDisk.w, elevation);
}

bool SolarExit(float3 position, float radiusSquared, float alongSun, float sunLengthSquared, out float distance)
{
    float outerSquared = EyeOuter.w * EyeOuter.w;
    float c = radiusSquared - outerSquared;
    // Interior samples have one positive root. Keep the existing root and
    // tangent classification for samples within float roundoff of the shell.
    if (c >= -1e-5 * outerSquared)
    {
        float2 roots;
        bool intersects = Sphere(position, SunEnergy.xyz, EyeOuter.w, roots);
        distance = roots.y;
        return intersects;
    }

    // |position × sun|² = |position|² |sun|² - dot(position, sun)².
    float discriminant = alongSun * alongSun - c - radiusSquared * (sunLengthSquared - 1);
    float root = sqrt(discriminant);
    // Use the product of the roots for outward rays to avoid cancellation.
    distance = alongSun < 0 ? root - alongSun : -c / (root + alongSun);
    return true;
}

float2 SolarDepth(float radiusSquared, float alongSun, float sunLengthSquared, float distance)
{
    // Four-point Gauss-Legendre quadrature resolves the dense end of grazing
    // light paths without increasing the existing four solar density samples.
    const float4 nodes = float4(0.0694318442, 0.3300094782, 0.6699905218, 0.9305681558);
    const float4 weights = float4(0.1739274226, 0.3260725774, 0.3260725774, 0.1739274226);
    float2 depth = 0;
    [unroll] for (uint j = 0; j < 4; ++j)
    {
        float travel = nodes[j] * distance;
        // Expand the squared length along the solar ray once per node.
        // This avoids reconstructing and re-squaring three coordinates.
        float solarRadiusSquared = radiusSquared + travel * (2 * alongSun + travel * sunLengthSquared);
        depth += DensityAtRadius(sqrt(max(solarRadiusSquared, 0))) * (weights[j] * distance);
    }
    return depth;
}
#endif

uint Hash(uint v)
{
    v = (v ^ (v >> 16)) * 0x7feb352du;
    v = (v ^ (v >> 15)) * 0x846ca68bu;
    return v ^ (v >> 16);
}

// The simple stars carry no brightness of their own, so the air alone has to hide them. A clear day sky has a luminance of
// 0.1 and more, which the strong fade turns into nothing. At night, with the sun 18 degrees down, a faint glow remains at the
// horizon. The strong fade would show every small error of that glow in the stars, so they keep the gentle one.
float SimpleStarFade()
{
    return -lerp(8, 200, smoothstep(-0.31, -0.21, dot(normalize(EyeOuter.xyz), SunEnergy.xyz)));
}

float Stars(float3 ray)
{
    // Cube chart selection gives stable canonical directions without longitude singularities.
    float3 a = abs(ray);
    float3 chart = a.x >= max(a.y,a.z) ? ray.yzx : a.y >= a.z ? ray.zxy : ray;
    uint face = a.x >= max(a.y,a.z) ? 0 : a.y >= a.z ? 2 : 4;
    face += chart.z < 0 ? 1 : 0;
    float2 p = (chart.xy / abs(chart.z) * 0.5 + 0.5) * 128;
    uint2 cell = (uint2)min(floor(p), 127);
    uint h = Hash(cell.x + 128 * cell.y + 16384 * face + Star.x);
#if defined(TWILIGHT_PREVIEW) && !defined(SKY_LOOKUP)
    // Keep quad derivatives outside the divergent star-coverage tests.
    float3 rayDx = ddx(ray);
    float3 rayDy = ddy(ray);
    [branch] if ((h >> 24) >= 9)
        return 0;
#endif
    float2 center = 0.25 + 0.5 * float2(h & 255, (h >> 8) & 255) / 255;
#if defined(TWILIGHT_PREVIEW) && !defined(SKY_LOOKUP)
    float2 offset = p - (float2(cell) + center);
    // The filter's widest support is 0.045 + 0.1. Leave a small margin
    // around its squared radius before skipping gradient-dependent work.
    [branch] if (dot(offset, offset) > 0.021026)
        return 0;
    float distance = length(offset);
    float aa = clamp(max(length(rayDx), length(rayDy)) * 64, 0.01, 0.1);
    return 1 - smoothstep(0.045 - aa * 0.3, 0.045 + aa, distance);
#else
    float distance = length(p - (float2(cell) + center));
    float aa = clamp(max(length(ddx(ray)), length(ddy(ray))) * 64, 0.01, 0.1);
    return (h >> 24) < 9 ? 1 - smoothstep(0.045 - aa * 0.3, 0.045 + aa, distance) : 0;
#endif
}

#include "CelestialCatalogue.generated.hlsli"

#include "NightSkyV2.hlsli"

// Derivatives remain outside coverage branches and use a bounded support.
float CelestialPixelRadius(float3 ray)
{
    return clamp(max(length(ddx(ray)), length(ddy(ray))), 0.00001, 0.03);
}

// Radiance and the luminance of its point sources alone.
// Contains no derivatives, so callers may evaluate it in divergent flow.
float4 CelestialRadiance(float3 ray, float pixelRadius)
{
    // Inverse unit quaternion: planet-relative direction -> canonical J2000.
    float3 q = -CelestialRotation.xyz;
    float3 celestial = ray + 2 * cross(q, cross(q, ray) + CelestialRotation.w * ray);
    // The strength's z component carries the catalogue version, uniform for the draw.
    [branch] if (CelestialStrength.z >= 2)
        return NightSkyV2Radiance(celestial, pixelRadius, CelestialStrength.x, CelestialStrength.y, CelestialStrength.z == 3);
    // The prepared catalogue's conservative bins include the entire support.
    float3 stars = CelestialStrength.x * CatalogueRadiance(celestial, pixelRadius);
    return float4(stars + CelestialStrength.y * GalacticBackgroundRadiance(celestial),
        dot(stars, float3(0.2126, 0.7152, 0.0722)));
}

#if defined(SCENE_COLOR_OUTPUT)
// Alpha two marks point sources. The edge filter of the scene output would smear them.
float SceneColorCoverage(float pointLight)
{
    return pointLight > 0.0004 ? 2 : 1;
}
#endif

#if defined(TWILIGHT_PREVIEW)
float3 SkyEye()
{
    float3 eye = EyeOuter.xyz;
    if (dot(eye, eye) < 1)
        eye = normalize(eye);
    return eye;
}

#if !defined(SKY_LOOKUP)
bool DirectIntervalInUmbra(float3 eye, float3 ray, float start, float step)
{
    const float margin = 0.0001;
    float outer = EyeOuter.w;
    float3 sun = SunEnergy.xyz;
    float radius = outer + margin;
    float radiusSquared = radius * radius;
    float diskSine = UpDisk.w;
    float rearLimit = -radius * diskSine - margin;
    float umbraSquared = 1 - radiusSquared * diskSine * (2 + diskSine) - margin;
    // Restrict the shortcut to deep-night cameras with bounded interior
    // coordinates before doing any per-ray endpoint work.
    [branch] if (!(outer <= 1.125 && dot(eye, sun) < min(rearLimit, -0.5) &&
                   dot(eye, eye) < outer * outer &&
                   abs(dot(sun, sun) - 1) <= 0.00001))
        return false;

    float3 first = eye + ray * (start + 0.5 * step);
    float3 last = eye + ray * (start + 7.5 * step);
    if (!(max(dot(first, sun), dot(last, sun)) < rearLimit &&
          max(dot(first, first), dot(last, last)) <= radiusSquared))
        return false;

    // Both bounds are convex, so checking the endpoints covers all eight
    // midpoints. For r >= 1, (horizon + r * diskSine)^2 is bounded by
    // r^2 - 1 + R^2 * diskSine * (2 + diskSine). The cylinder gives the
    // rear projection at least that squared magnitude, with a roundoff
    // margin. For r < 1, the shader's clamped horizon uses only the rear bound.
    float3 firstPerpendicular = cross(first, sun);
    float3 lastPerpendicular = cross(last, sun);
    return max(dot(firstPerpendicular, firstPerpendicular), dot(lastPerpendicular, lastPerpendicular)) < umbraSquared;
}
#endif

#if defined(SKY_SUNLIT_INTERVAL) && !defined(SKY_LOOKUP)
bool DirectIntervalFullySunlit(float3 eye, float3 ray, float start, float step, float sunLengthSquared)
{
    const float margin = 0.0001;
    float outer = EyeOuter.w;
    float3 sun = SunEnergy.xyz;
    [branch] if (!(outer <= 1.125 && dot(eye, sun) > 0.5 && dot(eye, eye) < outer * outer &&
                   abs(sunLengthSquared - 1) <= 0.00001))
        return false;

    float3 first = eye + ray * (start + 0.5 * step);
    float3 last = eye + ray * (start + 7.5 * step);
    float radius = outer + margin;
    // The radius bound is convex, and sun projection is affine between
    // the midpoints. The nonnegative horizon only raises elevation; the
    // projection margin covers floating-point error across the interval.
    return max(dot(first, first), dot(last, last)) <= radius * radius &&
        min(dot(first, sun), dot(last, sun)) > radius * (UpDisk.w + 0.00001) + margin;
}

void IntegrateFullySunlitDirectInterval(float3 eye, float3 ray, float mu, float start, float stepSize,
    float sunLengthSquared, out float3 light, out float2 viewDepth)
{
    light = 0;
    viewDepth = 0;
    // Match IntegrateAtmosphere's samples and accumulation order. The
    // interval certificate makes SolarVisibility exactly one at each sample.
    float rayleighPhase = 0.0596831 * (1 + mu * mu);
    float aerosolPhase = DirectAerosolPhase(mu);
    [loop] for (uint i = 0; i < 8; ++i)
    {
        float3 samplePosition = eye + ray * (start + (i + 0.5) * stepSize);
        float radiusSquared = dot(samplePosition, samplePosition);
        float radius = sqrt(radiusSquared);
        float alongSun = dot(samplePosition, SunEnergy.xyz);
        float2 density = DensityAtRadius(radius) * stepSize;
        float solarExit;
        if (SolarExit(samplePosition, radiusSquared, alongSun, sunLengthSquared, solarExit))
        {
            float2 solarDepth = SolarDepth(radiusSquared, alongSun, sunLengthSquared, solarExit);
            light += Transmission(viewDepth + density * 0.5 + solarDepth) *
                (density.x * RayleighInverseHeight.rgb * rayleighPhase + density.y * AerosolInverseHeight.rgb * aerosolPhase);
        }
        viewDepth += density;
    }
}
#endif

#if !defined(SKY_LOOKUP)
float2 IntegrateDirectViewDepth(float3 eye, float3 ray, float ground, float impact)
{
    float2 depth = 0;
    float2 segment;
    if (SphereWithImpact(eye, ray, EyeOuter.w, impact, segment))
    {
        float start = max(segment.x, 0);
        float stepSize = max(0, min(segment.y, ground) - start) / 8;
        if (stepSize > 0)
        {
            // Preserve the contributing path's exact view samples and sum order.
            [loop] for (uint i = 0; i < 8; ++i)
            {
                float3 samplePosition = eye + ray * (start + (i + 0.5) * stepSize);
                float radiusSquared = dot(samplePosition, samplePosition);
                float radius = sqrt(radiusSquared);
                depth += DensityAtRadius(radius) * stepSize;
            }
        }
    }
    return depth;
}
#endif

// The contributing Direct rays and Lookup retain the same eight view
// samples and four solar quadrature samples.
void IntegrateAtmosphere(float3 eye, float3 ray, float mu, float ground, bool needsDepth,
#ifndef SKY_LOOKUP
    float impact,
#endif
    out float3 light, out float2 viewDepth)
{
    float2 segment;
    light = 0;
    viewDepth = 0;
#ifdef SKY_LOOKUP
    if (Sphere(eye, ray, EyeOuter.w, segment))
#else
    if (SphereWithImpact(eye, ray, EyeOuter.w, impact, segment))
#endif
    {
        float start = max(segment.x, 0);
        float stepSize = max(0, min(segment.y, ground) - start) / 8;
        if (stepSize > 0)
        {
#if !defined(SKY_LOOKUP)
            [branch] if (!needsDepth && DirectIntervalInUmbra(eye, ray, start, stepSize))
                return;
#endif
#if defined(SKY_SUNLIT_INTERVAL) && !defined(SKY_LOOKUP)
            float sunLengthSquared = dot(SunEnergy.xyz, SunEnergy.xyz);
            [branch] if (DirectIntervalFullySunlit(eye, ray, start, stepSize, sunLengthSquared))
            {
                IntegrateFullySunlitDirectInterval(eye, ray, mu, start, stepSize, sunLengthSquared, light, viewDepth);
                return;
            }
#endif
            float rayleighPhase = 0.0596831 * (1 + mu * mu);
#ifdef SKY_LOOKUP
            float aerosolPhase = 0.0286479 * pow(max(1.64 - 1.6 * mu, 0.04), -1.5);
#else
            float aerosolPhase = DirectAerosolPhase(mu);
#endif
#if !defined(SKY_SUNLIT_INTERVAL) || defined(SKY_LOOKUP)
            float sunLengthSquared = dot(SunEnergy.xyz, SunEnergy.xyz);
#endif
            [loop] for (uint i = 0; i < 8; ++i)
            {
                float3 samplePosition = eye + ray * (start + (i + 0.5) * stepSize);
                float radiusSquared = dot(samplePosition, samplePosition);
                float radius = sqrt(radiusSquared);
                float alongSun = dot(samplePosition, SunEnergy.xyz);
                float2 density = DensityAtRadius(radius) * stepSize;
                float solarExit;
                float visibility = SolarVisibility(radius, alongSun);
                if (visibility > 0 && SolarExit(samplePosition, radiusSquared, alongSun, sunLengthSquared, solarExit))
                {
                    float2 solarDepth = SolarDepth(radiusSquared, alongSun, sunLengthSquared, solarExit);
                    light += Transmission(viewDepth + density * 0.5 + solarDepth) *
                        (density.x * RayleighInverseHeight.rgb * rayleighPhase + density.y * AerosolInverseHeight.rgb * aerosolPhase) * visibility;
                }
                viewDepth += density;
            }
        }
    }
}

#ifdef SKY_LOOKUP
// Fixed 256x128 view-ray fields, independent of the output target dimensions.
// The same frame camera/FOV/aspect constructs both compute and pixel rays.
// No history is used:
// the compute dispatch refreshes both fields with this frame's constants.
static const uint LookupWidth = 256;
static const uint LookupHeight = 128;
static const uint LookupRadianceSlice = 0;
static const uint LookupTransmissionSlice = 1;
RWTexture2DArray<float4> LookupFieldsOut : register(u0);
Texture2DArray<float4> LookupFields : register(t0);
SamplerState LookupLinearClamp : register(s0);

float3 LookupGridRay(int2 cell)
{
    cell = clamp(cell, int2(0,0), int2(LookupWidth - 1, LookupHeight - 1));
    float2 uv = (float2(cell) + 0.5) / float2(LookupWidth, LookupHeight);
    float2 screen = float2(uv.x * 2 - 1, 1 - uv.y * 2);
    return normalize(ForwardTan.xyz + ForwardTan.w *
        (screen.x * RightAspect.w * RightAspect.xyz + screen.y * UpDisk.xyz));
}

float LookupGeometryClass(float3 eye, float3 ray, float ground)
{
    uint geometry = ground < 1e9 ? 1u : 0u;
    float2 segment;
    if (Sphere(eye, ray, EyeOuter.w, segment))
    {
        // Use the direct integrator's positive forward, ground-clipped
        // interval verbatim, including its tangent and behind-eye rules.
        float start = max(segment.x, 0);
        float stepSize = max(0, min(segment.y, ground) - start) / 8;
        if (stepSize > 0)
            geometry |= 2u;
    }
    return float(geometry);
}

float PixelLookupGeometryClass(float3 eye, float3 ray, out float ground)
{
    float eyeSquared = dot(eye, eye);
    float cOuter = eyeSquared - EyeOuter.w * EyeOuter.w;
    if (cOuter < 0)
    {
        // For an eye strictly inside the outer sphere, its roots straddle
        // zero. Preserve Sphere's cross-product distance and strict tangent
        // decisions while avoiding roots needed only for classifying a ray.
        float b = dot(eye, ray);
        float distance = length(cross(eye, ray));
        bool surfaceZero = eyeSquared <= 1.0000003 && b < 0;
        bool hitsGround = surfaceZero || (b < 0 && distance < 1);
        bool hasAir = distance < EyeOuter.w && !surfaceZero;
        // Lookup composition only needs the ground/no-ground decision. Any
        // direct fallback below recomputes the actual original ground root.
        ground = hitsGround ? 0 : 1e10;
        return float((hitsGround ? 1u : 0u) | (hasAir ? 2u : 0u));
    }
    ground = Ground(eye, ray);
    return LookupGeometryClass(eye, ray, ground);
}

[numthreads(8,8,1)]
void SkyLookupCS(uint3 id : SV_DispatchThreadID)
{
    if (id.x >= LookupWidth || id.y >= LookupHeight)
        return;
    float3 eye = SkyEye();
    float3 ray = LookupGridRay(int2(id.xy));
    float3 light;
    float2 depth;
    float ground = Ground(eye, ray);
    float geometry = LookupGeometryClass(eye, ray, ground);
    const int2 neighbors[4] = { int2(-1,0), int2(1,0), int2(0,-1), int2(0,1) };
    bool edge = false;
    [unroll] for (uint n = 0; n < 4; ++n)
    {
        float3 neighborRay = LookupGridRay(int2(id.xy) + neighbors[n]);
        // Neighbors only need a class; keep actual roots for the integrated ray.
        float unusedGround;
        edge = edge || PixelLookupGeometryClass(eye, neighborRay, unusedGround) != geometry;
    }
    IntegrateAtmosphere(eye, ray, dot(ray, SunEnergy.xyz), ground, true, light, depth);
    // Alpha carries geometry, not an error tolerance: classify the ray and
    // mark adjacent cells crossing either the ground or outer air limb.
    LookupFieldsOut[uint3(id.xy, LookupRadianceSlice)] = float4(light, geometry);
    LookupFieldsOut[uint3(id.xy, LookupTransmissionSlice)] = float4(Transmission(depth), edge ? 1 : 0);
}

bool SampleLookup(float2 screen, float geometry, out float3 light, out float3 transmission)
{
    // Compute texel centres and the pixel's NDC-derived UV share the same
    // convention. Clamp only the outer half-texel; no per-pixel angular inverse.
    float2 coordinate = float2(screen.x * 0.5 + 0.5, 0.5 - screen.y * 0.5);
    float4 radianceField = LookupFields.SampleLevel(LookupLinearClamp, float3(coordinate, LookupRadianceSlice), 0);
    float4 transmissionField = LookupFields.SampleLevel(LookupLinearClamp, float3(coordinate, LookupTransmissionSlice), 0);
    light = radianceField.rgb;
    transmission = transmissionField.rgb;
    // A full-resolution ray can hit a small planet or atmosphere silhouette
    // between grid centres. Its exact geometry class must still agree.
    if (radianceField.a != geometry)
        return true;
    // The existing cardinal halo implies a potential edge, including cases
    // where filtering class values can cancel. Check its actual 2x2 footprint.
    [branch] if (transmissionField.a > 0)
    {
        float4 classes = LookupFields.GatherAlpha(LookupLinearClamp, float3(coordinate, LookupRadianceSlice));
        return any(classes != geometry);
    }
    return false;
}
#endif

#if defined(VOLUME_OPTICAL_SKY)
float4 LegacySkyLinear(SkyVertex input)
#else
[earlydepthstencil]
float4 SkyPS(SkyVertex input) : SV_Target
#endif
{
    float3 ray = normalize(ForwardTan.xyz + ForwardTan.w *
        (input.Screen.x * RightAspect.w * RightAspect.xyz + input.Screen.y * UpDisk.xyz));
    float mu = dot(ray, SunEnergy.xyz);
#ifdef SKY_LOOKUP
    float sine = length(cross(ray, SunEnergy.xyz));
    float diskAA = max(length(fwidth(ray)), 0.00001);
    float disk = mu > 0 ? 1 - smoothstep(max(0, UpDisk.w - diskAA), UpDisk.w + diskAA, sine) : 0;
#else
    // The summed derivative width bounds the disk filter, with slack for
    // normalization roundoff. Compute derivatives before the coverage branch.
    float3 width = fwidth(ray);
    float diskBound = UpDisk.w + max(width.x + width.y + width.z, 0.00001);
    float disk = 0;
    [branch] if (SunEnergy.w > 0 && mu > max(0, 1 - diskBound * diskBound - 0.00001))
    {
        float sine = length(cross(ray, SunEnergy.xyz));
        float diskAA = max(length(width), 0.00001);
        disk = 1 - smoothstep(max(0, UpDisk.w - diskAA), UpDisk.w + diskAA, sine);
    }
#endif
    float stars = 0;
    float4 celestial = 0;
    // Profile selection is uniform for the draw. Keep catalogue traversal off
    // the legacy path instead of permitting eager ternary evaluation.
    [branch] if (CelestialStrength.z != 0)
        celestial = CelestialRadiance(ray, CelestialPixelRadius(ray));
    else
        stars = Stars(ray);
    float3 eye = SkyEye();
    float ground;
    float3 light;
#ifdef SKY_LOOKUP
    float3 transmission;
    float geometry = PixelLookupGeometryClass(eye, ray, ground);
    bool directFallback = SampleLookup(input.Screen, geometry, light, transmission);
    [branch] if (directFallback)
    {
        ground = Ground(eye, ray);
        float2 directDepth;
        IntegrateAtmosphere(eye, ray, mu, ground, true, light, directDepth);
        transmission = ground > 1e9 ? Transmission(directDepth) : 1;
    }
#else
    // Both intersections use the same normalized ray and differ only in radius.
    float impact = length(cross(eye, ray));
    ground = Ground(eye, ray, impact);
    float2 viewDepth;
    bool needsDepth = ground > 1e9 && (stars > 0 || any(celestial.rgb > 0) || disk > 0);
    // A zero solar source contributes no scattering or disk radiance. Stars
    // still require view extinction; empty pixels require neither integral.
    [branch] if (SunEnergy.w == 0)
    {
        light = 0;
        viewDepth = 0;
        [branch] if (needsDepth)
            viewDepth = IntegrateDirectViewDepth(eye, ray, ground, impact);
    }
    else
        IntegrateAtmosphere(eye, ray, mu, ground, needsDepth, impact, light, viewDepth);
#endif
    light *= SunEnergy.w;
    float pointLight = 0;
#ifdef SKY_LOOKUP
    if (ground > 1e9)
#else
    // Empty disk/star coverage adds zero; reuse the integration depth predicate.
    [branch] if (needsDepth)
#endif
    {
        float fade = exp((CelestialStrength.z != 0 ? -8 : SimpleStarFade()) * dot(light, float3(0.2126, 0.7152, 0.0722)));
#ifndef SKY_LOOKUP
        float3 transmission = Transmission(viewDepth);
#endif
        light += transmission * (disk * SunEnergy.w +
            (CelestialStrength.z != 0 ? celestial.rgb * fade : stars * fade * 1.6));
        pointLight = transmission.g * fade * (CelestialStrength.z != 0 ? celestial.a : stars * 1.6);
    }
#ifdef SKY_LOOKUP
    // Only the idle-guarded internal capture helper sets Star.y. Normal output
    // remains opaque; the diagnostic export counts real branch decisions.
    return float4(light / (1 + light), Star.y == 0 ? 1 : (directFallback ? 1 : 0));
#else
#if defined(VOLUME_OPTICAL_SKY)
    return float4(light, 1);
#elif defined(SCENE_COLOR_OUTPUT)
    // The scene output owns the only exposure and tone mapping. Keep half-float storage finite.
    return float4(min(light, 65504), SceneColorCoverage(pointLight));
#else
    return float4(light / (1 + light), 1);
#endif
#endif
}
#else
#if defined(VOLUME_OPTICAL_SKY)
float4 LegacySkyLinear(SkyVertex input)
#else
float4 SkyPS(SkyVertex input) : SV_Target
#endif
{
    float3 ray = normalize(ForwardTan.xyz + ForwardTan.w *
        (input.Screen.x * RightAspect.w * RightAspect.xyz + input.Screen.y * UpDisk.xyz));
    float mu = dot(ray, SunEnergy.xyz);
    float sine = length(cross(ray, SunEnergy.xyz));
    float diskAA = max(length(fwidth(ray)), 0.00001);
    float disk = mu > 0 ? 1 - smoothstep(max(0, UpDisk.w - diskAA), UpDisk.w + diskAA, sine) : 0;
    float stars = 0;
    float4 celestial = 0;
    // Profile selection is uniform for the draw. Keep catalogue traversal off
    // the legacy path instead of permitting eager ternary evaluation.
    [branch] if (CelestialStrength.z != 0)
        celestial = CelestialRadiance(ray, CelestialPixelRadius(ray));
    else
        stars = Stars(ray);
    float3 eye = EyeOuter.xyz;
    if (dot(eye, eye) < 1)
        eye = normalize(eye);
    float ground = Ground(eye, ray);
    float2 segment;
    float3 light = 0;
    float2 viewDepth = 0;
    if (Sphere(eye, ray, EyeOuter.w, segment))
    {
        float start = max(segment.x, 0);
        float stepSize = max(0, min(segment.y, ground) - start) / 8;
        if (stepSize > 0)
        {
            float rayleighPhase = 0.0596831 * (1 + mu * mu);
            float aerosolPhase = 0.0286479 * pow(max(1.64 - 1.6 * mu, 0.04), -1.5);
            [loop] for (uint i = 0; i < 8; ++i)
            {
                float3 samplePosition = eye + ray * (start + (i + 0.5) * stepSize);
                float2 density = Density(samplePosition) * stepSize;
                float2 solar;
                if (Sphere(samplePosition, SunEnergy.xyz, EyeOuter.w, solar) && Ground(samplePosition, SunEnergy.xyz) >= solar.y)
                {
                    float sunStep = solar.y / 4;
                    float2 solarDepth = 0;
                    [unroll] for (uint j = 0; j < 4; ++j)
                        solarDepth += Density(samplePosition + SunEnergy.xyz * ((j + 0.5) * sunStep)) * sunStep;
                    light += Transmission(viewDepth + density * 0.5 + solarDepth) *
                        (density.x * RayleighHeight.rgb * rayleighPhase + density.y * AerosolHeight.rgb * aerosolPhase);
                }
                viewDepth += density;
            }
        }
    }
    light *= SunEnergy.w;
    float pointLight = 0;
    if (ground > 1e9)
    {
        float fade = exp((CelestialStrength.z != 0 ? -8 : SimpleStarFade()) * dot(light, float3(0.2126, 0.7152, 0.0722)));
        float3 transmission = Transmission(viewDepth);
        light += transmission * (disk * SunEnergy.w +
            (CelestialStrength.z != 0 ? celestial.rgb * fade : stars * fade * 1.6));
        pointLight = transmission.g * fade * (CelestialStrength.z != 0 ? celestial.a : stars * 1.6);
    }
#if defined(VOLUME_OPTICAL_SKY)
    return float4(light, 1);
#elif defined(SCENE_COLOR_OUTPUT)
    // The scene output owns the only exposure and tone mapping. Keep half-float storage finite.
    return float4(min(light, 65504), SceneColorCoverage(pointLight));
#else
    return float4(light / (1 + light), 1);
#endif
}
#endif
