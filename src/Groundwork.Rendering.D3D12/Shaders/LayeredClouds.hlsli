// Composition of CloudLayers with air. Only LAYERED_CLOUDS variants include this file.
//
// Real cloud layers are dense: light reaches some metres into a heap. Equal steps over a whole shell would cut them into
// visible slices. This march crosses gaps with coarse steps, then walks into a cloud with fine ones, and stops when no
// visible light passes any more. Fog, aurora, stars and the solar disk are added by the composite.
#ifndef GROUNDWORK_LAYERED_CLOUDS
#define GROUNDWORK_LAYERED_CLOUDS
static const uint LayeredAirSteps = 10;    // for each interval without clouds
static const uint LayeredFineSteps = 2;    // in one coarse step
static const float LayeredGrowth = 0.015;   // coarse step for each unit of distance
static const uint LayeredEdgeSearch = 4;
static const uint LayeredReserve = 2;      // of the cloud budget, for each later interval with clouds
static const float LayeredWalkShare = 1.3; // steps inside clouds are shorter than planned
static const uint LayeredLastSteps = 12;   // of the cloud budget, for whatever remains of the interval
static const float LayeredOpaque = 0.004;  // transmission, one display step
static const float LayeredDim = 0.07;      // transmission below which a cloud keeps its last optical depth to the sun
static const float LayeredFill = 0.03;     // transmission below which a dense cloud counts as endless

struct LayeredMedia
{
    OpticalSegment whole;
    float3 toSplit;       // transmission in front of the split distance
    float airLuminance;   // light from air alone, for the visibility of stars
    float depthToSun;     // of the last sample in the current cloud, negative outside
#if defined(TEMPORAL_CLOUD_TRACE)
    float2 cloudDistance; // weighted by the light that the cloud takes away, sum of the weights
#endif
};

// Zero when absent.
float2 LayeredShell(uint layer)
{
    return CloudStack.Shell[layer].z > 0
        ? float2(CloudStack.Shell[layer].x, CloudStack.Shell[layer].x + CloudStack.Shell[layer].y) : 0;
}
float LayeredOuterRadius()
{
    float radius = EyeOuter.w;
    [unroll] for (uint layer = 0; layer < CLOUD_LAYER_COUNT; layer++) radius = max(radius, LayeredShell(layer).y);
    return radius;
}

void LayeredAccumulate(inout LayeredMedia media, float3 position, float cloud, float mu, float phaseR, float phaseM, float physicalStep)
{
    float2 density = OpticalDensity(position);
    float3 extinction = density.x * RayleighLoss.rgb + density.y * AerosolLoss.rgb;
    float3 scattering;
    float3 sunlight = SunlitAir(position, density, cloud > 0 && any(CloudSun.rgb > 0), LayeredOuterRadius(), phaseR, phaseM, scattering);
    media.airLuminance += dot(media.whole.transmission * OpticalHomogeneous(extinction + cloud, scattering, physicalStep).radiance,
        float3(0.2126, 0.7152, 0.0722));
    [branch] if (cloud > 0)
    {
        float3 sun = CloudSun.rgb * sunlight;
        // Without direct sun only the sky light remains. The march towards the sun would change nothing.
        // It is the largest cost of a sample, so the little light from deep inside keeps the last result.
        [branch] if (any(sun > 0) && (media.depthToSun < 0 || any(media.whole.transmission > LayeredDim)))
            media.depthToSun = CloudLayersDepthToSun(CloudStack, CloudColumns, position, SunEnergy.xyz, CloudSky.w, clamp(CloudIdentity.w & 255u, 1u, 8u));
        scattering += cloud * CloudLayersLight(CloudStack, position, mu, max(media.depthToSun, 0), sun, CloudSky.rgb, CloudSun.w);
        extinction += cloud;
    }
    else media.depthToSun = -1;
#if defined(TEMPORAL_CLOUD_TRACE)
    float before = media.whole.transmission.g;
#endif
    OpticalAccumulate(media.whole, OpticalHomogeneous(extinction, scattering, physicalStep));
    // The rest of a dense cloud adds the light of an endless one like this sample.
    if (cloud * physicalStep > 0.5 && all(media.whole.transmission < LayeredFill))
    {
        media.whole.radiance += media.whole.transmission * scattering / extinction;
        media.whole.transmission = 0;
    }
#if defined(TEMPORAL_CLOUD_TRACE)
    float taken = cloud > 0 ? before - media.whole.transmission.g : 0;
    media.cloudDistance += taken * float2(length(position - VolumeEye.xyz * VolumeEye.w), 1);
#endif
}

// Radius inside an interval, for the choice of its layers. The middle is no safe place: a ray that grazes a shell has its
// lowest point there, and rounding could put it outside the shell and drop all clouds. A quarter is never that close.
float LayeredInsideRadius(float3 eye, float3 ray, float start, float end)
{
    return max(length(eye + ray * lerp(start, end, 0.25)), length(eye + ray * lerp(start, end, 0.75)));
}

// Shortest and longest coarse step of an interval in planet radii, or zero without a cloud layer.
// The thinnest layer and the smallest cells here limit the step.
float2 LayeredStepRange(float3 eye, float3 ray, float rayLength, float start, float end)
{
    float inside = LayeredInsideRadius(eye, ray, start, end);
    float finest = 1e10;
    float widest = 1e10;
    [unroll] for (uint layer = 0; layer < CLOUD_LAYER_COUNT; layer++)
    {
        float2 shell = LayeredShell(layer);
        if (inside > shell.x && inside < shell.y)
        {
            // A flat ray gains little height in a step, so it need not resolve the thickness of a thin layer.
            float flat = min((end - start) * rayLength / 20, 0.03 / CloudStack.Shell[layer].w);
            finest = min(finest, max(CloudStack.Shell[layer].y / 10, flat));
            widest = min(widest, 0.2 / CloudStack.Shell[layer].w);
        }
    }
    if (finest > 1e9) return 0;
    // A steep ray crosses a thin layer in a few metres.
    return float2(finest, max(finest, min(widest, (end - start) * rayLength / 8)));
}

// Number of coarse steps between two distances in planet radii: the integral over the inverse of the step.
float LayeredStepCount(float2 range, float from, float to)
{
    float2 bend = range / LayeredGrowth;
    float2 grown = clamp(float2(from, to), bend.x, bend.y);
    return max(min(to, bend.x) - from, 0) / range.x + log(grown.y / grown.x) / LayeredGrowth + max(to - max(from, bend.y), 0) / range.y;
}

// Only the composite with history tells terrain below the clouds apart. It marches little but terrain, while the slower
// composite of layers without history lost up to three percent over the globe.
#if defined(TEMPORAL_CLOUDS) && defined(VOLUME_FOREGROUND_OPTICS)
#define LAYERED_SHORT_AIR 1
// Terrain in front of every layer and of the aurora. A straight line inside a sphere ends inside, so both ends decide.
bool LayeredBelowClouds(float3 eye, float3 ray, float end)
{
    float lowest = min(CloudBounds(CloudStack).x, EyeOuter.w);
    if (AuroraPhase.z != 0) lowest = min(lowest, 1 + AuroraShell.x);
    return max(length(eye), length(eye + ray * end)) < lowest;
}

// Steps through air alone. Their number follows the change of the density with the height, weighted by the density itself.
// The sun turns along the ray too. Where it is low at either end, or the shadow of the planet can cross the ray, all
// steps stay. By day one step more for each fortieth of the planet radius keeps up with it.
uint LayeredAirStepCount(float3 eye, float3 ray, float rayLength, float end)
{
    float3 last = eye + ray * end;
    float2 sunHeight = float2(dot(eye, SunEnergy.xyz) / length(eye), dot(last, SunEnergy.xyz) / length(last));
    float lowest = min(sunHeight.x, sunHeight.y);
    // The shadow leaves no sunlight below the clouds once the sun is deeper than this.
    bool sunlit = SunEnergy.w > 0 && max(sunHeight.x, sunHeight.y) > -0.3;
    if (sunlit && lowest < 0.2) return LayeredAirSteps;
    float low = length(eye + ray * clamp(-dot(eye, ray) / dot(ray, ray), 0, end));
    float high = max(length(eye), length(last));
    float2 change = sqrt(OpticalDensity(eye * (low / length(eye)))) * (high - low) *
        float2(RayleighInverseHeight.w, AerosolInverseHeight.w);
    float needed = 4 * max(change.x, change.y);
    if (sunlit) needed = max(needed, 4 + 40 * end * rayLength);
    return clamp((uint)ceil(needed), 3u, LayeredAirSteps);
}
#endif

// Bounded: at most LayeredAirSteps for each of the sixteen intervals and OpticalParameters.w cloud steps for the ray.
// A ray that stays below the clouds has one interval of air and needs no plan. It takes the same loop: a march of its own
// would make the composite much longer to compile.
LayeredMedia MarchLayeredClouds(float3 eye, float3 ray, float rayLength, float farDistance, float splitDistance
#if defined(LAYERED_SHORT_AIR)
    , bool below
#endif
    )
{
    LayeredMedia media;
    media.whole = OpticalIdentity();
    media.toSplit = 1;
    media.airLuminance = 0;
    media.depthToSun = -1;
#if defined(TEMPORAL_CLOUD_TRACE)
    media.cloudDistance = 0;
#endif
    float mu = dot(ray, SunEnergy.xyz) / rayLength;
    float phaseR, phaseM;
    AirPhases(mu, phaseR, phaseM);
    float boundaries[OPTICAL_BOUNDARY_COUNT];
    [unroll] for (uint boundary = 0; boundary < OPTICAL_BOUNDARY_COUNT; boundary++) boundaries[boundary] = 0;
    boundaries[1] = farDistance;
    uint count = 2;
#if defined(LAYERED_SHORT_AIR)
    float later = 0;
    uint laterClouds = 0;
    [branch] if (!below)
    {
#endif
    AddSphereBoundaries(eye, ray, EyeOuter.w, farDistance, boundaries, count);
    AddBoundary(splitDistance, farDistance, boundaries, count);
    [unroll] for (uint layer = 0; layer < CLOUD_LAYER_COUNT; layer++)
    {
        float2 shell = LayeredShell(layer);
        if (shell.y > 0)
        {
            AddSphereBoundaries(eye, ray, shell.x, farDistance, boundaries, count);
            AddSphereBoundaries(eye, ray, shell.y, farDistance, boundaries, count);
        }
    }
    SortBoundaries(boundaries, count);

    // All intervals share one budget. Without this plan the first layer would leave only a few steps for the ones behind.
#if !defined(LAYERED_SHORT_AIR)
    float later = 0;
    uint laterClouds = 0;
#endif
    [loop] for (uint ahead = 0; ahead + 1 < count; ahead++)
    {
        float2 range = LayeredStepRange(eye, ray, rayLength, boundaries[ahead], boundaries[ahead + 1]);
        if (range.x > 0 && boundaries[ahead + 1] > boundaries[ahead])
        {
            later += LayeredStepCount(range, boundaries[ahead] * rayLength, boundaries[ahead + 1] * rayLength);
            laterClouds++;
        }
    }
#if defined(LAYERED_SHORT_AIR)
    }
#endif
    uint cloudSteps = clamp((uint)OpticalParameters.w, 64, 128);
    [loop] for (uint interval = 0; interval + 1 < count && any(media.whole.transmission > LayeredOpaque); interval++)
    {
        float position = boundaries[interval];
        float start = position;
        float end = boundaries[interval + 1];
        if (!(end > position)) continue;
#if defined(LAYERED_SHORT_AIR)
        float2 range = 0;
        [branch] if (!below) range = LayeredStepRange(eye, ray, rayLength, start, end);
#else
        float2 range = LayeredStepRange(eye, ray, rayLength, start, end);
#endif
        bool clouds = range.x > 0;
        if (!clouds && LayeredInsideRadius(eye, ray, start, end) >= EyeOuter.w) continue;
        if (clouds)
        {
            later -= LayeredStepCount(range, start * rayLength, end * rayLength);
            laterClouds--;
        }
        uint reserve = LayeredReserve * laterClouds;
        uint fineLeft = 0;
        uint searchLeft = 0;
        float edge = 0;
        float part = 0;
        uint airLeft = LayeredAirSteps;
#if defined(LAYERED_SHORT_AIR)
        if (below) airLeft = LayeredAirStepCount(eye, ray, rayLength, end);
#endif
        float airStep = (end - position) / airLeft;
        [loop] while (position < end && (clouds ? cloudSteps > reserve : airLeft > 0) && any(media.whole.transmission > LayeredOpaque))
        {
            float stepSize = airStep;
            float cloud = 0;
            bool advance = true;
            if (clouds)
            {
                // The pixel footprint grows with the distance, and so does the step. When the plan needs more steps than are
                // left, all steps grow alike, so the search still finds the edges of far clouds.
                float needed = max(later, 0) + LayeredStepCount(range, position * rayLength, end * rayLength);
                float coarse = clamp(position * rayLength * LayeredGrowth, range.x, range.y) / rayLength *
                    max(1, LayeredWalkShare * needed / cloudSteps);
                stepSize = fineLeft > 0 ? coarse / LayeredFineSteps : coarse;
                uint usable = cloudSteps - reserve;
                bool last = usable <= LayeredLastSteps;
                bool walk = fineLeft > 0 || last;
                if (last) stepSize = max(stepSize, (end - position) / usable);
                stepSize = min(stepSize, end - position);
                cloudSteps--;
                // A coarse step looks at its end. Its cloud is then walked from the edge, which is found by bisection.
                // Steps that start on the edge follow its shape. Steps on a fixed grid would show as terraces.
                // The last steps do not search, so the whole interval is covered. One density call serves all cases and
                // keeps the shader small.
                if (searchLeft > 0) part *= 0.5;
                float ahead = searchLeft > 0 ? edge - part : walk ? 0.5 * stepSize : stepSize;
                cloud = CloudLayersExtinction(CloudStack, CloudColumns, eye + ray * (position + ahead), false, 0);
                if (searchLeft > 0)
                {
                    if (cloud > 0) edge -= part;
                    searchLeft--;
                    advance = searchLeft == 0;
                    // The last clear point. Zero if the cloud starts right here.
                    stepSize = edge - part;
                    cloud = 0;
                    if (advance) fineLeft = LayeredFineSteps + 1;
                }
                else if (walk) fineLeft = cloud > 0 ? LayeredFineSteps + 1 : max(fineLeft, 1u) - 1;
                else if (cloud > 0)
                {
                    advance = false;
                    searchLeft = LayeredEdgeSearch;
                    edge = part = stepSize;
                }
            }
            else airLeft--;
            [branch] if (advance)
            {
                LayeredAccumulate(media, eye + ray * (position + 0.5 * stepSize), cloud, mu, phaseR, phaseM, stepSize * rayLength);
                position += stepSize;
            }
        }
        if (start < splitDistance) media.toSplit = media.whole.transmission;
    }
    return media;
}

// The values that the reduced route reads from its targets, finite in half floats. The composite applies exposure.
void PackLayeredMedia(LayeredMedia media, out float4 radiance, out float4 transmission)
{
    radiance = min(float4(media.whole.radiance, media.airLuminance), 65504);
    transmission = float4(media.whole.transmission, dot(media.toSplit, 1.0 / 3));
}
#endif
