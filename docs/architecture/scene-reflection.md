# Reflections from the image

Water shows what stands around it. `RenderWater.Reflections` turns it on. It is an opt-in preview without a qualified GPU time.
Wet ground follows (#623). `SceneReflection` and `SceneReflectionImage` in `Groundwork.Rendering` are the CPU references for
`SceneReflection.hlsl` and `SceneReflection.hlsli`.

## Passes

- `Mirror` runs after all opaque passes and before `Water`. Two compute dispatches write six levels each, from half of the width
  and height down to 1/64: the nearest depth, and the color of the scene. One group of threads writes all levels of 64 x 64 pixels.
- `Water` then runs with the pixel shader `WaterMirror`. Each pixel of water follows one ray. Without reflections the frame has the
  old shader, no extra pass and no extra resource, and its pixels do not change.
- At 1920x1080 the textures take 8 MiB. The first frame with reflections creates them, in the `SceneColor` ledger. If that fails,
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

- **Above and below:** a ray that leaves the image there keeps the computed sky. Over the last 6 % the weight fades.
- **Beside the image:** the scene goes on like its first or last column. Sky there would be a bright strip in the reflection of a forest.
- **Behind something:** a ray that ends behind a thing takes the color of that thing. Sky there would sparkle in a dark shore.
- **Below the surface:** a wave can turn a ray down to the next wave. That wave throws it up again, so the ray goes up by the same angle.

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

`TurningCameraSeesNoCrawlingReflection` keeps a smaller version of this.

## Open

- GPU time. The limit is 0.40 ms at 1920x1080 with a lake over half of the screen. `clouds-reduced-water-mirror` minus
  `clouds-reduced-water-sun` in `benchmarks/Measure-OpticalEffects.ps1` is the whole cost.
- Wet ground and ice show no scene yet.
