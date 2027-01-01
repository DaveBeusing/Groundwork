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

struct PropReference
{
    float3 CellOffset;
    uint Payload;
};
ByteAddressBuffer PropPayloads : register(t2);
StructuredBuffer<PropReference> PropReferences : register(t3);
Texture3D<float4> VolumeCover : register(t4); // optical depth along x, y and z, lean between x and y
Texture3D<float4> VolumeColor : register(t5); // linear color, lean between x and z
Texture3D<float> VolumeLean : register(t6);   // lean between y and z
SamplerState VolumeSampler : register(s0);

#include "PropPosition.hlsli"
#include "CloudShadow.hlsli"
#define PROP_FADE
#include "PropFade.hlsli"

static const float MaximumDepth = 6.25;
static const float EmptyDepth = 0.01;
static const float OpaqueRest = 0.03;
static const float Raggedness = 0.6;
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
    output.Sun = PropPositionLocal(SunDirection.xyz, 1, back, float3(0, 0, 0), float3(0, 0, 0));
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
    [loop] for (uint number = 0; number < steps; number++)
    {
        float at = start + (number + 0.5) * stride;
        float3 place = (input.Eye + direction * at - VolumeOrigin) * inverse;
        float4 cover = VolumeCover.SampleLevel(VolumeSampler, place, input.Level);
        float3 depth = cover.xyz * MaximumDepth;
        [branch] if (depth.x + depth.y + depth.z >= EmptyDepth)
        {
            float4 paint = VolumeColor.SampleLevel(VolumeSampler, place, input.Level);
            float3 lean = (float3(cover.w, paint.w, VolumeLean.SampleLevel(VolumeSampler, place, input.Level)) * 255 - 128) / 127;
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
            float sun = 0.5 * (both + sqrt(both * both + spread)) / (sqrt(seen) * (0.866 + 0.134 * flat));

            float part = passes * (1 - exp(-sqrt(max(square, 0)) * fit.w * stride / size));
            passes -= part;
            sum += part;
            hit += part * at;
            color += part * paint.rgb;
            light += part * sun;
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
    if (SunDirection.w <= 0)
        output.Color.rgb *= 1 - CloudShadowLight.rgb * (1 - sunlight);
    else
        output.Color.rgb *= SunAmbient.rgb + SunDirect.rgb * (saturate(light / sum * lightFit) * sunlight);
    if (FogColorOpacity.a > 0)
    {
        float amount = FogColorOpacity.a * saturate((clipped.w * FogDepth.z - FogDepth.x) * FogDepth.y);
        output.Color.rgb = lerp(output.Color.rgb, FogColorOpacity.rgb, amount);
    }
    return output;
}
