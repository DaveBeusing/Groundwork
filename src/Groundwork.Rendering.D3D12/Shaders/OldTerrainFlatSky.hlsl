#define FLAT_TERRAIN_SKY
#include "OldCube.hlsl"

struct FlatTerrainVertex
{
    VertexOutput Terrain;
    nointerpolation uint Background : TEXCOORD5;
};

FlatTerrainVertex TerrainFlatVS(float3 position : POSITION, float4 color : COLOR, uint normal : NORMAL,
    uint vertexId : SV_VertexID)
{
    FlatTerrainVertex result = (FlatTerrainVertex)0;
    result.Background = vertexId >= FlatFirstSkyVertex;
    if (result.Background)
    {
        uint corner = vertexId - FlatFirstSkyVertex;
        float2 cornerOffset = float2(corner == 2u ? 2.f : 0.f, corner == 1u ? 2.f : 0.f);
        result.Terrain.Position = float4(FlatBackgroundClip.xy + cornerOffset * FlatBackgroundClip.zw,
            asfloat(0x3f7fffffu), 1);
    }
    else
        result.Terrain = VSNormals(position, color, normal);
    return result;
}

[earlydepthstencil]
float4 TerrainFlatPS(FlatTerrainVertex input) : SV_Target
{
    [branch] if (!input.Background)
        return PSMain(input.Terrain);
    return float4(1, 0, 1, 1);
}
