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

- **Lakes:** `RenderWater.Lakes` holds up to 16 lakes above the sea, each with an axis from the planet center, a level and a
  radius. The host picks those that matter around the camera. The ground at the edge must be higher than the lake, because
  the surface ends there without a shore of its own.

## Drawing

No mesh, no streaming and no state between frames. A triangle covers the screen, and each pixel cuts its ray with the sphere.

| Pass | Runs after | Writes |
| --- | --- | --- |
| `Water` | terrain and objects | color, blended over the scene |
| `WaterDepth` | `Water` | depth of the surface |
| `Underwater` | sky, clouds and fog | color between the scene and a camera below the surface |

- **Order:** after `WaterDepth` the surface counts as opaque. Sky, clouds, ground fog and rain end at it like at terrain.
  The foreground route draws the opaque world twice, so it draws the water twice as well.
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

### Lakes

- Each lake is a sphere of its own, cut off at its radius, with the same shader, light and phases of its own waves. Its wind
  is 0.4 of the wind at sea.
- The passes draw one more triangle for each lake, after the sea. A box around the lake limits it to the pixels that it can
  cover. Lakes outside of the image or above the camera are left out.
- A camera in a lake sees the water of this lake. The pass `Underwater` then takes its values, and the surfaces of the sea and
  of other lakes are not drawn.

`WaterSurface` is the CPU reference for all of this. A WARP test compares color and depth with the image.

The first frame with water creates the pipelines and an upload buffer of 17 times 512 bytes for each frame in flight, in the
`SceneColor` ledger. If that fails, the renderer goes on without water and does not try again. With the scene color output,
the depth target always allows a shader view.

## Limits

- The proposed GPU limits at 1920x1080 on the reference laptop are 0.6 ms with the whole screen covered and 0.2 ms with a
  coast in view. They are not measured yet. `benchmarks/Measure-OpticalEffects.ps1` reports the passes as `waterUs`.
- The pipelines are created on the render thread in the first frame with water. How long that takes is not measured yet.
- The camera is either above or below. There is no line of water across the picture at the moment of crossing.
- Lakes are round. Their GPU time is not measured yet. [#528](https://github.com/DaveBeusing/Groundwork/issues/528)
- The depth buffer limits how far shallow water can be told from its ground. With a near plane of 0.08 m, ground 20 m deep
  counts as dry in some places from 20 km away. Views from that far need a larger near plane, as the globe has.
- No foam, no caustics, no shadows on the water and no reflection of terrain.
- The diagnostic snapshot grows by 40 bytes for the new passes, also without water.
