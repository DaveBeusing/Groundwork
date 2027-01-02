# Ambient occlusion

`RenderScene.AmbientOcclusion` and `VolumeCamera.AmbientOcclusion` darken corners, gaps and contact lines, where less light
arrives from the sky. Plants, rocks and buildings then stand on the ground instead of floating over it. It is opt-in and
needs the [scene color output](scene-color-output.md). Without a value, or with a strength of zero, the frame has no extra
pass and no extra resource, and its pixels do not change. [#577](https://github.com/DaveBeusing/Groundwork/issues/577)

## Input

- **Radius:** how far a surface can take light from another, 0.05 to 8 m. 1.5 m suits plants and rocks.
- **Strength:** 0 to 1.

## Drawing

Everything comes from the depth of the scene. No normals target, no mesh data and no state between frames.

| Pass | Runs after | Writes |
| --- | --- | --- |
| `AmbientOcclusion` | terrain and objects | `R16G16_FLOAT` target with half the width and height of the scene |
| `AmbientOcclusionApply` | `AmbientOcclusion` | scene color, multiplied |

- **Order:** before water, sky, clouds, fog and rain, so none of them gets darker. Objects that blend after the sky are not
  affected either.
- **Foreground route:** it draws the opaque world twice at the same depth. One result serves both, and
  `ForegroundLegacyAmbientOcclusionApply` is the second multiplication. Where the composite covers every opaque pixel, the
  world is drawn once, and only the optical image is multiplied.
- **First pass:** it runs for one of four pixels and stores the depth of that pixel too. The surface there follows from the
  neighbours in the full depth. Eight samples on a spiral add up how far
  the surroundings rise above it. The search covers at most a fifth of the height of the image.
- **No noise:** the spiral turns in a pattern of 4 x 4 values, and the second pass takes the mean of exactly one pattern for every
  pixel. Values at another depth count only if there is none at the same depth, such as on thin grass. So the effect does not
  leak over edges.
- **Sunlight:** only light from the sky should get darker. The color holds both, so the pass estimates the share of the sky
  from `RenderScene.Sunlight` and the direction of the surface. It does not know whether a shadow lies there. Half of the
  effect therefore stays on surfaces that face the sun.
- **Distance fog** of the scene is part of the color already. The effect fades by its opacity. In the foreground
  route the optical image gets that fog later, so the effect is a little too weak there.
- **Distance:** it fades out from 40 to 80 m. Farther pixels stop after one depth sample.

`AmbientOcclusion` is the CPU reference for both passes. A WARP test compares the image with it.

The first frame with the effect creates the pipelines and the target, one byte per pixel of the scene in the `SceneColor` ledger. If that
fails, the renderer goes on without the effect and does not try again.

## Limits

- The proposed GPU limit is 0.30 ms at 1920x1080 on the reference laptop with ground across the whole screen. A first
  version with a value for every pixel took 0.48 ms there, and this one is not measured yet. `benchmarks/Measure-OpticalEffects.ps1` reports the passes as `occlusionUs` in the effect `ground-occlusion`.
- The depth knows only what the camera sees. Something behind an edge or outside of the image does not darken anything, so
  the effect can change at the edge of the image while the camera turns.
- Light that a surface emits gets darker in corners as well.
- It covers the radius around a surface. It does not make the inside of a cave dark; the host sets that light.
- The pipelines are created on the render thread in the first frame with the effect. How long that takes is not measured yet.
- The diagnostic snapshot grows by 24 bytes for the new passes, also without the effect.
