# Water

`RenderScene.Water` and `VolumeCamera.Water` draw a sea around a planet, from the beach, from the air, from orbit and from
below the surface. The host decides how high it stands, how it is lit and how windy it is. It is opt-in and needs the
[scene color output](scene-color-output.md). Without a value the frame has no extra pass and no extra resource, and its
pixels do not change. [#526](https://github.com/DaveBeusing/Groundwork/issues/526)

## Input

- **Surface:** a sphere around the planet center. The renderer needs the position of the camera in the axes of the planet,
  in double precision. The axes of the scene must be parallel to them. The render origin has no part in it.
- **Light:** the radiance of the sky above and at the horizon for the reflection, and the radiance of deep water. The host
  derives them from its time of day. The glint follows `RenderScene.Sunlight`, or
  `RenderWater.Sunlight` where the scene lights its ground with a tint alone, such as a globe without normals.
- **Water:** the light lost per metre in red, green and blue. Red fades first in clear water, blue last.
- **Wind:** changes slope and height of the waves and how many of them break. `RenderWater.WindDirection` says where they run
  to. Without it a steady wind blows around the planet. At a wind of 0 the surface is a smooth sphere.

- **Lakes:** `RenderWater.Lakes` holds up to 16 lakes above the sea, each with an axis from the planet center, a level and a
  radius. The host picks those that matter around the camera. The ground at the edge must be higher than the lake, because
  the surface ends there without a shore of its own.

- **Ice:** `RenderWater.Ice` draws floes around both ends of an axis. The host gives the latitude where they start for 16
  longitudes at each pole, so the ice can follow its climate. `RenderLake.Ice` freezes a lake by a share. Without a value
  the water keeps its bits.

## Drawing

No mesh, no streaming and no state between frames. A triangle covers the screen, and each pixel cuts its ray with the waves.

| Pass | Runs after | Writes |
| --- | --- | --- |
| `Mirror` | terrain and objects, only with reflections | nearest depth and color of the scene in levels |
| `Water` | terrain and objects | color, blended over the scene |
| `WaterDepth` | `Water` | depth of the surface |
| `ForegroundWaterCopy` | `WaterDepth`, on the foreground route | the finished water in the replayed world |
| `Underwater` | sky, clouds and fog | color between the scene and a camera below the surface |
| `Spray` | sky, clouds and fog, before rain | drops of breaking waves over the scene |

- **Order:** after `WaterDepth` the surface counts as opaque. Sky, clouds, ground fog and rain end at it like at terrain.
  The foreground route draws the opaque world twice, but computes the water once, in the optical world. `ForegroundWaterCopy`
  puts the finished water into the replayed world, which stays in view where the composite has no proof, mostly far away. The
  alpha of the optical target marks the water for it. Over the globe of an orbital session and with ground to the horizon the
  composite covers every opaque pixel. There the world is drawn once and needs no copy. Only the replayed sky stays, because
  pixels without ground have no full proof and carry the mark of point sources. It runs after `WaterDepth` and ends there.
  A covered pixel whose light is not finite stays black there, because no second world lies below it.
- **Ground below:** the pass reads the scene depth. The way through the water, down and back up, gives the color. A second
  shader output holds the part of the scene that stays for each color, so no copy of the scene is needed. Refraction does
  not bend the ground.
- **Shore:** reflection and glint fade in over the first 12 cm of water. Far away the limit grows with the step of the
  stored depth.
- **Waves:** 24 plane waves through the space of the planet, from 0.25 to 31 m, cut by the surface. They have no seam and
  no chart, and they move with the speed of real waves of their length. Long waves push short ones. The CPU reduces their
  phase in double precision.
- **Ripples:** shorter ones would sparkle from frame to frame in the sun. They only roughen the surface, more with more wind.
- **Simple sea:** `RenderWater.Simple` has 16 waves from 0.45 m, which only change the slope of the sphere. It has
  neither ripples, foam nor wet ground, and a pixel shader of its own, `WaterSimple`, that does not pay for what it leaves out.
- **Direction:** a plane wave cannot turn without a jump. Each one therefore takes the direction closest to its place beside
  the wind from a fixed set of 96, and fades out where the next direction takes over. Long waves keep closer to the wind.
- **Height:** the eight longest waves, from 5 m, have a height: a spread of 0.3 m in a fresh breeze and 0.4 m in a storm, at
  most three times that. Each pixel searches for the first crossing of its ray in up to 10 steps, 20 for a camera between the
  crests, and a curve through three heights gives the exact place. Crests are steeper than troughs. Three slow noise fields bend the crests and gather high waves in groups.
- **Limits of the height:** waves flatten to a quarter over shallow ground, which lets them lap at the beach, and close to a
  low camera, so they never cover it. Ice calms them, and closed ice lies still. The height fades
  from two pixels of spread and ends at half a pixel, where the surface is the sphere. At a low angle a wave of one pixel would
  otherwise reach metres across a distant beach for a single frame. The foam that stays behind a crest fades with it,
  and its mean takes over as the long waves fade.
- **Depth:** `WaterDepth` writes the smooth sphere, and the shape of the waves only where crests rise above its horizon for a
  low camera. Sky, clouds, fog and rain do not need more.
- **Foam:** crests above a height break. In a storm their foam covers a tenth of the open sea, below a wind of 0.15 there is none. It stays
  behind for about a second, for which the longest waves turn back three times, tears into bands and becomes its mean far away. Over shallow ground more crests break, fewer again on a wide shoal. The
  edge of the water has foam of its own, most as a wave runs up. Foam is off-white, so bright sun does not burn it out. Foam is lit as the ice is, and needs sunlight.
- **Wet ground:** ground just above the water, as high as the waves reach there, is darker up to 160 m away. This includes any other
  object at that height.
- **Light on the ground:** with `RenderWater.SeabedLight`, waves gather sunlight into moving lines on ground up to 8 m deep.
  Seven waves from 0.4 to 1.3 m act as lenses above the place where the bent sunlight enters. The ground keeps its brightness
  on average, on lakes too, in the distance the pattern fades, and it ignores shadows on the ground. A simple sea and a camera below the surface show none.
- **Light in crests:** the color of deep water grows with the height of the wave, most against the sun.
- **Reflections:** with `RenderWater.Reflections`, water shows the terrain and the objects around it, where the image shows them.
  See [Reflections from the image](scene-reflection.md). It is an opt-in preview. A simple sea has none. Ice stays matte.
- **Distance:** a wave fades out as soon as a pixel covers more of it than it can show. Its slope then widens the glint
  and lowers the reflection at the horizon, so distant water neither flickers nor turns into a mirror.
- **Spray:** places on a grid of 2.5 m ask in turn, every five seconds, whether a crest breaks there. If so, up to seven small
  clouds fly from it with the wind for 1.6 s, fewer of them close to the camera and far away. Everything follows from place
  and time, without a state. The CPU places at most 512 clouds up to 54 m away and leaves out the farthest if there are more.
  A frame without one has no `Spray` pass. Close to the camera the mist shows single drops. It ends at terrain and at the
  surface. Cloud layers dim the sunlight of each small cloud at its middle. There is none on lakes, under ice, in the simple sea, below a wind of 0.15 or above 60 m.
- **Coast:** `RenderWater.Shore` is a small grid with the height of the ground around the camera. Where it is shallow, more waves
  break into spray, and land has none. Without it only the crests of the open sea spray.
- **Fog:** the distance fog of the scene covers water as it covers terrain.
- **From below:** the surface shows the sky inside of a cone of 49 degrees and is a mirror outside of it.

### Lakes

- Each lake is a sphere of its own, cut off at its radius, with the same shader, light and phases of its own waves. Its wind
  is 0.4 of the wind at sea.
- Lakes have waves of at most 9 m and no wet ground.
- The passes draw one more triangle for each lake, after the sea. A box around the lake limits it to the pixels that it can
  cover. Lakes outside of the image or above the camera are left out.
- A camera in a lake sees the water of this lake. The pass `Underwater` then takes its values, and the surfaces of the sea and
  of other lakes are not drawn.

### Ice

- Floes are the cells around scattered points in the space of the planet, 16 m wide on the sea and 7 m on lakes. Bent
  borders and an own size for each floe hide the lattice. They stay in the world, have no seam and need no texture.
- The share of ice grows from the edge to the pole. Noise with cells of 1000 and 333 m opens and closes whole fields. A
  closed cover keeps fine cracks, 90 % ice and 10 % water.
- A pixel that holds whole floes shows their mean, so ice does not flicker from the air or from orbit. The search for the
  nearest points is skipped there and wherever no ice lies.
- Closed ice skips the waves of the water below it, and ice far behind the edge skips the noise of the fields. Neither changes
  the image.
- Ice is lit by the same sunlight as the glint, as flat matte ground. Without any it is black. It hides the water, its reflection and its glint.
- It is a picture without height or collision. Within 1 to 3 m of the camera it opens, so a swimmer does not look into it.
  From below it is a dim blue ceiling and no mirror.

`WaterSurface` is the CPU reference for all of this. A WARP test compares color and depth with the image.

The first frame with water creates the pipelines and an upload buffer of 17 times 1280 bytes for each frame in flight, in the
`SceneColor` ledger. If that fails, the renderer goes on without water and does not try again. The first frame with spray
does the same for one pipeline and 16640 bytes for each frame in flight. With the scene color output,
the depth target always allows a shader view.

## Limits

- The proposed GPU limits at 1920x1080 on the reference laptop are 0.6 ms with the whole screen covered and 0.2 ms with a
  coast in view. `benchmarks/Measure-OpticalEffects.ps1` reports the passes as `waterUs`:
  the view `globe-down` fills the screen, and `layers-water` in `world-day` looks along the beach to the horizon.
  `clouds-reduced-water-simple` is the simple sea in the same view, and `clouds-reduced-water-sun`
  adds sunlight with its foam and glint. `clouds-reduced-water-seabed` also has the light on the ground. `clouds-reduced-water-mirror`
  has reflections instead, and includes the pass `Mirror`. `clouds-reduced-water-spray`
  is a storm with flying drops, whose pass counts as `rainUs`.
- On the reference laptop the full sea took 0.68 ms along the beach and the simple sea 0.20 ms, while the foreground route still
  computed the water twice. It now does so once and copies the result. A new GPU measurement is open.
  Those views had no sunlight, so the time of foam, glint and the light on the ground is not measured yet.
- The waves do not follow the coast: without a map of the ground they do not turn towards the beach. They are a picture only.
  `RenderWater.RadiusMeters` stays the level for the game.
- The pipelines are created on the render thread in the first frame with water. How long that takes is not measured yet.
- The camera is either above or below. There is no line of water across the picture at the moment of crossing.
- Lakes are round. Their GPU time is not measured yet; `layers-water-lake` in `globe-down` reports a lake across the screen. [#528](https://github.com/DaveBeusing/Groundwork/issues/528)
- The depth buffer limits how far shallow water can be told from its ground. With a near plane of 0.08 m, ground 20 m deep
  counts as dry in some places from 20 km away. Views from that far need a larger near plane, as the globe has.
- The GPU time of ice is not measured yet; `layers-water-ice` in `globe-down` reports closed ice across the screen. Close floes cost a search over 27 points for each pixel.
- Spray takes no distance fog, because it ends after 54 m. It meets solid objects with a hard edge.
- The light on the ground comes from the full sea alone. Terrain neither shades the water nor shows in its reflection.
- The diagnostic snapshot grows by 40 bytes for the new passes, also without water.
