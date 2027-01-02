// Cloud layers distributed over four frames. TemporalCloudTracePS marches one pixel of each block of two by two. The
// place in the block changes with every frame. TemporalCloudResolvePS keeps the marched pixels and takes the others from
// the last frame, moved with the camera and the wind. The composite reads the result for clear-depth pixels and for the
// ground of an orbital globe. All other opaque pixels, and pixels without a usable neighbour, march at full resolution as
// before. These values grant no raster, terrain or depth coverage. A negative fourth component of the radiance marks a pixel
// without a value. Ground stores its distance there, because it shows no stars and needs no luminance of the air.
// TEMPORAL_GROUND marches ground as well. It is a shader of its own for a globe camera above the lowest layer base: the
// same march costs clear pixels a quarter more time with it, although they compute the same.
#ifndef GROUNDWORK_TEMPORAL_CLOUDS
#define GROUNDWORK_TEMPORAL_CLOUDS
static const int TemporalCloudScale = 2;

cbuffer TemporalCloudFrame : register(b1)
{
    float4 TemporalEyeMotion;    // camera motion since the last frame in planet radii, one if history is usable, two if a flash lights it or this frame
    float4 TemporalForward;      // rows that turn a position into forward, right and up shares of the last camera
    float4 TemporalRight;
    float4 TemporalUp;
    float4 TemporalLayerMotion[CLOUD_LAYER_COUNT]; // wind since the last frame in planet radii
    uint4 TemporalPlace;         // of the marched pixel in its block
};

static const float TemporalGround = 2048;        // times one plus the distance in planet radii, exact enough in a half float
static const float TemporalGroundSpread = 0.2;   // relative difference of the distance up to which ground supports ground

#if defined(TEMPORAL_GROUND) || defined(TEMPORAL_CLOUD_RESOLVE)
// Length of the ray in ray units up to the ground, or far away for a clear pixel. False for a pixel that marches itself.
// The ground has to end below every layer. Then all neighbours look through the same layers. A mountain or a craft inside or
// above them is a hard edge in the clouds.
bool TryTemporalEnd(float depth, float3 eye, float3 ray, out float end)
{
    end = 1e10;
    if (depth == 1) return true;
    if (VolumeDepthProjection.z != 2) return false;
    end = VolumeDepthProjection.y / (depth + VolumeDepthProjection.x);
    return end > 0 && length(eye + ray * end) < asfloat(CloudStack.Common.y);
}

// Clear pixels support clear pixels only, and ground supports ground at a similar distance. Zero stands for a clear pixel.
bool TemporalSupports(float mark, float ground)
{
    return ground > 0 ? mark >= TemporalGround && abs(mark / TemporalGround - 1 - ground) <= TemporalGroundSpread * ground
        : mark >= 0 && mark < TemporalGround;
}
#endif

#if defined(TEMPORAL_CLOUD_TRACE)
struct TemporalCloudOutput
{
    float4 Radiance : SV_Target0;     // light from air and clouds, luminance of the part from air
    float4 Transmission : SV_Target1; // square root: the whole ray, mean of the part in front of the aurora
    float Distance : SV_Target2;      // mean of the visible cloud in planet radii, zero without a cloud
};

TemporalCloudOutput TemporalCloudTracePS(SkyVertex input)
{
    TemporalCloudOutput output;
    output.Radiance = float4(0, 0, 0, -1);
    output.Transmission = 1;
    output.Distance = 0;
    int2 pixel = int2(input.Position.xy) * TemporalCloudScale + int2(TemporalPlace.xy);
#if defined(TEMPORAL_GROUND)
    if (any(pixel >= int2(VolumeRaster.xy))) return output;
#else
    if (any(pixel >= int2(VolumeRaster.xy)) || OpticalDepth.Load(int3(pixel, 0)) != 1) return output;
#endif
    precise float2 screen = (float2(pixel) + 0.5) * VolumeScreen.xy + VolumeScreen.zw;
    precise float3 ray = (VolumeForward.xyz + screen.x * VolumeRight.xyz) + screen.y * VolumeUp.xyz;
    precise float3 eye = VolumeEye.xyz * VolumeEye.w;
#if defined(TEMPORAL_GROUND)
    float end;
    if (!TryTemporalEnd(OpticalDepth.Load(int3(pixel, 0)), eye, ray, end)) return output;
#endif
    float rayLength = sqrt(dot(ray, ray));
    float outer = max(LayeredOuterRadius(), AuroraPhase.z != 0 ? 1 + AuroraShell.x + AuroraShell.y : 1);
    float2 hit;
    float farDistance = OpticalSphere(eye, ray, outer, hit) ? max(0, hit.y) : 0;
#if defined(TEMPORAL_GROUND)
    farDistance = min(farDistance, end);
#endif
    LayeredMedia media = MarchLayeredClouds(eye, ray, rayLength, farDistance, AuroraDistance(eye, ray));
    PackLayeredMedia(media, output.Radiance, output.Transmission);
#if defined(TEMPORAL_GROUND)
    output.Radiance.a = end < 1e9 ? TemporalGround * (1 + end * rayLength) : min(output.Radiance.a, 0.5 * TemporalGround);
#endif
    output.Transmission = sqrt(output.Transmission);
    output.Distance = media.cloudDistance.y > 0.001 ? media.cloudDistance.x / media.cloudDistance.y : 0;
    return output;
}
#else
Texture2D<float4> TemporalTraceRadiance : register(t2);
Texture2D<float4> TemporalTraceTransmission : register(t3);
Texture2D<float> TemporalTraceDistance : register(t4);
Texture2D<float4> TemporalCloudRadiance : register(t5);
Texture2D<float4> TemporalCloudTransmission : register(t6);
#endif

#if defined(TEMPORAL_CLOUD_RESOLVE)
static const float TemporalSharpMotion = 2;  // pixels. Up to here the last frame counts fully,
static const float TemporalLostMotion = 5;   // and from here not at all: near clouds change their shape too fast.
static const float TemporalStillMotion = 0.02;
static const float TemporalMismatch = 0.05;  // difference of the means from which the last frame counts less, zero at twice

struct TemporalCloudResolved
{
    float4 Radiance : SV_Target0;
    float4 Transmission : SV_Target1;
};
struct TemporalCloudValue
{
    float4 shown;       // follows the display encode, which is steep in the dark
    float4 transmission;
};

float4 TemporalShown(float4 radiance)
{
    float4 exposed = max(radiance, 0) * OpticalParameters.z;
    return sqrt(exposed / (1 + exposed));
}
float4 TemporalLinear(float4 shown)
{
    float4 share = min(shown * shown, 0.9999);
    return share / (1 - share) / OpticalParameters.z;
}

// The wind of the layer at this place. Between layers the nearest one counts.
float3 TemporalWind(float3 position)
{
    float radius = length(position);
    float nearest = 1e10;
    float3 motion = 0;
    [unroll] for (uint layer = 0; layer < CLOUD_LAYER_COUNT; layer++)
    {
        float2 shell = LayeredShell(layer);
        float separation = max(max(shell.x - radius, radius - shell.y), 0);
        if (shell.y > 0 && separation < nearest)
        {
            nearest = separation;
            motion = TemporalLayerMotion[layer].xyz;
        }
    }
    return motion;
}

float4 TemporalCubic(float t)
{
    float s = t * t;
    float c = s * t;
    return float4(-0.5 * t + s - 0.5 * c, 1 - 2.5 * s + 1.5 * c, 0.5 * t + 2 * s - 1.5 * c, 0.5 * (c - s));
}

// Catmull-Rom keeps edges sharp over many frames. Next to a pixel without a value it is bilinear over the others.
// The base is the mean of the last frame at the places of the marched neighbours, one pixel to both sides on each marked axis.
// Only the detail above this base comes from the last frame. The marched neighbours give the base of the current one, so
// slow changes of light do not separate marched and other pixels.
bool TryLoadLastFrame(float2 place, bool2 beside, float ground, out TemporalCloudValue value, out TemporalCloudValue base)
{
    base.shown = 0;
    base.transmission = 0;
    value.shown = 0;
    value.transmission = 0;
    int2 extent = int2(VolumeRaster.xy);
    if (!all(place >= 0) || !all(place <= float2(extent))) return false;
    place -= 0.5;
    int2 low = (int2)floor(place);
    float2 share = place - low;
    float4 across = TemporalCubic(share.x);
    float4 down = TemporalCubic(share.y);
    float4 baseAcross = beside.x ? 0.5 * float4(1 - share.x, share.x, 1 - share.x, share.x) : float4(0, 1 - share.x, share.x, 0);
    float4 baseDown = beside.y ? 0.5 * float4(1 - share.y, share.y, 1 - share.y, share.y) : float4(0, 1 - share.y, share.y, 0);
    TemporalCloudValue plain = value;
    bool complete = true;
    float supported = 0;
    [loop] for (int y = 0; y < 4; y++)
    [loop] for (int x = 0; x < 4; x++)
    {
        int3 texel = int3(clamp(low + int2(x, y) - 1, 0, extent - 1), 0);
        float4 radiance = TemporalCloudRadiance.Load(texel);
        float4 shown = TemporalShown(radiance);
        float4 transmission = TemporalCloudTransmission.Load(texel);
        bool inner = x > 0 && x < 3 && y > 0 && y < 3;
        bool supports = TemporalSupports(radiance.a, ground);
        complete = complete && supports;
        float weight = across[x] * down[y];
        value.shown += shown * weight;
        value.transmission += transmission * weight;
        weight = baseAcross[x] * baseDown[y];
        base.shown += shown * weight;
        base.transmission += transmission * weight;
        if (inner && supports)
        {
            weight = (x == 1 ? 1 - share.x : share.x) * (y == 1 ? 1 - share.y : share.y);
            plain.shown += shown * weight;
            plain.transmission += transmission * weight;
            supported += weight;
        }
    }
    // Beside an edge the texels of the same kind count alone. A still view hits its own texel, up to rounding.
    if (!complete)
    {
        plain.shown /= max(supported, 0.0001);
        plain.transmission /= max(supported, 0.0001);
        value = base = plain;
    }
    value.shown = saturate(value.shown);
    value.transmission = saturate(value.transmission);
    return supported > 0.5;
}

TemporalCloudResolved TemporalCloudResolvePS(SkyVertex input)
{
    TemporalCloudResolved output;
    output.Radiance = float4(0, 0, 0, -1);
    output.Transmission = 1;
    int2 pixel = int2(input.Position.xy);
    precise float2 screen = (float2(pixel) + 0.5) * VolumeScreen.xy + VolumeScreen.zw;
    precise float3 ray = (VolumeForward.xyz + screen.x * VolumeRight.xyz) + screen.y * VolumeUp.xyz;
    precise float3 eye = VolumeEye.xyz * VolumeEye.w;
    float end;
    if (!TryTemporalEnd(OpticalDepth.Load(int3(pixel, 0)), eye, ray, end)) return output;
    float ground = end < 1e9 ? end * length(ray) : 0;
    int2 last = (int2(VolumeRaster.xy) + TemporalCloudScale - 1) / TemporalCloudScale - 1;
    int2 marched = int2(TemporalPlace.xy);
    if (all((pixel & 1) == marched))
    {
        output.Radiance = TemporalTraceRadiance.Load(int3(pixel >> 1, 0));
        output.Transmission = TemporalTraceTransmission.Load(int3(pixel >> 1, 0));
        return output;
    }

    // The marched neighbours give the range of believable values and a bilinear replacement.
    float2 centre = float2(pixel - marched) / TemporalCloudScale;
    int2 nearest = (pixel - marched + 1) >> 1;
    TemporalCloudValue coarse, lowest, highest;
    coarse.shown = coarse.transmission = 0;
    lowest.shown = lowest.transmission = 2;
    highest.shown = highest.transmission = -1;
    float weights = 0;
    float distance = 0;
    float closest = 1e10;
    [loop] for (int y = -1; y <= 1; y++)
    [loop] for (int x = -1; x <= 1; x++)
    {
        int3 texel = int3(clamp(nearest + int2(x, y), 0, last), 0);
        float4 radiance = TemporalTraceRadiance.Load(texel);
        if (!TemporalSupports(radiance.a, ground)) continue;
        float4 shown = TemporalShown(radiance);
        float4 transmission = TemporalTraceTransmission.Load(texel);
        lowest.shown = min(lowest.shown, shown);
        highest.shown = max(highest.shown, shown);
        lowest.transmission = min(lowest.transmission, transmission);
        highest.transmission = max(highest.transmission, transmission);
        float2 part = max(1 - abs(float2(nearest + int2(x, y)) - centre), 0);
        float weight = part.x * part.y;
        coarse.shown += shown * weight;
        coarse.transmission += transmission * weight;
        weights += weight;
        float cloud = TemporalTraceDistance.Load(texel);
        if (cloud > 0)
        {
            closest = min(closest, cloud);
            if (x == 0 && y == 0) distance = cloud;
        }
    }
    // Beside a ground silhouette the neighbours on one side look past the ground. The others alone are no replacement, so
    // such a pixel takes its value of the last frame as a whole, or stays unknown and marches itself.
    bool partial = ground > 0 && weights < 0.99;
    bool known = !partial && weights > 0.2;
    if (weights > 0.2)
    {
        coarse.shown /= weights;
        coarse.transmission /= weights;
    }
    if (distance <= 0) distance = closest < 1e9 ? closest : ground > 0 ? ground : 1;

    TemporalCloudValue result = coarse;
    [branch] if (TemporalEyeMotion.w > 0 && highest.shown.a >= 0)
    {
        float3 position = ray * (distance / length(ray));
        position += TemporalEyeMotion.xyz - TemporalWind(eye + position);
        float3 view = float3(dot(TemporalForward.xyz, position), dot(TemporalRight.xyz, position), dot(TemporalUp.xyz, position));
        float2 place = (view.yz / max(view.x, 1e-20) - VolumeScreen.zw) / VolumeScreen.xy;
        float motion = length(place - (float2(pixel) + 0.5));
        float keep = saturate((TemporalLostMotion - motion) / (TemporalLostMotion - TemporalSharpMotion));
        // A flash comes and goes between two frames. Only the detail of the last one is of use then, and only where all
        // neighbours give the light of this one.
        bool flash = TemporalEyeMotion.w > 1;
        if (flash && weights <= 0.99) keep = 0;
        TemporalCloudValue history, base;
        [branch] if (view.x > 0 && keep > (partial ? 0.99 : 0) && TryLoadLastFrame(place, (pixel & 1) != marched, ground, history, base))
        {
            // Without all neighbours there is no base to exchange, and a still view has nothing to correct. All channels take
            // part alike, at every edge. A share that follows the contrast of a channel leaves coloured dots.
            if (weights > 0.99)
            {
                float moving = flash ? 1 : saturate((motion - TemporalStillMotion) / 0.1);
                history.shown += moving * (coarse.shown - base.shown);
                history.transmission += moving * (coarse.transmission - base.transmission);
                // A large exchange means that the last frame shows another place. Its detail would leave dots and frames
                // around thin far clouds.
                float4 apart = max(abs(coarse.shown - base.shown), abs(coarse.transmission - base.transmission));
                float mismatch = max(max(apart.x, apart.y), max(apart.z, apart.w));
                keep *= lerp(1, saturate(2 - mismatch / TemporalMismatch), moving);
            }
            // Values that no marched neighbour supports are old. A still image keeps detail between the marched pixels.
            // Ground keeps its value as it is, because a bright pixel between dark neighbours is no error. It is marched again
            // after four frames, so no old light remains.
            float slack = !flash && motion < TemporalStillMotion ? ground > 0 ? 1000 : 9 : 1;
            float4 margin = slack * (0.5 * (highest.shown - lowest.shown) + 0.01);
            history.shown = clamp(history.shown, lowest.shown - margin, highest.shown + margin);
            margin = slack * (0.5 * (highest.transmission - lowest.transmission) + 0.01);
            history.transmission = clamp(history.transmission, lowest.transmission - margin, highest.transmission + margin);
            if (!known) keep = 1;
            known = true;
            result.shown = saturate(lerp(coarse.shown, history.shown, keep));
            result.transmission = saturate(lerp(coarse.transmission, history.transmission, keep));
        }
    }
    if (!known) return output;
    output.Radiance = min(TemporalLinear(result.shown), 65504);
    if (ground > 0) output.Radiance.a = TemporalGround * (1 + ground);
    output.Transmission = result.transmission;
    return output;
}
#elif defined(TEMPORAL_CLOUDS)
// False where the composite has to march this pixel itself.
bool TryLoadTemporalClouds(uint2 pixel, out float4 radiance, out float4 transmission)
{
    radiance = TemporalCloudRadiance.Load(int3(pixel, 0));
    transmission = TemporalCloudTransmission.Load(int3(pixel, 0));
    transmission *= transmission;
    return radiance.a >= 0;
}
#endif
#endif
