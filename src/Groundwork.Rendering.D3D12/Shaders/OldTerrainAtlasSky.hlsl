#include "OldCube.hlsl"
#include "SkyScatteringAtlas.hlsl"

struct TerrainAtlasVertex
{
    VertexOutput Terrain;
    nointerpolation uint Background : TEXCOORD5;
#if defined(SKY_PREFILTER)
    nointerpolation float4 SkyRadialRadius : TEXCOORD6;
    nointerpolation float4 SkyCameraSolar : TEXCOORD7;
    nointerpolation float4 SkyCameraPath : TEXCOORD8;
    nointerpolation uint4 SkyTangentAndSlice : TEXCOORD9;
#endif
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
#if defined(SKY_PREFILTER)
        // The shared vertex shader also serves the exterior pixel pipeline.
        // The native interior and exterior binders leave a gap at the shell.
        if (dot(EyeOuter.xyz, EyeOuter.xyz) < EyeOuter.w * EyeOuter.w)
        {
            AtlasSkyVertex camera = SkyScatteringAtlasVS(0);
            result.SkyRadialRadius = camera.RadialRadius;
            result.SkyCameraSolar = camera.CameraSolar;
            result.SkyCameraPath = camera.CameraPath;
            result.SkyTangentAndSlice = uint4(asuint(float2(camera.EyeTangent.w, camera.TangentCosine)),
                camera.AtlasSlice);
        }
#endif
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
#if defined(SKY_PREFILTER)
    AtlasSkyVertex camera = (AtlasSkyVertex)0;
    camera.RadialRadius = input.SkyRadialRadius;
    camera.CameraSolar = input.SkyCameraSolar;
    camera.CameraPath = input.SkyCameraPath;
    camera.EyeTangent.w = asfloat(input.SkyTangentAndSlice.x);
    camera.TangentCosine = asfloat(input.SkyTangentAndSlice.y);
    camera.AtlasSlice = input.SkyTangentAndSlice.zw;
    return SkyScatteringAtlasPS(sky, camera, rate);
#else
    return SkyScatteringAtlasPS(sky, rate);
#endif
}
