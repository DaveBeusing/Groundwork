#include "Cube.hlsl"
#include "SkyScatteringAtlas.hlsl"

struct TerrainAtlasVertex
{
    VertexOutput Terrain;
    nointerpolation uint Background : TEXCOORD5;
};

TerrainAtlasVertex TerrainAtlasVS(float3 position : POSITION, float4 color : COLOR, uint normal : NORMAL,
#if defined(TERRAIN_APPEARANCE)
    float3 texels : TEXCOORD0, uint material : TEXCOORD1,
#endif
    uint vertexId : SV_VertexID, out uint rate : SV_ShadingRate)
{
    TerrainAtlasVertex result = (TerrainAtlasVertex)0;
    result.Background = vertexId >= FusedFirstSkyVertex;
    rate = result.Background ? 10u : 0u; // 4x4 upper bound for the sky, 1x1 for terrain.
    if (result.Background)
    {
        SkyVertex sky = SkyVS(vertexId - FusedFirstSkyVertex);
        // Keep terrain's strict depth comparisons, including coplanar geometry.
        // Only the uncovered pixels take the representable depth just below the clear.
        sky.Position.z = asfloat(0x3f7fffffu);
        result.Terrain.Position = sky.Position;
        // The background has no normal. Its screen coordinates use the same
        // perspective-center interpolation as the normal of a terrain primitive.
        result.Terrain.Normal.xy = sky.Screen;
    }
    else
#if defined(TERRAIN_APPEARANCE)
        result.Terrain = VSTerrainAppearance(position, color, normal, texels, material);
#else
        result.Terrain = VSNormals(position, color, normal);
#endif
    return result;
}

[earlydepthstencil]
float4 TerrainAtlasPS(TerrainAtlasVertex input, uint rate : SV_ShadingRate) : SV_Target
{
    [branch] if (!input.Background)
#if defined(TERRAIN_PBR)
#if defined(FUSED_TERRAIN_SHADOW)
        return PSPbrShadowTerrain(input.Terrain);
#else
        return PSPbrTerrain(input.Terrain);
#endif
#elif defined(FUSED_TERRAIN_SHADOW)
        return PSShadow(input.Terrain);
#else
        return PSMain(input.Terrain);
#endif

    SkyVertex sky;
    sky.Position = input.Terrain.Position;
    sky.Screen = input.Terrain.Normal.xy;
    return SkyScatteringAtlasPS(sky, rate);
}
