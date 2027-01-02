#if defined(FUSED_TERRAIN_SKY)
#define ATLAS_REGISTER(slot) register(slot, space1)
#else
#define ATLAS_REGISTER(slot) register(slot)
#endif

cbuffer Atmosphere : ATLAS_REGISTER(b0)
{
#if defined(FUSED_TERRAIN_SKY) || defined(SKY_INTERIOR_CHART_COMPUTE)
    float4 FusedEyeOuter;
    float4 ForwardTan;
    float4 RightAspect;
    float4 UpDisk;
    float4 FusedSunEnergy;
    float4 FusedRayleighScale;
    float4 FusedAerosolScale;
    float4 FusedRayleighLoss;
    float4 FusedAerosolLoss;
#else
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
#endif
    uint4 Star;
    float4 CelestialRotation;
    float4 CelestialStrength;
    float4 AuroraRotation;
    float4 AuroraShell;
    float4 AuroraPhase;
#ifdef OPTICAL_COMPOSITE
    float4 OpticalParameters;
#endif
#if defined(FUSED_TERRAIN_SKY)
    uint FusedFirstSkyVertex;
#endif
};

#if defined(FUSED_TERRAIN_SKY) || defined(SKY_INTERIOR_CHART_COMPUTE)
// Fused graphics and interior chart compute require IsSolarTableProfile. The fixed optical
// parameters can fold into the shader while camera and haze still vary.
#define EyeOuter float4(FusedEyeOuter.xyz, 4208.0f / 4096.0f)
#define SunEnergy float4(FusedSunEnergy.xyz, 16.0f)
#define RayleighInverseHeight float4(float3(0.0012f, 0.0026f, 0.005f) * 4096.0f, 4096.0f / 40.0f)
#define AerosolInverseHeight float4(FusedAerosolScale.rgb, 4096.0f / 14.0f)
#define RayleighLoss float4(float3(0.0014f, 0.003f, 0.006f) * 4096.0f, 0)
#define AerosolLoss FusedAerosolLoss.rrrr
#endif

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

#if defined(SKY_SCATTERING_ATLAS) && !defined(SKY_PREFILTER)
// Stable roots for a normalized ray, with no interval for a tangent.
bool SphereFromRayTerms(float b, float c, float distance, float radius, out float2 roots)
{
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

bool Sphere(float3 eye, float3 ray, float radius, out float2 roots)
{
    return SphereFromRayTerms(dot(eye, ray), dot(eye, eye) - radius * radius,
        length(cross(eye, ray)), radius, roots);
}

#else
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

#endif

#if defined(TWILIGHT_PREVIEW)
float Ground(float3 eye, float3 ray)
{
    float b = dot(eye, ray);
    // The stable root q = -b-d is negative for b >= 0, so the original
    // minimum-root test cannot report a forward ground intersection.
    if (b >= 0)
        return 1e10;
    float2 hit;
    if (dot(eye, eye) <= 1.0000003 && b < 0)
        return 0;
    return Sphere(eye, ray, 1, hit) && hit.x >= 0 && hit.y > 0 ? hit.x : 1e10;
}

float2 Density(float3 samplePosition)
{
    float height = max(length(samplePosition) - 1, 0);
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
float SolarVisibility(float3 position)
{
    float radius = length(position);
    float horizon = sqrt(max((radius - 1) * (radius + 1), 0));
    // Approximate a finite solar disk's penumbra instead of switching the whole
    // atmosphere sample when its centre crosses the planet's tangent.
    float elevation = (dot(position, SunEnergy.xyz) + horizon) / radius;
    return smoothstep(-UpDisk.w, UpDisk.w, elevation);
}

#if defined(SKY_SCATTERING_ATLAS)
Texture2D<float2> SolarDepthTable : ATLAS_REGISTER(t5);
SamplerState ScatteringLinearClamp : ATLAS_REGISTER(s0);
#define SolarDepthLinearClamp ScatteringLinearClamp
#elif defined(SKY_SOLAR_TABLE)
Texture2D<float2> SolarDepthTable : register(t0);
SamplerState SolarDepthLinearClamp : register(s0);
#endif

#if defined(SKY_SOLAR_TABLE) || defined(SKY_SCATTERING_ATLAS)
float SolarSampleVisibility(float radius, float sunOffset)
{
#if defined(FUSED_TERRAIN_SKY)
    // Keep the original division and smoothstep within a guarded penumbra.
    float penumbra = radius * UpDisk.w;
    [branch] if (sunOffset >= penumbra + 0.000002)
        return 1;
    [branch] if (sunOffset <= -penumbra - 0.000002)
        return 0;
#endif
    return smoothstep(-UpDisk.w, UpDisk.w, sunOffset / radius);
}

bool CanSampleSolarDepth(float radius, float tangent, float projection)
{
    // Keep exact integration next to either geometric limit and near the
    // finite solar disk penumbra, where relative error is most sensitive.
    const float boundaryBand = 1.0 / 4096.0;
    return radius >= 1 + boundaryBand && radius <= EyeOuter.w - boundaryBand &&
        abs(projection + tangent) >= radius * UpDisk.w;
}

float2 SampleSolarDepth(float radius, float tangent, float projection)
{
    // Store denser samples near the optical ground tangent and within the
    // lowest scale height. Texel centres agree with the offline sampling.
    float delta = projection + tangent;
    float extent = delta >= 0 ? radius + tangent : radius - tangent;
    float u = 0.5 + 0.5 * sign(delta) * sqrt(saturate(abs(delta) / extent));
    float v = sqrt(saturate((radius - 1) / (EyeOuter.w - 1)));
    return SolarDepthTable.SampleLevel(SolarDepthLinearClamp, (float2(u, v) * 255 + 0.5) / 256, 0);
}
#endif

float2 SolarDepth(float3 position, float distance)
{
    // Four-point Gauss-Legendre quadrature resolves the dense end of grazing
    // light paths without increasing the existing four solar density samples.
    const float4 nodes = float4(0.0694318442, 0.3300094782, 0.6699905218, 0.9305681558);
    const float4 weights = float4(0.1739274226, 0.3260725774, 0.3260725774, 0.1739274226);
    float2 depth = 0;
    [unroll] for (uint j = 0; j < 4; ++j)
        depth += Density(position + SunEnergy.xyz * (nodes[j] * distance)) * (weights[j] * distance);
    return depth;
}
#endif

// The simple stars carry no brightness of their own, so the air alone has to hide them. A clear day sky has a luminance of
// 0.1 and more, which the strong fade turns into nothing. At night, with the sun 18 degrees down, a faint glow remains at the
// horizon. The strong fade would show every small error of that glow in the stars, so they keep the gentle one.
float SimpleStarFade()
{
    return -lerp(8, 200, smoothstep(-0.31, -0.21, dot(normalize(EyeOuter.xyz), SunEnergy.xyz)));
}

uint Hash(uint v)
{
    v = (v ^ (v >> 16)) * 0x7feb352du;
    v = (v ^ (v >> 15)) * 0x846ca68bu;
    return v ^ (v >> 16);
}

#if defined(SKY_PREFILTER)
float StarIntensity(float3 ray, float3 rayDx, float3 rayDy)
#else
float StarIntensity(float3 ray, float aa)
#endif
{
    // Cube chart selection gives stable canonical directions without longitude singularities.
    float3 a = abs(ray);
    float3 chart = a.x >= max(a.y,a.z) ? ray.yzx : a.y >= a.z ? ray.zxy : ray;
    uint face = a.x >= max(a.y,a.z) ? 0 : a.y >= a.z ? 2 : 4;
    face += chart.z < 0 ? 1 : 0;
    float2 p = (chart.xy / abs(chart.z) * 0.5 + 0.5) * 128;
    uint2 cell = (uint2)min(floor(p), 127);
    uint h = Hash(cell.x + 128 * cell.y + 16384 * face + Star.x);
#if defined(SKY_PREFILTER)
    [branch] if ((h >> 24) >= 9)
        return 0;
#endif
    float2 center = 0.25 + 0.5 * float2(h & 255, (h >> 8) & 255) / 255;
    float2 offset = p - (float2(cell) + center);
#if defined(SKY_PREFILTER)
    // AA is capped at 0.1. Beyond 0.145, every supported filter
    // produces exactly zero, independent of the directional gradients.
    float radiusSquared = dot(offset, offset);
    [branch] if (radiusSquared > 0.021026)
        return 0;
    float aa = clamp(max(length(rayDx), length(rayDy)) * 64, 0.01, 0.1);
    return 1 - smoothstep(0.045 - aa * 0.3, 0.045 + aa, sqrt(radiusSquared));
#else
    float distance = length(offset);
    return (h >> 24) < 9 ? 1 - smoothstep(0.045 - aa * 0.3, 0.045 + aa, distance) : 0;
#endif
}

float Stars(float3 ray)
{
#if defined(SKY_PREFILTER)
    return StarIntensity(ray, ddx(ray), ddy(ray));
#else
    float aa = clamp(max(length(ddx(ray)), length(ddy(ray))) * 64, 0.01, 0.1);
    return StarIntensity(ray, aa);
#endif
}

#if defined(TWILIGHT_PREVIEW)
float3 SkyEye()
{
    float3 eye = EyeOuter.xyz;
    if (dot(eye, eye) < 1)
        eye = normalize(eye);
    return eye;
}

// Shared direct oracle: both the fullscreen direct path and every lookup
// texel retain all eight view samples and four solar quadrature samples.
#if defined(SKY_SCATTERING_ATLAS) && !defined(SKY_PREFILTER)
void IntegrateAtmosphereInterval(float3 eye, float3 ray, float mu, float start, float end,
    out float3 light, out float2 viewDepth)
{
    light = 0;
    viewDepth = 0;
    float stepSize = max(0, end - start) / 8;
    if (stepSize > 0)
    {
        float rayleighPhase = 0.0596831 * (1 + mu * mu);
        float aerosolPhase = 0.0286479 * pow(max(1.64 - 1.6 * mu, 0.04), -1.5);
        [loop] for (uint i = 0; i < 8; ++i)
        {
            float3 samplePosition = eye + ray * (start + (i + 0.5) * stepSize);
#if defined(SKY_SOLAR_TABLE) || defined(SKY_SCATTERING_ATLAS)
            float radius = length(samplePosition);
            float height = max(radius - 1, 0);
            float2 density = exp(-min(height * float2(RayleighInverseHeight.w, AerosolInverseHeight.w), 80)) * stepSize;
            float projection = dot(samplePosition, SunEnergy.xyz);
            float tangent = sqrt(max((radius - 1) * (radius + 1), 0));
            float visibility = SolarSampleVisibility(radius, projection + tangent);
            if (visibility > 0)
            {
                float2 solarDepth;
                [branch] if (!CanSampleSolarDepth(radius, tangent, projection))
                {
                    float2 solar;
                    if (!Sphere(samplePosition, SunEnergy.xyz, EyeOuter.w, solar))
                    {
                        viewDepth += density;
                        continue;
                    }
                    solarDepth = SolarDepth(samplePosition, solar.y);
                }
                else
                    solarDepth = SampleSolarDepth(radius, tangent, projection);
#else
            float2 density = Density(samplePosition) * stepSize;
            float2 solar;
            float visibility = SolarVisibility(samplePosition);
            if (visibility > 0 && Sphere(samplePosition, SunEnergy.xyz, EyeOuter.w, solar))
            {
                float2 solarDepth = SolarDepth(samplePosition, solar.y);
#endif
                light += Transmission(viewDepth + density * 0.5 + solarDepth) *
                    (density.x * RayleighInverseHeight.rgb * rayleighPhase + density.y * AerosolInverseHeight.rgb * aerosolPhase) * visibility;
            }
            viewDepth += density;
        }
    }
}

void IntegrateAtmosphere(float3 eye, float3 ray, float mu, float ground, out float3 light, out float2 viewDepth)
{
    float2 segment;
    if (Sphere(eye, ray, EyeOuter.w, segment))
        IntegrateAtmosphereInterval(eye, ray, mu, max(segment.x, 0), min(segment.y, ground), light, viewDepth);
    else
    {
        light = 0;
        viewDepth = 0;
    }
}

#else
void IntegrateAtmosphere(float3 eye, float3 ray, float mu, float ground, out float3 light, out float2 viewDepth)
{
    float2 segment;
    light = 0;
    viewDepth = 0;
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
#if defined(SKY_SOLAR_TABLE) || defined(SKY_SCATTERING_ATLAS)
                float radius = length(samplePosition);
                float height = max(radius - 1, 0);
                float2 density = exp(-min(height * float2(RayleighInverseHeight.w, AerosolInverseHeight.w), 80)) * stepSize;
                float projection = dot(samplePosition, SunEnergy.xyz);
                float tangent = sqrt(max((radius - 1) * (radius + 1), 0));
                float visibility = SolarSampleVisibility(radius, projection + tangent);
                if (visibility > 0)
                {
                    float2 solarDepth;
                    [branch] if (!CanSampleSolarDepth(radius, tangent, projection))
                    {
                        float2 solar;
                        if (!Sphere(samplePosition, SunEnergy.xyz, EyeOuter.w, solar))
                        {
                            viewDepth += density;
                            continue;
                        }
                        solarDepth = SolarDepth(samplePosition, solar.y);
                    }
                    else
                        solarDepth = SampleSolarDepth(radius, tangent, projection);
#else
                float2 density = Density(samplePosition) * stepSize;
                float2 solar;
                float visibility = SolarVisibility(samplePosition);
                if (visibility > 0 && Sphere(samplePosition, SunEnergy.xyz, EyeOuter.w, solar))
                {
                    float2 solarDepth = SolarDepth(samplePosition, solar.y);
#endif
                    light += Transmission(viewDepth + density * 0.5 + solarDepth) *
                        (density.x * RayleighInverseHeight.rgb * rayleighPhase + density.y * AerosolInverseHeight.rgb * aerosolPhase) * visibility;
                }
                viewDepth += density;
            }
        }
    }
}

#endif

#if defined(SKY_PREFILTER)
// The native prefilter path admits cameras strictly inside the shell. The
// caller already clips each ray to its exact atmosphere and terrain roots.
void IntegrateInteriorAtmosphere(float3 eye, float3 ray, float mu, float distance, bool needsDepth,
    out float3 light, out float2 viewDepth)
{
    const float4 nodes = float4(0.0694318442, 0.3300094782, 0.6699905218, 0.9305681558);
    const float4 weights = float4(0.1739274226, 0.3260725774, 0.3260725774, 0.1739274226);
    light = 0;
    viewDepth = 0;
    // A ray segment inside the interior of this cylinder stays behind the
    // planet and outside the entire finite solar disk penumbra. Both the
    // cylinder and the rear half-space are convex. Use a margin for the
    // radial reconstruction and the uploaded unit sun direction.
    [branch] if (!needsDepth)
    {
        float3 end = eye + ray * distance;
        float3 sun = SunEnergy.xyz;
        float3 eyePerpendicular = cross(eye, sun);
        float3 endPerpendicular = cross(end, sun);
        float innerShadowSquared = 1 - 2 * EyeOuter.w * EyeOuter.w * UpDisk.w - 0.00002;
        if (max(dot(eye, sun), dot(end, sun)) < -0.00002 &&
            max(dot(eyePerpendicular, eyePerpendicular), dot(endPerpendicular, endPerpendicular)) < innerShadowSquared)
            return;
    }

    float step = distance * (1.0 / 8.0);
    float eyeSquared = dot(eye, eye);
    float viewProjection2 = 2 * dot(eye, ray);
    float eyeSunProjection = dot(eye, SunEnergy.xyz);
    float raySquared = dot(ray, ray);
    float sunSquared = dot(SunEnergy.xyz, SunEnergy.xyz);
    float outerSquared = EyeOuter.w * EyeOuter.w;
    float rayleighPhase = 0.0596831 * (1 + mu * mu);
    float inverseAerosol = rsqrt(max(1.64 - 1.6 * mu, 0.04));
    float aerosolPhase = 0.0286479 * inverseAerosol * inverseAerosol * inverseAerosol;
    float3 rayleighSource = RayleighInverseHeight.rgb * rayleighPhase;
    float3 aerosolSource = AerosolInverseHeight.rgb * aerosolPhase;
    [loop] for (uint i = 0; i < 8; ++i)
    {
        float viewDistance = (i + 0.5) * step;
        float r2 = eyeSquared + viewDistance * (viewProjection2 + viewDistance * raySquared);
        float radius = sqrt(r2);
        float height = max(radius - 1, 0);
#if defined(FUSED_TERRAIN_SKY) || defined(SKY_INTERIOR_CHART_COMPUTE)
        // The admitted profile's 112 m shell and 40/14 m scale heights
        // bound the clipped view and solar exponents below 9, with room for roundoff.
        float2 density = exp(-(height * float2(RayleighInverseHeight.w, AerosolInverseHeight.w))) * step;
#else
        float2 density = exp(-min(height * float2(RayleighInverseHeight.w, AerosolInverseHeight.w), 80)) * step;
#endif
        float projection = eyeSunProjection + viewDistance * mu;
        float horizon = sqrt(max((radius - 1) * (radius + 1), 0));
        float visibility = SolarSampleVisibility(radius, projection + horizon);
        [branch] if (visibility > 0)
        {
            float2 solarDepth;
            float sunOffset = projection + horizon;
            // The table's front half is invariant for fully illuminated
            // samples outside its radial guards. Preserve the original
            // signed sampling and Gauss path in the boundary bands.
            [branch] if (sunOffset >= radius * UpDisk.w + 0.000002 &&
                radius >= 1 + 1.0 / 4096.0 && radius <= EyeOuter.w - 1.0 / 4096.0)
            {
                float2 coordinate = float2(0.5 + 0.5 * sqrt(saturate(sunOffset / (radius + horizon))),
                    sqrt(saturate((radius - 1) / (EyeOuter.w - 1))));
                solarDepth = SolarDepthTable.SampleLevel(SolarDepthLinearClamp, (coordinate * 255 + 0.5) / 256, 0);
            }
            else if (CanSampleSolarDepth(radius, horizon, projection))
                solarDepth = SampleSolarDepth(radius, horizon, projection);
            else
            {
                // Preserve the radial variant's exact Gauss nodes and weights.
                float remaining = max(outerSquared - r2, 0);
                float root = sqrt(max(projection * projection + remaining, 0));
                float travel = projection > 0 ? remaining / (root + projection) : root - projection;
                float4 solarDistance = nodes * travel;
#if defined(FUSED_TERRAIN_SKY) || defined(SKY_INTERIOR_CHART_COMPUTE)
                float4 solarRadiusSquared = r2 + solarDistance * (2 * projection + solarDistance * sunSquared);
                float4 solarHeight = sqrt(max(solarRadiusSquared, 1)) - 1;
                float4 weightedDistance = weights * travel;
                solarDepth = float2(
                    dot(exp(-(solarHeight * RayleighInverseHeight.w)), weightedDistance),
                    dot(exp(-(solarHeight * AerosolInverseHeight.w)), weightedDistance));
#else
                float4 solarHeight = max(sqrt(max(r2 + solarDistance *
                    (2 * projection + solarDistance * sunSquared), 0)) - 1, 0);
                float4 weightedDistance = weights * travel;
                solarDepth = float2(
                    dot(exp(-min(solarHeight * RayleighInverseHeight.w, 80)), weightedDistance),
                    dot(exp(-min(solarHeight * AerosolInverseHeight.w, 80)), weightedDistance));
#endif
            }
            light += Transmission(viewDepth + density * 0.5 + solarDepth) *
                (density.x * rayleighSource + density.y * aerosolSource) * visibility;
        }
        viewDepth += density;
    }
}
#endif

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
        edge = edge || LookupGeometryClass(eye, neighborRay, Ground(eye, neighborRay)) != geometry;
    }
    IntegrateAtmosphere(eye, ray, dot(ray, SunEnergy.xyz), ground, light, depth);
    // Alpha carries geometry, not an error tolerance: classify the ray and
    // mark adjacent cells crossing either the ground or outer air limb.
    LookupFieldsOut[uint3(id.xy, LookupRadianceSlice)] = float4(light, geometry);
    LookupFieldsOut[uint3(id.xy, LookupTransmissionSlice)] = float4(Transmission(depth), edge ? 1 : 0);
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

[earlydepthstencil]
float4 SkyPS(SkyVertex input) : SV_Target
{
    float3 ray = normalize(ForwardTan.xyz + ForwardTan.w *
        (input.Screen.x * RightAspect.w * RightAspect.xyz + input.Screen.y * UpDisk.xyz));
    float mu = dot(ray, SunEnergy.xyz);
    float sine = length(cross(ray, SunEnergy.xyz));
    float diskAA = max(length(fwidth(ray)), 0.00001);
    float disk = mu > 0 ? 1 - smoothstep(max(0, UpDisk.w - diskAA), UpDisk.w + diskAA, sine) : 0;
    float stars = Stars(ray);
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
        IntegrateAtmosphere(eye, ray, mu, ground, light, directDepth);
        transmission = ground > 1e9 ? Transmission(directDepth) : 1;
    }
#else
    ground = Ground(eye, ray);
    float2 viewDepth;
    IntegrateAtmosphere(eye, ray, mu, ground, light, viewDepth);
#endif
    light *= SunEnergy.w;
    if (ground > 1e9)
    {
        float fade = exp(SimpleStarFade() * dot(light, float3(0.2126, 0.7152, 0.0722)));
#ifndef SKY_LOOKUP
        float3 transmission = Transmission(viewDepth);
#endif
        light += transmission * (disk * SunEnergy.w + stars * fade * 1.6);
    }
#ifdef SKY_LOOKUP
    // Only the idle-guarded internal capture helper sets Star.y. Normal output
    // remains opaque; the diagnostic export counts real branch decisions.
    return float4(light / (1 + light), Star.y == 0 ? 1 : (directFallback ? 1 : 0));
#else
    return float4(light / (1 + light), 1);
#endif
}
#else
float4 SkyPS(SkyVertex input) : SV_Target
{
    float3 ray = normalize(ForwardTan.xyz + ForwardTan.w *
        (input.Screen.x * RightAspect.w * RightAspect.xyz + input.Screen.y * UpDisk.xyz));
    float mu = dot(ray, SunEnergy.xyz);
    float sine = length(cross(ray, SunEnergy.xyz));
    float diskAA = max(length(fwidth(ray)), 0.00001);
    float disk = mu > 0 ? 1 - smoothstep(max(0, UpDisk.w - diskAA), UpDisk.w + diskAA, sine) : 0;
    float stars = Stars(ray);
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
    if (ground > 1e9)
    {
        float fade = exp(SimpleStarFade() * dot(light, float3(0.2126, 0.7152, 0.0722)));
        light += Transmission(viewDepth) * (disk * SunEnergy.w + stars * fade * 1.6);
    }
    return float4(light / (1 + light), 1);
}
#endif

#if defined(SKY_SCATTERING_ATLAS)
#define SKY_SCATTERING_ADAPTIVE 1
#define SKY_SCATTERING_SPLIT 1
// Compiled with the existing TWILIGHT_PREVIEW Sky.hlsl before this snippet.
// One texture X axis holds consecutive azimuth slabs. Sample each slab at its
// texel centers in X so linear filtering cannot mix adjacent slabs.
#if defined(SKY_PACKED_SCATTERING_ATLAS)
#if defined(SKY_EXTERIOR_PREFILTER) || defined(SKY_EXTERIOR_CHART_COMPUTE)
#define SKY_PACKED_TERMINAL_ONLY 1
#else
ByteAddressBuffer PackedScattering : ATLAS_REGISTER(t0);
#endif
Texture2D<float3> TerminalScatteringColors : ATLAS_REGISTER(t1);
Texture2D<float2> TerminalScatteringHaze : ATLAS_REGISTER(t2);
#else
Texture3D<float3> ScatteringRayleigh : ATLAS_REGISTER(t0);
Texture3D<float3> ScatteringAerosol : ATLAS_REGISTER(t1);
Texture3D<float2> ScatteringHaze : ATLAS_REGISTER(t2);
#endif
Texture2D<float2> ScatteringViewDepth : ATLAS_REGISTER(t3);
ByteAddressBuffer ScatteringRejectMask : ATLAS_REGISTER(t4);

static const uint HeightNodes = 12;
static const uint ViewNodesPerSide = 14;
static const uint ViewNodes = 2 * ViewNodesPerSide;
static const uint SolarNodes = 32;
static const uint AzimuthNodes = 16;
static const float Pi = 3.14159265358979323846;

struct AtlasSkyVertex
{
    float4 Position : SV_Position;
    float2 Screen : TEXCOORD0;
    nointerpolation float4 EyeTangent : TEXCOORD1;
    nointerpolation float4 RadialRadius : TEXCOORD2;
    nointerpolation float4 CameraSolar : TEXCOORD3;
    nointerpolation float4 CameraPath : TEXCOORD4;
    nointerpolation float TangentCosine : TEXCOORD5;
    nointerpolation uint2 AtlasSlice : TEXCOORD6;
};

AtlasSkyVertex SkyScatteringAtlasVS(uint id : SV_VertexID)
{
    SkyVertex raster = SkyVS(id);
    AtlasSkyVertex vertex;
    vertex.Position = raster.Position;
    vertex.Screen = raster.Screen;
    float3 eye = SkyEye();
    float radius = clamp(length(eye), 1, EyeOuter.w);
    float3 radial = normalize(eye);
    float tangentCosine = -sqrt(max(1 - rcp(radius * radius), 0));
    float tangent = acos(tangentCosine);
    float solar = clamp(dot(radial, SunEnergy.xyz), -1, 1);
    float solarAngle = acos(solar);
    float solarSide = solarAngle < tangent ? -sqrt(saturate((tangent - solarAngle) / tangent))
        : sqrt(saturate((solarAngle - tangent) / (Pi - tangent)));
    float height = sqrt(saturate((radius * radius - 1) / (EyeOuter.w * EyeOuter.w - 1))) * (HeightNodes - 1);
    float horizon = sqrt(max(radius * radius - 1, 0));
    float outerHorizon = sqrt(EyeOuter.w * EyeOuter.w - 1);
    // EyeTangent.w remains available for the exact tangent predicate.
    vertex.EyeTangent = float4(eye, tangent);
    vertex.RadialRadius = float4(radial, radius);
    vertex.CameraSolar = float4(solar, 1 - solar * solar, height, (0.5 + 0.5 * solarSide) * (SolarNodes - 1));
    vertex.CameraPath = float4(radius - 1, EyeOuter.w - radius, horizon, horizon + outerHorizon);
    vertex.TangentCosine = tangentCosine;
    float heightCell = min(floor(vertex.CameraSolar.z), HeightNodes - 2);
    float solarCell = min(floor(vertex.CameraSolar.w), SolarNodes - 2);
    vertex.AtlasSlice = uint2(((uint)heightCell * ViewNodes * AzimuthNodes * SolarNodes) + (uint)solarCell,
        (vertex.CameraSolar.z - heightCell >= 0.5 ? 1u : 0u) |
        (vertex.CameraSolar.w - solarCell >= 0.5 ? 2u : 0u));
    return vertex;
}

struct ScatteringCoordinate
{
    float Height;
    float View;
    float Solar;
    float Azimuth;
    float TangentDistance;
    uint ViewOffset;
};

ScatteringCoordinate ScatteringCoordinates(float3 radial, float radius, float3 ray, float mu,
    bool groundBlocked)
{
    float view = clamp(dot(radial, ray), -1, 1);
    float solar = clamp(dot(radial, SunEnergy.xyz), -1, 1);
    float tangentCosine = -sqrt(max(1 - rcp(radius * radius), 0));
    float tangent = acos(tangentCosine);
    float solarAngle = acos(solar);
    float relativeProduct = sqrt(max((1 - view * view) * (1 - solar * solar), 0));
    float relativeCosine = relativeProduct > 0.00001 ? (mu - view * solar) / relativeProduct : 1;

    ScatteringCoordinate result;
#if defined(SKY_SCATTERING_ADAPTIVE)
    float horizon = sqrt(max(radius * radius - 1, 0));
    float outerHorizon = sqrt(EyeOuter.w * EyeOuter.w - 1);
    float dLow = groundBlocked ? radius - 1 : EyeOuter.w - radius;
    float dHigh = horizon + (groundBlocked ? 0 : outerHorizon);
    float bound = groundBlocked ? 1 : EyeOuter.w;
    float projection = radius * view;
    float root = sqrt(max(projection * projection + bound * bound - radius * radius, 0));
    float distance = groundBlocked ? (radius * radius - 1) / max(-projection + root, 1e-8)
        : projection > 0 ? (bound * bound - radius * radius) / max(projection + root, 1e-8) : root - projection;
    result.Height = sqrt(saturate((radius * radius - 1) / (EyeOuter.w * EyeOuter.w - 1))) * (HeightNodes - 1);
    result.View = (dHigh - dLow > 1e-7 ? saturate((dHigh - distance) / (dHigh - dLow)) : 1)
        * (ViewNodesPerSide - 1);
#else
    result.Height = sqrt(saturate((radius - 1) / (EyeOuter.w - 1))) * (HeightNodes - 1);
    float viewAngle = acos(view);
    float viewSide = groundBlocked ? (viewAngle - tangent) / (Pi - tangent) : (tangent - viewAngle) / tangent;
    result.View = sqrt(saturate(viewSide)) * (ViewNodesPerSide - 1);
#endif
    // The acos test only rejects within 0.0002 radians. A wide guard
    // leaves it intact near the limb and avoids acos elsewhere.
    result.TangentDistance = 1;
    [branch] if (abs(view - tangentCosine) <= 0.001)
        result.TangentDistance = abs(acos(view) - tangent);
    result.ViewOffset = groundBlocked ? ViewNodesPerSide : 0;
    float solarSide = solarAngle < tangent ? -sqrt(saturate((tangent - solarAngle) / tangent))
        : sqrt(saturate((solarAngle - tangent) / (Pi - tangent)));
    result.Solar = (0.5 + 0.5 * solarSide) * (SolarNodes - 1);
    result.Azimuth = acos(clamp(relativeCosine, -1, 1)) * ((AzimuthNodes - 1) / Pi);
    return result;
}

ScatteringCoordinate LocalScatteringCoordinates(AtlasSkyVertex camera, float3 ray, float mu, bool groundBlocked)
{
    float view = clamp(dot(camera.RadialRadius.xyz, ray), -1, 1);
    float solar = camera.CameraSolar.x;
    float relativeProduct = sqrt(max((1 - view * view) * camera.CameraSolar.y, 0));
    float relativeCosine = relativeProduct > 0.00001 ? (mu - view * solar) / relativeProduct : 1;
    float radius = camera.RadialRadius.w;
    float dLow = groundBlocked ? camera.CameraPath.x : camera.CameraPath.y;
    float dHigh = groundBlocked ? camera.CameraPath.z : camera.CameraPath.w;
    float bound = groundBlocked ? 1 : EyeOuter.w;
    float projection = radius * view;
    float root = sqrt(max(projection * projection + bound * bound - radius * radius, 0));
    float distance = groundBlocked ? (radius * radius - 1) / max(-projection + root, 1e-8)
        : projection > 0 ? (bound * bound - radius * radius) / max(projection + root, 1e-8) : root - projection;

    ScatteringCoordinate result;
    result.Height = camera.CameraSolar.z;
    result.View = (dHigh - dLow > 1e-7 ? saturate((dHigh - distance) / (dHigh - dLow)) : 1)
        * (ViewNodesPerSide - 1);
    // Cosine is 1-Lipschitz in angle. Leave a wide guard for the GPU acos
    // approximation, then use the original rejection predicate within it.
    result.TangentDistance = 1;
    [branch] if (abs(view - camera.TangentCosine) <= 0.001)
        result.TangentDistance = abs(acos(view) - camera.EyeTangent.w);
    result.ViewOffset = groundBlocked ? ViewNodesPerSide : 0;
    result.Solar = camera.CameraSolar.w;
    result.Azimuth = acos(clamp(relativeCosine, -1, 1)) * ((AzimuthNodes - 1) / Pi);
    return result;
}

uint ScatteringCellId(ScatteringCoordinate position, uint azimuth)
{
    uint height = min((uint)position.Height, HeightNodes - 2);
    uint view = position.ViewOffset + min((uint)position.View, ViewNodesPerSide - 2);
    uint solar = min((uint)position.Solar, SolarNodes - 2);
    return ((height * ViewNodes + view) * AzimuthNodes + azimuth) * SolarNodes + solar;
}

float3 ScatteringUv(ScatteringCoordinate position, uint azimuth)
{
    return (float3(position.Solar + (SolarNodes * azimuth), position.View + position.ViewOffset,
        position.Height) + 0.5) / float3(SolarNodes * AzimuthNodes, ViewNodes, HeightNodes);
}

struct ScatteringValue
{
    float3 Rayleigh;
    float3 Aerosol;
    float2 Haze;
};

#if defined(SKY_PACKED_SCATTERING_ATLAS)
ScatteringValue LerpScattering(ScatteringValue lower, ScatteringValue upper, float blend)
{
    ScatteringValue value;
    value.Rayleigh = lerp(lower.Rayleigh, upper.Rayleigh, blend);
    value.Aerosol = lerp(lower.Aerosol, upper.Aerosol, blend);
    value.Haze = lerp(lower.Haze, upper.Haze, blend);
    return value;
}

ScatteringValue SampleTerminalScattering(float2 texel)
{
    // Y stacks Rayleigh above aerosol. Texel centers keep each footprint
    // inside its own 28 rows, including the terminal edge of either half.
    float2 uv = (texel + 0.5) / float2(SolarNodes * AzimuthNodes, ViewNodes);
    float2 colorUv = float2(uv.x, uv.y * 0.5);
    ScatteringValue value;
    value.Rayleigh = TerminalScatteringColors.SampleLevel(ScatteringLinearClamp, colorUv, 0);
    value.Aerosol = TerminalScatteringColors.SampleLevel(ScatteringLinearClamp, colorUv + float2(0, 0.5), 0);
    value.Haze = TerminalScatteringHaze.SampleLevel(ScatteringLinearClamp, uv, 0);
    return value;
}

float2 TerminalScatteringTexel(ScatteringCoordinate position, uint azimuth)
{
    float2 first = float2(SolarNodes * azimuth, position.ViewOffset);
    return first + clamp(float2(position.Solar, position.View), 0, float2(SolarNodes - 1, ViewNodesPerSide - 1));
}

#if !defined(SKY_PACKED_TERMINAL_ONLY)
static const uint PackedScatteringIndexOffset = 39424;
static const uint PackedScatteringColorOffset = 212584;
static const uint PackedScatteringHazeOffset = 693632;

float3 DecodeScatteringSharedExponent(uint color)
{
    // RGB9E5 uses a 15-biased exponent and nine mantissa bits.
    float scale = asfloat(((color >> 27) + (127u - 24u)) << 23);
    return float3(color & 511u, (color >> 9) & 511u, (color >> 18) & 511u) * scale;
}

uint LoadScatteringHalfword(uint offset, uint index)
{
    uint word = PackedScattering.Load(offset + 4 * (index >> 1));
    return (word >> (16 * (index & 1u))) & 65535u;
}

ScatteringValue LoadPackedScattering(uint3 cell)
{
    uint index = (cell.z * ViewNodes + cell.y) * (SolarNodes * AzimuthNodes) + cell.x;
    uint2 block = PackedScattering.Load2((index >> 5) * 8);
    uint bit = 1u << (index & 31u);
    ScatteringValue value = (ScatteringValue)0;
    value.Haze = 1;
    [branch] if ((block.x & bit) != 0)
    {
        uint rank = block.y + countbits(block.x & (bit - 1u));
        uint palette = LoadScatteringHalfword(PackedScatteringIndexOffset, rank);
        uint2 colors = PackedScattering.Load2(PackedScatteringColorOffset + 8 * palette);
        uint haze = LoadScatteringHalfword(PackedScatteringHazeOffset, palette);
        value.Rayleigh = DecodeScatteringSharedExponent(colors.x);
        value.Aerosol = DecodeScatteringSharedExponent(colors.y);
        value.Haze = float2(haze & 255u, haze >> 8) / 255.0;
    }
    return value;
}

ScatteringValue SamplePackedScattering(ScatteringCoordinate position, uint azimuth, float azimuthBlend)
{
    ScatteringValue value = (ScatteringValue)0;
    uint slabCount = azimuthBlend > 0 ? 2u : 1u;
    [loop] for (uint slab = 0; slab < slabCount; ++slab)
    {
        uint slabAzimuth = azimuth + slab;
        float3 texel;
        [branch] if (position.Height >= HeightNodes - 1)
            texel = float3(TerminalScatteringTexel(position, slabAzimuth), HeightNodes - 1);
        else
        {
            // Use the dense sampler's normalized coordinates and reference
            // eight-bit subtexel conversion for nonterminal footprints.
            float3 first = float3(SolarNodes * slabAzimuth, position.ViewOffset, 0);
            float3 last = first + float3(SolarNodes - 1, ViewNodesPerSide - 1, HeightNodes - 1);
            precise float3 scaled = ScatteringUv(position, slabAzimuth) * float3(SolarNodes * AzimuthNodes, ViewNodes, HeightNodes);
            texel = clamp(round(scaled * 256.0) / 256.0 - 0.5, first, last);
        }

        uint3 cell = (uint3)floor(texel);
        float3 blend = texel - cell;
        // A clamped edge has zero weight for its upper neighbor. Excluding
        // zero-weight taps keeps the decode inside the slab and hemisphere.
        uint3 tapCount = uint3(blend.x > 0 ? 2u : 1u, blend.y > 0 ? 2u : 1u, blend.z > 0 ? 2u : 1u);
        ScatteringValue slabValue = (ScatteringValue)0;
        [loop] for (uint z = 0; z < tapCount.z; ++z)
        {
            ScatteringValue plane = (ScatteringValue)0;
            [branch] if (cell.z + z == HeightNodes - 1)
                plane = SampleTerminalScattering(texel.xy);
            else
            {
                [loop] for (uint y = 0; y < tapCount.y; ++y)
                {
                    ScatteringValue row = (ScatteringValue)0;
                    [loop] for (uint x = 0; x < tapCount.x; ++x)
                    {
                        ScatteringValue tap = LoadPackedScattering(cell + uint3(x, y, z));
                        if (x == 0)
                            row = tap;
                        else
                            row = LerpScattering(row, tap, blend.x);
                    }
                    if (y == 0)
                        plane = row;
                    else
                        plane = LerpScattering(plane, row, blend.y);
                }
            }
            if (z == 0)
                slabValue = plane;
            else
                slabValue = LerpScattering(slabValue, plane, blend.z);
        }
        if (slab == 0)
            value = slabValue;
        else
            value = LerpScattering(value, slabValue, azimuthBlend);
    }
    return value;
}
#endif
#endif

ScatteringValue SampleAtlasSlabs(ScatteringCoordinate position, uint azimuth, float blend)
{
#if defined(SKY_PACKED_TERMINAL_ONLY)
    return LerpScattering(SampleTerminalScattering(TerminalScatteringTexel(position, azimuth)),
        SampleTerminalScattering(TerminalScatteringTexel(position, azimuth + 1)), blend);
#elif defined(SKY_PACKED_SCATTERING_ATLAS)
    return SamplePackedScattering(position, azimuth, blend);
#else
    float3 lower = ScatteringUv(position, azimuth);
    float3 upper = ScatteringUv(position, azimuth + 1);
    ScatteringValue value;
    value.Rayleigh = lerp(ScatteringRayleigh.SampleLevel(ScatteringLinearClamp, lower, 0),
        ScatteringRayleigh.SampleLevel(ScatteringLinearClamp, upper, 0), blend);
    value.Aerosol = lerp(ScatteringAerosol.SampleLevel(ScatteringLinearClamp, lower, 0),
        ScatteringAerosol.SampleLevel(ScatteringLinearClamp, upper, 0), blend);
    value.Haze = lerp(ScatteringHaze.SampleLevel(ScatteringLinearClamp, lower, 0),
        ScatteringHaze.SampleLevel(ScatteringLinearClamp, upper, 0), blend);
    return value;
#endif
}

#if defined(SKY_PREFILTER) || defined(SKY_EXTERIOR_PREFILTER) || defined(SKY_ADAPTIVE_RATE_CLASSIFIER)
Texture2D<float4> PrefilteredScattering : ATLAS_REGISTER(t6);
static const uint SkyTileCount = 64;
static const uint SkyChartHeight = 176;
static const uint SkyScratchHeight = 2 * ViewNodes + SkyChartHeight;
static const uint2 SkyChartCellCount = uint2(SkyTileCount, SkyChartHeight) - 1;
// Limit the change from the full-rate chart sample. Leave the remainder
// of one UNORM step for chart approximation and numeric error.
static const float SkyCoarseColorBudget = 0.0022;

uint SkyChartClass(float alpha)
{
    return (uint)alpha & 7u;
}

#if defined(SKY_EXTERIOR_CHART_COMPUTE)
uint CertifySkyChartRate(float3 a, float3 b, float3 c, float3 d, float2 nodesPerPixel)
{
    // Match the R16G16B16A16_FLOAT texture, including rounding at either edge.
    a = f16tof32(f32tof16(a));
    b = f16tof32(f32tof16(b));
    c = f16tof32(f32tof16(c));
    d = f16tof32(f32tof16(d));
    float3 slopeX = max(abs(b - a), abs(d - c));
    float3 slopeY = max(abs(c - a), abs(d - b));
    float3 onePixel = slopeX * nodesPerPixel.x + slopeY * nodesPerPixel.y;
    float3 interpolationGuard = (slopeX + slopeY) * (1.0 / 128);
    return all(1.5 * onePixel + interpolationGuard < SkyCoarseColorBudget) ? 2u :
        all(0.5 * onePixel + interpolationGuard < SkyCoarseColorBudget) ? 1u : 0u;
}
#endif

#if defined(SKY_ADAPTIVE_RATE_CLASSIFIER)
RWTexture2D<uint> SkyAdaptiveRates : register(u0);
static const uint SkyRateTileWidth = 16;

[numthreads(8, 8, 1)]
void SkyClassifyAdaptiveRateCS(uint3 id : SV_DispatchThreadID)
{
    const uint2 size = Star.zw;
    uint2 start = id.xy * SkyRateTileWidth;
    if (any(start >= size))
        return;
    uint2 end = min(start + SkyRateTileWidth, size);
    float2 nodesPerPixel = float2(SkyChartCellCount) / size;
    float2 chartMinimum = float2(start.x, size.y - end.y) * nodesPerPixel;
    float2 chartMaximum = float2(end.x, size.y - start.y) * nodesPerPixel;
    // Padding retains the guard in the presence of screen interpolation and
    // fixed-point bilinear weights near a chart cell boundary.
    uint2 first = min((uint2)max(chartMinimum - 0.006, 0), SkyChartCellCount - 1);
    uint2 last = min((uint2)(chartMaximum + 0.006), SkyChartCellCount - 1);
    if (any(last - first > uint2(2, 5)))
    {
        SkyAdaptiveRates[id.xy] = 0;
        return;
    }

    [branch] if (Star.y != 0)
    {
        // A segment crossing several cells accumulates at most the largest
        // certified color change per unit travel among its traversed cells.
        // Take the minimum tier across the padded tile footprint.
        uint tier = 2;
        [loop] for (uint y = first.y; y <= last.y && tier != 0; ++y)
        {
            [loop] for (uint x = first.x; x <= last.x && tier != 0; ++x)
            {
                uint packed = (uint)PrefilteredScattering.Load(int3(x, y + 2 * ViewNodes, 0)).a;
                tier = min(tier, packed >> 3);
            }
        }
        SkyAdaptiveRates[id.xy] = tier == 2 ? 10u : tier == 1 ? 5u : 0u;
        return;
    }

    float3 slopeX = 0;
    float3 slopeY = 0;
    [loop] for (uint y = first.y; y <= last.y; ++y)
    {
        uint2 texel = uint2(first.x, y + 2 * ViewNodes);
        float4 a = PrefilteredScattering.Load(int3(texel, 0));
        float3 c = PrefilteredScattering.Load(int3(texel + uint2(0, 1), 0)).rgb;
        [loop] for (uint x = first.x; x <= last.x; ++x)
        {
            // Interior class 4 rules out stars, the solar disk, and ground.
            if (a.a != 1 && a.a != 4)
            {
                SkyAdaptiveRates[id.xy] = 0;
                return;
            }
            float4 b = PrefilteredScattering.Load(int3(texel + uint2(1, 0), 0));
            float3 d = PrefilteredScattering.Load(int3(texel + 1, 0)).rgb;
            slopeX = max(slopeX, max(abs(b.rgb - a.rgb), abs(d - c)));
            slopeY = max(slopeY, max(abs(c - a.rgb), abs(d - b.rgb)));
            // Adjacent cells share this edge, including the next class tag.
            a = b;
            c = d;
            ++texel.x;
        }
    }
    // Bilinear partial derivatives are linear in the other coordinate.
    // Their per-cell maxima bound any movement across connected cells.
    float3 onePixel = slopeX * nodesPerPixel.x + slopeY * nodesPerPixel.y;
    float3 interpolationGuard = (slopeX + slopeY) * (1.0 / 128);
    uint rate = all(1.5 * onePixel + interpolationGuard < SkyCoarseColorBudget) ? 10u :
        all(0.5 * onePixel + interpolationGuard < SkyCoarseColorBudget) ? 5u : 0u;
    SkyAdaptiveRates[id.xy] = rate;
}
#endif

static const float SkyTileColorTolerance = 0.0008;
#endif

#if defined(SKY_EXTERIOR_PREFILTER) || defined(SKY_EXTERIOR_CHART_COMPUTE)
static const float ExteriorLimbGuard = 0.004;
#endif

#if defined(SKY_PREFILTER)
RWTexture2D<float4> PrefilterOutput : register(u0);

// Ground's exact hit predicate without calculating an endpoint. On the
// forward hemisphere the ground cannot be hit. Above the at-eye band the
// product of the roots is positive, so both roots are forward when b < 0.
bool HasInteriorAirSegment(float3 eye, float3 ray, out bool groundBlocked)
{
    const float projection = dot(eye, ray);
    if (projection >= 0)
    {
        groundBlocked = false;
        return true;
    }
    if (dot(eye, eye) <= 1.0000003)
    {
        groundBlocked = true;
        return false;
    }
    groundBlocked = length(cross(eye, ray)) < 1;
    return true;
}

// The prefilter binder admits only interior eyes. Preserve Sphere's
// cross-product discriminant and stable root, but compute only its exit.
float InteriorShellExit(float3 eye, float3 ray)
{
    float projection = dot(eye, ray);
    float distance = length(cross(eye, ray));
    float discriminant = (EyeOuter.w - distance) * (EyeOuter.w + distance);
    if (discriminant <= 0)
        return 0;
    float root = sqrt(discriminant);
    [branch] if (projection < 0)
        return -projection + root;
    float residual = dot(eye, eye) - EyeOuter.w * EyeOuter.w;
    return residual / (-projection - root);
}

float3 SkyChartUnnormalizedRay(float2 screen)
{
    return ForwardTan.xyz + ForwardTan.w *
        (screen.x * RightAspect.w * RightAspect.xyz + screen.y * UpDisk.xyz);
}

float4 EvaluateSkyTileSample(float3 eye, float2 screen)
{
    float3 ray = normalize(SkyChartUnnormalizedRay(screen));
#if defined(SKY_EXTERIOR_CHART_COMPUTE)
    float impact = length(cross(eye, ray));
    if (dot(eye, ray) >= 0 || impact >= EyeOuter.w - ExteriorLimbGuard ||
        abs(impact - 1) < ExteriorLimbGuard)
        return 0;

    float ground = Ground(eye, ray);
    float2 shell;
    if (!Sphere(eye, ray, EyeOuter.w, shell) || min(shell.y, ground) <= shell.x)
        return 0;

    float3 light;
    float2 unusedDepth;
    IntegrateAtmosphere(eye, ray, dot(ray, SunEnergy.xyz), ground, light, unusedDepth);
    light *= SunEnergy.w;
    return float4(light / (1 + light), ground < 1e9 ? 1 : 2);
#else
    float view = dot(normalize(eye), ray);
    float radiusSquared = max(dot(eye, eye), 1);
    float tangent = -sqrt(max(1 - rcp(radiusSquared), 0));
    [branch] if (abs(view - tangent) < 0.008)
        return 0;
    float ground = Ground(eye, ray);
    if (ground <= 0)
        return 0;
    bool groundBlocked = ground < 1e9;
#if defined(SKY_AIR_ONLY_CHART)
    // Invalid knots make every touching cell use the unchanged per-ray fallback.
    if (groundBlocked) return 0;
#endif
    float segmentEnd = ground;
    [branch] if (!groundBlocked)
        segmentEnd = InteriorShellExit(eye, ray);
    if (segmentEnd <= 0)
        return 0;

    float3 light;
    float2 unusedDepth;
    IntegrateInteriorAtmosphere(eye, ray, dot(ray, SunEnergy.xyz), segmentEnd, false, light, unusedDepth);
    light *= SunEnergy.w;
    return float4(light * rcp(1 + light), groundBlocked ? 1 : 2);
#endif
}

#if defined(SKY_INTERIOR_CHART_COMPUTE) || defined(SKY_PARALLEL_CHART_COMPUTE)
static const uint SkyChartGroupWidth = 8;
#else
static const uint SkyChartGroupWidth = 16;
#endif
#if defined(SKY_PARALLEL_CHART_COMPUTE)
static const uint SkyChartGroupHeight = 4;
#else
static const uint SkyChartGroupHeight = 8;
#endif
static const uint SkyChartNodeStride = SkyChartGroupWidth + 1;
groupshared float4 SkyChartNodes[SkyChartNodeStride * (SkyChartGroupHeight + 1)];

float4 EvaluateSkyChartNode(float3 eye, uint2 node)
{
    return EvaluateSkyTileSample(eye, (float2(node) * (2.0 / float2(SkyChartCellCount))) - 1);
}

// Match the dominant cube face and sign used by StarIntensity. Reject rays
// near a face seam where normalization roundoff can alter the face.
bool SkyStarChartCorner(float3 ray, uint axis, float faceSign, out float2 starChart)
{
    float3 chart = axis == 0 ? ray.yzx : axis == 1 ? ray.zxy : ray;
    float denominator = faceSign * chart.z;
    starChart = 0;
    if (denominator <= 0 || max(abs(chart.x), abs(chart.y)) >= denominator * 0.9999)
        return false;
    starChart = (chart.xy / denominator * 0.5 + 0.5) * 128;
    return true;
}

bool SkyChartCellHasNoStars(float3 lowerLeft, float3 lowerRight, float3 upperLeft, float3 upperRight)
{
    float3 axisMagnitude = abs(lowerLeft);
    uint axis = axisMagnitude.x >= max(axisMagnitude.y, axisMagnitude.z) ? 0 :
        axisMagnitude.y >= axisMagnitude.z ? 1 : 2;
    float faceSign = lowerLeft[axis] < 0 ? -1 : 1;
    float2 first, second, third, fourth;
    if (!SkyStarChartCorner(lowerLeft, axis, faceSign, first) ||
        !SkyStarChartCorner(lowerRight, axis, faceSign, second) ||
        !SkyStarChartCorner(upperLeft, axis, faceSign, third) ||
        !SkyStarChartCorner(upperRight, axis, faceSign, fourth))
        return false;

    // Positive-denominator ratios of affine coordinates attain their extrema
    // at the corners. Pad the rectangle for raster and normalization rounding.
    float2 minimum = min(min(first, second), min(third, fourth)) - 0.002;
    float2 maximum = max(max(first, second), max(third, fourth)) + 0.002;
    uint2 firstCell = (uint2)clamp(floor(minimum), 0, 127);
    uint2 lastCell = (uint2)clamp(floor(maximum), 0, 127);
    if (any(lastCell - firstCell >= 4))
        return false;

    uint face = 2 * axis + (faceSign < 0 ? 1 : 0);
    uint faceSeed = 16384 * face + Star.x;
    [loop] for (uint y = firstCell.y; y <= lastCell.y; ++y)
    {
        [loop] for (uint x = firstCell.x; x <= lastCell.x; ++x)
        {
            uint hash = Hash(x + 128 * y + faceSeed);
            [branch] if ((hash >> 24) < 9)
            {
                float2 center = float2(x, y) + (0.25 + 0.5 * float2(hash & 255, (hash >> 8) & 255) / 255);
                // StarIntensity clamps AA at 0.1. The 0.145 support never
                // crosses the source hash cell because its center is in [.25,.75].
                if (all(center + 0.146 >= minimum) && all(center - 0.146 <= maximum))
                    return false;
            }
        }
    }
    return true;
}

// A positive gap from a supporting plane of a cone excludes all cell rays.
// The unnormalized rays vary affinely over the screen cell.
bool SkyChartCellOutsideCone(float3 lowerLeft, float3 lowerRight, float3 upperLeft, float3 upperRight,
    float3 axis, float sine, float cosine)
{
    const float guard = 0.0002;
    float4 projections = float4(dot(axis, lowerLeft), dot(axis, lowerRight),
        dot(axis, upperLeft), dot(axis, upperRight));
    if (all(projections < -guard))
        return true;

    float3 center = lowerLeft + upperRight;
    float3 side = center - axis * dot(center, axis);
    float sideSquared = dot(side, side);
    if (sideSquared < 0.000001)
        return false;

    float3 outward = side * (cosine * rsqrt(sideSquared)) - axis * sine;
    return all(float4(dot(outward, lowerLeft), dot(outward, lowerRight),
        dot(outward, upperLeft), dot(outward, upperRight)) > guard);
}

float CertifySkyChartAirCell(float3 eye, uint2 id)
{
    // Bound amplification of raster/interpolation error in the fixed guards.
    if (ForwardTan.w * max(1, RightAspect.w) > 4)
        return 2;

    const float2 scale = 2.0 / float2(SkyChartCellCount);
    float3 lowerLeft = SkyChartUnnormalizedRay(float2(id) * scale - 1);
    float3 lowerRight = SkyChartUnnormalizedRay(float2(id + uint2(1, 0)) * scale - 1);
    float3 upperLeft = SkyChartUnnormalizedRay(float2(id + uint2(0, 1)) * scale - 1);
    float3 upperRight = SkyChartUnnormalizedRay(float2(id + 1) * scale - 1);
    if (!SkyChartCellHasNoStars(lowerLeft, lowerRight, upperLeft, upperRight))
        return 2;

    // Star.z is the viewport height. Each adjacent unnormalized ray changes
    // by 2*tan(FOV/2)/height; its normalization cannot enlarge that difference
    // when ray lengths are at least one. The slope and margins cover float error.
    float maximumDiskFilter = max(0.00001, 4.04 * ForwardTan.w / max(Star.z, 1u));
    float diskSine = UpDisk.w + maximumDiskFilter + 0.00002;
    float eyeSquared = max(dot(eye, eye), 1);
#if defined(SKY_EXTERIOR_CHART_COMPUTE)
    // Exclude the entire guarded ground cone, including rays whose
    // original fullscreen interpolation is needed at the silhouette.
    float groundSine = min((1 + ExteriorLimbGuard) * rsqrt(eyeSquared), 1);
    float groundCosine = sqrt(max(1 - groundSine * groundSine, 0));
#else
    float groundSine = rsqrt(eyeSquared);
    float groundCosine = sqrt(max(1 - rcp(eyeSquared), 0));
#endif
    if (Star.z == 0 || diskSine >= 1 ||
        !SkyChartCellOutsideCone(lowerLeft, lowerRight, upperLeft, upperRight,
            -normalize(eye), groundSine, groundCosine) ||
        !SkyChartCellOutsideCone(lowerLeft, lowerRight, upperLeft, upperRight,
            normalize(SunEnergy.xyz), diskSine, sqrt(max(1 - diskSine * diskSine, 0))))
        return 3;

    return 4;
}

void RecordSkyChart(float3 eye, uint2 id, uint2 local)
{
    uint corner = local.y * SkyChartNodeStride + local.x;
    float4 lowerLeft = EvaluateSkyChartNode(eye, id);
    SkyChartNodes[corner] = lowerLeft;
    // Put the right edge, top edge and shared corner in one contiguous set
    // of lanes. Each lane evaluates at most one halo node before the barrier.
    uint halo = local.y * SkyChartGroupWidth + local.x;
    [branch] if (halo < SkyChartGroupHeight + SkyChartGroupWidth + 1)
    {
        uint2 edge = halo < SkyChartGroupHeight ? uint2(SkyChartGroupWidth, halo)
            : uint2(halo - SkyChartGroupHeight, SkyChartGroupHeight);
        uint2 node = id - local + edge;
        if (all(node <= SkyChartCellCount))
            SkyChartNodes[edge.y * SkyChartNodeStride + edge.x] = EvaluateSkyChartNode(eye, node);
    }
    GroupMemoryBarrierWithGroupSync();

    float cellClass = 0;
    if (all(id < SkyChartCellCount) && lowerLeft.a != 0)
    {
        float4 lowerRight = SkyChartNodes[corner + 1];
        float4 upperLeft = SkyChartNodes[corner + SkyChartNodeStride];
        float4 upperRight = SkyChartNodes[corner + SkyChartNodeStride + 1];
        if (lowerRight.a == lowerLeft.a && upperLeft.a == lowerLeft.a && upperRight.a == lowerLeft.a)
        {
            float2 center = ((id + 0.5) * (2.0 / float2(SkyChartCellCount))) - 1;
            float4 sample = EvaluateSkyTileSample(eye, center);
            float3 linearCenter = (lowerLeft.rgb + lowerRight.rgb + upperLeft.rgb + upperRight.rgb) * 0.25;
            if (sample.a == lowerLeft.a && all(abs(sample.rgb - linearCenter) <= SkyTileColorTolerance * 0.5))
#if defined(SKY_EXTERIOR_CHART_COMPUTE)
            {
                cellClass = lowerLeft.a;
                if (Star.w != 0)
                {
                    if (cellClass == 2 && CertifySkyChartAirCell(eye, id) == 4)
                        cellClass = 4;
                    if (cellClass == 1 || cellClass == 4)
                    {
                        float2 nodesPerPixel = float2(SkyChartCellCount) / Star.wz;
                        uint tier = CertifySkyChartRate(lowerLeft.rgb, lowerRight.rgb,
                            upperLeft.rgb, upperRight.rgb, nodesPerPixel);
                        // Small integral values round-trip exactly through FP16.
                        cellClass += 8 * tier;
                    }
                }
            }
#else
                cellClass = lowerLeft.a == 2 ? CertifySkyChartAirCell(eye, id) : lowerLeft.a;
#endif
        }
    }
    PrefilterOutput[id + uint2(0, 2 * ViewNodes)] = float4(lowerLeft.rgb, cellClass);
}

#if defined(SKY_PARALLEL_CHART_COMPUTE)
#if !defined(SKY_EXTERIOR_CHART_COMPUTE)
#error Parallel chart sampling is available only for exterior views.
#endif
#if defined(SKY_FALLBACK_ATLAS)
#error The parallel chart cannot use the independent serial fallback-atlas barriers.
#endif
// Eight explicitly indexed threads evaluate one ray's original eight samples.
// The prefix and radiance sums retain the serial sample order. Inactive nodes
// participate in every barrier, including the halo and center evaluations.
static const uint SkyParallelNodeCount = SkyChartGroupWidth * SkyChartGroupHeight;
groupshared float2 SkyParallelDensity[SkyParallelNodeCount * 8];
groupshared float3 SkyParallelContribution[SkyParallelNodeCount * 8];
groupshared float3 SkyParallelRadiance[SkyParallelNodeCount];

float3 IntegrateParallelSky(float3 eye, float3 ray, float mu, float start, float distance,
    bool active, uint node, uint sampleLane)
{
    const uint slot = sampleLane * SkyParallelNodeCount + node;
    float2 density = 0;
    float2 solarDepth = 0;
    float visibility = 0;
    bool contributes = false;
    float stepSize = distance / 8;
    float rayleighPhase = 0.0596831 * (1 + mu * mu);
    float aerosolPhase = 0.0286479 * pow(max(1.64 - 1.6 * mu, 0.04), -1.5);
    if (active && stepSize > 0)
    {
        float3 samplePosition = eye + ray * (start + (sampleLane + 0.5) * stepSize);
        float radius = length(samplePosition);
        float height = max(radius - 1, 0);
        density = exp(-min(height * float2(RayleighInverseHeight.w, AerosolInverseHeight.w), 80)) * stepSize;
        float projection = dot(samplePosition, SunEnergy.xyz);
        float tangent = sqrt(max((radius - 1) * (radius + 1), 0));
        visibility = SolarSampleVisibility(radius, projection + tangent);
        if (visibility > 0)
        {
            if (!CanSampleSolarDepth(radius, tangent, projection))
            {
                float2 solar;
                contributes = Sphere(samplePosition, SunEnergy.xyz, EyeOuter.w, solar);
                if (contributes)
                    solarDepth = SolarDepth(samplePosition, solar.y);
            }
            else
            {
                solarDepth = SampleSolarDepth(radius, tangent, projection);
                contributes = true;
            }
        }
    }
    SkyParallelDensity[slot] = density;
    GroupMemoryBarrierWithGroupSync();
    precise float2 viewDepth = 0;
    [loop] for (uint prior = 0; prior < sampleLane; ++prior)
        viewDepth += SkyParallelDensity[prior * SkyParallelNodeCount + node];
    float3 contribution = 0;
    if (contributes)
        contribution = Transmission(viewDepth + density * 0.5 + solarDepth) *
            (density.x * RayleighInverseHeight.rgb * rayleighPhase + density.y * AerosolInverseHeight.rgb * aerosolPhase) * visibility;
    SkyParallelContribution[slot] = contribution;
    GroupMemoryBarrierWithGroupSync();
    if (sampleLane == 0)
    {
        precise float3 light = 0;
        [loop] for (uint sampleIndex = 0; sampleIndex < 8; ++sampleIndex)
            light += SkyParallelContribution[sampleIndex * SkyParallelNodeCount + node];
        SkyParallelRadiance[node] = light;
    }
    GroupMemoryBarrierWithGroupSync();
    return SkyParallelRadiance[node];
}

float4 EvaluateParallelSkyTileSample(float3 eye, float2 screen, bool active, uint node, uint sampleLane)
{
    float3 ray = normalize(SkyChartUnnormalizedRay(screen));
    float start = 0;
    float distance = 0;
    float sampleClass = 0;
    bool integrates = false;
    if (active)
    {
        float impact = length(cross(eye, ray));
        if (dot(eye, ray) < 0 && impact < EyeOuter.w - ExteriorLimbGuard &&
            abs(impact - 1) >= ExteriorLimbGuard)
        {
            float ground = Ground(eye, ray);
            float2 shell;
            if (Sphere(eye, ray, EyeOuter.w, shell) && min(shell.y, ground) > shell.x)
            {
                start = max(shell.x, 0);
                distance = max(0, min(shell.y, ground) - start);
                sampleClass = ground < 1e9 ? 1 : 2;
                integrates = true;
            }
        }
    }
    float3 light = IntegrateParallelSky(eye, ray, dot(ray, SunEnergy.xyz), start, distance,
        integrates, node, sampleLane);
    light *= SunEnergy.w;
    return float4(light / (1 + light), sampleClass);
}

bool CertifyParallelSkySpaceCell(float3 eye, uint2 id)
{
    float radius = length(eye);
    float expandedOuter = EyeOuter.w + ExteriorLimbGuard;
    if (radius <= expandedOuter)
        return false;
    float2 scale = 2.0 / float2(SkyChartCellCount);
    float3 lowerLeft = SkyChartUnnormalizedRay(float2(id) * scale - 1);
    float3 lowerRight = SkyChartUnnormalizedRay(float2(id + uint2(1, 0)) * scale - 1);
    float3 upperLeft = SkyChartUnnormalizedRay(float2(id + uint2(0, 1)) * scale - 1);
    float3 upperRight = SkyChartUnnormalizedRay(float2(id + 1) * scale - 1);
    float sine = expandedOuter / radius;
    // The affine screen footprint lies outside a supporting plane of the
    // expanded shell cone. Every ray therefore has exactly zero atmosphere.
    return SkyChartCellOutsideCone(lowerLeft, lowerRight, upperLeft, upperRight,
        -normalize(eye), sine, sqrt(max(1 - sine * sine, 0))) &&
        CertifySkyChartAirCell(eye, id) == 4;
}

bool ParallelSkyGroupHasNoAtmosphere(float3 eye, uint2 origin)
{
    // Planet-facing views seldom amortize the extra group certificate.
    [branch] if (dot(eye, ForwardTan.xyz) <= 0)
        return false;
    // Keep the existing absolute cone margin within its bounded projection domain.
    if (ForwardTan.w * max(1, RightAspect.w) > 4)
        return false;
    float radius = length(eye);
    float expandedOuter = EyeOuter.w + ExteriorLimbGuard;
    if (!isfinite(radius) || radius <= expandedOuter)
        return false;
    float2 scale = 2.0 / float2(SkyChartCellCount);
    uint2 extent = uint2(SkyChartGroupWidth, SkyChartGroupHeight);
    float3 lowerLeft = SkyChartUnnormalizedRay(float2(origin) * scale - 1);
    float3 lowerRight = SkyChartUnnormalizedRay(float2(origin + uint2(extent.x, 0)) * scale - 1);
    float3 upperLeft = SkyChartUnnormalizedRay(float2(origin + uint2(0, extent.y)) * scale - 1);
    float3 upperRight = SkyChartUnnormalizedRay(float2(origin + extent) * scale - 1);
    float sine = expandedOuter / radius;
    // Include all knots, halo nodes and centers in one affine footprint.
    // A separating plane outside the expanded shell certifies zero scattering.
    return SkyChartCellOutsideCone(lowerLeft, lowerRight, upperLeft, upperRight,
        -normalize(eye), sine, sqrt(max(1 - sine * sine, 0)));
}

void RecordParallelSkyChart(float3 eye, uint2 id, uint3 local, uint2 groupOrigin)
{
    // GroupID and camera constants make this predicate identical for every lane.
    // All lanes leave together before any shared-memory access or barrier.
    [branch] if (ParallelSkyGroupHasNoAtmosphere(eye, groupOrigin))
    {
        if (local.z == 0)
        {
            float cellClass = 0;
            if (Star.w != 0 && all(id < SkyChartCellCount) && CertifyParallelSkySpaceCell(eye, id))
                cellClass = 4 + 8 * 2;
            PrefilterOutput[id + uint2(0, 2 * ViewNodes)] = float4(0, 0, 0, cellClass);
        }
        return;
    }
    uint node = local.y * SkyChartGroupWidth + local.x;
    uint corner = local.y * SkyChartNodeStride + local.x;
    float4 lowerLeft = EvaluateParallelSkyTileSample(eye,
        float2(id) * (2.0 / float2(SkyChartCellCount)) - 1, true, node, local.z);
    if (local.z == 0)
        SkyChartNodes[corner] = lowerLeft;
    uint halo = node;
    uint2 edge = halo < SkyChartGroupHeight ? uint2(SkyChartGroupWidth, halo)
        : uint2(halo - SkyChartGroupHeight, SkyChartGroupHeight);
    uint2 haloNode = id - local.xy + edge;
    bool validHalo = halo < SkyChartGroupHeight + SkyChartGroupWidth + 1 && all(haloNode <= SkyChartCellCount);
    float4 haloSample = EvaluateParallelSkyTileSample(eye,
        float2(haloNode) * (2.0 / float2(SkyChartCellCount)) - 1, validHalo, node, local.z);
    if (local.z == 0 && validHalo)
        SkyChartNodes[edge.y * SkyChartNodeStride + edge.x] = haloSample;
    GroupMemoryBarrierWithGroupSync();
    float4 lowerRight = 0, upperLeft = 0, upperRight = 0;
    bool eligible = all(id < SkyChartCellCount) && lowerLeft.a != 0;
    if (eligible)
    {
        lowerRight = SkyChartNodes[corner + 1];
        upperLeft = SkyChartNodes[corner + SkyChartNodeStride];
        upperRight = SkyChartNodes[corner + SkyChartNodeStride + 1];
        eligible = lowerRight.a == lowerLeft.a && upperLeft.a == lowerLeft.a && upperRight.a == lowerLeft.a;
    }
    float4 sample = EvaluateParallelSkyTileSample(eye,
        ((id + 0.5) * (2.0 / float2(SkyChartCellCount))) - 1, eligible, node, local.z);
    if (local.z == 0)
    {
        float cellClass = 0;
        float3 linearCenter = (lowerLeft.rgb + lowerRight.rgb + upperLeft.rgb + upperRight.rgb) * 0.25;
        if (eligible && sample.a == lowerLeft.a && all(abs(sample.rgb - linearCenter) <= SkyTileColorTolerance * 0.5))
        {
            cellClass = lowerLeft.a;
            if (Star.w != 0)
            {
                if (cellClass == 2 && CertifySkyChartAirCell(eye, id) == 4)
                    cellClass = 4;
                if (cellClass == 1 || cellClass == 4)
                {
                    float2 nodesPerPixel = float2(SkyChartCellCount) / Star.wz;
                    uint tier = CertifySkyChartRate(lowerLeft.rgb, lowerRight.rgb,
                        upperLeft.rgb, upperRight.rgb, nodesPerPixel);
                    cellClass += 8 * tier;
                }
            }
        }
        else if (Star.w != 0 && all(id < SkyChartCellCount) && lowerLeft.a == 0 &&
            CertifyParallelSkySpaceCell(eye, id))
        {
            // Existing star/sun/ground certificates also exclude every emissive
            // contribution. Zero slope admits the existing coarsest VRS tier.
            cellClass = 4 + 8 * 2;
        }
        PrefilterOutput[id + uint2(0, 2 * ViewNodes)] = float4(lowerLeft.rgb, cellClass);
    }
}
#endif

ScatteringValue SamplePrefiltered(ScatteringCoordinate position, uint mode)
{
    // Each half has the same chart, with azimuth running across adjacent
    // columns. A bilinear sample filters azimuth and view together.
    float y = (position.View + position.ViewOffset + (mode != 0 ? ViewNodes : 0) + 0.5) / SkyScratchHeight;
    float2 uv = float2((position.Azimuth + 0.5) / SkyTileCount, y);
    float4 rayleigh = PrefilteredScattering.SampleLevel(ScatteringLinearClamp, uv, 0);
    float4 aerosol = PrefilteredScattering.SampleLevel(ScatteringLinearClamp, uv + float2((float)AzimuthNodes / SkyTileCount, 0), 0);
    ScatteringValue value;
    value.Rayleigh = rayleigh.rgb;
    value.Aerosol = aerosol.rgb;
    value.Haze = float2(rayleigh.a, aerosol.a);
    return value;
}
#endif

float2 SampleAtlasDepth(ScatteringCoordinate position)
{
    float2 uv = (float2(position.View + position.ViewOffset, position.Height) + 0.5) / float2(ViewNodes, HeightNodes);
    return ScatteringViewDepth.SampleLevel(ScatteringLinearClamp, uv, 0);
}

#if defined(SKY_SCATTERING_ADAPTIVE)
void ScatteringCubic(float position, float last, out float3 coordinates, out float3 weights)
{
    float low = min(floor(position), last - 1);
    float t = position - low;
    float t2 = t * t;
    float t3 = t2 * t;
    float w1 = 1 - 2.5 * t2 + 1.5 * t3;
    float w2 = 0.5 * t + 2 * t2 - 1.5 * t3;
    weights = float3(-0.5 * t + t2 - 0.5 * t3, w1 + w2, -0.5 * t2 + 0.5 * t3);
    coordinates = float3(max(0, low - 1), low + w2 / weights.y, min(last, low + 2));
}

#if defined(SKY_PREFILTER)
#if !defined(SKY_EXTERIOR_CHART_COMPUTE)
ScatteringValue SampleOriginalNode(ScatteringCoordinate position, uint azimuth)
{
#if defined(SKY_PACKED_SCATTERING_ATLAS)
    // Prefilter dispatch supplies a global view row, unlike per-ray samples.
    position.ViewOffset = position.View >= ViewNodesPerSide ? ViewNodesPerSide : 0;
    position.View -= position.ViewOffset;
    return SamplePackedScattering(position, azimuth, 0);
#else
    float3 uv = ScatteringUv(position, azimuth);
    ScatteringValue value;
    value.Rayleigh = ScatteringRayleigh.SampleLevel(ScatteringLinearClamp, uv, 0);
    value.Aerosol = ScatteringAerosol.SampleLevel(ScatteringLinearClamp, uv, 0);
    value.Haze = ScatteringHaze.SampleLevel(ScatteringLinearClamp, uv, 0);
    return value;
#endif
}
#endif

#if defined(SKY_FALLBACK_ATLAS)
static const uint SkyFallbackAtlasWidth = SkyTileCount - 2 * AzimuthNodes;
static const uint SkyFallbackAtlasRows = 8;
static const float SkyFallbackMinCosineOffset = 0.00016;
static const float SkyFallbackMaxCosineOffset = 0.012;
static const float SkyFallbackColorTolerance = 0.0004;

#if defined(SKY_INTERIOR_CHART_COMPUTE)
// Each group spans all view knots on one side of the tangent. The right
// halo lets adjacent azimuth groups certify their shared cell boundary.
static const uint SkyFallbackNodeStride = SkyChartGroupWidth + 1;
groupshared float4 SkyFallbackNodes[SkyFallbackNodeStride * SkyFallbackAtlasRows];

float4 EvaluateSkyFallbackNode(AtlasSkyVertex camera, float2 node, bool groundSide)
{
    float3 eye = camera.EyeTangent.xyz;
    if (dot(eye, eye) <= 1.0000003 || camera.CameraSolar.y <= 0.0001)
        return 0;

    float viewFraction = node.y / (SkyFallbackAtlasRows - 1);
    float cosineOffset = lerp(SkyFallbackMinCosineOffset, SkyFallbackMaxCosineOffset, viewFraction * viewFraction);
    float view = camera.TangentCosine + (groundSide ? -cosineOffset : cosineOffset);
    float3 radial = camera.RadialRadius.xyz;
    float3 towardSun = normalize(SunEnergy.xyz - camera.CameraSolar.x * radial);
    float3 acrossSun = cross(radial, towardSun);
    float sine, cosine;
    sincos(node.x * (Pi / (SkyFallbackAtlasWidth - 1)), sine, cosine);
    float3 ray = normalize(view * radial + sqrt(1 - view * view) * (cosine * towardSun + sine * acrossSun));

    float ground = Ground(eye, ray);
    if (ground <= 0 || (ground < 1e9) != groundSide)
        return 0;
    float distance = groundSide ? ground : InteriorShellExit(eye, ray);
    if (distance <= 0)
        return 0;

    float3 light;
    float2 unusedDepth;
    IntegrateInteriorAtmosphere(eye, ray, dot(ray, SunEnergy.xyz), distance, false, light, unusedDepth);
    light *= SunEnergy.w;
    return float4(light * rcp(1 + light), 1);
}

bool SkyFallbackMatches(AtlasSkyVertex camera, float2 node, bool groundSide, float3 interpolated)
{
    float4 reference = EvaluateSkyFallbackNode(camera, node, groundSide);
    return reference.a != 0 && all(abs(reference.rgb - interpolated) <= SkyFallbackColorTolerance);
}

void RecordSkyFallbackAtlas(AtlasSkyVertex camera, uint2 id, uint2 local)
{
    bool groundSide = id.y < SkyFallbackAtlasRows;
    uint2 node = uint2(id.x - 2 * AzimuthNodes, id.y % SkyFallbackAtlasRows);
    uint knot = local.y * SkyFallbackNodeStride + local.x;
    float4 lowerLeft = EvaluateSkyFallbackNode(camera, node, groundSide);
    SkyFallbackNodes[knot] = lowerLeft;
    if (local.x == 0 && node.x + SkyChartGroupWidth < SkyFallbackAtlasWidth)
        SkyFallbackNodes[knot + SkyChartGroupWidth] =
            EvaluateSkyFallbackNode(camera, node + uint2(SkyChartGroupWidth, 0), groundSide);
    GroupMemoryBarrierWithGroupSync();

    float certificate = 0;
    if (node.x + 1 < SkyFallbackAtlasWidth && node.y + 1 < SkyFallbackAtlasRows && lowerLeft.a != 0)
    {
        float4 lowerRight = SkyFallbackNodes[knot + 1];
        float4 upperLeft = SkyFallbackNodes[knot + SkyFallbackNodeStride];
        float4 upperRight = SkyFallbackNodes[knot + SkyFallbackNodeStride + 1];
        if (min(lowerRight.a, min(upperLeft.a, upperRight.a)) != 0 &&
            SkyFallbackMatches(camera, node + 0.5, groundSide,
                (lowerLeft.rgb + lowerRight.rgb + upperLeft.rgb + upperRight.rgb) * 0.25))
        {
            // Sample both axes independently where a center-only check could
            // miss interpolation error. Every accepted cell keeps its side.
            if (SkyFallbackMatches(camera, node + float2(0.5, 0), groundSide, (lowerLeft.rgb + lowerRight.rgb) * 0.5) &&
                SkyFallbackMatches(camera, node + float2(0, 0.5), groundSide, (lowerLeft.rgb + upperLeft.rgb) * 0.5))
                certificate = 1;
        }
    }
    PrefilterOutput[id] = float4(lowerLeft.rgb, certificate);
}
#endif

#if defined(FUSED_SKY_CHART_QUADS)
bool TrySampleSkyFallbackAtlas(AtlasSkyVertex camera, ScatteringCoordinate position,
    float3 ray, bool groundBlocked, out float3 color)
{
    color = 0;
    if (camera.CameraSolar.y <= 0.0001)
        return false;

    float signedOffset = dot(camera.RadialRadius.xyz, ray) - camera.TangentCosine;
    float offset = groundBlocked ? -signedOffset : signedOffset;
    if (!(offset >= SkyFallbackMinCosineOffset && offset <= SkyFallbackMaxCosineOffset))
        return false;

    float2 maximum = float2(SkyFallbackAtlasWidth - 1, SkyFallbackAtlasRows - 1);
    float2 node = min(float2(position.Azimuth * ((SkyFallbackAtlasWidth - 1.0) / (AzimuthNodes - 1.0)),
        sqrt(saturate((offset - SkyFallbackMinCosineOffset) /
            (SkyFallbackMaxCosineOffset - SkyFallbackMinCosineOffset))) * maximum.y), maximum);
    uint2 origin = uint2(2 * AzimuthNodes, groundBlocked ? 0 : SkyFallbackAtlasRows);
    uint2 cell = min((uint2)node, (uint2)maximum - 1);
    if (PrefilteredScattering.Load(int3(origin + cell, 0)).a != 1)
        return false;

    float2 uv = (float2(origin) + node + 0.5) / float2(SkyTileCount, SkyScratchHeight);
    color = PrefilteredScattering.SampleLevel(ScatteringLinearClamp, uv, 0).rgb;
    return true;
}
#endif
#endif
#if defined(SKY_PARALLEL_CHART_COMPUTE)
[numthreads(SkyChartGroupWidth, SkyChartGroupHeight, 8)]
#else
[numthreads(SkyChartGroupWidth, SkyChartGroupHeight, 1)]
#endif
void SkyAtlasPrefilterCS(uint3 id : SV_DispatchThreadID, uint3 local : SV_GroupThreadID, uint3 group : SV_GroupID)
{
    AtlasSkyVertex camera = SkyScatteringAtlasVS(0);
#if defined(SKY_PARALLEL_CHART_COMPUTE)
    RecordParallelSkyChart(camera.EyeTangent.xyz, id.xy, local,
        group.xy * uint2(SkyChartGroupWidth, SkyChartGroupHeight));
    if (local.z != 0)
        return;
#else
    RecordSkyChart(camera.EyeTangent.xyz, id.xy, local.xy);
#endif
#if defined(SKY_EXTERIOR_CHART_COMPUTE)
    // A cold exterior chart can sample the preceding row with zero weight.
    if (id.y == 0)
        PrefilterOutput[uint2(id.x, 2 * ViewNodes - 1)] = 0;
#else
    // Camera rotation still refreshes the screen chart above. The accepted
    // interior eye/optical decode rows remain valid until those inputs change.
    if ((Star.y & 0x80000000u) != 0)
        return;
    // Bilinear footprints at the end of the packed atlas or at the first
    // chart row can include a neighboring texel with zero nominal weight.
    if (id.x >= 2 * AzimuthNodes && id.y < 2 * ViewNodes)
    {
#if defined(SKY_FALLBACK_ATLAS) && defined(SKY_INTERIOR_CHART_COMPUTE)
        // This range comprises whole groups. Both the cache enable and
        // the slab eligibility are uniform across the group barrier.
        if (Star.w != 0 && id.y < 2 * SkyFallbackAtlasRows)
            RecordSkyFallbackAtlas(camera, id.xy, local.xy);
        else
#endif
            PrefilterOutput[id.xy] = 0;
    }
    if (id.x >= AzimuthNodes || id.y >= ViewNodes)
        return;
    ScatteringCoordinate position = (ScatteringCoordinate)0;
    position.Height = camera.CameraSolar.z;
    position.View = id.y;
    position.Solar = camera.CameraSolar.w;

    float3 solarNodes, solarWeights;
    ScatteringCubic(position.Solar, SolarNodes - 1, solarNodes, solarWeights);
    ScatteringValue cubic = (ScatteringValue)0;
#if defined(SKY_PACKED_SCATTERING_ATLAS)
    // Share the decode between the linear and cubic chart rows. A trailing
    // zero cubic weight does not need a sample.
    uint sampleCount = solarWeights.z != 0 ? 4u : 3u;
    [loop] for (uint sampleIndex = 0; sampleIndex < sampleCount; ++sampleIndex)
    {
        if (sampleIndex != 0)
            position.Solar = solarNodes[sampleIndex - 1];
        ScatteringValue sample = SampleOriginalNode(position, id.x);
        if (sampleIndex == 0)
        {
            PrefilterOutput[id.xy] = float4(sample.Rayleigh, sample.Haze.x);
            PrefilterOutput[id.xy + uint2(AzimuthNodes, 0)] = float4(sample.Aerosol, sample.Haze.y);
        }
        else
        {
            float weight = solarWeights[sampleIndex - 1];
            cubic.Rayleigh += weight * sample.Rayleigh;
            cubic.Aerosol += weight * sample.Aerosol;
            cubic.Haze += weight * sample.Haze;
        }
    }
#else
    ScatteringValue linearValue = SampleOriginalNode(position, id.x);
    PrefilterOutput[id.xy] = float4(linearValue.Rayleigh, linearValue.Haze.x);
    PrefilterOutput[id.xy + uint2(AzimuthNodes, 0)] = float4(linearValue.Aerosol, linearValue.Haze.y);
    [unroll] for (int s = 0; s < 3; ++s)
    {
        position.Solar = solarNodes[s];
        ScatteringValue sample = SampleOriginalNode(position, id.x);
        cubic.Rayleigh += solarWeights[s] * sample.Rayleigh;
        cubic.Aerosol += solarWeights[s] * sample.Aerosol;
        cubic.Haze += solarWeights[s] * sample.Haze;
    }
#endif
    PrefilterOutput[id.xy + uint2(0, ViewNodes)] = float4(cubic.Rayleigh, cubic.Haze.x);
    PrefilterOutput[id.xy + uint2(AzimuthNodes, ViewNodes)] = float4(cubic.Aerosol, cubic.Haze.y);
#endif
}

void FilterPrefiltered(ScatteringCoordinate position, uint mode,
    bool needsTransmission, out ScatteringValue value, out float2 depth)
{
    depth = 0;
    [branch] if (mode < 2)
    {
        value = SamplePrefiltered(position, mode);
        [branch] if (needsTransmission)
            depth = SampleAtlasDepth(position);
    }
    else
    {
        float3 viewPositions, viewWeights;
        ScatteringCubic(position.View, ViewNodesPerSide - 1, viewPositions, viewWeights);
        value = (ScatteringValue)0;
        [unroll] for (int v = 0; v < 3; ++v)
        {
            position.View = viewPositions[v];
            ScatteringValue sample = SamplePrefiltered(position, mode);
            float weight = viewWeights[v];
            value.Rayleigh += weight * sample.Rayleigh;
            value.Aerosol += weight * sample.Aerosol;
            value.Haze += weight * sample.Haze;
            [branch] if (needsTransmission)
                depth += weight * SampleAtlasDepth(position);
        }
    }
    value.Rayleigh = max(value.Rayleigh, 0);
    value.Aerosol = max(value.Aerosol, 0);
    value.Haze = saturate(value.Haze);
    depth = max(depth, 0);
}
#endif

void FilterScattering(ScatteringCoordinate position, uint azimuth, float azimuthBlend, uint mode,
    bool needsTransmission, out ScatteringValue value, out float2 depth)
{
    float3 solarPositions, solarWeights, viewPositions, viewWeights;
#if defined(SKY_PACKED_SCATTERING_ATLAS) && !defined(SKY_PACKED_TERMINAL_ONLY)
    int solarSamples = 1;
    solarPositions = float3(position.Solar, 0, 0);
    solarWeights = float3(1, 0, 0);
    [branch] if (mode != 0)
    {
        ScatteringCubic(position.Solar, SolarNodes - 1, solarPositions, solarWeights);
        solarSamples = 3;
    }
    viewPositions = float3(position.View, 0, 0);
    viewWeights = float3(1, 0, 0);
    [branch] if (mode == 2)
        ScatteringCubic(position.View, ViewNodesPerSide - 1, viewPositions, viewWeights);
#else
    ScatteringCubic(position.Solar, SolarNodes - 1, solarPositions, solarWeights);
    ScatteringCubic(position.View, ViewNodesPerSide - 1, viewPositions, viewWeights);
    const int solarSamples = 3;
#endif
    int views = mode == 2 ? 3 : 1;
    value = (ScatteringValue)0;
    depth = 0;
    [loop] for (int v = 0; v < views; ++v)
    {
        ScatteringCoordinate at = position;
        at.View = mode == 2 ? viewPositions[v] : position.View;
        float viewWeight = mode == 2 ? viewWeights[v] : 1;
        [branch] if (needsTransmission)
            depth += viewWeight * SampleAtlasDepth(at);
        [loop] for (int s = 0; s < solarSamples; ++s)
        {
            at.Solar = solarPositions[s];
            ScatteringValue sample = SampleAtlasSlabs(at, azimuth, azimuthBlend);
            float weight = viewWeight * solarWeights[s];
            value.Rayleigh += weight * sample.Rayleigh;
            value.Aerosol += weight * sample.Aerosol;
            value.Haze += weight * sample.Haze;
        }
    }
    value.Rayleigh = max(value.Rayleigh, 0);
    value.Aerosol = max(value.Aerosol, 0);
    value.Haze = saturate(value.Haze);
    depth = max(depth, 0);
}
#endif

bool TryScatteringAtlas(ScatteringCoordinate position, float mu, bool needsTransmission,
#if defined(SKY_PREFILTER)
    uint2 atlasSlice,
#endif
    out float3 light, out float3 transmission)
{
    light = 0;
    transmission = 1;
    uint azimuth = min((uint)position.Azimuth, AzimuthNodes - 2);
#if defined(SKY_PREFILTER)
    uint view = min((uint)position.View, ViewNodesPerSide - 2);
    uint cell = atlasSlice.x + ((position.ViewOffset + view) * AzimuthNodes + azimuth) * SolarNodes;
#else
    uint cell = ScatteringCellId(position, azimuth);
#endif
    uint mode = 0;
#if defined(SKY_SCATTERING_ADAPTIVE)
#if defined(SKY_SCATTERING_SPLIT)
    uint packed = (ScatteringRejectMask.Load((cell >> 2) * 4) >> ((cell & 3) * 8)) & 255;
#if defined(SKY_PREFILTER)
    uint halves = (atlasSlice.y & 1u) | ((atlasSlice.y & 2u) << 1) |
        (position.View - view >= 0.5 ? 2u : 0u) | (position.Azimuth - azimuth >= 0.5 ? 8u : 0u);
    uint side = (halves >> ((packed >> 4) & 3)) & 1u;
    mode = (packed >> (side * 2)) & 3u;
#else
    float4 fractions = float4(position.Height - min(floor(position.Height), HeightNodes - 2),
        position.View - min(floor(position.View), ViewNodesPerSide - 2),
        position.Solar - min(floor(position.Solar), SolarNodes - 2), position.Azimuth - azimuth);
    uint axis = (packed >> 4) & 3;
    mode = (packed >> (fractions[axis] < 0.5 ? 0 : 2)) & 3;
#endif
#else
    mode = (ScatteringRejectMask.Load((cell >> 4) * 4) >> ((cell & 15) * 2)) & 3;
#endif
    if (position.TangentDistance < 0.0002 || mode == 3)
#else
    if (position.TangentDistance < 0.0002 ||
        (ScatteringRejectMask.Load((cell / 32) * 4) & (1u << (cell % 32))) != 0)
#endif
        return false;

    float blend = position.Azimuth - azimuth;
    float2 depth = 0;
    ScatteringValue value;
#if defined(SKY_PREFILTER)
    FilterPrefiltered(position, mode, needsTransmission, value, depth);
#elif defined(SKY_PACKED_SCATTERING_ATLAS) && !defined(SKY_PACKED_TERMINAL_ONLY)
    // Linear and cubic filtering share one decode loop in the generic pixel shader.
    FilterScattering(position, azimuth, blend, mode, needsTransmission, value, depth);
#else
#if defined(SKY_SCATTERING_ADAPTIVE)
    [branch] if (mode > 0)
        FilterScattering(position, azimuth, blend, mode, needsTransmission, value, depth);
    else
#endif
    {
        value = SampleAtlasSlabs(position, azimuth, blend);
        [branch] if (needsTransmission)
            depth = SampleAtlasDepth(position);
    }
#endif
    float haze = saturate((AerosolLoss.r / (0.0024 * 4096) - 1) / 0.35);
    float2 attenuation = lerp(float2(1, 1), value.Haze, haze);
    float rayleighPhase = 0.0596831 * (1 + mu * mu);
    float aerosolPhase = 0.0286479 * pow(max(1.64 - 1.6 * mu, 0.04), -1.5);
    light = SunEnergy.w * (value.Rayleigh * RayleighInverseHeight.rgb * (rayleighPhase * attenuation.x)
        + value.Aerosol * AerosolInverseHeight.rgb * (aerosolPhase * attenuation.y));
    [branch] if (needsTransmission)
        transmission = Transmission(depth);
    return true;
}

#if defined(SKY_PREFILTER) || defined(SKY_EXTERIOR_PREFILTER)
float4 SampleSkyScreenChart(float2 node)
{
    float2 uv = (node + float2(0.5, 2 * ViewNodes + 0.5)) / float2(SkyTileCount, SkyScratchHeight);
    return float4(PrefilteredScattering.SampleLevel(ScatteringLinearClamp, uv, 0).rgb, 1);
}
#endif

#if !defined(SKY_PREFILTER)
bool AtlasSkyRayIntervals(float3 eye, float3 ray, out float2 shell, out float ground)
{
    float projection = dot(eye, ray);
    float eyeSquared = dot(eye, eye);
    float outerSquared = EyeOuter.w * EyeOuter.w;
    shell = 0;
    ground = 1e10;
    // An external ray pointing away cannot have a forward atmosphere or
    // ground interval. Avoid the shared distance calculation in this case.
    [branch] if (projection >= 0 && eyeSquared >= outerSquared)
        return false;

    float distance = length(cross(eye, ray));
    bool hasShell = SphereFromRayTerms(projection, eyeSquared - outerSquared, distance, EyeOuter.w, shell);
    [branch] if (projection < 0)
    {
        if (eyeSquared <= 1.0000003)
            ground = 0;
        else if (distance < 1)
        {
            float2 hit;
            if (SphereFromRayTerms(projection, eyeSquared - 1, distance, 1, hit) && hit.x >= 0 && hit.y > 0)
                ground = hit.x;
        }
    }
    return hasShell;
}

float AtlasStarIntensity(float3 ray, float3 rayDx, float3 rayDy)
{
    float3 a = abs(ray);
    float3 chart = a.x >= max(a.y,a.z) ? ray.yzx : a.y >= a.z ? ray.zxy : ray;
    uint face = a.x >= max(a.y,a.z) ? 0 : a.y >= a.z ? 2 : 4;
    face += chart.z < 0 ? 1 : 0;
    float2 p = (chart.xy / abs(chart.z) * 0.5 + 0.5) * 128;
    uint2 cell = (uint2)min(floor(p), 127);
    uint hash = Hash(cell.x + 128 * cell.y + 16384 * face + Star.x);
    [branch] if ((hash >> 24) >= 9)
        return 0;

    float2 center = 0.25 + 0.5 * float2(hash & 255, (hash >> 8) & 255) / 255;
    float2 offset = p - (float2(cell) + center);
    // The largest possible support is 0.045 + 0.1 for the clamped AA.
    [branch] if (dot(offset, offset) > 0.021026)
        return 0;
    float aa = clamp(max(length(rayDx), length(rayDy)) * 64, 0.01, 0.1);
    return 1 - smoothstep(0.045 - aa * 0.3, 0.045 + aa, length(offset));
}
#endif

#if defined(SKY_SPLIT_FINE_VERTEX) || defined(SKY_SPARSE_MESH)
Texture2D<uint> SkyFineRateImage : register(t7);
#endif

#if defined(SKY_SPLIT_FINE_VERTEX)

struct SkyFineVertex
{
    AtlasSkyVertex Raster;
    float4 Clip : SV_ClipDistance;
};

SkyFineVertex SkyFineTileVS(uint vertex : SV_VertexID, uint instance : SV_InstanceID)
{
    uint2 size = Star.zw;
    uint widthInTiles = (size.x + 15) / 16;
    uint2 tile = uint2(instance % widthInTiles, instance / widthInTiles);
    SkyFineVertex result = (SkyFineVertex)0;
    result.Raster.Position = float4(0, 0, 1, 1);
    result.Clip = -1;

    // Only the start of a horizontal run emits geometry. Reject masked
    // instances before any of the ray/solar atlas vertex preparation.
    [branch] if (SkyFineRateImage.Load(int3(tile, 0)) != 0)
        return result;
    [branch] if (tile.x != 0 && SkyFineRateImage.Load(int3(tile - uint2(1, 0), 0)) == 0)
        return result;

    uint stop = tile.x + 1;
    [loop] while (stop < widthInTiles)
    {
        if (SkyFineRateImage.Load(int3(uint2(stop, tile.y), 0)) != 0)
            break;
        ++stop;
    }
    result.Raster = SkyScatteringAtlasVS(vertex);
    float2 first = float2(tile * 16) / size;
    float2 last = float2(min(uint2(stop, tile.y + 1) * 16, size)) / size;
    float2 position = float2(result.Raster.Position.x * 0.5 + 0.5,
        0.5 - result.Raster.Position.y * 0.5);
    result.Clip = float4(position - first, last - position);
    return result;
}

#endif

#if defined(SKY_EXTERIOR_PREFILTER)
struct SparseTileVertex
{
    float4 Position : SV_Position;
};
#else
typedef AtlasSkyVertex SparseTileVertex;
#endif

#if defined(SKY_SPARSE_MESH)
groupshared uint ActiveSkyTiles;
groupshared uint SkyRunStarts;

[numthreads(32, 1, 1)]
[outputtopology("triangle")]
void SkySparseTilesMS(uint3 group : SV_GroupID, uint lane : SV_GroupIndex,
    out vertices SparseTileVertex vertices[128], out indices uint3 triangles[64])
{
    // A full wave contains every logical thread in this 32-thread group.
    // Check the active count before any lanes diverge or reject a tile.
    bool wholeGroupWave = WaveActiveCountBits(true) == 32;
    uint2 size = Star.zw;
    uint2 tileGrid = (size + 15) / 16;
    uint tileIndex = group.x * 32 + lane;
    uint2 tile = uint2(tileIndex % tileGrid.x, tileIndex / tileGrid.x);
    bool active = false;
    if (tile.y < tileGrid.y)
        active = SkyFineRateImage.Load(int3(tile, 0)) == 0;

    // Build masks from logical thread indices rather than hardware lane IDs.
    uint laneBit = 1u << lane;
    uint mask;
    [branch] if (wholeGroupWave)
        mask = WaveActiveBitOr(active ? laneBit : 0u);
    else
    {
        if (lane == 0)
        {
            ActiveSkyTiles = 0;
            SkyRunStarts = 0;
        }
        GroupMemoryBarrierWithGroupSync();
        if (active)
            InterlockedOr(ActiveSkyTiles, laneBit);
        GroupMemoryBarrierWithGroupSync();
        mask = ActiveSkyTiles;
    }

    // Runs never cross a row or a mesh workgroup. The shift yields zero
    // for lane zero so it can start a run regardless of the previous group.
    bool startsRun = active && (tile.x == 0 || (mask & (laneBit >> 1)) == 0);
    uint runMask;
    [branch] if (wholeGroupWave)
        runMask = WaveActiveBitOr(startsRun ? laneBit : 0u);
    else
    {
        if (startsRun)
            InterlockedOr(SkyRunStarts, laneBit);
        GroupMemoryBarrierWithGroupSync();
        runMask = SkyRunStarts;
    }

    uint count = countbits(runMask);
    SetMeshOutputCounts(4 * count, 2 * count);
    if (!startsRun)
        return;

    uint run = min((uint)firstbitlow(~(mask >> lane)), min(32 - lane, tileGrid.x - tile.x));
    uint slot = countbits(runMask & (laneBit - 1));
    uint v = 4 * slot;
    float2 first = float2(tile * 16) / size;
    float2 last = float2(min((tile + uint2(run, 1)) * 16, size)) / size;
    float2 low = float2(2 * first.x - 1, 1 - 2 * first.y);
    float2 high = float2(2 * last.x - 1, 1 - 2 * last.y);
#if defined(SKY_EXTERIOR_PREFILTER)
    SparseTileVertex corner;
#else
    SparseTileVertex corner = SkyScatteringAtlasVS(0);
#endif
    corner.Position = float4(low, 1, 1);
    vertices[v] = corner;
    corner.Position.x = high.x;
    vertices[v + 1] = corner;
    corner.Position.xy = float2(low.x, high.y);
    vertices[v + 2] = corner;
    corner.Position.x = high.x;
    vertices[v + 3] = corner;

    triangles[2 * slot] = uint3(v, v + 1, v + 2);
    triangles[2 * slot + 1] = uint3(v + 2, v + 1, v + 3);
}
#endif

#if defined(SKY_ADAPTIVE_RATE_PIXEL) || (defined(SKY_EXTERIOR_PREFILTER) && (defined(SKY_SPLIT_COARSE_PIXEL) || defined(SKY_SPARSE_FINE_PIXEL)))
bool NeedsOriginalGroundLimb(float2 pixel, float3 eye)
{
    // Both passes use the same pixel-center predicate to partition coverage.
    // The fullscreen primitive retains Direct's actual interpolated ray on
    // this narrow discontinuity. Tiled primitives cannot reproduce it.
    precise float2 raster = pixel / Star.zw;
    precise float2 screen = float2(2 * raster.x - 1, 1 - 2 * raster.y);
    precise float3 raw = ForwardTan.xyz + ForwardTan.w *
        (screen.x * RightAspect.w * RightAspect.xyz + screen.y * UpDisk.xyz);
    // Only rays that point toward the ground can touch its limb.
    [branch] if (!(dot(eye, raw) < 0))
        return false;

    precise float3 lateral = cross(eye, raw);
    precise float rawLengthSquared = dot(raw, raw);
    precise float impactSquared = dot(lateral, lateral);
    return abs(impactSquared - rawLengthSquared) <= 0.000016 * rawLengthSquared;
}
#endif

#if defined(SKY_ADAPTIVE_RATE_PIXEL) || (defined(SKY_EXTERIOR_PREFILTER) && defined(SKY_SPLIT_COARSE_PIXEL))
float4 ShadeOriginalGroundLimb(float3 eye, float3 ray, float3 rayDx, float3 rayDy)
{
    float ground = Ground(eye, ray);
    float mu = dot(ray, SunEnergy.xyz);
    float3 light;
    float2 viewDepth;
    IntegrateAtmosphere(eye, ray, mu, ground, light, viewDepth);
    light *= SunEnergy.w;
    [branch] if (ground > 1e9)
    {
        float diskAA = max(length(abs(rayDx) + abs(rayDy)), 0.00001);
        float sine = length(cross(ray, SunEnergy.xyz));
        float disk = mu > 0 ? 1 - smoothstep(max(0, UpDisk.w - diskAA), UpDisk.w + diskAA, sine) : 0;
#if defined(SKY_PREFILTER)
        float stars = StarIntensity(ray, rayDx, rayDy);
#else
        float starAA = clamp(max(length(rayDx), length(rayDy)) * 64, 0.01, 0.1);
        float stars = StarIntensity(ray, starAA);
#endif
        float fade = exp(SimpleStarFade() * dot(light, float3(0.2126, 0.7152, 0.0722)));
        light += Transmission(viewDepth) * (disk * SunEnergy.w + stars * fade * 1.6);
    }
    return float4(light / (1 + light), 1);
}
#endif

#if defined(SKY_SPLIT_COARSE_PIXEL)
[earlydepthstencil]
float4 SkySplitCoarsePS(AtlasSkyVertex input, uint shadingRate : SV_ShadingRate) : SV_Target
{
#if defined(SKY_EXTERIOR_PREFILTER)
    float3 originalRay = normalize(ForwardTan.xyz + ForwardTan.w *
        (input.Screen.x * RightAspect.w * RightAspect.xyz + input.Screen.y * UpDisk.xyz));
    float3 rayDx = ddx(originalRay);
    float3 rayDy = ddy(originalRay);
#endif
    if (shadingRate != 5u && shadingRate != 10u)
    {
#if defined(SKY_EXTERIOR_PREFILTER)
        [branch] if (NeedsOriginalGroundLimb(input.Position.xy, input.EyeTangent.xyz))
            return ShadeOriginalGroundLimb(input.EyeTangent.xyz, originalRay, rayDx, rayDy);
#endif
        discard;
    }
    uint rate = shadingRate == 10u ? 4u : 2u;
    uint2 size = Star.zw;
    uint2 start = (uint2)input.Position.xy / rate * rate;
    float2 center = 0.5 * float2(start + min(start + rate, size));
    float2 chart = float2(center.x / size.x, 1 - center.y / size.y) * SkyChartCellCount;
    return SampleSkyScreenChart(chart);
}
#endif

#if defined(SKY_SPARSE_FINE_PIXEL)
bool TrySparseGroundTangent(float3 eye, float3 ray, float2 pixel, out float ground)
{
    ground = 1e10;
    if (dot(eye, ray) >= 0 || dot(eye, eye) <= 1.0000003 ||
        abs(length(cross(eye, ray)) - 1) > 0.000008)
        return false;

    // Scale the canonical pixel-center ray by width*height so the
    // discriminant can be evaluated in double precision without division.
    double width = (double)Star.z;
    double height = (double)Star.w;
    double3 origin = double3(eye);
    double3 direction = width * height * double3(ForwardTan.xyz) + (double)ForwardTan.w *
        (((2 * (double)pixel.x - width) * height * (double)RightAspect.w) * double3(RightAspect.xyz) +
            ((height - 2 * (double)pixel.y) * width) * double3(UpDisk.xyz));
    double3 lateral = double3(origin.y * direction.z - origin.z * direction.y,
        origin.z * direction.x - origin.x * direction.z, origin.x * direction.y - origin.y * direction.x);
    double norm2 = direction.x * direction.x + direction.y * direction.y + direction.z * direction.z;
    double discriminant = norm2 - (lateral.x * lateral.x + lateral.y * lateral.y + lateral.z * lateral.z);
    if (discriminant > 0)
    {
        float inverseLength = rsqrt((float)norm2);
        float projection = (float)(origin.x * direction.x + origin.y * direction.y + origin.z * direction.z) * inverseLength;
        float exit = -projection + sqrt((float)discriminant) * inverseLength;
        ground = (float)(origin.x * origin.x + origin.y * origin.y + origin.z * origin.z - 1) / exit;
    }
    return true;
}
#endif

#if !defined(FUSED_TERRAIN_SKY)
[earlydepthstencil]
#endif
float4 SkyScatteringAtlasPS(
#if defined(SKY_EXTERIOR_PREFILTER) && defined(SKY_SPARSE_FINE_PIXEL)
    SparseTileVertex rasterInput
#elif defined(FUSED_TERRAIN_SKY)
    SkyVertex input
#if defined(SKY_PREFILTER)
    , AtlasSkyVertex camera
#endif
#else
    AtlasSkyVertex input
#endif
#if defined(SKY_ADAPTIVE_RATE_PIXEL)
    , uint shadingRate : SV_ShadingRate
#endif
    ) : SV_Target
{
#if defined(SKY_EXTERIOR_PREFILTER) && defined(SKY_SPARSE_FINE_PIXEL)
    AtlasSkyVertex input = (AtlasSkyVertex)0;
    input.Position = rasterInput.Position;
    // The exterior pipeline is bound only above the atmosphere shell.
    input.EyeTangent.xyz = EyeOuter.xyz;
#endif
#if defined(SKY_SPARSE_FINE_PIXEL)
    // Clip distances can re-interpolate varyings at each run boundary.
    // Recover the uncut full-viewport ray from the hardware pixel center.
    float2 raster = input.Position.xy / Star.zw;
    input.Screen = float2(2 * raster.x - 1, 1 - 2 * raster.y);
#endif

#if defined(FUSED_SKY_CHART_QUADS)
    float2 node = saturate(input.Screen * 0.5 + 0.5) * SkyChartCellCount;
    bool chartOnly = shadingRate == 5u || shadingRate == 10u;
    float3 eye = 0;
    bool groundLimb = false;
    uint cellClass = 0;
    [branch] if (!chartOnly)
    {
        eye = SkyEye();
        groundLimb = NeedsOriginalGroundLimb(input.Position.xy, eye);
        [branch] if (!groundLimb)
        {
            uint2 cell = min((uint2)node, SkyChartCellCount - 1);
            cellClass = SkyChartClass(PrefilteredScattering.Load(int3(cell + uint2(0, 2 * ViewNodes), 0)).a);
            float2 withinCell = node - cell;
            chartOnly = (cellClass == 1 || cellClass == 4) &&
                all(withinCell > 0.0001) && all(withinCell < 0.9999);
        }
    }

    // The row and column differences reduce the exact zero/one mask across
    // the quad. Any ray that needs gradients keeps its helper lanes active.
    float needsRay = chartOnly ? 0.0 : 1.0;
    float rowNeedsRay = max(needsRay, abs(ddx_fine(needsRay)));
    [branch] if (max(rowNeedsRay, abs(ddy_fine(rowNeedsRay))) == 0)
        return SampleSkyScreenChart(node);
#endif
#if defined(SKY_PREFILTER)
    float3 ray = normalize(SkyChartUnnormalizedRay(input.Screen));
#else
    float3 ray = normalize(ForwardTan.xyz + ForwardTan.w *
        (input.Screen.x * RightAspect.w * RightAspect.xyz + input.Screen.y * UpDisk.xyz));
#endif
    // The fine path needs intact screen-space derivatives, including at rate edges.
    float3 rayDx = ddx(ray);
    float3 rayDy = ddy(ray);
#if defined(FUSED_SKY_CHART_QUADS)
    [branch] if (chartOnly)
        return SampleSkyScreenChart(node);
    [branch] if (groundLimb)
        return ShadeOriginalGroundLimb(eye, ray, rayDx, rayDy);
#else
#if defined(SKY_ADAPTIVE_RATE_PIXEL)
    [branch] if (shadingRate == 5u || shadingRate == 10u)
    {
        // D3D12 center interpolation supplies the full coarse block center,
        // including when early depth clips part of the block's coverage.
        float2 chart = saturate(input.Screen * 0.5 + 0.5) * SkyChartCellCount;
        return SampleSkyScreenChart(chart);
    }
#endif
#if defined(FUSED_TERRAIN_SKY)
    // A coarse chart sample only needs the interpolated screen coordinate.
    float3 eye = SkyEye();
#endif
#if defined(SKY_ADAPTIVE_RATE_PIXEL)
#if defined(FUSED_TERRAIN_SKY)
    [branch] if (NeedsOriginalGroundLimb(input.Position.xy, eye))
        return ShadeOriginalGroundLimb(eye, ray, rayDx, rayDy);
#else
    [branch] if (NeedsOriginalGroundLimb(input.Position.xy, input.EyeTangent.xyz))
        return ShadeOriginalGroundLimb(input.EyeTangent.xyz, ray, rayDx, rayDy);
#endif
#endif
#endif
#if defined(SKY_PREFILTER)
#if !defined(FUSED_SKY_CHART_QUADS)
    float2 node = saturate(input.Screen * 0.5 + 0.5) * SkyChartCellCount;
    uint2 cell = min((uint2)node, SkyChartCellCount - 1);
    uint cellClass = SkyChartClass(PrefilteredScattering.Load(int3(cell + uint2(0, 2 * ViewNodes), 0)).a);
    // Class 1 has four corners inside the convex ground-hit cone.
    // Class 4 is outside both cones and its air sample has no possible star.
    // Quantized cell borders retain the per-ray checks.
    float2 withinCell = node - cell;
    uint certified = (cellClass == 1 || cellClass == 4) &&
        all(withinCell > 0.0001) && all(withinCell < 0.9999) ? 1u : 0u;
    [branch] if (certified != 0)
        return SampleSkyScreenChart(node);

#if !defined(FUSED_TERRAIN_SKY)
    float3 eye = input.EyeTangent.xyz;
#endif
#endif
    bool groundBlocked;
    bool hasAir = HasInteriorAirSegment(eye, ray, groundBlocked);
#if defined(SKY_SPARSE_FINE_PIXEL)
    float preciseGround;
    bool hasPreciseGround = TrySparseGroundTangent(eye, ray, input.Position.xy, preciseGround);
    if (hasPreciseGround)
        groundBlocked = preciseGround < 1e9;
#endif

    float stars = 0;
    float disk = 0;
    [branch] if (!groundBlocked)
    {
        [branch] if (cellClass < 3)
            stars = StarIntensity(ray, rayDx, rayDy);
        float mu = dot(ray, SunEnergy.xyz);
        float3 width = abs(rayDx) + abs(rayDy);
        // The one-norm bounds the Euclidean filter width from above.
        // For unit rays cos(theta) >= 1 - sin(theta)^2 on the forward hemisphere.
        float diskBound = UpDisk.w + max(width.x + width.y + width.z, 0.00001);
        [branch] if (mu > max(0, 1 - diskBound * diskBound - 0.00001))
        {
            float diskAA = max(length(width), 0.00001);
            float sine = length(cross(ray, SunEnergy.xyz));
            disk = 1 - smoothstep(max(0, UpDisk.w - diskAA), UpDisk.w + diskAA, sine);
        }
    }
#else
#if defined(SKY_EXTERIOR_PREFILTER)
    float2 node = saturate(input.Screen * 0.5 + 0.5) * SkyChartCellCount;
    uint2 cell = min((uint2)node, SkyChartCellCount - 1);
    uint cellClass = SkyChartClass(PrefilteredScattering.Load(int3(cell + uint2(0, 2 * ViewNodes), 0)).a);
    float2 fraction = node - cell;
    // The shell-hit cone is convex; each certified cell has four guarded
    // corners. Class 4 also excludes the expanded ground cone, stars and sun.
    [branch] if ((cellClass == 1 || cellClass == 4) && all(fraction > 0.0001) && all(fraction < 0.9999))
        return SampleSkyScreenChart(node);
#if defined(SKY_SPARSE_FINE_PIXEL)
    if (NeedsOriginalGroundLimb(input.Position.xy, input.EyeTangent.xyz))
        discard;
#endif
#endif
#if !defined(FUSED_TERRAIN_SKY)
    float3 eye = input.EyeTangent.xyz;
#endif
    float2 shell;
    float ground;
    bool hasShell = AtlasSkyRayIntervals(eye, ray, shell, ground);
#if defined(SKY_ADAPTIVE_RATE_PIXEL)
    // At a ground tangent, normalization rounding alone can change which
    // scatter interval is chosen. Reevaluate the near-zero discriminant
    // against the unnormalized camera direction with fixed float evaluation.
    [branch] if (hasShell && abs(length(cross(eye, ray)) - 1) <= 0.000008 &&
        dot(eye, ray) < 0 && dot(eye, eye) > 1.0000003)
    {
        double3 eye64 = double3(eye);
        double3 raw = double3(ForwardTan.xyz) + (double)ForwardTan.w *
            ((double)input.Screen.x * (double)RightAspect.w * double3(RightAspect.xyz) +
                (double)input.Screen.y * double3(UpDisk.xyz));
        double3 crossed = double3(eye64.y * raw.z - eye64.z * raw.y,
            eye64.z * raw.x - eye64.x * raw.z, eye64.x * raw.y - eye64.y * raw.x);
        double raySquared = raw.x * raw.x + raw.y * raw.y + raw.z * raw.z;
        double rawDiscriminant = raySquared -
            (crossed.x * crossed.x + crossed.y * crossed.y + crossed.z * crossed.z);
        ground = 1e10;
        if (rawDiscriminant > 0)
        {
            float norm = rsqrt((float)raySquared);
            float projection = (float)(eye64.x * raw.x + eye64.y * raw.y + eye64.z * raw.z) * norm;
            float farRoot = -projection + sqrt((float)rawDiscriminant) * norm;
            ground = (dot(eye, eye) - 1) / farRoot;
        }
    }
#endif
    bool groundBlocked = ground < 1e9;
    float mu = dot(ray, SunEnergy.xyz);
    float stars = 0;
    float disk = 0;
    [branch] if (!groundBlocked)
    {
        stars = AtlasStarIntensity(ray, rayDx, rayDy);
        float3 width = abs(rayDx) + abs(rayDy);
        float diskBound = UpDisk.w + max(width.x + width.y + width.z, 0.00001);
        [branch] if (mu > max(0, 1 - diskBound * diskBound - 0.00001))
        {
            float diskAA = max(length(width), 0.00001);
            float sine = length(cross(ray, SunEnergy.xyz));
            disk = 1 - smoothstep(max(0, UpDisk.w - diskAA), UpDisk.w + diskAA, sine);
        }
    }
#endif
    // Only the star and disk terms consume final view transmission.
    bool needsTransmission = !groundBlocked && (stars > 0 || disk > 0);
#if defined(SKY_PREFILTER)
    // Air cells and ground cell boundaries retain the per-ray checks.
    [branch] if (!needsTransmission && hasAir && (groundBlocked ? cellClass == 1 : cellClass >= 2))
        return SampleSkyScreenChart(node);
#endif
    float3 light = 0;
    float3 transmission = 1;
#if defined(SKY_PREFILTER)
    // The native binding admits only strictly interior eyes. A positive ground
    // intersection is before the outer exit; other rays always cross the shell.
    if (hasAir)
#else
    float start = max(shell.x, 0);
    float end = min(shell.y, ground);
    [branch] if (hasShell && end > start)
#endif
    {
#if defined(SKY_PREFILTER)
        float mu = dot(ray, SunEnergy.xyz);
#if defined(FUSED_TERRAIN_SKY)
        ScatteringCoordinate position = LocalScatteringCoordinates(camera, ray, mu, groundBlocked);
        [branch] if (!TryScatteringAtlas(position, mu, needsTransmission, camera.AtlasSlice, light, transmission))
#else
        ScatteringCoordinate position = LocalScatteringCoordinates(input, ray, mu, groundBlocked);
        [branch] if (!TryScatteringAtlas(position, mu, needsTransmission, input.AtlasSlice, light, transmission))
#endif
#else
#if defined(SKY_EXTERIOR_PREFILTER)
        // Preserve exact fallback near either silhouette or for depth
        // consumed by a visible star or solar disk.
        [branch] if (!needsTransmission && shell.x > 0 && (groundBlocked ? cellClass == 1 : (cellClass == 2 || cellClass == 4)))
        {
            float impact = length(cross(eye, ray));
            [branch] if (impact < EyeOuter.w - ExteriorLimbGuard && abs(impact - 1) >= ExteriorLimbGuard)
                return SampleSkyScreenChart(node);
        }
#endif
        ScatteringCoordinate position;
#if !defined(SKY_EXTERIOR_PREFILTER) || (!defined(SKY_SPARSE_FINE_PIXEL) && !defined(SKY_PACKED_TERMINAL_ONLY))
        [branch] if (shell.x <= 0)
#if defined(FUSED_TERRAIN_SKY)
            position = LocalScatteringCoordinates(SkyScatteringAtlasVS(0), ray, mu, groundBlocked);
#else
            position = LocalScatteringCoordinates(input, ray, mu, groundBlocked);
#endif
        else
#endif
        {
            float3 entry = eye + ray * shell.x;
            position = ScatteringCoordinates(normalize(entry), EyeOuter.w, ray, mu, groundBlocked);
#if defined(SKY_PACKED_TERMINAL_ONLY)
            // The exterior binder keeps the eye outside the guarded shell,
            // so every contributing interval begins on the outer sphere.
            position.Height = HeightNodes - 1;
#endif
        }
        [branch] if (!TryScatteringAtlas(position, mu, needsTransmission, light, transmission))
#endif
        {
#if defined(SKY_FALLBACK_ATLAS) && defined(FUSED_SKY_CHART_QUADS)
            float3 cachedColor;
            [branch] if (Star.y != 0 && !needsTransmission &&
                TrySampleSkyFallbackAtlas(camera, position, ray, groundBlocked, cachedColor))
                return float4(cachedColor, 1);
#endif
            float2 viewDepth;
#if defined(SKY_PREFILTER)
            float segmentEnd;
            [branch] if (groundBlocked)
#if defined(SKY_SPARSE_FINE_PIXEL)
                segmentEnd = hasPreciseGround ? preciseGround : Ground(eye, ray);
#else
                segmentEnd = Ground(eye, ray);
#endif
            else
                segmentEnd = InteriorShellExit(eye, ray);
            IntegrateInteriorAtmosphere(eye, ray, mu, segmentEnd, needsTransmission, light, viewDepth);
#else
            IntegrateAtmosphereInterval(eye, ray, mu, start, end, light, viewDepth);
#endif
            light *= SunEnergy.w;
            [branch] if (needsTransmission)
                transmission = Transmission(viewDepth);
        }
    }
    [branch] if (needsTransmission)
    {
        float starEnergy = 0;
        [branch] if (stars > 0)
        {
            float fade = exp(SimpleStarFade() * dot(light, float3(0.2126, 0.7152, 0.0722)));
            starEnergy = stars * fade * 1.6;
        }
        light += transmission * (disk * SunEnergy.w + starEnergy);
    }
#if defined(SKY_PREFILTER)
    return float4(light * rcp(1 + light), 1);
#else
    return float4(light / (1 + light), 1);
#endif
}

#endif
