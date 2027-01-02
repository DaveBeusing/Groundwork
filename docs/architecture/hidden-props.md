# Hidden props

`D3D12DiagnosticsOptions.SkipHiddenProps` skips groups of props that the volume terrain hides from the eye. It is an unqualified preview and off by default. Without it nothing is built and no frame changes. It needs the packed prop selection, which is the default, and a volume terrain.

## What is hidden

`GroundCover` holds how high the drawn ground is sure to reach, in tiles of 4 m and 8 m up to 512 m around the render origin. It is built from the packed triangles of the near mesh and of the distant sheet, so it describes exactly what the frame draws.

A tile has a height only if the signed area of its triangles equals the area of the tile. Then every vertical line through it starts in rock and ends in the air, and the ground below its lowest triangle is solid. A cave, a dug hole or an overhang lowers the height to its deepest floor. A tile with an open edge has no height and hides nothing. Near triangles that do not close a tile are not replaced by the sheet.

`GroundHorizon` follows narrow sectors away from the eye and keeps the steepest line of sight that is blocked so far. Each side of the eye has 128 sectors. One step crosses at most two tiles, and both are sure to reach the lower one of their heights. A prop cell is skipped if its box lies beyond a ring and below the blocked slope of every sector that it touches. The box includes the radius of every prop.

Both sides of the terrain are drawn. A line from the eye through solid ground to a prop in the air therefore always meets a drawn triangle. Roots below the distant sheet are the only exception, if someone looks out of a cave through the open side of the terrain window.

An eye outside the terrain window has no horizon. A cell that a tracked scene requires is always drawn.

## When it changes

The cover belongs to the native terrain geometry. An edit installs a mesh with a cover of its own, and the cover of an older mesh never serves a newer one. A view that an edit opens is therefore open in the same publication.

`GroundCoverBuilder` measures the cover on one background thread. The work starts when the terrain is submitted, and the submission does not wait for it. Until the cover is ready nothing is hidden, so a frame costs as much as without the option. One cover is built at a time and none waits in a queue. If the builder is busy, the drawn ground asks again with its next frame.

The horizon is built for the eye of each frame on the CPU. There is no read back and no result of an earlier frame, so nothing appears late after a turn or a jump.

Hidden cells keep changing between their near and far meshes, like cells outside the view. Shadow casters have their own selection and keep their shadows.

`D3D12PropStatistics.HiddenCells` and `HiddenInstances` report what the last frame skipped.

## Cost

| Part | Measured on a cloud CPU |
| --- | --- |
| Horizon and tests of one view, limit 50 µs | 32 to 54 µs, single samples |
| Cover after an edit, background thread | 2 to 7 ms |
| Cover for a new terrain window, background thread | 14 to 37 ms |
| Memory | 0.33 MB for the heights, 1.1 MB for the tiles of the sheet, 0.1 MB for the horizon |

A terrain window turns the axes of the boxes. At most about 8192 props are measured again per frame. Cells that wait stay visible.

## Share of skipped props

Places on two generated worlds with trees up to 400 m and all directions of view, one placement each:

| Place | Skipped cells | Skipped props |
| --- | --- | --- |
| Eight valleys | 36 to 59 % | 17 to 41 %, 28 % of all |
| Three summits | 47 to 53 % | 33 to 39 % |
| Three forests | 5 to 36 % | 1, 3 and 24 % |

Level forests gain almost nothing, because only terrain hides. Props do not hide each other.

On the reference laptop, three runs of the same build gave these times. The selection with 478 hidden cells
stays within the 500 µs gate of the prop route. The horizon alone missed its limit in the second run, where
all its samples were slower. The reason is open, so this limit counts as not met yet.

| Part | p50 in µs | p99 in µs |
| --- | --- | --- |
| Horizon and tests of one view, limit 50 µs | 17, 110, 24 | 25, 215, 42 |
| Selection with ground, 2,065 props left | 61, 61, 79 | 132, 124, 128 |
| Selection without ground, 22,420 props | 143, 42, 74 | 397, 51, 128 |

GPU time of the props in a valley is not measured yet.

## Checks

`GroundHorizonTests` compares 10,000 pairs of an eye and a box on eight generated landscapes with tunnels against exact rays through all drawn triangles. Heights that are 1.5 m too high fail on all eight.
