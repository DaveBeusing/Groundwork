# Water

`RenderScene.Water` and `VolumeCamera.Water` draw a sea around a planet, from the beach, from the air, from orbit and from
below the surface. The host decides how high it stands, how it is lit and how windy it is. It is opt-in and needs the
[scene color output](scene-color-output.md). Without a value the frame has no extra pass and no extra resource, and its
pixels do not change. [#526](https://github.com/DaveBeusing/Groundwork/issues/526)

## Input

- **Surface:** a sphere around the planet center. The renderer needs the position of the camera in the axes of the planet,
  in double precision. The axes of the scene must be parallel to them. The render origin has no part in it.
- **Light:** the radiance of the sky above and at the horizon for the reflection, and the radiance of deep water. The host
  derives them from its time of day. The glint follows `RenderScene.Sunlight`.
- **Water:** the light lost per metre in red, green and blue. Red fades first in clear water, blue last.
- **Wind:** changes the slope of the waves. The surface itself stays a sphere, so waves do not lap over the beach.

## Drawing

No mesh, no streaming and no state between frames. A triangle covers the screen, and each pixel cuts its ray with the sphere.

| Pass | Runs after | Writes |
| --- | --- | --- |
| `Water` | terrain and objects | color, blended over the scene |
| `WaterDepth` | `Water` | depth of the surface |
| `Underwater` | sky, clouds and fog | color between the scene and a camera below the surface |

- **Order:** after `WaterDepth` the surface counts as opaque. Sky, clouds, ground fog and rain end at it like at terrain.
  The foreground route draws the opaque world twice, so it draws the water twice as well.
  The globe of an orbital session is the exception: the composite covers every opaque pixel there, so the water in the
  covered replay is left out.
- **Ground below:** the pass reads the scene depth. The way through the water, down and back up, gives the color. A second
  shader output holds the part of the scene that stays for each color, so no copy of the scene is needed. Refraction does
  not bend the ground.
- **Shore:** reflection and glint fade in over the first 12 cm of water. Far away the limit grows with the step of the
  stored depth.
- **Waves:** 16 plane waves through the space of the planet, from 0.45 to 31 m, cut by the surface. They have no seam and
  no chart, and they move with the speed of real waves of their length. Long waves push short ones, which breaks up the
  regular pattern. The CPU reduces their phase in double precision.
- **Distance:** a wave fades out as soon as a pixel covers more of it than it can show. Its slope then widens the glint
  and lowers the reflection at the horizon, so distant water neither flickers nor turns into a mirror.
- **Fog:** the distance fog of the scene covers water as it covers terrain.
- **From below:** the surface shows the sky inside of a cone of 49 degrees and is a mirror outside of it.

`WaterSurface` is the CPU reference for all of this. A WARP test compares color and depth with the image.

The first frame with water creates the pipelines and an upload buffer of 512 bytes for each frame in flight, in the
`SceneColor` ledger. If that fails, the renderer goes on without water and does not try again. With the scene color output,
the depth target always allows a shader view.

## Limits

- The proposed GPU limits at 1920x1080 on the reference laptop are 0.6 ms with the whole screen covered and 0.2 ms with a
  coast in view. They are not measured yet. `benchmarks/Measure-OpticalEffects.ps1` reports the passes as `waterUs`:
  the view `globe-down` fills the screen, and `layers-water` in `world-day` looks along the beach to the horizon.
- Up to a height of some hundred metres a pixel near the camera resolves almost all 16 waves, so skipping the others per
  pixel would save little there. From 4 km up about half of them fade out. The shader computes all of them everywhere.
- The pipelines are created on the render thread in the first frame with water. How long that takes is not measured yet.
- The camera is either above or below. There is no line of water across the picture at the moment of crossing.
- One level for the whole planet. Lakes above the sea follow with [#528](https://github.com/DaveBeusing/Groundwork/issues/528).
- The depth buffer limits how far shallow water can be told from its ground. With a near plane of 0.08 m, ground 20 m deep
  counts as dry in some places from 20 km away. Views from that far need a larger near plane, as the globe has.
- No foam, no caustics, no shadows on the water and no reflection of terrain.
- The diagnostic snapshot grows by 40 bytes for the new passes, also without water.
