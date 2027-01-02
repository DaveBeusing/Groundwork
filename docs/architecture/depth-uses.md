# Uses of depth

Scene depth runs from 0 at the near plane to 1 far away. [#633](https://github.com/DaveBeusing/Groundwork/issues/633)
reverses it, to 1 at the near plane and 0 at infinity, so that distant surfaces stop flickering into each other. All passes
have to change in one step. This page lists every place that step has to look at. Nothing is reversed yet.

`DepthUseTests` compares the tables with the source of `Groundwork.Rendering` and `Groundwork.Rendering.D3D12`. It fails when
a file gains or loses a line of one of these kinds:

| Kind of use | Lines that count |
| --- | --- |
| projection | build a projection |
| range | name `NearPlane` or `FarPlane` |
| matrix | read `M33` or `M43`, the entries that hold the range |
| state | set a depth comparison, a depth bias or the depth of a viewport |
| clear | clear depth, declare its clear value or take the float next to 1 |
| read | bind, copy or load a depth texture |
| compare | compare a depth with 0 or 1 |
| unproject | use the constants that turn depth into metres |
| write | write a depth, or place a triangle at a fixed depth |

The test reads names, not meaning. A depth under a new name, such as a parameter called `z`, passes unseen.
A use that the names do not reveal gets a row with 0 lines.

To add a use, add a row or correct its number of lines, and say what happens to it when the range turns:

- **turns:** the code has to change.
- **follows:** the code stays and gets other numbers from a place that turns.
- **keeps:** the range does not matter here.

The last column names a test that runs the code. It does not say that the test would notice a wrong range.

## What the calculation shows

`DepthPrecisionTests` computes depth with the floats of the vertex shader, for a near plane of 0.08 m. It is a calculation,
not an image.

- Two planes 1 m apart at 10 km are in the right order at 23 % of the pixels today, and at all of them with the range
  reversed. There 5 cm are enough, up to 25 km.
- The gain needs triangles of moderate size. The depth inside of a triangle is interpolated and rounds like its nearest corner.
  One triangle from 2 m to 20 km keeps the order of two surfaces 1 m apart at only 10 % of the pixels around 10 km. Patches that
  start at 1 km or farther keep it at all of them.

## What changes for a host

- A capture holds the numbers of the depth target: `D3D12MaterialFrame` documents 1 as far. The reversal has to
  convert them or to give them a new version.
- Many WARP tests read depth with `DepthAt` and take 1 for the sky. They read it from the same place as a capture, so converting
  there keeps them as they are.

## Lens

| File | Kind | Lines | Change | Use | Test |
| --- | --- | --- | --- | --- | --- |
| `Rendering/RenderFrame.cs` | projection | 1 | turns | Tests that a scene gives a finite projection. Builds it itself. | `RendererFrameAdmissionTests` |
| `Rendering/RenderFrame.cs` | matrix | 3 | turns | Finite entries of that projection. The other two lines check the view and keep. | `RendererFrameAdmissionTests` |
| `Rendering/RenderFrame.cs` | range | 4 | turns | `FarPlane` has to be finite and behind `NearPlane`. It stays as the limit of what the host wants to see, but no longer clips. | `RendererFrameAdmissionTests` |
| `Rendering.D3D12/D3D12VolumeTerrain.cs` | range | 2 | keeps | `VolumeCamera` hands both planes on. | `VolumeTerrainTests` |
| `Rendering.D3D12/GpuPipeline.cs` | projection | 1 | turns | The matrix that draws terrain. | `WarpReadbackTests` |
| `Rendering.D3D12/GpuPipeline.cs` | range | 1 | turns | Its planes. | `WarpReadbackTests` |
| `Rendering.D3D12/GpuPipeline.cs` | matrix | 1 | keeps | Direction of the view for the light at the eye. | `SunlightTests` |
| `Rendering.D3D12/GpuProps.cs` | projection | 2 | turns | The matrix that draws props, and the one that compares their depth with the fused sky. | `PropTests` |
| `Rendering.D3D12/GpuProps.cs` | range | 2 | turns | Its planes. | `PropTests` |
| `Rendering.D3D12/GpuRain.cs` | projection | 1 | turns | The matrix that draws rain and snow. | `SceneOutputRainTests` |
| `Rendering.D3D12/GpuRain.cs` | range | 1 | turns | Its planes. | `SceneOutputRainTests` |

## Culling and what the far plane promises

| File | Kind | Lines | Change | Use | Test |
| --- | --- | --- | --- | --- | --- |
| `Rendering.D3D12/GpuMeshGeometry.cs` | matrix | 1 | turns | Clip planes of terrain. `w - z` becomes the near plane. `z` is a positive constant without a far plane and rejects nothing. | `OrbitalAtlasFusionTests` |
| `Rendering.D3D12/GpuProps.cs` | matrix | 4 | turns | Clip planes of props, as for terrain. The bound that keeps props in front of the fused sky has to hold against the smallest depth instead of the largest. | `AtlasPropDepthTests` |
| `Rendering.D3D12/GpuAtlasBackgroundReuse.cs` | matrix | 2 | turns | Refuses a box that reaches the near plane, by `z > 0`. That is always true with the range reversed, so it has to test `w - z`. Only a test on real hardware covers it today. | `AtlasBackgroundReuseTests` |
| `Rendering.D3D12/GpuAtlasBackgroundReuse.cs` | range | 2 | keeps | Equal cameras keep the picture. | `AtlasBackgroundReuseTests` |
| `Rendering/OrbitalHorizon.cs` | range | 3 | keeps | Distance of the corners of the near plane, in metres. | `OrbitalHorizonTests` |
| `Rendering/OrbitalHorizon.cs` | matrix | 1 | keeps | Axes of the camera. | `OrbitalHorizonTests` |
| `Rendering.D3D12/GpuOptical.cs` | range | 5 | turns | Atmosphere is refused if the far plane cuts it. Nothing is cut any more. Whether the limit of the host still counts is a decision. | `OpticalRadianceRangeTests` |
| `Rendering.D3D12/GpuOpticalSessionGlobe.cs` | range | 3 | turns | The same for the globe in flight. | `SessionGlobeOpticalTests` |
| `Rendering.D3D12/GpuOpticalVolumeForegroundExtras.cs` | range | 2 | turns | The same for distant terrain that reaches the horizon. | `VolumeOpticalDistantTerrainTests` |

## State and clear

| File | Kind | Lines | Change | Use | Test |
| --- | --- | --- | --- | --- | --- |
| `Rendering.D3D12/GpuDevice.cs` | clear | 1 | turns | Clear value of the scene depth: 1 becomes 0. It must equal the value of the clear itself. | `WarpReadbackTests` |
| `Rendering.D3D12/GpuPipeline.cs` | clear | 7 | turns | `ClearFrameDepth` clears the scene depth, with 1 as the default of its parameter. Its calls here take the default and follow. | `WarpReadbackTests` |
| `Rendering.D3D12/GpuTerrainAtlasSky.cs` | clear | 4 | turns | The same at the start of the fused render pass. Without terrain in the changed part, one call clears to the depth of the fused sky, one step below 1. It does not take the default, and would stay at the near end. | `OrbitalAtlasFusionTests` |
| `Rendering.D3D12/GpuPipeline.cs` | state | 2 | turns | `LESS` and, for the sky, `LESS_EQUAL`. The same function builds the pipeline of the shadow maps, which keeps `LESS`. The viewport keeps 0 to 1. | `SkyDepthTests` |
| `Rendering.D3D12/GpuRain.cs` | state | 1 | turns | `LESS`, without writing. | `SceneOutputRainTests` |
| `Rendering.D3D12/GpuWater.cs` | state | 1 | turns | `LESS`, where the surface writes its depth. | `SceneOutputWaterTests` |
| `Rendering.D3D12/GpuOpticalReducedClouds.cs` | state | 1 | keeps | Viewport of a pass without depth. | `ReducedCloudOpticalTests` |
| `Rendering.D3D12/GpuOpticalTemporalClouds.cs` | state | 1 | keeps | Viewport of a pass without depth. | `TemporalCloudOpticalTests` |

## Background at the far end

| File | Kind | Lines | Change | Use | Test |
| --- | --- | --- | --- | --- | --- |
| `Rendering.D3D12/Shaders/Sky.hlsl` | write | 2 | turns | The sky lies at 1, the cleared depth, and becomes 0. The other triangle is drawn without a depth test. | `SkyDepthTests` |
| `Rendering.D3D12/Shaders/SkyScatteringAtlas.hlsl` | write | 4 | turns | The same four times: whole screen, tiles and runs of tiles. | `OrbitalNativeCaptureTests` |
| `Rendering.D3D12/Shaders/TerrainAtlasSky.hlsl` | write | 1 | turns | The fused sky lies one step in front of the cleared depth. Next to 0 that step is a number that hardware may flush to 0, so it needs the smallest normal float. | `OrbitalAtlasFusionTests` |
| `Rendering.D3D12/Shaders/TerrainFlatSky.hlsl` | write | 1 | turns | The same for the flat background. | `OrbitalNativeCaptureTests` |
| `Rendering.D3D12/Shaders/SceneOutput.hlsl` | write | 1 | keeps | Triangle over the screen without a depth test. | `SceneOutputTests` |
| `Rendering.D3D12/Shaders/Interface.hlsl` | write | 1 | keeps | The interface has no depth test. | `SceneOutputInterfaceTests` |

## Water

| File | Kind | Lines | Change | Use | Test |
| --- | --- | --- | --- | --- | --- |
| `Rendering.D3D12/GpuWater.cs` | range | 2 | follows | Hands both planes to `WaterSurface`. | `SceneOutputWaterTests` |
| `Rendering.D3D12/GpuWater.cs` | read | 2 | keeps | Makes the scene depth readable and writable again. | `SceneOutputWaterTests` |
| `Rendering.D3D12/GpuSceneOutput.cs` | read | 1 | keeps | View of the scene depth for the water. | `SceneOutputWaterTests` |
| `Rendering/WaterSurface.cs` | matrix | 1 | keeps | Direction of the view. | `SceneOutputWaterSurfaceTests` |
| `Rendering/WaterSurface.cs` | unproject | 9 | turns | Scale and offset between depth and metres, from both planes. The width of the shore line uses the offset as the size of one step, which is far smaller with the range reversed. | `SceneOutputWaterSurfaceTests` |
| `Rendering/WaterSurface.cs` | compare | 4 | turns | A depth below 1 has ground behind the water. | `SceneOutputWaterSurfaceTests` |
| `Rendering/WaterSurface.cs` | write | 3 | turns | The surface stays one step in front of the cleared depth. See the fused sky. | `SceneOutputWaterSurfaceTests` |
| `Rendering.D3D12/Shaders/Water.hlsl` | read | 3 | keeps | The scene behind the water. | `SceneOutputWaterTests` |
| `Rendering.D3D12/Shaders/Water.hlsl` | unproject | 5 | turns | As in `WaterSurface.cs`. | `SceneOutputWaterTests` |
| `Rendering.D3D12/Shaders/Water.hlsl` | compare | 3 | turns | As in `WaterSurface.cs`. | `SceneOutputWaterTests` |
| `Rendering.D3D12/Shaders/Water.hlsl` | write | 4 | turns | As in `WaterSurface.cs`. The triangle over the screen keeps, because the pixel shader writes the depth. | `SceneOutputWaterTests` |

## Air, clouds and fog

| File | Kind | Lines | Change | Use | Test |
| --- | --- | --- | --- | --- | --- |
| `Rendering.D3D12/GpuOptical.cs` | projection | 2 | turns | Depth to metres for the composite, and a check of the lens. | `OpticalRadianceRangeTests` |
| `Rendering.D3D12/GpuOptical.cs` | matrix | 4 | turns | The check wants `M43` below 0, and it is the near plane above 0 then. The constants for the shader follow. | `OpticalRadianceRangeTests` |
| `Rendering.D3D12/GpuOptical.cs` | read | 3 | keeps | View of the scene depth and its changes of state. | `WorldForegroundOpticalTests` |
| `Rendering.D3D12/GpuOpticalVolume.cs` | read | 3 | keeps | The same for the volume route. | `WorldForegroundOpticalTests` |
| `Rendering.D3D12/GpuOpticalSessionGlobe.cs` | projection | 2 | turns | Depth to metres in flight. | `SessionGlobeOpticalTests` |
| `Rendering.D3D12/GpuOpticalSessionGlobe.cs` | matrix | 1 | follows | `M33` and `M43` for the shader. | `SessionGlobeOpticalTests` |
| `Rendering.D3D12/Shaders/Optical.hlsl` | read | 3 | keeps | Depth of the pixel. | `WorldForegroundOpticalTests` |
| `Rendering.D3D12/Shaders/Optical.hlsl` | compare | 5 | turns | A depth of 1 is sky, and below 1 is ground. | `WorldForegroundOpticalTests` |
| `Rendering.D3D12/Shaders/Optical.hlsl` | unproject | 1 | follows | `y / (depth + x)` is right for both ranges, with `x` = `M33` and `y` = `M43`. | `OpticalRadianceRangeTests` |
| `Rendering.D3D12/Shaders/ReducedClouds.hlsli` | read | 3 | keeps | Depth of the pixel and its neighbours. | `ReducedCloudOpticalTests` |
| `Rendering.D3D12/Shaders/ReducedClouds.hlsli` | compare | 3 | turns | Only sky takes clouds of a lower resolution. | `ReducedCloudOpticalTests` |
| `Rendering.D3D12/Shaders/TemporalClouds.hlsli` | read | 2 | keeps | Depth of the pixel. | `TemporalCloudOpticalTests` |
| `Rendering.D3D12/Shaders/TemporalClouds.hlsli` | compare | 2 | turns | Only sky takes clouds of earlier frames. | `TemporalCloudOpticalTests` |
| `Rendering.D3D12/Shaders/GroundFog.hlsli` | compare | 2 | turns | Fog ends at ground, which has a depth below 1. | `GroundFogBlendOpticalTests` |
| `Rendering.D3D12/Shaders/GroundFog.hlsli` | unproject | 5 | follows | Depth to metres by the lens or by the proved bounds. | `GroundFogBlendOpticalTests` |
| `Rendering.D3D12/CloudShadowConstants.cs` | matrix | 1 | keeps | Axes of the planet. | `CloudShadowTests` |

## Proofs of coverage

| File | Kind | Lines | Change | Use | Test |
| --- | --- | --- | --- | --- | --- |
| `Rendering.D3D12/GpuOpticalVolumeAdmission.cs` | projection | 1 | turns | The lens that the proof covers. It has to be the one that draws. | `VolumeAuroraNearClipNativeTests` |
| `Rendering.D3D12/GpuOpticalVolumeAdmission.cs` | range | 2 | turns | Its planes, and the free space around the camera in metres, which keeps. | `VolumeAuroraNearClipNativeTests` |
| `Rendering.D3D12/GpuOpticalVolumeForegroundExtras.cs` | projection | 1 | turns | The lens for the bounds of a stored depth. | `WorldForegroundOpticalTests` |
| `Rendering.D3D12/GpuOpticalVolumeForegroundExtras.cs` | matrix | 1 | follows | `M33` and `M43` for the shader. | `WorldForegroundOpticalTests` |
| `Rendering.D3D12/GpuOpticalRasterCoverage.cs` | matrix | 15 | turns | Accepts only `M33 < -1` and `M43 < 0`. Finds the near plane by `z`, the far plane by `w - z`, and the depth at infinity as `-M33`. `w - z` is the near plane with the range reversed. The condition for the far plane has to go, not to be mirrored: `z` is a constant of a few centimetres there, and no tolerance scaled by coordinates fits below it. | `OpticalRasterCoverageTests` |
| `Rendering.D3D12/GpuOpticalRasterPrefixPlanes.cs` | matrix | 1 | turns | The far plane as one of the planes that bound a ray. It goes. | `OpticalRasterPrefixPlaneTests` |
| `Rendering.D3D12/D3D12VolumeOpticalRasterObservation.cs` | matrix | 5 | turns | The same conditions for the lens as in the proof. | `VolumeOpticalRasterObservationTests` |
| `Rendering.D3D12/Shaders/Sky.hlsl` | unproject | 1 | keeps | Layout of the constants. | `WorldForegroundOpticalTests` |
| `Rendering.D3D12/Shaders/VolumeForeground.hlsli` | unproject | 11 | turns | Metres with proved error bounds. Delta, numerator and denominator all change their sign. The guard `denominator.y >= 0` would refuse every pixel. The error is added to the numerator to shorten the ray; added to a positive numerator it would carry the ray behind the surface, so it has to be subtracted. Turning the guard alone breaks the proof without a sign of it. The part that keeps the ray in front of the far plane goes. | `WorldForegroundOpticalTests` |
| `Rendering.D3D12/Shaders/VolumeForeground.hlsli` | compare | 3 | turns | A depth of exactly 1 is sky. The valid range stays 0 to 1. | `WorldForegroundOpticalTests` |

## Captures

| File | Kind | Lines | Change | Use | Test |
| --- | --- | --- | --- | --- | --- |
| `Rendering.D3D12/GpuPipeline.cs` | read | 7 | keeps | Views of the depth target, its changes of state, and the copy for a capture. The captured numbers turn, see below. | `WarpReadbackTests` |
| `Rendering.D3D12/GpuReadback.cs` | read | 0 | turns | Copies the stored numbers into the capture and into `DepthAt`. The place to convert them. | `WarpReadbackTests` |
| `Rendering.D3D12/GpuUserInterface.cs` | read | 1 | keeps | The copy for a capture with the interface. | `SceneOutputInterfaceTests` |

## Shadow maps, which keep their range

| File | Kind | Lines | Change | Use | Test |
| --- | --- | --- | --- | --- | --- |
| `Rendering.D3D12/ShadowCascade.cs` | range | 4 | keeps | Distances in metres. | `ShadowTests` |
| `Rendering.D3D12/ShadowCascade.cs` | matrix | 2 | keeps | Axes of the camera. | `ShadowTests` |
| `Rendering.D3D12/GpuShadows.cs` | clear | 2 | keeps | Cleared to 1. | `ShadowTests` |
| `Rendering.D3D12/GpuShadows.cs` | state | 1 | keeps | Viewport. | `ShadowTests` |
| `Rendering.D3D12/GpuPropShadows.cs` | state | 1 | keeps | `LESS`. | `PropShadowTests` |
| `Rendering.D3D12/Shaders/Cube.hlsl` | read | 2 | keeps | Both maps. `CompareShadowQuad` compares them with `step`. | `ShadowTests` |
