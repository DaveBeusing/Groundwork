# Reflections from the image

Water, ice and wet ground shall show what stands around them. This is the CPU reference for that, `SceneReflection` in
`Groundwork.Rendering`. No shader uses it yet, and no image changes. The passes for water and wet ground follow (#623).

## How a ray finds its picture

- **Pyramid:** each level halves the image and keeps the nearest depth of every cell, seven levels at most. A cell at the right
  or lower edge covers fewer pixels, so a shift of the pixel always gives its cell.
- **Walk:** over the image 1 / view depth is linear. Where the ray is nearer than the nearest depth of a cell, the whole cell is
  behind it and is skipped, and the next cell is one level larger. Otherwise the ray looks at a finer level, down to one pixel.
- **Meeting:** a ray that was in front and goes behind a pixel meets it, if it is behind by less than 0.3 m and 2 % of the
  distance. The image does not tell how thick things are. Farther behind, the ray goes on and may come out again, so a post in
  front does not cut a hole into the far shore.
- **Own surface:** a pixel that lies lower over the mirror than half of the height of the ray is the mirror itself.
- **Sky:** a ray that leaves the image, ends behind something, or is turned below the surface by a wave has a weight of 0. The
  computed sky takes its place, so there is no hole. Over the last 6 % at the edge of the image the weight fades.

There is no noise and no state between frames.

## Against an exact ray tracer

`SceneOutputReflectionReferenceTests` puts a plane mirror before six boxes, one of them a thin post and one in the air, and
compares each ray with an exact one.

- Every picture that the image shows is found, at most two pixels from its exact place. Edges may move by two pixels.
- Where the exact ray sees the sky, no box appears.
- At most one ray in 1,000 takes a surface for the thing that it closely passes behind.
- At 1920x1080 a ray reads 25 cells on average without the water in the pyramid and 31 with it. Water starts rays and never ends
  one, so its pixels are best left out.
- A ray along an upright edge walks pixel by pixel. The limit of 256 cells stops about one ray in 1,000 with a level
  camera and one in 400 with a strongly rolled one. With 96 it is one in 85, and lines of sky appear beside posts.

## Open

- Rough surfaces need a filtered copy of the color, and waves need their slope in the pass. Neither has a reference yet.
- Whether a picture crawls while the camera turns is checked with the change measure of #582 once a pass draws it.
- GPU time. The limit is 0.40 ms at 1920x1080 with a lake over half of the screen.
