# Moving a held image

While new ground or a new globe is not ready, the window keeps the last complete image. [#637](https://github.com/DaveBeusing/Groundwork/issues/637)
proposes to draw that image again for the current camera, moved by its depth. This page records the CPU reference and what it shows.
There is no GPU pass and no option, and the renderer does not use the reference.

## Waits that are left

Measured in the game on the reference laptop. The limit for dropping the issue is 50 ms.

| Wait | Time |
| --- | --- |
| New terrain window while walking or falling, 1 January 2027 | 18 to 35 ms |
| Terrain for the takeoff, 30 December 2026 | 42 to 62 ms |
| Ground to orbit, 30 and 31 December 2026 | 51 to 80 ms, longest gap between images 59 ms with #521 |
| Orbit to ground, 30 December 2026 | 40 to 77 ms |
| Orbit to ground, one flight each on 1 January 2027 | 76 ms and 404 ms, the cause of the second is unknown |

#570 makes single slow terrain builds faster. #650 and #658 keep the interface moving and do not shorten a wait. Walking is below the
limit. The changes between orbit and ground are not.

## Reference

`HeldImageMotion` follows the ray of each new pixel through the depth of the held image. On screen the ray is a straight line, and
equal steps in inverse distance are close to equal steps in pixels. The first crossing with a surface is refined. Flat ground at a low
angle counts as one surface, because its inverse distance is linear in pixels.

| Source | Meaning | Color |
| --- | --- | --- |
| `Surface` | the held image shows the place | from there |
| `Sky` | nothing is in front of the sky | drawn fresh |
| `Uncovered` | a nearer surface covered the place | the surface beside it |
| `Outside` | the held image ends before the place | the edge of the image |

`HeldImageCoverage` measures the last two, and their largest connected area. Softening, the blend into the first real image and the
separate count of bridged frames are not part of the reference.

## Result

480 x 270 pixels, field of view 54 degrees, 1,024 steps on each ray. "Missing" compares with a landscape that is drawn again for the new
camera: the share of the image whose place the held image never showed.

| Camera | Largest hole | All holes | Missing |
| --- | --- | --- | --- |
| Flight at 74 m, 1.5 m down | 1.2 % | 1.2 % | 1.3 % |
| Flight at 74 m, 5 m down | 4.2 % | 4.2 % | 4.0 % |
| Flight at 74 m, 5 m ahead | 0.0 % | 0.0 % | 0.4 % |
| Open land, 5 m ahead | 0.1 % | 0.3 % | 0.2 % |
| Open land, 5 m to the side | 22.5 % | 22.6 % | 22.4 % |
| Forest, 0.2 m ahead | 0.6 % | 3.1 % | 2.3 % |
| Forest, 5 m ahead | 4.0 % | 19.3 % | 17.5 % |
| Turn by 1 degree | 2.1 % | 2.1 % | 2.4 % |
| Turn by 3 degrees | 6.0 % | 6.0 % | 6.4 % |
| Turn by 30 degrees | 41.2 % | 41.2 % | 41.3 % |

- **The criterion of #637 cannot be met as written.** After a turn by 30 degrees, 41 % of the image lie beside the held one. No method
  can show a place that the image never contained. The limit of 2 % ends near one degree.
- **The waits that are left are within the limit.** They belong to the flight, where the player does not turn the view. At the change of
  view the craft moves at 12 to 20 m/s, so it sinks by up to 1.5 m in 77 ms.
- **The limit of 250 ms is too long for that.** A craft then sinks by 3 to 5 m.
- **The host must go on.** Worlds Yet Unseen stops its flight steps during the change, so its camera stands still too. Without a change
  there, a moved image shows no difference.
- **Steps cost quality.** With 64 steps, a forest after 5 m has 33 % instead of 19 % holes. A shader within 0.20 ms needs another
  search, or has to be limited to the flight.
