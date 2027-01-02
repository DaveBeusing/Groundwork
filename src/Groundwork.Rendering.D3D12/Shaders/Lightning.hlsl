// Bolts, and the light of their flashes on the ground. LightningBolt is the CPU reference.
struct LightningPoint
{
    float3 Place;
    float Width;
    float3 Along;
    float Light;
};
cbuffer LightningDraw : register(b1)
{
    float3 Radiance;
    uint First;
};
StructuredBuffer<LightningPoint> Points : register(t0);
Texture2D<float> SceneDepth : register(t1);
#define LIGHTNING_DEPTH SceneDepth
#define LIGHTNING_REGISTER b0
#include "LightningGround.hlsli"

// The ribbon is wider than the channel and leaves room for a faint glow.
static const float Halo = 6;

struct BoltVertex
{
    float4 Position : SV_Position;
    float Across : TEXCOORD0;
    float Depth : TEXCOORD1;
    float Light : TEXCOORD3;
};

// One quad for each pair of corners. Neighbours share their side, so the joints neither gap nor overlap.
BoltVertex BoltVS(uint corner : SV_VertexID, uint instance : SV_InstanceID)
{
    BoltVertex vertex = (BoltVertex)0;
    LightningPoint start = Points[First + instance];
    if (start.Light < 0)
        return vertex;
    LightningPoint here = start;
    if ((corner & 1) != 0)
        here = Points[First + instance + 1];
    float side = (corner & 2) != 0 ? 1 : -1;
    float depth = dot(here.Place, LightningForward);
    float width = max(here.Width, 1.5 * LightningPixelTangent * max(depth, 0));
    float3 across = cross(here.Place, here.Along);
    across /= max(length(across), 1e-6);
    vertex.Position = mul(float4(here.Place + across * (side * 0.5 * Halo * width), 1), LightningToClip);
    // A bolt can strike beyond the far plane, and nothing else reads this value.
    vertex.Position.z = 0.5 * vertex.Position.w;
    vertex.Across = side;
    vertex.Depth = depth;
    vertex.Light = abs(here.Light) * here.Width / width;
    return vertex;
}

float4 BoltPS(BoltVertex input) : SV_Target
{
    float depth = SceneDepth.Load(int3(input.Position.xy, 0));
    // The bolt ends in the ground, which may hide its last centimetres.
    if (depth < 1 && LightningDistance(depth) < input.Depth - 0.5)
        discard;
    float place = input.Across * Halo;
    float glow = 1 - input.Across * input.Across;
    float fog = LightningFogOpacity * saturate((input.Depth - LightningFogStart) * LightningFogScale);
    return float4(Radiance * (input.Light * (1 - fog) * (exp(-place * place) + 0.02 * glow * glow)), 0);
}

float4 GlowVS(uint id : SV_VertexID) : SV_Position
{
    return float4(id == 1 ? 3 : -1, id == 2 ? 3 : -1, 0, 1);
}

// The blending multiplies the image with this, plus one.
float4 Glow(float4 position)
{
    float depth = SceneDepth.Load(int3(position.xy, 0));
    if (depth >= 1)
        discard;
    return float4(LightningGain((int2)position.xy), 0);
}

#if defined(LIGHTNING_BOTH)
struct GlowImages
{
    float4 First : SV_Target0;
    float4 Second : SV_Target1;
};
GlowImages GlowPS(float4 position : SV_Position)
{
    GlowImages images;
    images.First = images.Second = Glow(position);
    return images;
}
#else
float4 GlowPS(float4 position : SV_Position) : SV_Target { return Glow(position); }
#endif
