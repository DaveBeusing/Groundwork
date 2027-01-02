# Rain and snow

`RenderScene.Rain` and `VolumeCamera.Rain` draw rain around the camera. The host decides when and where it rains and how
bright a drop is. It is opt-in and needs the [scene color output](scene-color-output.md). Without a value, or with a
strength of zero, the frame has no extra pass and no extra resource, and its pixels do not change.

## Input

- **Upright frame:** the host picks a fixed point on the ground, a unit axis to the east and one upwards. It gives the
  position of the camera in that frame. The planet is round, so the host picks a new frame after some distance. All
  streaks then jump once. As long as the frame stays, they keep their place in the world. The render origin has no part in it.
- **Time:** the streaks follow from the time of the weather alone and stand still while it does.
- **Ground:** `RenderRainGround` holds the height at which rain ends for 24 x 24 columns of one square metre. An unknown
  column stays dry, and so does everything outside the map. Streaks are visible up to 11 m away and the map reaches 12 m,
  so the host moves it with every column that the camera crosses. Only the new row needs a look at the world. Heights are stored in centimetres, 1,152 bytes in all.
- **Snow:** `RenderRain.Snow` is the frozen part, from 0 for rain to 1 for snow. The host derives it, for example from the
  temperature of the air at the camera. Everything else keeps its meaning.

## Drawing

The `Rain` pass runs after sky, clouds and fog and before `SceneOutput`. It draws two volumes that move with the camera:

| Volume | Size | Streak | Visible between |
| --- | ---: | ---: | ---: |
| near | 8 m | 0.4 m x 4 mm | 0.3 and 4 m |
| far | 24 m | 0.9 m x 12 mm | 3 and 11 m |

- **No particles:** the vertex shader derives each streak from its number by a hash. The volume repeats, so a streak that
  leaves on one side enters on the other, where it is invisible. Nothing is kept between frames.
- **Number:** 16,384 per volume times the square of the strength, so 4,096 at 0.5. The last sixteenth fades in, so a
  shower grows without single streaks popping up.
- **Fall:** four speeds from 7 to 10 m/s. The CPU reduces time and position in double precision to a part of the volume.
- **Width:** at least one pixel of the scene, also below a limited scene extent. A widened streak is fainter by the same factor.
- **Depth:** terrain and objects hide rain behind them. The pass writes no depth and leaves the alpha of the scene color
  alone, which marks the stars.

## Snow

Flakes run in the same pass, with the same ground, constants and root, but with shaders and a pipeline of their own. The
shaders of rain are unchanged.

| Volume | Size | Flake | Sway | Visible between |
| --- | ---: | ---: | ---: | ---: |
| near | 8 m | 8 to 18 mm | 0.10 m | 0.5 and 3.8 m |
| far | 24 m | 19 to 45 mm | 0.25 m | 2.8 and 11 m |

- **Number:** two flakes take the place of one streak, because slow flakes stand closer in the air. A flake is one triangle,
  so the number of vertices stays the same. Sleet with 0.3 keeps 70 % of the streaks. The last sixteenth of each kind
  fades in, so rain turns to snow without single flakes popping up.
- **Motion:** four speeds from 0.8 to 1.6 m/s. Each flake also circles about its fall line in 2.9 to 6.1 seconds, half of
  them backwards. So they sway in the world without a common drift.
- **Width:** at least one and a half pixels. A widened flake is fainter by the square of the factor.
- **Ground:** a flake ends when its centre reaches the top of its column. Snow on the ground belongs to the host.

`RainStreaks` and `SnowFlakes` are the CPU references for the placement. WARP tests compare them with the image.

The first frame with rain creates the pipeline and an upload buffer of 1,536 bytes for each frame in flight, in the
`SceneColor` ledger. If that fails, the renderer goes on without rain and does not try again.
The first frame with snow creates the second pipeline. If only that fails, frames with snow stay dry.

## Wet ground

`RenderRain.GroundWet` says how wet exposed terrain is, from 0 to 1. It is opt-in and adds no pass, texture or draw. It works
at strength zero too, so the host can let the ground dry after the rain. Without it, constants and pixels do not change.

- **Where:** the ground map decides within 12 m. Ground below a roof and unknown columns stay dry. Ground up to 0.5 m below the
  top of its column is wet, and up to 2 m on steep slopes, because one height stands for a whole square metre. The last 2 m
  of the map blend into the ground outside, where all ground counts as exposed. Faces that point down stay dry.
- **Sea:** ground below the sea of `RenderScene.Water` stays as it is. The effect grows over the first half metre above it, where
  the waves have [their own wet ground](water.md).
- **Darker:** dark earth loses up to 45 % of its reflectance, snow almost nothing.
- **Reflection:** water reflects 2 % from above and much more at a flat angle. Wet ground shows `RenderRain.Light` as the
  color of the sky, and the sun as a wide glint. Shadows and clouds take the sun away. This needs `Sunlight`.
  The glint ends where the ground turns away from the sun, as its other light does.
- **Puddles:** they stand where the coarse layer of the [fine structure](terrain-grain.md) is low, and only up to about 10
  degrees of slope. They cover about a sixth of flat ground, are level and mirror more. Like that layer, they keep their place when the render origin
  moves and fade out before they flicker. They need `TerrainGrain`.
- **Surroundings:** `RenderRain.GroundReflections` shows the forest and the mountains in puddles and, blurred, on wet ground. Without it
  ground at a flat angle is as bright as the sky, even in front of a dark forest. See [reflections](scene-reflection.md).

`WetGround` is the CPU reference, and WARP tests compare the image. The constants fill the free end of the block for white
ground. The GPU limit is 0.1 ms more for a terrain pass whose ground fills the screen in 1920x1080. On the reference
machine it took about 0.08 ms. `benchmarks/Measure-OpticalEffects.ps1` shows it as `terrainUs` of `ground-wet` minus
`ground-grain`.

Terrain with a material, props and the globe stay dry. Ground in a cave more than 12 m from the camera gets wet, unless the
host sets the value to zero there. Puddles show one color of the sky unless `GroundReflections` is on. The bed of a lake gets wet like open ground, because the
terrain pass does not know the lakes.

## Limits

- The proposed GPU limits are 0.3 ms at ordinary and 0.5 ms at full strength in 1920x1080. They are not measured yet.
  They hold for snow too. `benchmarks/Measure-OpticalEffects.ps1` reports the pass as `rainUs`.
- The pipeline is created on the render thread in the first frame with rain. `PipelineTrace` records
  how long that takes. It is not measured yet.
- Clouds and fog do not cover the streaks. All of them are within 12 m of the camera.
- A roof is as exact as its columns. Rain can end up to one metre beside the edge of a roof.
- No splashes, ripples, wind or shadows.
- The diagnostic snapshot grows by 8 bytes for the new pass, also without rain.
