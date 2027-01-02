# Light between near surfaces

A matte surface sends part of its light to the surfaces beside it. Screen space indirect lighting finds this light in the image that the
camera already has. `NearLight` in `Groundwork.Rendering` is the CPU reference for it (#622). No pass runs on the GPU yet, and nothing in a
frame uses this class.

## Method

The reference follows Therrien, Levesque and Gilet, "Screen Space Indirect Lighting with Visibility Bitmask" (2023).

- A slice is a plane through the eye and the place that receives light. In the image it is a straight line.
- The half circle of directions above the surface is cut into 32 sectors. Each has the same share of the light of a matte surface.
- The search runs along the line to both sides. A surface covers the sectors from its front to its back. The back is a fixed
  thickness behind the front, as seen from the eye.
- A surface gives its color to the sectors that it covers first. It gives nothing if the camera sees its other side.
- Sectors that stay open see the sky. Their part takes the place of ambient occlusion, so nothing is darkened twice.

A random direction by the cosine picks the slice. The chance of a slice is then its share of all light, and every slice has the same
weight. The usual way picks slices evenly and weighs them afterwards. With few slices these weights can add up to more than one,
and light that is fed back from frame to frame can grow. Here the result is a mean of colors that were read, with black for what is
missing. It is never brighter than the brightest of them, for any number of slices and steps. This holds for each pixel. The sum over
the image has no such bound, because one bright pixel can light many others.

## Measured against exact values

Ground with a glowing ball of 0.5 m radius on it, 320 x 180 pixels, search radius 4 m, 4096 slices with 128 steps. The exact value is the
share of the sky that the ball takes, `r² h / d³`.

| Place | Thickness | Light / exact | Cover / exact |
| --- | --- | --- | --- |
| In front of the ball, 0.7 to 2 m from its middle | 0.5 m | 1.001 to 1.009 | 1.003 to 1.011 |
| In front of the ball, 0.7 to 2 m from its middle | 1 m | 1.004 to 1.010 | 1.007 to 1.012 |
| Beside the ball, 0.9 m and 1.5 m | 0.5 m | 1.10 and 1.04 | 1.13 and 1.04 |
| Beside the ball, 0.9 m and 1.5 m | 1 m | 1.42 and 1.56 | 1.46 and 1.56 |

The values depend on the view. From a second one, 1 m to the side and 2.5 m high, the light in front of the ball is 1.017 to 1.049 times
the exact value.

Flat ground alone stays open to 1 % and lights itself by less than 1 %.

## Limits

- The image does not show the back of an object. Beside it the thickness decides, and a value that does not fit the object is wrong by
  more than half in the table above. Light from surfaces outside the image or behind others is missing.
- The search misses what lies between two steps. In front of the ball 16 steps give 60 to 94 % of the exact light and 8 steps give 31 to
  72 %, both with a thickness of 0.5 m. The GPU pass needs more steps near the place, a smaller radius, or a fill between neighbouring
  steps on the same surface.
- A closed white room does not keep its light. In the test room a white image gives back 34 % with 8 slices and 16 steps, and 46 % with 64
  slices and 512 steps. Most of the loss comes from walls outside the image, which leave half of the directions open, and a smaller part
  from the steps. The result is too dark and never too bright.

The GPU pass follows after the ambient occlusion and the frame history that it builds on.
