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
#elif defined(PROP_SHADOW_LEAVES)
    float2 Uv : TEXCOORD0;
    nointerpolation float Leaf : LEAF; // Number of the outline, or less than zero for wood.
#endif
};

PropShadowVertex VSPropShadow(float3 position : POSITION,
#if defined(PROP_SHADOW_MASK)
    float2 uv : TEXCOORD0,
#elif defined(PROP_SHADOW_LEAVES)
    float2 uv : TEXCOORD0, float4 color : COLOR, float textures : TANGENT,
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
#elif defined(PROP_SHADOW_LEAVES)
    output.Uv = uv;
    output.Leaf = 255 * color.a < 128.5 ? floor((abs(textures) + 0.5) / 16) - 1 : -1;
#endif
    return output;
}

#if defined(PROP_SHADOW_MASK)
Texture2D<float4> PropBaseColor : register(t4);
SamplerState PropSampler : register(s0);
#elif defined(PROP_SHADOW_LEAVES)
Texture2DArray<float4> LeafLayers : register(t4);
SamplerState LeafSampler : register(s1);
#endif

void PSPropShadow(PropShadowVertex input)
{
#if defined(PROP_SHADOW_MASK)
    clip(PropBaseColor.Sample(PropSampler, input.Uv).a - AlphaCutoff);
#elif defined(PROP_SHADOW_LEAVES)
    float outline = LeafLayers.Sample(LeafSampler, float3(input.Uv, max(input.Leaf, 0))).a;
    clip(input.Leaf < 0 ? 1 : 255 * outline - 127.5);
#endif
    // The dissolve of PropFade.hlsli in shadow texels. The filter of the receiver turns it into a lighter shadow.
    // The far mesh of a blended model keeps the highest thresholds and any other mesh the lowest, so a blended prop leaves no gap.
    float threshold = PropFadeThreshold(input.Position.xy);
    clip((PropShadowComplements != 0 ? threshold >= input.Hidden : 1 - input.Hidden > threshold) ? 1 : -1);
}
