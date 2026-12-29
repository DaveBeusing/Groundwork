// Composition of CloudLayers with air. Only LAYERED_CLOUDS variants include this file.
//
// Real cloud layers are dense: light reaches some metres into a heap. Equal steps over a whole shell would cut them into
// visible slices. This march crosses gaps with coarse steps, then walks into a cloud with fine ones, and stops when no
// visible light passes any more. Fog, aurora, stars and the solar disk are added by the composite.
#ifndef GROUNDWORK_LAYERED_CLOUDS
#define GROUNDWORK_LAYERED_CLOUDS
static const uint LayeredAirSteps = 10;    // for each interval without clouds
static const uint LayeredFineSteps = 2;    // in one coarse step
static const uint LayeredEdgeSearch = 4;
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
            media.depthToSun = CloudLayersDepthToSun(CloudStack, position, SunEnergy.xyz, CloudSky.w, clamp(CloudIdentity.w & 255u, 1u, 8u));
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

// Bounded: at most LayeredAirSteps for each of the sixteen intervals and OpticalParameters.w cloud steps for the ray.
LayeredMedia MarchLayeredClouds(float3 eye, float3 ray, float rayLength, float farDistance, float splitDistance)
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

    uint cloudSteps = clamp((uint)OpticalParameters.w, 64, 128);
    [loop] for (uint interval = 0; interval + 1 < count && any(media.whole.transmission > LayeredOpaque); interval++)
    {
        float position = boundaries[interval];
        float start = position;
        float end = boundaries[interval + 1];
        if (!(end > position)) continue;
        float middle = length(eye + ray * (0.5 * (position + end)));
        // The thinnest layer and the smallest cells here limit the coarse step.
        float finest = 1e10;
        float widest = 1e10;
        [unroll] for (uint shellIndex = 0; shellIndex < CLOUD_LAYER_COUNT; shellIndex++)
        {
            float2 shell = LayeredShell(shellIndex);
            if (middle > shell.x && middle < shell.y)
            {
                finest = min(finest, CloudStack.Shell[shellIndex].y / 10);
                widest = min(widest, 0.2 / CloudStack.Shell[shellIndex].w);
            }
        }
        bool clouds = finest < 1e9;
        if (!clouds && middle >= EyeOuter.w) continue;
        // A steep ray crosses a thin layer in a few metres.
        widest = max(finest, min(widest, (end - start) * rayLength / 8));
        // Later intervals keep some steps, so a high layer cannot disappear behind a costly low one.
        uint reserve = 4 * (count - 2 - interval);
        uint fineLeft = 0;
        uint searchLeft = 0;
        float edge = 0;
        float part = 0;
        uint airLeft = LayeredAirSteps;
        float airStep = (end - position) / LayeredAirSteps;
        [loop] while (position < end && (clouds ? cloudSteps > reserve : airLeft > 0) && any(media.whole.transmission > LayeredOpaque))
        {
            float stepSize = airStep;
            float cloud = 0;
            bool advance = true;
            if (clouds)
            {
                // The pixel footprint grows with the distance, and so does the step. The last steps reach the end.
                float coarse = clamp(position * rayLength * 0.015, finest, widest) / rayLength;
                // A long way through a layer needs more growth, so that the search still finds the edges of far clouds.
                uint planned = max(cloudSteps - reserve, LayeredLastSteps + 1) - LayeredLastSteps;
                float growing = max(position, finest / (0.015 * rayLength));
                coarse = max(coarse, growing * (exp2(log2(max(end / growing, 1)) / planned) - 1));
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
                cloud = CloudLayersExtinction(CloudStack, eye + ray * (position + ahead), false, 0);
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
