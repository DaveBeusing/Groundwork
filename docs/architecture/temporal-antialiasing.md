# Temporal anti-aliasing

`D3D12SceneColorOutput.TemporalAntialiasing` keeps thin and distant geometry steady while the camera moves. Branches, trunks
and far tree crowns are often narrower than one pixel. With one sample per pixel they appear and vanish from frame to frame.
It is opt-in and part of the [scene color output](scene-color-output.md). Without it, every pass, target and pixel stays as it
is. [#582](https://github.com/DaveBeusing/Groundwork/issues/582)

## Drawing

Each frame moves its samples by less than half a pixel, in a cycle of eight places with a mean of zero. Only terrain, objects
and water move, through the origin of their viewport. Projection, culling, shadows, sky and clouds keep the centre of the pixel.

| Pass | Runs after | Writes |
| --- | --- | --- |
| `TemporalResolve` | sky, clouds, fog and water | one of two `R16G16B16A16_FLOAT` images with the extent of the scene |
| `TemporalCopy` | `TemporalResolve` | scene color |

- **Finding the last image:** terrain, objects and the water surface stand still in the world. The depth and both cameras then
  tell where a surface was. There is no motion target. The nearest depth among the neighbours counts, so the edge of a near
  surface moves with that surface. The sky follows the turn of the camera alone. A move of the local origin is included.
- **Mixing:** the new frame gets a share of 10 %. Colors count with their displayed brightness, so one very bright sample does
  not outweigh the others.
- **Old places:** mean and deviation of the 3 x 3 neighbours bound what the last image can contribute. Ground that appears
  behind a trunk, animated waves and moving objects then lose their old color.
- **Sharpness:** a Catmull-Rom filter reads the last image. Where there is one, `SceneOutput` leaves out its edge filter.
  An [interface](user-interface.md) that moves without a new scene shows the last image with the same choice, also over
  the held image of an orbital predecessor.
- **Stars** keep their exact value, because they are smaller than a pixel and the sky does not move its samples.
- **Rain** follows after the copy. Streaks never enter the history, which would wipe them out.

A new extent, another field of view, a turn of more than 30 degrees in one frame and a frame without the effect end the
history. A rejected frame never becomes the last image.

`TemporalAntialiasing` is the CPU reference for the resolve. A WARP test compares a moving camera with it.

The first frame with the effect creates the pipeline and both images. They take 16 bytes per pixel, about 32 MiB at 1920 x 1080,
in the `SceneColor` ledger. If that fails, the renderer goes on without the effect and does not try again.

## Optical routes

The [coverage proof](volume-aurora-coverage.md) of a clear sky holds for the centres of the pixels. Routes with clouds, aurora
or ground fog therefore use the effect only if the caller declares `ClearDepthIsSky`. Other optical frames have no moved samples
and no history.

## Quality

A CPU rasterizer drew the tree meshes of Worlds Yet Unseen, 240 x 100 pixels at the scale of 1080 lines, with a walk at 4.5 m/s.
"False change" is the share of pixels whose change between two frames differs from the image with 16 samples by more than 0.05.
"Error" is the mean distance to that image. Both use display values.

| Scene | False change: edge filter | temporal | Error: edge filter | temporal |
| --- | --- | --- | --- | --- |
| 8-20 m | 2.87 % | 2.01 % | 0.0026 | 0.0025 |
| 30-45 m | 3.59 % | 1.40 % | 0.0048 | 0.0042 |
| 60-90 m | 2.80 % | 0.47 % | 0.0049 | 0.0037 |
| 120-180 m | 1.93 % | 0.24 % | 0.0050 | 0.0030 |
| 250-380 m | 1.12 % | 0.18 % | 0.0038 | 0.0020 |
| 8-20 m, turning 30 degrees per second | 5.57 % | 5.88 % | 0.0058 | 0.0069 |
| 60-90 m, turning 30 degrees per second | 3.68 % | 1.89 % | 0.0033 | 0.0023 |

## Limits

- The proposed GPU limit is 0.30 ms at 1920x1080 on the reference laptop. It is not measured yet.
  `benchmarks/Measure-OpticalEffects.ps1` reports both passes as `temporalUs` in the effect `ground-temporal`.
- It does not help close trees during a fast turn. They get a little softer there.
- Objects that move by themselves have no motion of their own here. The neighbours bound the error, and fine detail on them gets softer.
- Dithered fades and animated waves are averaged like any other change.
- The pipeline is created on the render thread in the first frame with the effect. How long that takes is not measured yet.
- The diagnostic snapshot grows by 16 bytes for the new passes, also without the effect.
