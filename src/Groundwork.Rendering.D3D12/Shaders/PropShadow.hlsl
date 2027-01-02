// Depth of props in a sunlight shadow map. The positions use the same operations as the drawn props.
#include "PropPosition.hlsli"
#include "PropFade.hlsli"
#if defined(PROP_WIND)
#include "PropWind.hlsli"
#endif

cbuffer PropShadow : register(b0)
{
    row_major float4x4 LightViewProjection;
    float AlphaCutoff;
    float PropShadowComplements; // One for the far mesh of a blended model, otherwise zero.
    float2 PropShadowPadding;
};
struct PropReference
{
    float3 CellOffset;
    uint Payload; // The upper byte holds the part of the prop that a fade or its other mesh hides.
};
ByteAddressBuffer PropPayloads : register(t2);
StructuredBuffer<PropReference> PropReferences : register(t3);

struct PropShadowVertex
{
    float4 Position : SV_Position;
    nointerpolation float Hidden : HIDDEN;
#if defined(PROP_SHADOW_MASK)
    float2 Uv : TEXCOORD0;
#endif
};

PropShadowVertex VSPropShadow(float3 position : POSITION,
#if defined(PROP_SHADOW_MASK)
    float2 uv : TEXCOORD0,
#endif
#if defined(PROP_WIND)
    uint4 wind : WIND,
#endif
    uint instance : SV_InstanceID)
{
    PropReference reference = PropReferences[instance];
    uint offset = (reference.Payload & 0xffffff) * 32;
    uint2 rotation = PropPayloads.Load2(offset + 12);
    int4 packedRotation = int4((int)(rotation.x << 16) >> 16, (int)rotation.x >> 16,
        (int)(rotation.y << 16) >> 16, (int)rotation.y >> 16);
#if defined(PROP_WIND)
    position = PropWindPosition(position, wind, asfloat(PropPayloads.Load3(offset)), reference.CellOffset,
        PropPositionQuaternion(packedRotation));
#endif
    precise float3 local = PropPositionLocal(position, asfloat(PropPayloads.Load(offset + 20)),
        PropPositionQuaternion(packedRotation), asfloat(PropPayloads.Load3(offset)), reference.CellOffset);
    PropShadowVertex output;
    output.Position = PropPositionClip(local, LightViewProjection);
    output.Hidden = (reference.Payload >> 24) / 255.0;
#if defined(PROP_SHADOW_MASK)
    output.Uv = uv;
#endif
    return output;
}

#if defined(PROP_SHADOW_MASK)
Texture2D<float4> PropBaseColor : register(t4);
SamplerState PropSampler : register(s0);
#endif

void PSPropShadow(PropShadowVertex input)
{
#if defined(PROP_SHADOW_MASK)
    clip(PropBaseColor.Sample(PropSampler, input.Uv).a - AlphaCutoff);
#endif
    // The dissolve of PropFade.hlsli in shadow texels. The filter of the receiver turns it into a lighter shadow.
    // The far mesh of a blended model keeps the highest thresholds and any other mesh the lowest, so a blended prop leaves no gap.
    float threshold = PropFadeThreshold(input.Position.xy);
    clip((PropShadowComplements != 0 ? threshold >= input.Hidden : 1 - input.Hidden > threshold) ? 1 : -1);
}
