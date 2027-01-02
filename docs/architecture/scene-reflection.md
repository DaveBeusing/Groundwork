# Reflections from the image

Water, puddles and wet ground show what stands around them. `RenderWater.Reflections` turns it on for water and
`RenderRain.GroundReflections` for [wet ground](rain.md). Both are opt-in previews. `SceneReflection` and `SceneReflectionImage` in `Groundwork.Rendering` are the CPU references for
`SceneReflection.hlsl`, `SceneReflection.hlsli` and `GroundReflection.hlsl`.

## Passes

- `Mirror` runs after all opaque passes and before `Water`. Two compute dispatches write six levels each, from half of the width
  and height down to 1/64: the nearest depth, and the color of the scene. One group of threads writes all levels of 64 x 64 pixels.
- `Water` then runs with the pixel shader `WaterMirror`. Each pixel of water follows one ray. Without reflections the frame has the
  old shader, no extra pass and no extra resource, and its pixels do not change.
- `GroundMirror` runs between both on frames with reflecting wet ground. See below.
- At 1920x1080 the textures take 8 MiB, and the marks of wet ground 4 MiB more. The first frame with reflections creates them, in the `SceneColor` ledger. If that fails,
  the water keeps the computed sky and does not try again.

## How a ray finds its picture

- **Pyramid:** each level halves the image and keeps the nearest depth of every cell, seven levels at most with the image itself. A
  cell at the right or lower edge covers fewer pixels, so a shift of the pixel always gives its cell.
- **Walk:** over the image 1 / view depth is linear. Where the ray is nearer than the nearest depth of a cell, the whole cell is
  behind it and is skipped, and the next cell is one level larger. Otherwise the ray looks at a finer level, down to one pixel.
- **Meeting:** a ray that was in front and goes behind a pixel meets it, if it is behind by less than 0.3 m and 2 % of the
  distance. The image does not tell how thick things are. Farther behind, the ray goes on and may come out again, so a post in
  front does not cut a hole into the far shore.
- **Own surface:** a pixel that lies lower over the mirror than half of the height of the ray is the mirror itself.

## What the image does not show

- **Below:** a ray that leaves the image there keeps the computed sky. Over the last 6 % the weight fades.
- **Above:** a camera that looks down cuts off the forest behind a lake. The scene goes on like its first row, with a blur that grows, and
  ends between a sine of 0.1 and 0.6 above it. Where this row lies below the horizon it shows ground, so the sky begins there, and the
  last 6 % fade.
- **Beside the image:** the scene goes on like its first or last column. Sky there would be a bright strip in the reflection of a forest.
- **Behind something:** a ray that ends behind a thing takes the color of that thing. Sky there would sparkle in a dark shore.
- **Below the surface:** a wave can turn a ray down to the next wave. That wave throws it up again, so the ray goes up by the same angle.
- **Close to the view:** where the ray moves by less than a pixel, the reflection shows what the image has there without the mirror.

## Color

- The alpha of the color levels is the share of pixels that hold any scene. The sky is drawn later and has none, so it never
  darkens the edge of a mountain, and the computed sky fills the rest.
- Waves that a pixel cannot show blur the reflection. At a low angle the blur is much higher than wide, so four places along it read a
  level that fits its width. Below the foot of the reflected thing lies water again, so the blur ends there.
- A ray into the open sky takes the same blur at its end, so a blurred mountain has no sharp edge. From a mean square slope of
  0.03 the reflection fades to the computed sky, and at 0.06 no ray starts.
- Reflected ground has the distance fog of its whole way. Aerial haze of the sky counts up to the water only, so far mountains look a
  little clearer in the water than above it.

There is no noise and no state between frames.

## Wet ground

- **Marks:** only the shader of the terrain knows how wet a pixel is, whether a puddle stands there and how much sky it reflects. With
  reflections it writes this into the alpha of the scene color, below zero, where no other pass writes. `Mirror` copies it to a
  texture of its own, and `GroundMirror` puts the alpha of an opaque pixel back.
- **Addition:** with the mark, the terrain leaves out its share of `RenderRain.Light`, and `GroundMirror` adds what this share really
  shows: the scene, or the sky where the scene ends. So [shade in corners](ambient-occlusion.md) and near light in between change the
  ground alone. Near light comes before this addition, so wet ground throws no mirrored sky on things beside it. Ground with a share below 2 % follows no ray, and up to 5 % the scene fades in.
- **Normal:** puddles are level. Other ground takes the slope of 1 / view depth over the image, which gives the normal of a plane exactly.
- **Blur:** roughness 0.45 for earth and 0.08 for puddles, as in the glint of the sun.
- **Second reflection:** the color levels hold wet ground before this addition. Otherwise puddles on a slope would show the bright
  ground behind them.
- **Kept world:** where the composite of clouds keeps a replayed world, that image gets the reflection too, with its fog.
- A second scene in the frame, a camera under water or missing `Sunlight` turns it off.

On a software GPU the shader and the reference agree for 827,891 wet pixels in two views, 960x540: one of them differs by more than
4 of 255, all others by less than 0.3.

## Against an exact ray tracer

`SceneOutputReflectionReferenceTests` puts a plane mirror before six boxes, one of them a thin post and one in the air, and
compares each ray with an exact one.

- Every picture that the image shows is found, at most two pixels from its exact place. Edges may move by two pixels.
- Where the exact ray sees the sky, no box appears.
- At most one ray in 1,000 takes a surface for the thing that it closely passes behind.
- At 1920x1080 a ray reads 22 cells on average without the water in the pyramid and 28 with it. Water starts rays and never ends
  one, so the pyramid is built before the water.
- A ray along an upright edge walks pixel by pixel. The limit of 256 cells stops about one ray in 1,000 with a level
  camera and one in 400 with a strongly rolled one. It then takes the color at this edge.

## While the camera turns

A turn of 30 degrees a second at 60 images a second, over a lake before a forest, 480x270. "False change" is the measure of #582: the
share of pixels whose change differs by more than 0.05 from an image with 16 samples for each pixel.

| Wind | Water without reflections | Water with reflections | Forest itself |
| --- | --- | --- | --- |
| 0.1 | 0.09 % | 0.18 % | 30 % |
| 0.35 | 0.65 % | 0.63 % | 30 % |

Wet ground up to the edge of a forest, with puddles, 1.7 m above the ground: 7.93 % without reflections and 0.17 % with them. Without them
every small bump shows a bright sky that the forest really hides.

`TurningCameraSeesNoCrawlingReflection` keeps a smaller version of this.

## GPU time

Reference laptop, 1920x1080, fixed clock, one run on 2 January 2027 with `benchmarks/Measure-OpticalEffects.ps1`:

| Part | Day | Night | Limit |
| --- | --- | --- | --- |
| Water: `clouds-reduced-water-mirror` minus `clouds-reduced-water-sun` | 0.165 ms | 0.161 ms | 0.40 ms |
| Wet ground alone: `waterUs` of `layers-wet-mirror` | 0.351 ms | 0.356 ms | 0.40 ms, provisional |

## Open

- Ice shows no scene yet.
- The limit for wet ground is the one of water for now. It still needs a decision.
- The look in the game is not approved.
