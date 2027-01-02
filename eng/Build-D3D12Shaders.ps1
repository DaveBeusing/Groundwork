param(
    [Parameter(Mandatory)][string]$OutputDirectory,
    [string]$DxcPackagePath,
    [switch]$VerifyDeterminism
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

if (-not $IsWindows -or [Runtime.InteropServices.RuntimeInformation]::ProcessArchitecture -ne 'X64') {
    throw 'The Groundwork D3D12 shader build requires Windows x64 PowerShell.'
}

$packageId = 'Microsoft.Direct3D.DXC'
$packageVersion = '1.9.2609.5'
$packageName = "microsoft.direct3d.dxc.$packageVersion.nupkg"
$expectedHash = '73CFA082245918C2CC1EC6740250EB7377E83A757B3B3A3E16E0D71535BFBFC3'
$source = Join-Path $PSScriptRoot '../src/Groundwork.Rendering.D3D12/Shaders'
$output = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory)
$commonFlags = @('-HV', '2021', '-O3', '-WX', '-Zpr')
$fusedTerrainShaderDefines = @('-D', 'FUSED_TERRAIN_SKY=1', '-D', 'TWILIGHT_PREVIEW=1',
    '-D', 'SKY_SCATTERING_ATLAS=1', '-D', 'SKY_ADAPTIVE_RATE_PIXEL=1')
$cloudNoiseDefines = @('-D', 'VOLUME_OPTICAL_SKY=1', '-D', 'VOLUME_CLOUD_OPTICS=1', '-D', 'TWILIGHT_PREVIEW=1', '-D', 'LAYERED_CLOUDS=1')
$shaders = @(
    @{ EntryPoint = 'PSPropsMaterial'; Profile = 'ps_6_0'; Output = 'Old.PropsMaterial.ps.dxil'; Source = 'OldCube.hlsl'; Defines = @('-D', 'PROP_MATERIALS=1') },
    @{ EntryPoint = 'PSPropsMaterialMipTail'; Profile = 'ps_6_0'; Output = 'Old.PropsMaterialMipTail.ps.dxil'; Source = 'OldCube.hlsl'; Defines = @('-D', 'PROP_MATERIALS=1') },
    @{ EntryPoint = 'PSPropsMaterial'; Profile = 'ps_6_0'; Output = 'Old.PropsMaterialFade.ps.dxil'; Source = 'OldCube.hlsl'; Defines = @('-D', 'PROP_MATERIALS=1', '-D', 'PROP_FADE=1') },
    @{ EntryPoint = 'PSPropsMaterialMipTail'; Profile = 'ps_6_0'; Output = 'Old.PropsMaterialMipTailFade.ps.dxil'; Source = 'OldCube.hlsl'; Defines = @('-D', 'PROP_MATERIALS=1', '-D', 'PROP_FADE=1') },
    @{ EntryPoint = 'PSPropsFade'; Profile = 'ps_6_0'; Output = 'Old.PropsFade.ps.dxil'; Source = 'OldCube.hlsl'; Defines = @('-D', 'PROP_FADE=1', '-D', 'NO_GROUND_SNOW=1') },
    @{ EntryPoint = 'PSMain'; Profile = 'ps_6_0'; Output = 'Old.PropsShadowed.ps.dxil'; Source = 'OldCube.hlsl'; Defines = @('-D', 'PROP_SHADOWS=1', '-D', 'NO_GROUND_SNOW=1') },
    @{ EntryPoint = 'PSPropsFade'; Profile = 'ps_6_0'; Output = 'Old.PropsShadowedFade.ps.dxil'; Source = 'OldCube.hlsl'; Defines = @('-D', 'PROP_SHADOWS=1', '-D', 'PROP_FADE=1', '-D', 'NO_GROUND_SNOW=1') },
    @{ EntryPoint = 'PSPropsSurface'; Profile = 'ps_6_0'; Output = 'Old.PropsSurface.ps.dxil'; Source = 'OldCube.hlsl'; Defines = @('-D', 'PROP_SURFACE=1', '-D', 'NO_GROUND_SNOW=1') },
    @{ EntryPoint = 'PSPropsSurface'; Profile = 'ps_6_0'; Output = 'Old.PropsSurfaceFade.ps.dxil'; Source = 'OldCube.hlsl'; Defines = @('-D', 'PROP_SURFACE=1', '-D', 'PROP_FADE=1', '-D', 'NO_GROUND_SNOW=1') },
    @{ EntryPoint = 'PSPropsSurface'; Profile = 'ps_6_0'; Output = 'Old.PropsSurfaceShadowed.ps.dxil'; Source = 'OldCube.hlsl'; Defines = @('-D', 'PROP_SURFACE=1', '-D', 'PROP_SHADOWS=1', '-D', 'NO_GROUND_SNOW=1') },
    @{ EntryPoint = 'PSPropsSurface'; Profile = 'ps_6_0'; Output = 'Old.PropsSurfaceShadowedFade.ps.dxil'; Source = 'OldCube.hlsl'; Defines = @('-D', 'PROP_SURFACE=1', '-D', 'PROP_SHADOWS=1', '-D', 'PROP_FADE=1', '-D', 'NO_GROUND_SNOW=1') },
    @{ EntryPoint = 'PSPropsSurface'; Profile = 'ps_6_0'; Output = 'Old.PropsLeaves.ps.dxil'; Source = 'OldCube.hlsl'; Defines = @('-D', 'PROP_SURFACE=1', '-D', 'PROP_LEAVES=1', '-D', 'NO_GROUND_SNOW=1') },
    @{ EntryPoint = 'PSPropsSurface'; Profile = 'ps_6_0'; Output = 'Old.PropsLeavesFade.ps.dxil'; Source = 'OldCube.hlsl'; Defines = @('-D', 'PROP_SURFACE=1', '-D', 'PROP_LEAVES=1', '-D', 'PROP_FADE=1', '-D', 'NO_GROUND_SNOW=1') },
    @{ EntryPoint = 'PSPropsSurface'; Profile = 'ps_6_0'; Output = 'Old.PropsLeavesShadowed.ps.dxil'; Source = 'OldCube.hlsl'; Defines = @('-D', 'PROP_SURFACE=1', '-D', 'PROP_LEAVES=1', '-D', 'PROP_SHADOWS=1', '-D', 'NO_GROUND_SNOW=1') },
    @{ EntryPoint = 'PSPropsSurface'; Profile = 'ps_6_0'; Output = 'Old.PropsLeavesShadowedFade.ps.dxil'; Source = 'OldCube.hlsl'; Defines = @('-D', 'PROP_SURFACE=1', '-D', 'PROP_LEAVES=1', '-D', 'PROP_SHADOWS=1', '-D', 'PROP_FADE=1', '-D', 'NO_GROUND_SNOW=1') },
    @{ EntryPoint = 'PSMain'; Profile = 'ps_6_0'; Output = 'Old.PropsColor.ps.dxil'; Source = 'OldCube.hlsl'; Defines = @('-D', 'NO_GROUND_SNOW=1') },
    @{ EntryPoint = 'PSShadow'; Profile = 'ps_6_0'; Output = 'Old.ShadowTerrain.ps.dxil'; Source = 'OldCube.hlsl' },
    @{ EntryPoint = 'PSTexture'; Profile = 'ps_6_0'; Output = 'Old.TextureTerrain.ps.dxil'; Source = 'OldCube.hlsl' },
    @{ EntryPoint = 'PSShadowTexture'; Profile = 'ps_6_0'; Output = 'Old.TextureShadowTerrain.ps.dxil'; Source = 'OldCube.hlsl' },
    @{ EntryPoint = 'PSPbrTerrain'; Profile = 'ps_6_0'; Output = 'Old.PbrTerrain.ps.dxil'; Source = 'OldCube.hlsl'; Defines = @('-D', 'TERRAIN_PBR=1') },
    @{ EntryPoint = 'PSPbrShadowTerrain'; Profile = 'ps_6_0'; Output = 'Old.PbrShadowTerrain.ps.dxil'; Source = 'OldCube.hlsl'; Defines = @('-D', 'TERRAIN_PBR=1') },
    @{ EntryPoint = 'PSPbrTerrain'; Profile = 'ps_6_0'; Output = 'Old.TerrainAppearance.ps.dxil'; Source = 'OldCube.hlsl'; Defines = @('-D', 'TERRAIN_PBR=1', '-D', 'TERRAIN_APPEARANCE=1') },
    @{ EntryPoint = 'PSPbrShadowTerrain'; Profile = 'ps_6_0'; Output = 'Old.TerrainAppearanceShadow.ps.dxil'; Source = 'OldCube.hlsl'; Defines = @('-D', 'TERRAIN_PBR=1', '-D', 'TERRAIN_APPEARANCE=1') },
    @{ EntryPoint = 'PSMain'; Profile = 'ps_6_0'; Output = 'Old.Cube.ps.dxil'; Source = 'OldCube.hlsl' },
    @{ EntryPoint = 'TerrainAtlasPS'; Profile = 'ps_6_4'; Output = 'Old.Preview.TerrainAtlasSky.ps.dxil'; Source = 'OldTerrainAtlasSky.hlsl'; Defines = @('-D', 'FUSED_TERRAIN_SKY=1', '-D', 'TWILIGHT_PREVIEW=1', '-D', 'SKY_SCATTERING_ATLAS=1', '-D', 'SKY_PREFILTER=1', '-D', 'SKY_ADAPTIVE_RATE_PIXEL=1') },
    @{ EntryPoint = 'TerrainFlatPS'; Profile = 'ps_6_0'; Output = 'Old.Preview.TerrainFlatSky.ps.dxil'; Source = 'OldTerrainFlatSky.hlsl' },
    @{ EntryPoint = 'TerrainAtlasPS'; Profile = 'ps_6_4'; Output = 'Old.Preview.TerrainExteriorSky.ps.dxil'; Source = 'OldTerrainAtlasSky.hlsl'; Defines = @('-D', 'FUSED_TERRAIN_SKY=1', '-D', 'TWILIGHT_PREVIEW=1', '-D', 'SKY_SCATTERING_ATLAS=1', '-D', 'SKY_EXTERIOR_PREFILTER=1', '-D', 'SKY_ADAPTIVE_RATE_PIXEL=1') },
    @{ EntryPoint = 'TerrainAtlasPS'; Profile = 'ps_6_4'; Output = 'Old.Preview.TerrainAtlasShadowSky.ps.dxil'; Source = 'OldTerrainAtlasSky.hlsl'; Defines = $fusedTerrainShaderDefines + @('-D', 'SKY_PREFILTER=1', '-D', 'FUSED_TERRAIN_SHADOW=1') },
    @{ EntryPoint = 'TerrainAtlasPS'; Profile = 'ps_6_4'; Output = 'Old.Preview.TerrainAtlasAppearanceSky.ps.dxil'; Source = 'OldTerrainAtlasSky.hlsl'; Defines = $fusedTerrainShaderDefines + @('-D', 'SKY_PREFILTER=1', '-D', 'TERRAIN_PBR=1', '-D', 'TERRAIN_APPEARANCE=1', '-D', 'FUSED_SKY_CHART_QUADS=1', '-D', 'SKY_FALLBACK_ATLAS=1') },
    @{ EntryPoint = 'TerrainAtlasPS'; Profile = 'ps_6_4'; Output = 'Old.Preview.TerrainAtlasAppearanceFilteredSky.ps.dxil'; Source = 'OldTerrainAtlasSky.hlsl'; Defines = $fusedTerrainShaderDefines + @('-D', 'SKY_PREFILTER=1', '-D', 'TERRAIN_PBR=1', '-D', 'TERRAIN_APPEARANCE=1', '-D', 'TERRAIN_FILTERED=1', '-D', 'FUSED_SKY_CHART_QUADS=1', '-D', 'SKY_FALLBACK_ATLAS=1') },
    @{ EntryPoint = 'TerrainAtlasPS'; Profile = 'ps_6_4'; Output = 'Old.Preview.TerrainAtlasAppearanceShadowSky.ps.dxil'; Source = 'OldTerrainAtlasSky.hlsl'; Defines = $fusedTerrainShaderDefines + @('-D', 'SKY_PREFILTER=1', '-D', 'TERRAIN_PBR=1', '-D', 'TERRAIN_APPEARANCE=1', '-D', 'FUSED_TERRAIN_SHADOW=1') },
    @{ EntryPoint = 'TerrainAtlasPS'; Profile = 'ps_6_4'; Output = 'Old.Preview.TerrainAtlasAppearanceFilteredShadowSky.ps.dxil'; Source = 'OldTerrainAtlasSky.hlsl'; Defines = $fusedTerrainShaderDefines + @('-D', 'SKY_PREFILTER=1', '-D', 'TERRAIN_PBR=1', '-D', 'TERRAIN_APPEARANCE=1', '-D', 'TERRAIN_FILTERED=1', '-D', 'FUSED_TERRAIN_SHADOW=1') },
    @{ EntryPoint = 'TerrainAtlasPS'; Profile = 'ps_6_4'; Output = 'Old.Preview.TerrainAtlasPbrSky.ps.dxil'; Source = 'OldTerrainAtlasSky.hlsl'; Defines = $fusedTerrainShaderDefines + @('-D', 'SKY_PREFILTER=1', '-D', 'TERRAIN_PBR=1') },
    @{ EntryPoint = 'TerrainAtlasPS'; Profile = 'ps_6_4'; Output = 'Old.Preview.TerrainAtlasPbrShadowSky.ps.dxil'; Source = 'OldTerrainAtlasSky.hlsl'; Defines = $fusedTerrainShaderDefines + @('-D', 'SKY_PREFILTER=1', '-D', 'TERRAIN_PBR=1', '-D', 'FUSED_TERRAIN_SHADOW=1') },
    @{ EntryPoint = 'TerrainAtlasPS'; Profile = 'ps_6_4'; Output = 'Old.Preview.TerrainExteriorShadowSky.ps.dxil'; Source = 'OldTerrainAtlasSky.hlsl'; Defines = $fusedTerrainShaderDefines + @('-D', 'SKY_EXTERIOR_PREFILTER=1', '-D', 'FUSED_TERRAIN_SHADOW=1') },
    @{ EntryPoint = 'TerrainAtlasPS'; Profile = 'ps_6_4'; Output = 'Old.Preview.TerrainExteriorAppearanceSky.ps.dxil'; Source = 'OldTerrainAtlasSky.hlsl'; Defines = $fusedTerrainShaderDefines + @('-D', 'SKY_EXTERIOR_PREFILTER=1', '-D', 'TERRAIN_PBR=1', '-D', 'TERRAIN_APPEARANCE=1') },
    @{ EntryPoint = 'TerrainAtlasPS'; Profile = 'ps_6_4'; Output = 'Old.Preview.TerrainExteriorAppearanceFilteredSky.ps.dxil'; Source = 'OldTerrainAtlasSky.hlsl'; Defines = $fusedTerrainShaderDefines + @('-D', 'SKY_EXTERIOR_PREFILTER=1', '-D', 'TERRAIN_PBR=1', '-D', 'TERRAIN_APPEARANCE=1', '-D', 'TERRAIN_FILTERED=1') },
    @{ EntryPoint = 'TerrainAtlasPS'; Profile = 'ps_6_4'; Output = 'Old.Preview.TerrainExteriorAppearanceShadowSky.ps.dxil'; Source = 'OldTerrainAtlasSky.hlsl'; Defines = $fusedTerrainShaderDefines + @('-D', 'SKY_EXTERIOR_PREFILTER=1', '-D', 'TERRAIN_PBR=1', '-D', 'TERRAIN_APPEARANCE=1', '-D', 'FUSED_TERRAIN_SHADOW=1') },
    @{ EntryPoint = 'TerrainAtlasPS'; Profile = 'ps_6_4'; Output = 'Old.Preview.TerrainExteriorAppearanceFilteredShadowSky.ps.dxil'; Source = 'OldTerrainAtlasSky.hlsl'; Defines = $fusedTerrainShaderDefines + @('-D', 'SKY_EXTERIOR_PREFILTER=1', '-D', 'TERRAIN_PBR=1', '-D', 'TERRAIN_APPEARANCE=1', '-D', 'TERRAIN_FILTERED=1', '-D', 'FUSED_TERRAIN_SHADOW=1') },
    @{ EntryPoint = 'TerrainAtlasPS'; Profile = 'ps_6_4'; Output = 'Old.Preview.TerrainExteriorPbrSky.ps.dxil'; Source = 'OldTerrainAtlasSky.hlsl'; Defines = $fusedTerrainShaderDefines + @('-D', 'SKY_EXTERIOR_PREFILTER=1', '-D', 'TERRAIN_PBR=1') },
    @{ EntryPoint = 'TerrainAtlasPS'; Profile = 'ps_6_4'; Output = 'Old.Preview.TerrainExteriorPbrShadowSky.ps.dxil'; Source = 'OldTerrainAtlasSky.hlsl'; Defines = $fusedTerrainShaderDefines + @('-D', 'SKY_EXTERIOR_PREFILTER=1', '-D', 'TERRAIN_PBR=1', '-D', 'FUSED_TERRAIN_SHADOW=1') },
    @{ EntryPoint = 'PSPbrTerrain'; Profile = 'ps_6_0'; Output = 'Old.Preview.PbrTerrain.ps.dxil'; Source = 'OldCube.hlsl'; Defines = @('-D', 'TWILIGHT_PREVIEW=1', '-D', 'TERRAIN_PBR=1') },
    @{ EntryPoint = 'PSPbrShadowTerrain'; Profile = 'ps_6_0'; Output = 'Old.Preview.PbrShadowTerrain.ps.dxil'; Source = 'OldCube.hlsl'; Defines = @('-D', 'TWILIGHT_PREVIEW=1', '-D', 'TERRAIN_PBR=1') },
    @{ EntryPoint = 'PSPbrTerrain'; Profile = 'ps_6_0'; Output = 'Old.Preview.TerrainAppearance.ps.dxil'; Source = 'OldCube.hlsl'; Defines = @('-D', 'TWILIGHT_PREVIEW=1', '-D', 'TERRAIN_PBR=1', '-D', 'TERRAIN_APPEARANCE=1') },
    @{ EntryPoint = 'PSPbrTerrain'; Profile = 'ps_6_0'; Output = 'Old.TerrainAppearanceFiltered.ps.dxil'; Source = 'OldCube.hlsl'; Defines = @('-D', 'TWILIGHT_PREVIEW=1', '-D', 'TERRAIN_PBR=1', '-D', 'TERRAIN_APPEARANCE=1', '-D', 'TERRAIN_FILTERED=1') },
    @{ EntryPoint = 'PSPbrTerrain'; Profile = 'ps_6_0'; Output = 'Old.Preview.TerrainAppearanceSingleAxis.ps.dxil'; Source = 'OldCube.hlsl'; Defines = @('-D', 'TWILIGHT_PREVIEW=1', '-D', 'TERRAIN_PBR=1', '-D', 'TERRAIN_APPEARANCE=1', '-D', 'TERRAIN_SINGLE_AXIS=1') },
    @{ EntryPoint = 'PSPbrShadowTerrain'; Profile = 'ps_6_0'; Output = 'Old.Preview.TerrainAppearanceShadow.ps.dxil'; Source = 'OldCube.hlsl'; Defines = @('-D', 'TWILIGHT_PREVIEW=1', '-D', 'TERRAIN_PBR=1', '-D', 'TERRAIN_APPEARANCE=1') },
    @{ EntryPoint = 'PSPbrShadowTerrain'; Profile = 'ps_6_0'; Output = 'Old.TerrainAppearanceFilteredShadow.ps.dxil'; Source = 'OldCube.hlsl'; Defines = @('-D', 'TWILIGHT_PREVIEW=1', '-D', 'TERRAIN_PBR=1', '-D', 'TERRAIN_APPEARANCE=1', '-D', 'TERRAIN_FILTERED=1') },
    @{ EntryPoint = 'OpticalPS'; Profile = 'ps_6_0'; Output = 'Optical.ps.dxil'; Source = 'Optical.hlsl' },
    @{ EntryPoint = 'OpticalPS'; Profile = 'ps_6_0'; Output = 'VolumeOptical.ps.dxil'; Source = 'Optical.hlsl'; Defines = @('-D', 'VOLUME_OPTICAL_SKY=1', '-D', 'TWILIGHT_PREVIEW=1') },
    @{ EntryPoint = 'OpticalPS'; Profile = 'ps_6_0'; Output = 'VolumeCloudOptical.ps.dxil'; Source = 'Optical.hlsl'; Defines = @('-D', 'VOLUME_OPTICAL_SKY=1', '-D', 'VOLUME_CLOUD_OPTICS=1', '-D', 'TWILIGHT_PREVIEW=1') },
    @{ EntryPoint = 'OpticalPS'; Profile = 'ps_6_0'; Output = 'VolumeForegroundOptical.ps.dxil'; Source = 'Optical.hlsl'; Defines = @('-D', 'VOLUME_OPTICAL_SKY=1', '-D', 'VOLUME_CLOUD_OPTICS=1', '-D', 'VOLUME_FOREGROUND_OPTICS=1', '-D', 'TWILIGHT_PREVIEW=1') },
    @{ EntryPoint = 'VSPropsMaterial'; Profile = 'vs_6_0'; Output = 'PropsMaterial.vs.dxil'; Source = 'Cube.hlsl'; Defines = @('-D', 'PROP_MATERIALS=1') },
    @{ EntryPoint = 'PSPropsMaterial'; Profile = 'ps_6_0'; Output = 'PropsMaterial.ps.dxil'; Source = 'Cube.hlsl'; Defines = @('-D', 'PROP_MATERIALS=1') },
    @{ EntryPoint = 'PSPropsMaterialMipTail'; Profile = 'ps_6_0'; Output = 'PropsMaterialMipTail.ps.dxil'; Source = 'Cube.hlsl'; Defines = @('-D', 'PROP_MATERIALS=1') },
    @{ EntryPoint = 'PSPropsMaterial'; Profile = 'ps_6_0'; Output = 'PropsMaterialFade.ps.dxil'; Source = 'Cube.hlsl'; Defines = @('-D', 'PROP_MATERIALS=1', '-D', 'PROP_FADE=1') },
    @{ EntryPoint = 'PSPropsMaterialMipTail'; Profile = 'ps_6_0'; Output = 'PropsMaterialMipTailFade.ps.dxil'; Source = 'Cube.hlsl'; Defines = @('-D', 'PROP_MATERIALS=1', '-D', 'PROP_FADE=1') },
    @{ EntryPoint = 'PSPropsFade'; Profile = 'ps_6_0'; Output = 'PropsFade.ps.dxil'; Source = 'Cube.hlsl'; Defines = @('-D', 'PROP_FADE=1', '-D', 'NO_GROUND_SNOW=1') },
    @{ EntryPoint = 'PSMain'; Profile = 'ps_6_0'; Output = 'PropsShadowed.ps.dxil'; Source = 'Cube.hlsl'; Defines = @('-D', 'PROP_SHADOWS=1', '-D', 'NO_GROUND_SNOW=1') },
    @{ EntryPoint = 'PSPropsFade'; Profile = 'ps_6_0'; Output = 'PropsShadowedFade.ps.dxil'; Source = 'Cube.hlsl'; Defines = @('-D', 'PROP_SHADOWS=1', '-D', 'PROP_FADE=1', '-D', 'NO_GROUND_SNOW=1') },
    @{ EntryPoint = 'PSPropsSurface'; Profile = 'ps_6_0'; Output = 'PropsSurface.ps.dxil'; Source = 'Cube.hlsl'; Defines = @('-D', 'PROP_SURFACE=1', '-D', 'NO_GROUND_SNOW=1') },
    @{ EntryPoint = 'PSPropsSurface'; Profile = 'ps_6_0'; Output = 'PropsSurfaceFade.ps.dxil'; Source = 'Cube.hlsl'; Defines = @('-D', 'PROP_SURFACE=1', '-D', 'PROP_FADE=1', '-D', 'NO_GROUND_SNOW=1') },
    @{ EntryPoint = 'PSPropsSurface'; Profile = 'ps_6_0'; Output = 'PropsSurfaceShadowed.ps.dxil'; Source = 'Cube.hlsl'; Defines = @('-D', 'PROP_SURFACE=1', '-D', 'PROP_SHADOWS=1', '-D', 'NO_GROUND_SNOW=1') },
    @{ EntryPoint = 'PSPropsSurface'; Profile = 'ps_6_0'; Output = 'PropsSurfaceShadowedFade.ps.dxil'; Source = 'Cube.hlsl'; Defines = @('-D', 'PROP_SURFACE=1', '-D', 'PROP_SHADOWS=1', '-D', 'PROP_FADE=1', '-D', 'NO_GROUND_SNOW=1') },
    @{ EntryPoint = 'PSPropsSurface'; Profile = 'ps_6_0'; Output = 'PropsLeaves.ps.dxil'; Source = 'Cube.hlsl'; Defines = @('-D', 'PROP_SURFACE=1', '-D', 'PROP_LEAVES=1', '-D', 'NO_GROUND_SNOW=1') },
    @{ EntryPoint = 'PSPropsSurface'; Profile = 'ps_6_0'; Output = 'PropsLeavesFade.ps.dxil'; Source = 'Cube.hlsl'; Defines = @('-D', 'PROP_SURFACE=1', '-D', 'PROP_LEAVES=1', '-D', 'PROP_FADE=1', '-D', 'NO_GROUND_SNOW=1') },
    @{ EntryPoint = 'PSPropsSurface'; Profile = 'ps_6_0'; Output = 'PropsLeavesShadowed.ps.dxil'; Source = 'Cube.hlsl'; Defines = @('-D', 'PROP_SURFACE=1', '-D', 'PROP_LEAVES=1', '-D', 'PROP_SHADOWS=1', '-D', 'NO_GROUND_SNOW=1') },
    @{ EntryPoint = 'PSPropsSurface'; Profile = 'ps_6_0'; Output = 'PropsLeavesShadowedFade.ps.dxil'; Source = 'Cube.hlsl'; Defines = @('-D', 'PROP_SURFACE=1', '-D', 'PROP_LEAVES=1', '-D', 'PROP_SHADOWS=1', '-D', 'PROP_FADE=1', '-D', 'NO_GROUND_SNOW=1') },
    @{ EntryPoint = 'PSMain'; Profile = 'ps_6_0'; Output = 'PropsColor.ps.dxil'; Source = 'Cube.hlsl'; Defines = @('-D', 'NO_GROUND_SNOW=1') },
    @{ EntryPoint = 'VSProps'; Profile = 'vs_6_0'; Output = 'Props.vs.dxil'; Source = 'Cube.hlsl'; Defines = @('-D', 'NO_GROUND_SNOW=1') },
    @{ EntryPoint = 'VSProps'; Profile = 'vs_6_0'; Output = 'PropsWind.vs.dxil'; Source = 'Cube.hlsl'; Defines = @('-D', 'PROP_WIND=1', '-D', 'NO_GROUND_SNOW=1') },
    @{ EntryPoint = 'VSPropsMaterial'; Profile = 'vs_6_0'; Output = 'PropsMaterialWind.vs.dxil'; Source = 'Cube.hlsl'; Defines = @('-D', 'PROP_MATERIALS=1', '-D', 'PROP_WIND=1') },
    @{ EntryPoint = 'VSPropShadow'; Profile = 'vs_6_0'; Output = 'PropShadowWind.vs.dxil'; Source = 'PropShadow.hlsl'; Defines = @('-D', 'PROP_WIND=1') },
    @{ EntryPoint = 'VSPropShadow'; Profile = 'vs_6_0'; Output = 'PropShadowLeavesWind.vs.dxil'; Source = 'PropShadow.hlsl'; Defines = @('-D', 'PROP_SHADOW_LEAVES=1', '-D', 'PROP_WIND=1') },
    @{ EntryPoint = 'VSMain'; Profile = 'vs_6_0'; Output = 'Cube.vs.dxil'; Source = 'Cube.hlsl' },
    @{ EntryPoint = 'VSNormals'; Profile = 'vs_6_0'; Output = 'TerrainNormals.vs.dxil'; Source = 'Cube.hlsl' },
    @{ EntryPoint = 'VSDepth'; Profile = 'vs_6_0'; Output = 'ShadowDepth.vs.dxil'; Source = 'Cube.hlsl' },
    @{ EntryPoint = 'PSShadow'; Profile = 'ps_6_0'; Output = 'ShadowTerrain.ps.dxil'; Source = 'Cube.hlsl' },
    @{ EntryPoint = 'PSTexture'; Profile = 'ps_6_0'; Output = 'TextureTerrain.ps.dxil'; Source = 'Cube.hlsl' },
    @{ EntryPoint = 'PSShadowTexture'; Profile = 'ps_6_0'; Output = 'TextureShadowTerrain.ps.dxil'; Source = 'Cube.hlsl' },
    @{ EntryPoint = 'PSPbrTerrain'; Profile = 'ps_6_0'; Output = 'PbrTerrain.ps.dxil'; Source = 'Cube.hlsl'; Defines = @('-D', 'TERRAIN_PBR=1') },
    @{ EntryPoint = 'PSPbrShadowTerrain'; Profile = 'ps_6_0'; Output = 'PbrShadowTerrain.ps.dxil'; Source = 'Cube.hlsl'; Defines = @('-D', 'TERRAIN_PBR=1') },
    @{ EntryPoint = 'VSTerrainAppearance'; Profile = 'vs_6_0'; Output = 'TerrainAppearance.vs.dxil'; Source = 'Cube.hlsl'; Defines = @('-D', 'TERRAIN_PBR=1', '-D', 'TERRAIN_APPEARANCE=1') },
    @{ EntryPoint = 'PSPbrTerrain'; Profile = 'ps_6_0'; Output = 'TerrainAppearance.ps.dxil'; Source = 'Cube.hlsl'; Defines = @('-D', 'TERRAIN_PBR=1', '-D', 'TERRAIN_APPEARANCE=1') },
    @{ EntryPoint = 'PSPbrShadowTerrain'; Profile = 'ps_6_0'; Output = 'TerrainAppearanceShadow.ps.dxil'; Source = 'Cube.hlsl'; Defines = @('-D', 'TERRAIN_PBR=1', '-D', 'TERRAIN_APPEARANCE=1') },
    @{ EntryPoint = 'PSMain'; Profile = 'ps_6_0'; Output = 'Cube.ps.dxil'; Source = 'Cube.hlsl' },
    @{ EntryPoint = 'TerrainAtlasVS'; Profile = 'vs_6_4'; Output = 'Preview.TerrainAtlasSky.vs.dxil'; Source = 'TerrainAtlasSky.hlsl'; Defines = @('-D', 'FUSED_TERRAIN_SKY=1', '-D', 'TWILIGHT_PREVIEW=1', '-D', 'SKY_SCATTERING_ATLAS=1', '-D', 'SKY_PREFILTER=1', '-D', 'SKY_ADAPTIVE_RATE_PIXEL=1') },
    @{ EntryPoint = 'TerrainAtlasPS'; Profile = 'ps_6_4'; Output = 'Preview.TerrainAtlasSky.ps.dxil'; Source = 'TerrainAtlasSky.hlsl'; Defines = @('-D', 'FUSED_TERRAIN_SKY=1', '-D', 'TWILIGHT_PREVIEW=1', '-D', 'SKY_SCATTERING_ATLAS=1', '-D', 'SKY_PREFILTER=1', '-D', 'SKY_ADAPTIVE_RATE_PIXEL=1') },
    @{ EntryPoint = 'TerrainFlatVS'; Profile = 'vs_6_0'; Output = 'Preview.TerrainFlatSky.vs.dxil'; Source = 'TerrainFlatSky.hlsl' },
    @{ EntryPoint = 'TerrainFlatPS'; Profile = 'ps_6_0'; Output = 'Preview.TerrainFlatSky.ps.dxil'; Source = 'TerrainFlatSky.hlsl' },
    @{ EntryPoint = 'TerrainAtlasPS'; Profile = 'ps_6_4'; Output = 'Preview.TerrainExteriorSky.ps.dxil'; Source = 'TerrainAtlasSky.hlsl'; Defines = @('-D', 'FUSED_TERRAIN_SKY=1', '-D', 'TWILIGHT_PREVIEW=1', '-D', 'SKY_SCATTERING_ATLAS=1', '-D', 'SKY_EXTERIOR_PREFILTER=1', '-D', 'SKY_ADAPTIVE_RATE_PIXEL=1') },
    @{ EntryPoint = 'TerrainAtlasVS'; Profile = 'vs_6_4'; Output = 'Preview.TerrainAtlasAppearanceSky.vs.dxil'; Source = 'TerrainAtlasSky.hlsl'; Defines = $fusedTerrainShaderDefines + @('-D', 'SKY_PREFILTER=1', '-D', 'TERRAIN_PBR=1', '-D', 'TERRAIN_APPEARANCE=1') },
    @{ EntryPoint = 'TerrainAtlasPS'; Profile = 'ps_6_4'; Output = 'Preview.TerrainAtlasShadowSky.ps.dxil'; Source = 'TerrainAtlasSky.hlsl'; Defines = $fusedTerrainShaderDefines + @('-D', 'SKY_PREFILTER=1', '-D', 'FUSED_TERRAIN_SHADOW=1') },
    @{ EntryPoint = 'TerrainAtlasPS'; Profile = 'ps_6_4'; Output = 'Preview.TerrainAtlasAppearanceSky.ps.dxil'; Source = 'TerrainAtlasSky.hlsl'; Defines = $fusedTerrainShaderDefines + @('-D', 'SKY_PREFILTER=1', '-D', 'TERRAIN_PBR=1', '-D', 'TERRAIN_APPEARANCE=1', '-D', 'FUSED_SKY_CHART_QUADS=1', '-D', 'SKY_FALLBACK_ATLAS=1') },
    @{ EntryPoint = 'TerrainAtlasPS'; Profile = 'ps_6_4'; Output = 'Preview.TerrainAtlasAppearanceFilteredSky.ps.dxil'; Source = 'TerrainAtlasSky.hlsl'; Defines = $fusedTerrainShaderDefines + @('-D', 'SKY_PREFILTER=1', '-D', 'TERRAIN_PBR=1', '-D', 'TERRAIN_APPEARANCE=1', '-D', 'TERRAIN_FILTERED=1', '-D', 'FUSED_SKY_CHART_QUADS=1', '-D', 'SKY_FALLBACK_ATLAS=1') },
    @{ EntryPoint = 'TerrainAtlasPS'; Profile = 'ps_6_4'; Output = 'Preview.TerrainAtlasAppearanceShadowSky.ps.dxil'; Source = 'TerrainAtlasSky.hlsl'; Defines = $fusedTerrainShaderDefines + @('-D', 'SKY_PREFILTER=1', '-D', 'TERRAIN_PBR=1', '-D', 'TERRAIN_APPEARANCE=1', '-D', 'FUSED_TERRAIN_SHADOW=1') },
    @{ EntryPoint = 'TerrainAtlasPS'; Profile = 'ps_6_4'; Output = 'Preview.TerrainAtlasAppearanceFilteredShadowSky.ps.dxil'; Source = 'TerrainAtlasSky.hlsl'; Defines = $fusedTerrainShaderDefines + @('-D', 'SKY_PREFILTER=1', '-D', 'TERRAIN_PBR=1', '-D', 'TERRAIN_APPEARANCE=1', '-D', 'TERRAIN_FILTERED=1', '-D', 'FUSED_TERRAIN_SHADOW=1') },
    @{ EntryPoint = 'TerrainAtlasPS'; Profile = 'ps_6_4'; Output = 'Preview.TerrainAtlasPbrSky.ps.dxil'; Source = 'TerrainAtlasSky.hlsl'; Defines = $fusedTerrainShaderDefines + @('-D', 'SKY_PREFILTER=1', '-D', 'TERRAIN_PBR=1') },
    @{ EntryPoint = 'TerrainAtlasPS'; Profile = 'ps_6_4'; Output = 'Preview.TerrainAtlasPbrShadowSky.ps.dxil'; Source = 'TerrainAtlasSky.hlsl'; Defines = $fusedTerrainShaderDefines + @('-D', 'SKY_PREFILTER=1', '-D', 'TERRAIN_PBR=1', '-D', 'FUSED_TERRAIN_SHADOW=1') },
    @{ EntryPoint = 'TerrainAtlasPS'; Profile = 'ps_6_4'; Output = 'Preview.TerrainExteriorShadowSky.ps.dxil'; Source = 'TerrainAtlasSky.hlsl'; Defines = $fusedTerrainShaderDefines + @('-D', 'SKY_EXTERIOR_PREFILTER=1', '-D', 'FUSED_TERRAIN_SHADOW=1') },
    @{ EntryPoint = 'TerrainAtlasPS'; Profile = 'ps_6_4'; Output = 'Preview.TerrainExteriorAppearanceSky.ps.dxil'; Source = 'TerrainAtlasSky.hlsl'; Defines = $fusedTerrainShaderDefines + @('-D', 'SKY_EXTERIOR_PREFILTER=1', '-D', 'TERRAIN_PBR=1', '-D', 'TERRAIN_APPEARANCE=1') },
    @{ EntryPoint = 'TerrainAtlasPS'; Profile = 'ps_6_4'; Output = 'Preview.TerrainExteriorAppearanceFilteredSky.ps.dxil'; Source = 'TerrainAtlasSky.hlsl'; Defines = $fusedTerrainShaderDefines + @('-D', 'SKY_EXTERIOR_PREFILTER=1', '-D', 'TERRAIN_PBR=1', '-D', 'TERRAIN_APPEARANCE=1', '-D', 'TERRAIN_FILTERED=1') },
    @{ EntryPoint = 'TerrainAtlasPS'; Profile = 'ps_6_4'; Output = 'Preview.TerrainExteriorAppearanceShadowSky.ps.dxil'; Source = 'TerrainAtlasSky.hlsl'; Defines = $fusedTerrainShaderDefines + @('-D', 'SKY_EXTERIOR_PREFILTER=1', '-D', 'TERRAIN_PBR=1', '-D', 'TERRAIN_APPEARANCE=1', '-D', 'FUSED_TERRAIN_SHADOW=1') },
    @{ EntryPoint = 'TerrainAtlasPS'; Profile = 'ps_6_4'; Output = 'Preview.TerrainExteriorAppearanceFilteredShadowSky.ps.dxil'; Source = 'TerrainAtlasSky.hlsl'; Defines = $fusedTerrainShaderDefines + @('-D', 'SKY_EXTERIOR_PREFILTER=1', '-D', 'TERRAIN_PBR=1', '-D', 'TERRAIN_APPEARANCE=1', '-D', 'TERRAIN_FILTERED=1', '-D', 'FUSED_TERRAIN_SHADOW=1') },
    @{ EntryPoint = 'TerrainAtlasPS'; Profile = 'ps_6_4'; Output = 'Preview.TerrainExteriorPbrSky.ps.dxil'; Source = 'TerrainAtlasSky.hlsl'; Defines = $fusedTerrainShaderDefines + @('-D', 'SKY_EXTERIOR_PREFILTER=1', '-D', 'TERRAIN_PBR=1') },
    @{ EntryPoint = 'TerrainAtlasPS'; Profile = 'ps_6_4'; Output = 'Preview.TerrainExteriorPbrShadowSky.ps.dxil'; Source = 'TerrainAtlasSky.hlsl'; Defines = $fusedTerrainShaderDefines + @('-D', 'SKY_EXTERIOR_PREFILTER=1', '-D', 'TERRAIN_PBR=1', '-D', 'FUSED_TERRAIN_SHADOW=1') },
    @{ EntryPoint = 'SkyVS'; Profile = 'vs_6_0'; Output = 'Sky.vs.dxil'; Source = 'Sky.hlsl' },
    @{ EntryPoint = 'SkyPS'; Profile = 'ps_6_0'; Output = 'Sky.ps.dxil'; Source = 'Sky.hlsl' },
    @{ EntryPoint = 'PSPbrTerrain'; Profile = 'ps_6_0'; Output = 'Preview.PbrTerrain.ps.dxil'; Source = 'Cube.hlsl'; Defines = @('-D', 'TWILIGHT_PREVIEW=1', '-D', 'TERRAIN_PBR=1') },
    @{ EntryPoint = 'PSPbrShadowTerrain'; Profile = 'ps_6_0'; Output = 'Preview.PbrShadowTerrain.ps.dxil'; Source = 'Cube.hlsl'; Defines = @('-D', 'TWILIGHT_PREVIEW=1', '-D', 'TERRAIN_PBR=1') },
    @{ EntryPoint = 'PSPbrTerrain'; Profile = 'ps_6_0'; Output = 'Preview.TerrainAppearance.ps.dxil'; Source = 'Cube.hlsl'; Defines = @('-D', 'TWILIGHT_PREVIEW=1', '-D', 'TERRAIN_PBR=1', '-D', 'TERRAIN_APPEARANCE=1') },
    @{ EntryPoint = 'PSPbrTerrain'; Profile = 'ps_6_0'; Output = 'TerrainAppearanceFiltered.ps.dxil'; Source = 'Cube.hlsl'; Defines = @('-D', 'TWILIGHT_PREVIEW=1', '-D', 'TERRAIN_PBR=1', '-D', 'TERRAIN_APPEARANCE=1', '-D', 'TERRAIN_FILTERED=1') },
    @{ EntryPoint = 'PSPbrTerrain'; Profile = 'ps_6_0'; Output = 'Preview.TerrainAppearanceSingleAxis.ps.dxil'; Source = 'Cube.hlsl'; Defines = @('-D', 'TWILIGHT_PREVIEW=1', '-D', 'TERRAIN_PBR=1', '-D', 'TERRAIN_APPEARANCE=1', '-D', 'TERRAIN_SINGLE_AXIS=1') },
    @{ EntryPoint = 'PSPbrShadowTerrain'; Profile = 'ps_6_0'; Output = 'Preview.TerrainAppearanceShadow.ps.dxil'; Source = 'Cube.hlsl'; Defines = @('-D', 'TWILIGHT_PREVIEW=1', '-D', 'TERRAIN_PBR=1', '-D', 'TERRAIN_APPEARANCE=1') },
    @{ EntryPoint = 'PSPbrShadowTerrain'; Profile = 'ps_6_0'; Output = 'TerrainAppearanceFilteredShadow.ps.dxil'; Source = 'Cube.hlsl'; Defines = @('-D', 'TWILIGHT_PREVIEW=1', '-D', 'TERRAIN_PBR=1', '-D', 'TERRAIN_APPEARANCE=1', '-D', 'TERRAIN_FILTERED=1') },
    @{ EntryPoint = 'SkyVS'; Profile = 'vs_6_0'; Output = 'Preview.Sky.vs.dxil'; Source = 'Sky.hlsl'; Defines = @('-D', 'TWILIGHT_PREVIEW=1') },
    @{ EntryPoint = 'SkyPS'; Profile = 'ps_6_0'; Output = 'Preview.Sky.ps.dxil'; Source = 'Sky.hlsl'; Defines = @('-D', 'TWILIGHT_PREVIEW=1') },
    @{ EntryPoint = 'SkyPS'; Profile = 'ps_6_0'; Output = 'Preview.SkySunlit.ps.dxil'; Source = 'Sky.hlsl'; Defines = @('-D', 'TWILIGHT_PREVIEW=1', '-D', 'SKY_SUNLIT_INTERVAL=1') },
    @{ EntryPoint = 'SkyPS'; Profile = 'ps_6_0'; Output = 'SceneColor.Sky.ps.dxil'; Source = 'Sky.hlsl'; Defines = @('-D', 'SCENE_COLOR_OUTPUT=1') },
    @{ EntryPoint = 'SkyPS'; Profile = 'ps_6_0'; Output = 'SceneColor.Preview.Sky.ps.dxil'; Source = 'Sky.hlsl'; Defines = @('-D', 'TWILIGHT_PREVIEW=1', '-D', 'SCENE_COLOR_OUTPUT=1') },
    @{ EntryPoint = 'SkyPS'; Profile = 'ps_6_0'; Output = 'SceneColor.Preview.SkySunlit.ps.dxil'; Source = 'Sky.hlsl'; Defines = @('-D', 'TWILIGHT_PREVIEW=1', '-D', 'SKY_SUNLIT_INTERVAL=1', '-D', 'SCENE_COLOR_OUTPUT=1') },
    @{ EntryPoint = 'OpticalPS'; Profile = 'ps_6_0'; Output = 'SceneColor.VolumeOptical.ps.dxil'; Source = 'Optical.hlsl'; Defines = @('-D', 'VOLUME_OPTICAL_SKY=1', '-D', 'TWILIGHT_PREVIEW=1', '-D', 'SCENE_COLOR_OUTPUT=1') },
    @{ EntryPoint = 'OpticalPS'; Profile = 'ps_6_0'; Output = 'SceneColor.VolumeCloudOptical.ps.dxil'; Source = 'Optical.hlsl'; Defines = @('-D', 'VOLUME_OPTICAL_SKY=1', '-D', 'VOLUME_CLOUD_OPTICS=1', '-D', 'TWILIGHT_PREVIEW=1', '-D', 'SCENE_COLOR_OUTPUT=1') },
    @{ EntryPoint = 'OpticalPS'; Profile = 'ps_6_0'; Output = 'SceneColor.VolumeForegroundOptical.ps.dxil'; Source = 'Optical.hlsl'; Defines = @('-D', 'VOLUME_OPTICAL_SKY=1', '-D', 'VOLUME_CLOUD_OPTICS=1', '-D', 'VOLUME_FOREGROUND_OPTICS=1', '-D', 'TWILIGHT_PREVIEW=1', '-D', 'SCENE_COLOR_OUTPUT=1') },
    @{ EntryPoint = 'OpticalPS'; Profile = 'ps_6_0'; Output = 'SceneColor.VolumeCloudOpticalReduced.ps.dxil'; Source = 'Optical.hlsl'; Defines = @('-D', 'VOLUME_OPTICAL_SKY=1', '-D', 'VOLUME_CLOUD_OPTICS=1', '-D', 'TWILIGHT_PREVIEW=1', '-D', 'SCENE_COLOR_OUTPUT=1', '-D', 'REDUCED_CLOUDS=1') },
    @{ EntryPoint = 'OpticalPS'; Profile = 'ps_6_0'; Output = 'SceneColor.VolumeForegroundOpticalReduced.ps.dxil'; Source = 'Optical.hlsl'; Defines = @('-D', 'VOLUME_OPTICAL_SKY=1', '-D', 'VOLUME_CLOUD_OPTICS=1', '-D', 'VOLUME_FOREGROUND_OPTICS=1', '-D', 'TWILIGHT_PREVIEW=1', '-D', 'SCENE_COLOR_OUTPUT=1', '-D', 'REDUCED_CLOUDS=1') },
    @{ EntryPoint = 'ReducedCloudPS'; Profile = 'ps_6_0'; Output = 'SceneColor.ReducedCloud.ps.dxil'; Source = 'Optical.hlsl'; Defines = @('-D', 'VOLUME_OPTICAL_SKY=1', '-D', 'VOLUME_CLOUD_OPTICS=1', '-D', 'TWILIGHT_PREVIEW=1', '-D', 'SCENE_COLOR_OUTPUT=1', '-D', 'REDUCED_CLOUD_PASS=1') },
    @{ EntryPoint = 'OpticalPS'; Profile = 'ps_6_0'; Output = 'SceneColor.VolumeCloudOpticalLayered.ps.dxil'; Source = 'Optical.hlsl'; Defines = @('-D', 'VOLUME_OPTICAL_SKY=1', '-D', 'VOLUME_CLOUD_OPTICS=1', '-D', 'TWILIGHT_PREVIEW=1', '-D', 'SCENE_COLOR_OUTPUT=1', '-D', 'LAYERED_CLOUDS=1') },
    @{ EntryPoint = 'OpticalPS'; Profile = 'ps_6_0'; Output = 'SceneColor.VolumeForegroundOpticalLayered.ps.dxil'; Source = 'Optical.hlsl'; Defines = @('-D', 'VOLUME_OPTICAL_SKY=1', '-D', 'VOLUME_CLOUD_OPTICS=1', '-D', 'VOLUME_FOREGROUND_OPTICS=1', '-D', 'TWILIGHT_PREVIEW=1', '-D', 'SCENE_COLOR_OUTPUT=1', '-D', 'LAYERED_CLOUDS=1') },
    @{ EntryPoint = 'OpticalPS'; Profile = 'ps_6_0'; Output = 'SceneColor.VolumeCloudOpticalTemporal.ps.dxil'; Source = 'Optical.hlsl'; Defines = @('-D', 'VOLUME_OPTICAL_SKY=1', '-D', 'VOLUME_CLOUD_OPTICS=1', '-D', 'TWILIGHT_PREVIEW=1', '-D', 'SCENE_COLOR_OUTPUT=1', '-D', 'LAYERED_CLOUDS=1', '-D', 'TEMPORAL_CLOUDS=1') },
    @{ EntryPoint = 'OpticalPS'; Profile = 'ps_6_0'; Output = 'SceneColor.VolumeForegroundOpticalTemporal.ps.dxil'; Source = 'Optical.hlsl'; Defines = @('-D', 'VOLUME_OPTICAL_SKY=1', '-D', 'VOLUME_CLOUD_OPTICS=1', '-D', 'VOLUME_FOREGROUND_OPTICS=1', '-D', 'TWILIGHT_PREVIEW=1', '-D', 'SCENE_COLOR_OUTPUT=1', '-D', 'LAYERED_CLOUDS=1', '-D', 'TEMPORAL_CLOUDS=1') },
    @{ EntryPoint = 'TemporalCloudTracePS'; Profile = 'ps_6_0'; Output = 'SceneColor.TemporalCloudTrace.ps.dxil'; Source = 'Optical.hlsl'; Defines = @('-D', 'VOLUME_OPTICAL_SKY=1', '-D', 'VOLUME_CLOUD_OPTICS=1', '-D', 'TWILIGHT_PREVIEW=1', '-D', 'SCENE_COLOR_OUTPUT=1', '-D', 'LAYERED_CLOUDS=1', '-D', 'TEMPORAL_CLOUD_TRACE=1') },
    @{ EntryPoint = 'TemporalCloudTracePS'; Profile = 'ps_6_0'; Output = 'SceneColor.TemporalCloudTraceGround.ps.dxil'; Source = 'Optical.hlsl'; Defines = @('-D', 'VOLUME_OPTICAL_SKY=1', '-D', 'VOLUME_CLOUD_OPTICS=1', '-D', 'TWILIGHT_PREVIEW=1', '-D', 'SCENE_COLOR_OUTPUT=1', '-D', 'LAYERED_CLOUDS=1', '-D', 'TEMPORAL_CLOUD_TRACE=1', '-D', 'TEMPORAL_GROUND=1') },
    @{ EntryPoint = 'TemporalCloudResolvePS'; Profile = 'ps_6_0'; Output = 'SceneColor.TemporalCloudResolve.ps.dxil'; Source = 'Optical.hlsl'; Defines = @('-D', 'VOLUME_OPTICAL_SKY=1', '-D', 'VOLUME_CLOUD_OPTICS=1', '-D', 'TWILIGHT_PREVIEW=1', '-D', 'SCENE_COLOR_OUTPUT=1', '-D', 'LAYERED_CLOUDS=1', '-D', 'TEMPORAL_CLOUD_RESOLVE=1') },
    @{ EntryPoint = 'CloudColumnsCS'; Profile = 'cs_6_0'; Output = 'CloudColumns.cs.dxil'; Source = 'CloudNoise.hlsl'; Defines = $cloudNoiseDefines },
    @{ EntryPoint = 'CloudBulgesCS'; Profile = 'cs_6_0'; Output = 'CloudBulges.cs.dxil'; Source = 'CloudNoise.hlsl'; Defines = $cloudNoiseDefines },
    @{ EntryPoint = 'CloudShadowCS'; Profile = 'cs_6_0'; Output = 'CloudShadow.cs.dxil'; Source = 'CloudShadow.hlsl'; Defines = $cloudNoiseDefines },
    @{ EntryPoint = 'WaterVS'; Profile = 'vs_6_0'; Output = 'Water.vs.dxil'; Source = 'Water.hlsl' },
    @{ EntryPoint = 'WaterPS'; Profile = 'ps_6_0'; Output = 'Water.ps.dxil'; Source = 'Water.hlsl' },
    @{ EntryPoint = 'WaterSimplePS'; Profile = 'ps_6_0'; Output = 'WaterSimple.ps.dxil'; Source = 'Water.hlsl' },
    @{ EntryPoint = 'WaterDepthPS'; Profile = 'ps_6_0'; Output = 'WaterDepth.ps.dxil'; Source = 'Water.hlsl' },
    @{ EntryPoint = 'WaterCopyPS'; Profile = 'ps_6_0'; Output = 'WaterCopy.ps.dxil'; Source = 'Water.hlsl' },
    @{ EntryPoint = 'UnderwaterPS'; Profile = 'ps_6_0'; Output = 'Underwater.ps.dxil'; Source = 'Water.hlsl' },
    @{ EntryPoint = 'TemporalVS'; Profile = 'vs_6_0'; Output = 'TemporalResolve.vs.dxil'; Source = 'TemporalResolve.hlsl' },
    @{ EntryPoint = 'TemporalResolvePS'; Profile = 'ps_6_0'; Output = 'TemporalResolve.ps.dxil'; Source = 'TemporalResolve.hlsl' },
    @{ EntryPoint = 'OcclusionVS'; Profile = 'vs_6_0'; Output = 'AmbientOcclusion.vs.dxil'; Source = 'AmbientOcclusion.hlsl' },
    @{ EntryPoint = 'OcclusionPS'; Profile = 'ps_6_0'; Output = 'AmbientOcclusion.ps.dxil'; Source = 'AmbientOcclusion.hlsl' },
    @{ EntryPoint = 'OcclusionApplyPS'; Profile = 'ps_6_0'; Output = 'AmbientOcclusionApply.ps.dxil'; Source = 'AmbientOcclusion.hlsl' },
    @{ EntryPoint = 'NearLightPS'; Profile = 'ps_6_0'; Output = 'NearLight.ps.dxil'; Source = 'NearLight.hlsl' },
    @{ EntryPoint = 'NearLightApplyPS'; Profile = 'ps_6_0'; Output = 'NearLightApply.ps.dxil'; Source = 'NearLight.hlsl' },
    @{ EntryPoint = 'VSPropShadow'; Profile = 'vs_6_0'; Output = 'PropShadow.vs.dxil'; Source = 'PropShadow.hlsl' },
    @{ EntryPoint = 'PSPropShadow'; Profile = 'ps_6_0'; Output = 'PropShadowFade.ps.dxil'; Source = 'PropShadow.hlsl' },
    @{ EntryPoint = 'VSPropShadow'; Profile = 'vs_6_0'; Output = 'PropShadowMask.vs.dxil'; Source = 'PropShadow.hlsl'; Defines = @('-D', 'PROP_SHADOW_MASK=1') },
    @{ EntryPoint = 'PSPropShadow'; Profile = 'ps_6_0'; Output = 'PropShadowMask.ps.dxil'; Source = 'PropShadow.hlsl'; Defines = @('-D', 'PROP_SHADOW_MASK=1') },
    @{ EntryPoint = 'VSPropShadow'; Profile = 'vs_6_0'; Output = 'PropShadowLeaves.vs.dxil'; Source = 'PropShadow.hlsl'; Defines = @('-D', 'PROP_SHADOW_LEAVES=1') },
    @{ EntryPoint = 'PSPropShadow'; Profile = 'ps_6_0'; Output = 'PropShadowLeaves.ps.dxil'; Source = 'PropShadow.hlsl'; Defines = @('-D', 'PROP_SHADOW_LEAVES=1') },
    @{ EntryPoint = 'BoltVS'; Profile = 'vs_6_0'; Output = 'LightningBolt.vs.dxil'; Source = 'Lightning.hlsl' },
    @{ EntryPoint = 'BoltPS'; Profile = 'ps_6_0'; Output = 'LightningBolt.ps.dxil'; Source = 'Lightning.hlsl' },
    @{ EntryPoint = 'GlowVS'; Profile = 'vs_6_0'; Output = 'LightningGlow.vs.dxil'; Source = 'Lightning.hlsl' },
    @{ EntryPoint = 'GlowPS'; Profile = 'ps_6_0'; Output = 'LightningGlow.ps.dxil'; Source = 'Lightning.hlsl' },
    @{ EntryPoint = 'GlowPS'; Profile = 'ps_6_0'; Output = 'LightningGlow.Both.ps.dxil'; Source = 'Lightning.hlsl'; Defines = @('-D', 'LIGHTNING_BOTH=1') },
    @{ EntryPoint = 'SmokeNoiseCS'; Profile = 'cs_6_0'; Output = 'SmokeNoise.cs.dxil'; Source = 'Smoke.hlsl' },
    @{ EntryPoint = 'SmokeLightCS'; Profile = 'cs_6_0'; Output = 'SmokeLight.cs.dxil'; Source = 'Smoke.hlsl' },
    @{ EntryPoint = 'SmokeVS'; Profile = 'vs_6_0'; Output = 'Smoke.vs.dxil'; Source = 'Smoke.hlsl' },
    @{ EntryPoint = 'SmokeTracePS'; Profile = 'ps_6_0'; Output = 'SmokeTrace.ps.dxil'; Source = 'Smoke.hlsl' },
    @{ EntryPoint = 'SmokePS'; Profile = 'ps_6_0'; Output = 'Smoke.ps.dxil'; Source = 'Smoke.hlsl' },
    @{ EntryPoint = 'ParticleStepCS'; Profile = 'cs_6_0'; Output = 'ParticleStep.cs.dxil'; Source = 'Particles.hlsl'; Defines = @('-D', 'PARTICLE_COMPUTE=1') },
    @{ EntryPoint = 'ParticleSumCS'; Profile = 'cs_6_0'; Output = 'ParticleSum.cs.dxil'; Source = 'Particles.hlsl'; Defines = @('-D', 'PARTICLE_COMPUTE=1') },
    @{ EntryPoint = 'ParticlePlaceCS'; Profile = 'cs_6_0'; Output = 'ParticlePlace.cs.dxil'; Source = 'Particles.hlsl'; Defines = @('-D', 'PARTICLE_COMPUTE=1') },
    @{ EntryPoint = 'ParticleVS'; Profile = 'vs_6_0'; Output = 'Particle.vs.dxil'; Source = 'Particles.hlsl' },
    @{ EntryPoint = 'ParticlePS'; Profile = 'ps_6_0'; Output = 'Particle.ps.dxil'; Source = 'Particles.hlsl' },
    @{ EntryPoint = 'PlumeVS'; Profile = 'vs_6_0'; Output = 'EnginePlume.vs.dxil'; Source = 'EnginePlume.hlsl' },
    @{ EntryPoint = 'PlumePS'; Profile = 'ps_6_0'; Output = 'EnginePlume.ps.dxil'; Source = 'EnginePlume.hlsl' },
    @{ EntryPoint = 'RainVS'; Profile = 'vs_6_0'; Output = 'Rain.vs.dxil'; Source = 'Rain.hlsl' },
    @{ EntryPoint = 'RainPS'; Profile = 'ps_6_0'; Output = 'Rain.ps.dxil'; Source = 'Rain.hlsl' },
    @{ EntryPoint = 'SnowVS'; Profile = 'vs_6_0'; Output = 'Snow.vs.dxil'; Source = 'Rain.hlsl' },
    @{ EntryPoint = 'SnowPS'; Profile = 'ps_6_0'; Output = 'Snow.ps.dxil'; Source = 'Rain.hlsl' },
    @{ EntryPoint = 'SprayVS'; Profile = 'vs_6_0'; Output = 'Spray.vs.dxil'; Source = 'Spray.hlsl' },
    @{ EntryPoint = 'SprayPS'; Profile = 'ps_6_0'; Output = 'Spray.ps.dxil'; Source = 'Spray.hlsl' },
    @{ EntryPoint = 'InterfaceVS'; Profile = 'vs_6_0'; Output = 'Interface.vs.dxil'; Source = 'Interface.hlsl' },
    @{ EntryPoint = 'InterfacePS'; Profile = 'ps_6_0'; Output = 'Interface.ps.dxil'; Source = 'Interface.hlsl' },
    @{ EntryPoint = 'SceneOutputVS'; Profile = 'vs_6_0'; Output = 'SceneOutput.vs.dxil'; Source = 'SceneOutput.hlsl' },
    @{ EntryPoint = 'SceneOutputPS'; Profile = 'ps_6_0'; Output = 'SceneOutput.ps.dxil'; Source = 'SceneOutput.hlsl' },
    @{ EntryPoint = 'SceneOutputImagePS'; Profile = 'ps_6_0'; Output = 'SceneOutput.Image.ps.dxil'; Source = 'SceneOutput.hlsl'; Defines = @('-D', 'IMAGE_EFFECTS=1') },
    @{ EntryPoint = 'ImageHistogramCS'; Profile = 'cs_6_0'; Output = 'ImageHistogram.cs.dxil'; Source = 'ImageExposure.hlsl' },
    @{ EntryPoint = 'ImageExposureCS'; Profile = 'cs_6_0'; Output = 'ImageExposure.cs.dxil'; Source = 'ImageExposure.hlsl' },
    @{ EntryPoint = 'ImageGlowFirstPS'; Profile = 'ps_6_0'; Output = 'ImageGlowFirst.ps.dxil'; Source = 'ImageGlow.hlsl' },
    @{ EntryPoint = 'ImageGlowDownPS'; Profile = 'ps_6_0'; Output = 'ImageGlowDown.ps.dxil'; Source = 'ImageGlow.hlsl' },
    @{ EntryPoint = 'ImageGlowUpPS'; Profile = 'ps_6_0'; Output = 'ImageGlowUp.ps.dxil'; Source = 'ImageGlow.hlsl' },
    @{ EntryPoint = 'SkyPS'; Profile = 'ps_6_0'; Output = 'SkyLookup.ps.dxil'; Source = 'Sky.hlsl'; Defines = @('-D', 'TWILIGHT_PREVIEW=1', '-D', 'SKY_LOOKUP=1') },
    @{ EntryPoint = 'SkyScatteringAtlasVS'; Profile = 'vs_6_0'; Output = 'Preview.SkySolarTable.vs.dxil'; Source = 'SkyScatteringAtlas.hlsl'; Defines = @('-D', 'TWILIGHT_PREVIEW=1', '-D', 'SKY_SCATTERING_ATLAS=1') },
    @{ EntryPoint = 'SkyScatteringAtlasPS'; Profile = 'ps_6_0'; Output = 'Preview.SkySolarTable.ps.dxil'; Source = 'SkyScatteringAtlas.hlsl'; Defines = @('-D', 'TWILIGHT_PREVIEW=1', '-D', 'SKY_SCATTERING_ATLAS=1') },
    @{ EntryPoint = 'SkyScatteringAtlasPS'; Profile = 'ps_6_0'; Output = 'Preview.SkyAtlasPrefilter.ps.dxil'; Source = 'SkyScatteringAtlas.hlsl'; Defines = @('-D', 'TWILIGHT_PREVIEW=1', '-D', 'SKY_SCATTERING_ATLAS=1', '-D', 'SKY_PREFILTER=1') },
    @{ EntryPoint = 'SkyScatteringAtlasPS'; Profile = 'ps_6_0'; Output = 'Preview.SkySparseInterior.ps.dxil'; Source = 'SkyScatteringAtlas.hlsl'; Defines = @('-D', 'TWILIGHT_PREVIEW=1', '-D', 'SKY_SCATTERING_ATLAS=1', '-D', 'SKY_PREFILTER=1', '-D', 'SKY_SPARSE_FINE_PIXEL=1') },
    @{ EntryPoint = 'SkyClassifyAdaptiveRateCS'; Profile = 'cs_6_0'; Output = 'Preview.SkyClassifyAdaptiveRate.cs.dxil'; Source = 'SkyScatteringAtlas.hlsl'; Defines = @('-D', 'TWILIGHT_PREVIEW=1', '-D', 'SKY_SCATTERING_ATLAS=1', '-D', 'SKY_ADAPTIVE_RATE_CLASSIFIER=1') },
    @{ EntryPoint = 'SkyFineTileVS'; Profile = 'vs_6_0'; Output = 'Preview.SkyFineTile.vs.dxil'; Source = 'SkyScatteringAtlas.hlsl'; Defines = @('-D', 'TWILIGHT_PREVIEW=1', '-D', 'SKY_SCATTERING_ATLAS=1', '-D', 'SKY_SPLIT_FINE_VERTEX=1') },
    @{ EntryPoint = 'SkySparseTilesMS'; Profile = 'ms_6_5'; Output = 'Preview.SkySparseTiles.ms.dxil'; Source = 'SkyScatteringAtlas.hlsl'; Defines = @('-D', 'TWILIGHT_PREVIEW=1', '-D', 'SKY_SCATTERING_ATLAS=1', '-D', 'SKY_SPARSE_MESH=1') },
    @{ EntryPoint = 'SkySparseTilesMS'; Profile = 'ms_6_5'; Output = 'Preview.SkySparseExteriorTiles.ms.dxil'; Source = 'SkyScatteringAtlas.hlsl'; Defines = @('-D', 'TWILIGHT_PREVIEW=1', '-D', 'SKY_SCATTERING_ATLAS=1', '-D', 'SKY_SPARSE_MESH=1', '-D', 'SKY_EXTERIOR_PREFILTER=1') },
    @{ EntryPoint = 'SkySplitCoarsePS'; Profile = 'ps_6_4'; Output = 'Preview.SkyAtlasAdaptiveRate.ps.dxil'; Source = 'SkyScatteringAtlas.hlsl'; Defines = @('-D', 'TWILIGHT_PREVIEW=1', '-D', 'SKY_SCATTERING_ATLAS=1', '-D', 'SKY_PREFILTER=1', '-D', 'SKY_SPLIT_COARSE_PIXEL=1') },
    @{ EntryPoint = 'SkyScatteringAtlasPS'; Profile = 'ps_6_4'; Output = 'Preview.SkyAtlasSingleDraw.ps.dxil'; Source = 'SkyScatteringAtlas.hlsl'; Defines = @('-D', 'TWILIGHT_PREVIEW=1', '-D', 'SKY_SCATTERING_ATLAS=1', '-D', 'SKY_PREFILTER=1', '-D', 'SKY_ADAPTIVE_RATE_PIXEL=1') },
    @{ EntryPoint = 'SkyScatteringAtlasPS'; Profile = 'ps_6_4'; Output = 'Preview.SkyExteriorSingleDraw.ps.dxil'; Source = 'SkyScatteringAtlas.hlsl'; Defines = @('-D', 'TWILIGHT_PREVIEW=1', '-D', 'SKY_SCATTERING_ATLAS=1', '-D', 'SKY_EXTERIOR_PREFILTER=1', '-D', 'SKY_ADAPTIVE_RATE_PIXEL=1') },
    @{ EntryPoint = 'SkyScatteringAtlasPS'; Profile = 'ps_6_0'; Output = 'Preview.SkyExteriorPrefilter.ps.dxil'; Source = 'SkyScatteringAtlas.hlsl'; Defines = @('-D', 'TWILIGHT_PREVIEW=1', '-D', 'SKY_SCATTERING_ATLAS=1', '-D', 'SKY_EXTERIOR_PREFILTER=1') },
    @{ EntryPoint = 'SkyScatteringAtlasPS'; Profile = 'ps_6_0'; Output = 'Preview.SkySparseExterior.ps.dxil'; Source = 'SkyScatteringAtlas.hlsl'; Defines = @('-D', 'TWILIGHT_PREVIEW=1', '-D', 'SKY_SCATTERING_ATLAS=1', '-D', 'SKY_EXTERIOR_PREFILTER=1', '-D', 'SKY_SPARSE_FINE_PIXEL=1') },
    @{ EntryPoint = 'SkySplitCoarsePS'; Profile = 'ps_6_4'; Output = 'Preview.SkyExteriorAdaptiveRate.ps.dxil'; Source = 'SkyScatteringAtlas.hlsl'; Defines = @('-D', 'TWILIGHT_PREVIEW=1', '-D', 'SKY_SCATTERING_ATLAS=1', '-D', 'SKY_EXTERIOR_PREFILTER=1', '-D', 'SKY_SPLIT_COARSE_PIXEL=1') },
    @{ EntryPoint = 'SkyAtlasPrefilterCS'; Profile = 'cs_6_0'; Output = 'Preview.SkyAtlasPrefilter.cs.dxil'; Source = 'SkyScatteringAtlas.hlsl'; Defines = @('-D', 'TWILIGHT_PREVIEW=1', '-D', 'SKY_SCATTERING_ATLAS=1', '-D', 'SKY_PREFILTER=1', '-D', 'SKY_INTERIOR_CHART_COMPUTE=1', '-D', 'SKY_FALLBACK_ATLAS=1') },
    @{ EntryPoint = 'SkyAtlasPrefilterCS'; Profile = 'cs_6_0'; Output = 'Preview.SkyAirOnlyChart.cs.dxil'; Source = 'SkyScatteringAtlas.hlsl'; Defines = @('-D', 'TWILIGHT_PREVIEW=1', '-D', 'SKY_SCATTERING_ATLAS=1', '-D', 'SKY_PREFILTER=1', '-D', 'SKY_INTERIOR_CHART_COMPUTE=1', '-D', 'SKY_AIR_ONLY_CHART=1') },
    @{ EntryPoint = 'SkyAtlasPrefilterCS'; Profile = 'cs_6_0'; Output = 'Preview.SkyExteriorPrefilter.cs.dxil'; Source = 'SkyScatteringAtlas.hlsl'; Defines = @('-D', 'TWILIGHT_PREVIEW=1', '-D', 'SKY_SCATTERING_ATLAS=1', '-D', 'SKY_PREFILTER=1', '-D', 'SKY_EXTERIOR_CHART_COMPUTE=1') },
    @{ EntryPoint = 'SkyAtlasPrefilterCS'; Profile = 'cs_6_0'; Output = 'Preview.SkyParallelExterior.cs.dxil'; Source = 'SkyScatteringAtlas.hlsl'; Defines = @('-D', 'TWILIGHT_PREVIEW=1', '-D', 'SKY_SCATTERING_ATLAS=1', '-D', 'SKY_PREFILTER=1', '-D', 'SKY_EXTERIOR_CHART_COMPUTE=1', '-D', 'SKY_PARALLEL_CHART_COMPUTE=1') },
    @{ EntryPoint = 'SkyLookupCS'; Profile = 'cs_6_0'; Output = 'SkyLookup.cs.dxil'; Source = 'Sky.hlsl'; Defines = @('-D', 'TWILIGHT_PREVIEW=1', '-D', 'SKY_LOOKUP=1') }
)
foreach ($shader in $shaders) {
    if ($shader.Source -cin @('SkyScatteringAtlas.hlsl', 'TerrainAtlasSky.hlsl', 'OldTerrainAtlasSky.hlsl')) {
        $shader.Defines += @('-D', 'SKY_PACKED_SCATTERING_ATLAS=1')
    }
}
$toolFiles = @('dxc.exe', 'dxcompiler.dll', 'dxil.dll', 'dxv.exe')
$licenses = @('LICENSE-LLVM.txt', 'LICENSE-MS.txt')

function Build-Shaders([string]$Directory) {
    New-Item -ItemType Directory -Path $Directory | Out-Null

    foreach ($file in $shaders.Source | Sort-Object -Unique) {
        Copy-Item -LiteralPath (Join-Path $source $file) -Destination $Directory
    }

    Get-ChildItem -LiteralPath $source -Filter '*.hlsli' -File | ForEach-Object {
        Copy-Item -LiteralPath $_.FullName -Destination $Directory
    }

    # Every shader has its own compiler process and output, so they compile on all processors at once.
    $failures = @($shaders | ForEach-Object -ThrottleLimit ([Environment]::ProcessorCount) -Parallel {
        $shader = $_
        $inputFile = Join-Path $using:Directory $shader.Source
        $compiled = Join-Path $using:Directory $shader.Output
        $flags = $using:commonFlags
        $defines = $shader['Defines'] ?? @()
        & $using:compiler -E $shader.EntryPoint -T $shader.Profile @flags @defines -Fo $compiled $inputFile | Out-Host
        if ($LASTEXITCODE -ne 0) { "DXC failed for $($shader.Output) ($($shader.Profile))."; return }
        & $using:validator $compiled | Out-Host
        if ($LASTEXITCODE -ne 0) { "DXV rejected $($shader.Output) ($($shader.Profile))." }
    })
    if ($failures.Count -ne 0) { throw ($failures -join ' ') }
    foreach ($shader in $shaders) {
        if (!(Test-Path -LiteralPath (Join-Path $Directory $shader.Output) -PathType Leaf)) { throw "DXC wrote no $($shader.Output)." }
    }
}

# Every script that shapes the output, every shader source and the requested check are inputs. The tool package has a fixed hash.
. (Join-Path $PSScriptRoot 'D3D12ShaderReceipt.ps1')
$inputs = @($PSCommandPath) + @('D3D12ShaderReceipt.ps1', 'Test-PropPositionCompiledProfile.ps1' | ForEach-Object { Join-Path $PSScriptRoot $_ }) +
    @(Get-ChildItem -LiteralPath $source -File | Where-Object Extension -In '.hlsl', '.hlsli' | ForEach-Object FullName)
$packageInput = if ($DxcPackagePath) { (Get-FileHash -LiteralPath $DxcPackagePath -Algorithm SHA256).Hash } else { $expectedHash }
$inputKey = Get-ShaderInputKey $inputs @("package $packageInput", "determinism $($VerifyDeterminism.IsPresent)")
if (Test-ShaderReceipt $output $inputKey) {
    Write-Host "Reused $($shaders.Count) unchanged Groundwork D3D12 shaders. Determinism checked: $($VerifyDeterminism.IsPresent)."
    return
}

$tempRoot = [IO.Path]::TrimEndingDirectorySeparator((Resolve-Path -LiteralPath ([IO.Path]::GetTempPath())).ProviderPath)
$scratch = Join-Path $tempRoot ('groundwork-dxc-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $scratch | Out-Null
try {
    $package = Join-Path $scratch $packageName
    if ($DxcPackagePath) {
        Copy-Item -LiteralPath $DxcPackagePath -Destination $package
    } else {
        $uri = "https://api.nuget.org/v3-flatcontainer/microsoft.direct3d.dxc/$packageVersion/$packageName"
        Invoke-WebRequest -Uri $uri -OutFile $package -TimeoutSec 90
    }

    $hash = (Get-FileHash -LiteralPath $package -Algorithm SHA256).Hash
    if ($hash -cne $expectedHash) { throw "$packageId $packageVersion SHA-256 mismatch." }
    & dotnet nuget verify $package --all
    if ($LASTEXITCODE -ne 0) { throw "$packageId $packageVersion signature verification failed." }

    $tools = Join-Path $scratch 'bin'
    New-Item -ItemType Directory -Path $tools | Out-Null
    $archive = [IO.Compression.ZipFile]::OpenRead($package)
    try {
        foreach ($name in $toolFiles + $licenses) {
            $entryName = if ($name -in $toolFiles) { "build/native/bin/x64/$name" } else { $name }
            $entry = $archive.GetEntry($entryName)
            if ($null -eq $entry) { throw "Verified DXC package is missing $entryName." }
            [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, (Join-Path $tools $name))
        }
    } finally {
        $archive.Dispose()
    }

    $compiler = Join-Path $tools 'dxc.exe'
    $validator = Join-Path $tools 'dxv.exe'
    $first = Join-Path $scratch 'build-a'
    Push-Location -LiteralPath $tools
    try {
        $identity = (& $compiler --version | Out-String).Trim()
        if ($LASTEXITCODE -ne 0 -or -not $identity) { throw 'Could not determine the verified compiler identity.' }
        Build-Shaders $first
        if ($VerifyDeterminism) {
            $second = Join-Path $scratch 'independent checkout/build-b'
            Build-Shaders $second
            foreach ($shader in $shaders) {
                $firstHash = (Get-FileHash -LiteralPath (Join-Path $first $shader.Output)).Hash
                $secondHash = (Get-FileHash -LiteralPath (Join-Path $second $shader.Output)).Hash
                if ($firstHash -cne $secondHash) { throw "DXIL differs between source paths for $($shader.Profile)." }
            }
        }
    } finally {
        Pop-Location
    }

    . (Join-Path $PSScriptRoot 'Test-PropPositionCompiledProfile.ps1')
    $positionProfiles = @{}
    $positionIdentities = [byte[]]::new(64)
    $positionIndex = 0
    foreach ($name in @('Props.vs.dxil', 'PropsMaterial.vs.dxil')) {
        $dxil = Join-Path $first $name
        $dump = Join-Path $first ($name + '.ll')
        & $compiler -dumpbin $dxil | Set-Content -LiteralPath $dump -Encoding utf8NoBOM
        if ($LASTEXITCODE -ne 0) { throw "Could not inspect compiled prop position profile $name." }
        $proof = Test-PropPositionCompiledProfile $dump $dxil $name
        $positionProfiles[$name] = $proof
        if ($proof.admitted) { [Convert]::FromHexString($proof.sha256).CopyTo($positionIdentities, 32 * $positionIndex) }
        $positionIndex++
    }
    # No partial profile: both variants and every optical/legacy peer agree.
    if (!($positionProfiles['Props.vs.dxil'].admitted -and $positionProfiles['PropsMaterial.vs.dxil'].admitted)) {
        [Array]::Clear($positionIdentities)
    }
    $manifest = [ordered]@{
        propPositionProfiles = $positionProfiles
        packageId = $packageId
        packageVersion = $packageVersion
        packageSha256 = $hash
        compilerIdentity = $identity
        toolHashes = @($toolFiles | ForEach-Object {
            [ordered]@{ file = $_; sha256 = (Get-FileHash -LiteralPath (Join-Path $tools $_)).Hash }
        })
        includes = @(Get-ChildItem -LiteralPath $source -Filter '*.hlsli' -File | Sort-Object Name | ForEach-Object {
            [ordered]@{ file = $_.Name; sha256 = (Get-FileHash -LiteralPath $_.FullName).Hash }
        })
        source = 'Cube.hlsl'
        sourceSha256 = (Get-FileHash -LiteralPath (Join-Path $first 'Cube.hlsl')).Hash
        determinismVerified = $VerifyDeterminism.IsPresent
        shaders = @($shaders | ForEach-Object {
            [ordered]@{
                output = $_.Output
                source = $_.Source
                sourceSha256 = (Get-FileHash -LiteralPath (Join-Path $first ($_.Source))).Hash
                arguments = @('-E', $_.EntryPoint, '-T', $_.Profile) + $commonFlags + ($_['Defines'] ?? @()) + @('-Fo', $_.Output, ($_.Source))
                sha256 = (Get-FileHash -LiteralPath (Join-Path $first $_.Output)).Hash
            }
        })
    }

    [IO.Directory]::CreateDirectory($output) | Out-Null
    Remove-ShaderReceipt $output
    [IO.File]::WriteAllBytes((Join-Path $output 'prop-position-profile.bin'), $positionIdentities)
    foreach ($shader in $shaders) {
        Copy-Item -LiteralPath (Join-Path $first $shader.Output) -Destination (Join-Path $output $shader.Output) -Force
    }
    foreach ($name in @('Props.vs.dxil.ll', 'PropsMaterial.vs.dxil.ll')) {
        Copy-Item -LiteralPath (Join-Path $first $name) -Destination (Join-Path $output $name) -Force
    }
    foreach ($name in $licenses) {
        Copy-Item -LiteralPath (Join-Path $tools $name) -Destination (Join-Path $output "DXC.$name") -Force
    }
    $manifest | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $output 'shader-provenance.json') -Encoding utf8NoBOM
    Write-ShaderReceipt $output $inputKey (@($shaders | ForEach-Object { $_.Output }) + @('prop-position-profile.bin',
        'Props.vs.dxil.ll', 'PropsMaterial.vs.dxil.ll', 'shader-provenance.json') + @($licenses | ForEach-Object { "DXC.$_" }))
    Write-Host "Validated $($shaders.Count) Groundwork D3D12 shaders. Determinism checked: $($VerifyDeterminism.IsPresent)."
} finally {
    $resolvedScratch = (Resolve-Path -LiteralPath $scratch).ProviderPath
    if ((Split-Path -Parent $resolvedScratch) -ne $tempRoot) { throw 'Refusing to remove a directory outside the tool scratch area.' }
    Remove-Item -LiteralPath $resolvedScratch -Recurse -Force
}
