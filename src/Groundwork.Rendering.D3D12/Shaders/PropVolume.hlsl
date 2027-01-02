// Far props drawn as small volumes. RenderPropVolume.cs fills the cells and is the twin of the walk through them.
cbuffer Frame : register(b0)
{
    row_major float4x4 WorldViewProjection;
    float4 Tint;
    float4 FogColorOpacity;
    float4 FogDepth;
    float4 SunDirection;
    float4 SunDirect;
    float4 SunAmbient;
    float3 PropFadeEye;
    float PropFadeProgress;
    float PropFadeBegin;
    float PropFadeInverseLength;
    float PropFadeLower;
    float PropFadeUpper;
    float VolumePixel; // width of a pixel at a distance of one
};

cbuffer PropVolume : register(b1)
{
    float3 VolumeMinimum; // bounds of the mesh
    float VolumeCellSize;
    float3 VolumeMaximum;
    float VolumePadding;
    float3 VolumeOrigin;  // corner of the first cell
    float VolumePadding1;
    float3 VolumeCells;
    float VolumePadding2;
    float4 VolumeFits[12];  // color and density for three views of each level
    float4 VolumeLights[4]; // sunlight for the same views
};

#if defined(PROP_SHADOWS)
// PropReceiverConstants in GpuPropShadowReceiver.cs, as in Cube.hlsl.
cbuffer PropReceiver : register(b2)
{
    float3 PropNearShadow;
    float PropShadowStart;
    float3 PropFarShadow;
    float PropShadowInverseDepth;
};
Texture2D<float> NearDepth : register(t0);
Texture2D<float> FarDepth : register(t1);
#endif

struct PropReference
{
    float3 CellOffset;
    uint Payload;
};
ByteAddressBuffer PropPayloads : register(t2);
StructuredBuffer<PropReference> PropReferences : register(t3);
Texture3D<float4> VolumeCover : register(t4); // optical depth along x, y and z, lean between x and y
Texture3D<float4> VolumeColor : register(t5); // linear color, lean between x and z
Texture3D<float2> VolumeLean : register(t6);  // lean between y and z, share of leaves or zero
SamplerState VolumeSampler : register(s0);

#include "PropPosition.hlsli"
#include "CloudShadow.hlsli"
#define PROP_FADE
#include "PropFade.hlsli"

static const float MaximumDepth = 6.25;
static const float EmptyDepth = 0.01;
static const float OpaqueRest = 0.03;
static const float Raggedness = 0.6;
static const float ShadowCells = 1.75;
static const float LevelCount = 4;

struct VolumeVertex
{
    // The pixel shader returns a depth that is never nearer. That needs this mode.
    linear noperspective centroid float4 Position : SV_Position;
    float3 Local : TEXCOORD0;
    float3 Surface : TEXCOORD1; // in the space of the mesh, like the eye and the sun
    nointerpolation float3 Eye : TEXCOORD2;
    nointerpolation float3 Sun : TEXCOORD3;
    nointerpolation float4 Color : COLOR;
    nointerpolation uint Plant : TEXCOORD4;
    nointerpolation uint Level : TEXCOORD5;
    nointerpolation float Ragged : TEXCOORD6;
    nointerpolation float3 Up : TEXCOORD7; // zero without light from sky and ground
    nointerpolation float4 Ground : TEXCOORD8; // light from the ground, sunlight that leaves share
};

struct VolumePixelOutput
{
    float4 Color : SV_Target;
    float Depth : SV_DepthGreaterEqual;
};

float VolumeRandom(uint3 place, uint plant)
{
    uint bits = place.x * 0x8da6b343u ^ place.y * 0xd8163841u ^ place.z * 0xcb1ab31fu ^ plant * 0x9e3779b9u;
    bits = (bits ^ (bits >> 13)) * 0x5bd1e995u;
    bits = (bits ^ (bits >> 15)) * 0x5bd1e995u;
    bits ^= bits >> 14;
    return (bits & 0xffff) / 65536.0;
}

float2 SplitPropPair(float value)
{
    float high = floor(value / 4096);
    return float2(high, value - high * 4096);
}

// PropSkyLight.cs explains the packed constants.
void UnpackPropSky(out float3 up, out float3 ground)
{
    float2 flat = (SplitPropPair(FogDepth.w) - 2047) / 2047;
    up = float3(flat, 1 - abs(flat.x) - abs(flat.y));
    if (up.z < 0)
        up.xy = (1 - abs(flat.yx)) * float2(flat.x < 0 ? -1 : 1, flat.y < 0 ? -1 : 1);
    up = normalize(up);
    float3 root = float3(SplitPropPair(SunDirect.w), SunAmbient.w) / 4095;
    ground = 8 * root * root;
}

// The sides of the bounds that face the eye: up to three, with six vertices each.
VolumeVertex VSPropVolume(uint vertex : SV_VertexID, uint instance : SV_InstanceID)
{
    PropReference reference = PropReferences[instance];
    uint offset = reference.Payload * 32;
    float3 translation = asfloat(PropPayloads.Load3(offset));
    uint2 rotation = PropPayloads.Load2(offset + 12);
    uint packedScale = PropPayloads.Load(offset + 20);
    float scale = asfloat(packedScale);
    int4 packedRotation = int4((int)(rotation.x << 16) >> 16, (int)rotation.x >> 16,
        (int)(rotation.y << 16) >> 16, (int)rotation.y >> 16);
    float4 q = PropPositionQuaternion(packedRotation);
    float4 back = float4(-q.xyz, q.w);

    VolumeVertex output;
    output.Eye = PropPositionLocal(PropFadeEye - reference.CellOffset - translation, 1, back, float3(0, 0, 0), float3(0, 0, 0)) / scale;
    // The lane of the sun holds the route, plus 16 for each metre of an eye light's range, as in Shade of Cube.hlsl.
    float range = floor(SunDirection.w / 16);
    float3 toLight = SunDirection.xyz;
    // An eye light is far away for a volume, so one direction serves the whole plant.
    if (range > 0)
        toLight = normalize(toLight - PropPositionLocal((VolumeMinimum + VolumeMaximum) * 0.5, scale, q, translation, reference.CellOffset));
    output.Sun = PropPositionLocal(toLight, 1, back, float3(0, 0, 0), float3(0, 0, 0));
    output.Up = 0;
    output.Ground = 0;
    if (SunDirection.w - 16 * range > 4)
    {
        float3 up;
        UnpackPropSky(up, output.Ground.rgb);
        output.Ground.a = range > 0 ? 0 : 0.6 * saturate(dot(up, toLight));
        output.Up = PropPositionLocal(up, 1, back, float3(0, 0, 0), float3(0, 0, 0));
    }
    uint rgba = PropPayloads.Load(offset + 24);
    output.Color = Tint * (float4(rgba & 255, (rgba >> 8) & 255, (rgba >> 16) & 255, rgba >> 24) / 255);
    output.Plant = rotation.x * 31 + rotation.y * 17 + packedScale;

    float pixel = max(VolumePixel * distance((VolumeMinimum + VolumeMaximum) * 0.5, output.Eye) / VolumeCellSize, 0.000001);
    output.Level = (uint)clamp(ceil(log2(pixel) - 1 + VolumeRandom(uint3(7, 9, 3), output.Plant)), 0.0, LevelCount - 1);
    // Further away the ragged edges would be finer than the pixels.
    output.Ragged = Raggedness * saturate(0.5 / pixel - 1);

    uint axis = vertex / 6;
    uint corner = vertex % 6;
    bool3 above = output.Eye > VolumeMaximum;
    bool3 faces = or(above, output.Eye < VolumeMinimum);
    bool right = corner == 1 || corner == 2 || corner == 4;
    bool up = corner == 2 || corner >= 4;
    bool3 high = axis == 0 ? bool3(above.x, right, up) : axis == 1 ? bool3(up, above.y, right) : bool3(right, up, above.z);
    output.Surface = select(high, VolumeMaximum, VolumeMinimum);
    // A side that looks away shrinks to a point.
    if (!(axis == 0 ? faces.x : axis == 1 ? faces.y : faces.z)) output.Surface = VolumeMinimum;
    output.Local = PropPositionLocal(output.Surface, scale, q, translation, reference.CellOffset);
    output.Position = PropPositionClip(output.Local, WorldViewProjection);
    return output;
}

float VolumeForm(float3 a, float3 b, float3 squares, float3 mixed)
{
    return dot(a * b, squares) + mixed.x * (a.x * b.y + a.y * b.x) + mixed.y * (a.x * b.z + a.z * b.x) +
        mixed.z * (a.y * b.z + a.z * b.y);
}

#if defined(PROP_SHADOWS)
// ComparePropShadow of Cube.hlsl without the plane of a triangle. The bias replaces it.
float CompareVolumeShadow(Texture2D<float> map, float3 area, float3 local, float bias, float3 right, float3 up)
{
    if (area.z == 0)
        return 1;
    float2 uv = (float2(dot(local, right), dot(local, up)) - area.xy) * area.z * float2(0.5, -0.5) + 0.5;
    float depth = (-dot(local, SunDirection.xyz) - PropShadowStart) * PropShadowInverseDepth;
    if (any(uv < 0) || any(uv >= 1) || depth <= 0)
        return 1;
    depth = min(depth, 1) - bias * PropShadowInverseDepth;
    float2 pixel = uv * 1024 - 0.5;
    float2 base = floor(pixel);
    float2 weight = pixel - base;
    // The gather returns the texels below left, below right, above right and above left. Places outside of the map are lit.
    float4 depths = map.Gather(VolumeSampler, (base + 1) / 1024).wzxy;
    float4 x = base.x + float4(0, 1, 0, 1);
    float4 y = base.y + float4(0, 0, 1, 1);
    float4 inside = step(0, x) * (1 - step(1024, x)) * step(0, y) * (1 - step(1024, y));
    float4 lit = max(step(depth, depths), 1 - inside);
    return dot(lit, float4(1 - weight.x, weight.x, 1 - weight.x, weight.x) * float4((1 - weight.y).xx, weight.yy));
}

// The bands of PropShadowVisibility in Cube.hlsl.
float VolumeShadowVisibility(float3 local, float distance, float bias)
{
    if (distance >= 64)
        return 1;
    float3 right = normalize(cross(abs(SunDirection.y) < 0.95 ? float3(0, 1, 0) : float3(1, 0, 0), -SunDirection.xyz));
    float3 up = cross(-SunDirection.xyz, right);
    float visibility = 1;
    [branch] if (PropNearShadow.z > 0 && (distance < 26 || PropFarShadow.z == 0))
        visibility = CompareVolumeShadow(NearDepth, PropNearShadow, local, bias, right, up);
    [branch] if (PropFarShadow.z > 0 && (distance > 22 || PropNearShadow.z == 0))
    {
        float farVisibility = CompareVolumeShadow(FarDepth, PropFarShadow, local, bias, right, up);
        visibility = PropNearShadow.z > 0 ? lerp(visibility, farVisibility, smoothstep(22, 26, distance)) : farVisibility;
    }
    return lerp(visibility, 1, smoothstep(60, 64, distance));
}
#endif

VolumePixelOutput PSPropVolume(VolumeVertex input)
{
    // The near mesh keeps the other pixels while both are drawn.
    ClipPropFade(input.Position.xy, input.Local);

    float3 away = input.Surface - input.Eye;
    float reach = length(away);
    float3 direction = away / reach;
    // A ray inside a side of a cell has no finite distance to the next side.
    direction = select(abs(direction) < 0.000001, float3(0.000001, 0.000001, 0.000001), direction);
    float3 first = (VolumeMinimum - input.Eye) / direction;
    float3 last = (VolumeMaximum - input.Eye) / direction;
    float3 near = min(first, last);
    float3 far = max(first, last);
    float start = max(0, max(near.x, max(near.y, near.z)));
    float end = min(far.x, min(far.y, far.z));
    if (!(start < end)) discard;

    float size = VolumeCellSize * (1u << input.Level);
    float height = abs(direction.y);
    uint view = height < 0.5 ? 0 : 1;
    float share = saturate((height - (view == 0 ? 0.05 : 0.5)) / (view == 0 ? 0.45 : 0.4));
    float4 fit = lerp(VolumeFits[input.Level * 3 + view], VolumeFits[input.Level * 3 + view + 1], share);
    float3 lights = VolumeLights[input.Level].xyz;
    float lightFit = view == 0 ? lerp(lights.x, lights.y, share) : lerp(lights.y, lights.z, share);

    uint steps = (uint)clamp(ceil((end - start) / size), 1, 96);
    float stride = (end - start) / steps;
    float3 inverse = 1 / (VolumeCells * VolumeCellSize);
    float passes = 1;
    float sum = 0;
    float light = 0;
    float hit = 0;
    float3 color = 0;
    bool sky = any(input.Up != 0);
    float3 more = 0; // light on the other side, height of the seen side, share of leaves
    [loop] for (uint number = 0; number < steps; number++)
    {
        float at = start + (number + 0.5) * stride;
        float3 place = (input.Eye + direction * at - VolumeOrigin) * inverse;
        float4 cover = VolumeCover.SampleLevel(VolumeSampler, place, input.Level);
        float3 depth = cover.xyz * MaximumDepth;
        [branch] if (depth.x + depth.y + depth.z >= EmptyDepth)
        {
            float4 paint = VolumeColor.SampleLevel(VolumeSampler, place, input.Level);
            float2 rest = VolumeLean.SampleLevel(VolumeSampler, place, input.Level);
            float3 lean = (float3(cover.w, paint.w, rest.x) * 255 - 128) / 127;
            // RenderPropVolume.Look explains the terms.
            float3 squares = depth * depth;
            float3 mixed = lean * float3(depth.x * depth.y, depth.x * depth.z, depth.y * depth.z);
            float total = dot(depth, depth);
            float square = VolumeForm(direction, direction, squares, mixed);
            float seen = max(square / total, 0.0001);
            float lit = max(VolumeForm(input.Sun, input.Sun, squares, mixed) / total, 0);
            float both = -VolumeForm(direction, input.Sun, squares, mixed) / total;
            float flat = saturate((3 * (dot(squares, squares) + 2 * dot(mixed, mixed)) / (total * total) - 1) / 2);
            float spread = (0.405 + 0.595 * flat) * max(0, seen * lit - both * both);
            float root = sqrt(both * both + spread);
            float scale = 1 / (sqrt(seen) * (0.866 + 0.134 * flat));
            float sun = 0.5 * (root + both) * scale;

            float part = passes * (1 - exp(-sqrt(max(square, 0)) * fit.w * stride / size));
            passes -= part;
            sum += part;
            hit += part * at;
            color += part * paint.rgb;
            light += part * sun;
            [branch] if (sky)
                more += part * float3(0.5 * (root - both) * scale, -VolumeForm(direction, input.Up, squares, mixed) / total * scale, rest.y);
            if (passes <= OpaqueRest) break;
        }
    }
    if (sum <= 0) discard;
    hit /= sum;
    if (passes > OpaqueRest)
    {
        // Half covered pixels are the edge. One threshold per place, so that the edge stays where it is.
        uint3 place = (uint3)max((input.Eye + direction * hit - VolumeOrigin) / size * 2, 0);
        if (sum <= 0.5 + input.Ragged * (VolumeRandom(place, input.Plant) - 0.5)) discard;
    }

    float3 local = PropFadeEye + (input.Local - PropFadeEye) * (hit / reach);
    float4 clipped = PropPositionClip(local, WorldViewProjection);
    VolumePixelOutput output;
    output.Depth = max(clipped.z / clipped.w, input.Position.z);
    output.Color = float4(color / sum * fit.rgb, 1) * input.Color;
    // The light of Shade in Cube.hlsl. Only the direction of the surface comes from the cells.
    float sunlight = CloudSunlight(local);
#if defined(PROP_SHADOWS)
    // The first surfaces lie in front of this mean and must not shade it.
    float unit = length(input.Local - PropFadeEye) / reach;
    sunlight *= VolumeShadowVisibility(local, clipped.w, 0.1 + ShadowCells * sqrt(size * VolumeCellSize) * unit);
#endif
    if (SunDirection.w <= 0)
        output.Color.rgb *= 1 - CloudShadowLight.rgb * (1 - sunlight);
    else
    {
        float3 direct = SunDirect.rgb * sunlight;
        float range = floor(SunDirection.w / 16);
        if (range > 0)
        {
            float3 toLight = SunDirection.xyz - local;
            direct *= range * range / (range * range + dot(toLight, toLight));
        }
        float front = saturate(light / sum * lightFit);
        [branch] if (sky)
        {
            // PropSkyLight.cs is the CPU reference.
            more /= sum;
            float3 ambient = lerp(input.Ground.rgb, SunAmbient.rgb, 0.5 + 0.5 * more.y);
            float shared = range > 0 ? 0.6 * front : input.Ground.a;
            float3 through = shared + 0.4 * front + float3(0.48, 0.52, 0.20) * ((1 - shared) * saturate(more.x * lightFit));
            output.Color.rgb *= ambient + direct * lerp(front.xxx, through, 1 - (1 - more.z) * output.Color.a);
            output.Color.a = 1;
        }
        else
            output.Color.rgb *= SunAmbient.rgb + direct * front;
    }
    if (FogColorOpacity.a > 0)
    {
        float amount = FogColorOpacity.a * saturate((clipped.w * FogDepth.z - FogDepth.x) * FogDepth.y);
        output.Color.rgb = lerp(output.Color.rgb, FogColorOpacity.rgb, amount);
    }
    return output;
}
