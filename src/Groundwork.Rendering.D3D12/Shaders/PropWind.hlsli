#ifndef GROUNDWORK_PROP_WIND
#define GROUNDWORK_PROP_WIND
// Sway of the trunk, bend of the branches and flutter of the leaves. PropWind.cs is the reference and has the same operations
// in the same order. Color and shadow maps include this file, so a plant and its shadow move together.
cbuffer PropWind : register(b4)
{
    float3 WindDirection;
    float WindStrength;
    float4 WindGust;
    float3 WindEye;
    float WindFadeEnd;
    float WindFadeScale;
    float WindInverseHeight;
    float WindRootScale;
    float WindSwayPhase;
    float WindBranchPhase;
    float WindLeafPhase;
    float WindTrunkBend;
    float WindBranchBend;
    float3 WindPadding;
    float WindLeafBend;
};

static const float4 WindWaves = float4(0.012284, 0.0094647, 0.0069560, 0.0051093);
static const float4 WindWaveX = WindWaves * float4(1, -1, -1, 1);
static const float4 WindWaveY = WindWaves * float4(1, 1, -1, -1);
static const float4 WindWaveZ = WindWaves * float4(1, -1, 1, -1);

float4 PropWindWave(float4 phase)
{
    float4 part = abs(2 * frac(phase) - 1);
    return part * part * (6 - 4 * part) - 1;
}

float3 PropWindTurn(float3 turn, float3 arm)
{
    float square = dot(turn, turn);
    float3 side = cross(turn, arm);
    return side * (1 - square * (1 / 6.0 - square * (1 / 120.0 - square * (1 / 5040.0)))) +
        cross(turn, side) * (0.5 - square * (1 / 24.0 - square * (1 / 720.0 - square * (1 / 40320.0))));
}

float2 PropWindPair(uint value)
{
    return float2((int)(value << 16) >> 16, (int)value >> 16) * WindRootScale;
}

float3 PropWindPosition(float3 position, uint4 weights, float3 translation, float3 cellOffset, float4 rotation)
{
    float2 rootXY = PropWindPair(weights.x), rootZLeafX = PropWindPair(weights.y), leafYZ = PropWindPair(weights.z);
    float3 root = float3(rootXY, rootZLeafX.x), leaf = float3(rootZLeafX.y, leafYZ);
    float3 bough = float3((int)(weights.w << 24) >> 24, (int)(weights.w << 16) >> 24, (int)(weights.w << 8) >> 24) / 127.0;
    float flexibility = (weights.w >> 24) / 127.0;
    float3 place = translation + cellOffset;
    float calm = saturate((WindFadeEnd - distance(place, WindEye)) * WindFadeScale);
    float gust = saturate(0.5 + 0.25 * dot(PropWindWave(WindGust + WindWaveX * place.x + WindWaveY * place.y + WindWaveZ * place.z), 1));
    float strength = WindStrength * calm * (0.25 + 0.75 * gust);

    float3 along = WindDirection + 2 * cross(-rotation.xyz, cross(-rotation.xyz, WindDirection) + rotation.w * WindDirection);
    along.y = 0;

    float plant = dot(translation, float3(0.7549, 0.5698, 0.4302));
    float limb = plant + dot(root, float3(1.3247, 2.1479, 1.7549)) + dot(bough, float3(0.8192, 0.6710, 0.5497));
    float blade = plant + dot(leaf, float3(3.2361, 2.6180, 4.2361));
    float4 swing = PropWindWave(float4(WindSwayPhase + plant, WindBranchPhase + limb, WindBranchPhase + limb + 0.31, WindLeafPhase + blade));
    float4 flutter = PropWindWave(float4(WindLeafPhase + blade + 0.37, WindLeafPhase + blade + 0.71, 0, 0));

    float3 moved = position + PropWindTurn(float3(swing.w, flutter.xy) * (0.5773 * WindLeafBend * strength), position - leaf);
    float3 lean = cross(bough, along) * (0.5 + 0.3 * swing.y) + float3(bough.z, 0, -bough.x) * (0.2 * swing.z);
    moved += PropWindTurn(lean * (flexibility * WindBranchBend * strength), moved - root);

    float height = max(flexibility > 0 ? root.y : position.y, 0);
    float turn = WindTrunkBend * strength * (0.65 + 0.35 * swing.x) * height * WindInverseHeight;
    float3 axis = float3(along.z, 0, -along.x) * turn;
    float square = dot(axis, axis);
    float3 arc = along * (height * turn * (0.5 - square * (1 / 24.0 - square * (1 / 720.0)))) -
        float3(0, height * square * (1 / 6.0 - square * (1 / 120.0 - square * (1 / 5040.0))), 0);
    return moved + arc + PropWindTurn(axis, moved - float3(0, height, 0));
}
#endif
