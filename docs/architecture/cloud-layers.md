# Cloud layers

Refs #191 and DaveBeusing/wyu#81. `CloudLayers` describes up to three cloud layers at once with shapes that follow
real cloud genera. It is opt-in and stands beside `CloudProfile`, whose field, shader and pixels are unchanged.

This contract covers the density field, its lighting and the shader twin. The renderer draws layers from
`RenderSky.CloudLayers`. Admission and integration belong to the
[finite optical runtime](finite-optical-runtime.md#cloud-layers).

## What a layer describes

| Value | Meaning | Basis |
| --- | --- | --- |
| Base, thickness | flat condensation level and highest top | WMO levels: low, middle, high |
| Coverage | share of the area below clouds; one is a closed deck | oktas in weather reports |
| Optical depth | vertical, for a column that fills the layer | satellite cloud climatology |
| Cell size | distance between neighbouring heaps or rolls | observed cell spacing |
| Convection | 0 even sheet, 1 separate heaps with domed tops | stratiform and cumuliform |
| Streaks | pattern drawn out to eight times its length along the wind | cirriform fibres |
| Anvil | several cells gather into one tower with an upper shield | cumulonimbus |

The three shape values are continuous. A game morphs between genera by changing numbers, without a switch or a second
field. Cell size and streaks scale the noise pattern about the planet centre, so keep them fixed for a layer; storms
gather several cells on their own. Real heights do not fit a small planet, so the caller compresses altitude and keeps
the optical depth. That keeps the brightness of a deck and the darkness of a storm base.

## Density

1. A column value on the layer base decides whether a cloud stands there and how high it grows. It mixes cellular
   noise with a broad field. The base is flat, heaps get domed tops.
   The cells are bent and the broad field is turned as well. Otherwise storms get straight walls along the axes.
   The broad field repeats after 32 of its cells, 85 cells of the layer, so the advection still ends where it began.
2. The column is spread to an even distribution, so `Coverage` is the covered share. Tests hold it within 0.1 for
   heaps, rolls, sheets and streaks at 15, 40 and 70 percent. At one, every column keeps at least a tenth of its depth.
   A closed sheet loses its cells and becomes an even deck.
   Shortly before that, the last gaps widen upwards and have soft margins. Upright walls would look like cut blocks.
   A sheet with gaps gets a second set of cells, a third as large, like altocumulus. Their seams also cross the middle of
   a piece. Without them each piece was a smooth disc: 31 percent of the base points had the same grey as a point 8 m
   away, now it is 3 percent. Heaps, streaks and closed decks have no such cells. From a coverage of a tenth,
   the covered share stays within 0.03 of what it was without them. Sheets between 20 and 70 percent have up to 36 percent
   less mean depth.
3. An envelope rises slowly from the margin to the middle of a cloud. Three octaves of cellular noise carve bulges into
   it. Because the envelope is wide, the carving moves the surface by metres instead of leaving a smooth shell.
   Each octave has its own axes, and smooth waves bend its cells. Otherwise thin clouds show the grid of the noise.
   The turns use whole numbers, so the pattern still repeats with the period of the advection.
4. The density starts thin at base and margin and grows upwards, as droplets do in a rising cloud. It ends inside the
   layer, so a camera can stand below, inside or above it.

In the CPU field one view sample costs at most 56 lattice corners per layer it lies in, up to 32 for the column and 24 for
the carving. Outside a cloud it stops after the column. The first light sample is carved as well, the others leave out the carving.

### Detail

`CloudLayers.Detail` goes from 0, the default, to 1. Zero gives the shapes above, bit by bit. Seen from close below, those look
like smooth cotton: the envelope is full at the base, so no bulge reaches it, and every wall stands upright.

- Smooth waves lean the column by up to a tenth of a cell, different at each height. Walls get overhangs and notches.
- The envelope also rises above the base, so the carving shapes the underside. Storms with an anvil take half of it, because
  their low margins are too thin.
- The folds are 1.3 times as deep around the same mean. They replace the smallest bulges, which saves a lookup.
  Do not skip the middle bulges where a sample is solid or empty without them. That is only one sample in seven, and the
  branch between the lookups made the march up to 0.5 ms slower on an RTX PRO 5000 Blackwell Generation Laptop GPU.
- The second light sample sees the largest bulges, so folds shade each other. The light samples leave out the lean, apart
  from the first one.
- The sky light of a sample falls with the cloud above it, `0.25 + 0.75 / (1 + 0.3 tau sin(elevation))`. The depth towards
  the sun gives tau. Below an elevation of about 12 degrees this fades out, because then that depth says nothing about the
  sky above.

The shaders with detail are copies of their own, `*Detail.ps.dxil`, and a renderer compiles the ones that it draws. One shader
for both cost layers without detail up to 13 percent more, although none of it ran for them. Zero and more than zero are different
pipelines, so a host that fades the detail in should draw one frame with it while loading.

The covered share stays within 0.03 and the mean depth within 6 percent of the smooth shapes, over 100,000 columns of fair
and broken heaps, a rain deck and a thunderstorm. Fibres keep their shape. A fourth, finer octave was tried and left out: in a
slow walk the steps of the march cannot follow it, and the change between frames tripled.

### Noise textures

The shader reads this noise from two textures. On a software Vulkan device the march then took 14 to 45 percent of its
former time, 14 to 25 percent in most of ten views. On an RTX PRO 5000 Laptop
the whole optical composite got 18 to 61 percent shorter, see [the optical runtime](finite-optical-runtime.md).

- **Columns:** the mixed noise depends only on the direction from the planet centre, not on the height. One pass per frame
  writes it into a map around the camera, one layer in each channel. The size of a texel grows with the distance: about
  a hundredth of a cell below the camera, less than one percent of the distance far away. The map ends behind the last
  visible cloud, also from orbit. Its centre and its scale move in steps, so the texels stay in place on the planet
  while the camera moves.
- **Bulges:** all octaves and layers of the carving read one cellular pattern with a period of 16 cells and eight texels for
  each cell. The seed moves it by whole cells. The period divides that of the advection. Three octaves with different
  axes and sizes, inside different columns, leave no visible repetition. The filter rounds the bulges a little.

The map alone changes the image by a mean of 0.2 to 0.3 of 255 display steps against the exact columns, mostly at small far
clouds. Both together change it by 0.3 to 2.5 in ten views from the ground to an altitude of 2,000 m, most inside a cloud.
Both ranges are from before the small cells of broken sheets. With them, both together change three views by 0.40, 0.44 and
1.49 steps, against 0.34, 0.40 and 1.47 before.

## Light

Three orders of scattering reach ever deeper into the cloud. Each keeps 60 percent of the light of the one before, sees
30 percent of its optical depth and half its asymmetry. A last part stands for all further scattering. It uses the
two-stream transmission of a cloud that absorbs nothing, `1 / (1 + 0.75 (1 - g) tau)` with `g = 0.85` for water droplets.
An optical depth of 10 lets 47 percent of that light through and one of 80 lets 10 percent. Without this part, a dense
deck would be black from below. A single order with one diffuse part gave white rims around flat grey bases. The scales
0.32 and 0.3 are authored by eye.

The light samples lie on a quadratic scale. The short first steps show the folds of the own cloud, the long last ones
the shadow of the others. Each long step stands for many metres. With sharp margins it would print the gaps of a deck
once more on the cloud beside them, as pale bands with an edge of their own. So the light samples of a closing deck see
wider margins, by the level part of their step. Single heaps and storms keep sharp margins. The lattice cost is the same.

## Shade on the ground

`RenderScene.CloudShadows` is off by default. With it, terrain, props, water and ice receive only the share of the direct sunlight that the layers let through. `Strength` scales the effect. Ambient light stays as the caller sets it, so a caller that already dims its sunlight for an overcast sky must not count the clouds twice. A terrain color without separate sunlight holds its light already: `SunlightInColor` tells which share of it is direct. Glint, foam and ice follow the sunlight of the water. The light that deep water sends back loses the part that the sun has in it. A view below the surface has no shade. Without `CloudLayers` and `CloudLighting` in the sky, or without the optical volume, the ground keeps its full light.

`CloudShadow.hlsl` writes one map in each frame, 1.25 MiB in five squares of 256 × 256 texels. Each square has texels twice as large as the one inside it. A texel stands for a place on the lowest cloud base and holds `exp(-(1 - g²) τ)` along the light through all layers, with the asymmetry g = 0.85 of the droplets: light that they turn by a small angle still counts as direct. Every layer takes 12 to 40 samples, 16 for each cell that the light crosses. A second channel holds the same for the upper two layers alone. Ground above the lowest base keeps of each layer the part of its height that is left overhead, so a peak above a closed deck stands in the sun. The upper two share one channel and count by their cover times optical depth.

The pass leaves out every texel that no ground in the image can read. Ground reads the place where its light passes the lowest base, so a texel serves the line along the light from the highest top down to the lowest ground. Peaks whose light never comes down to the base read the texel below its lowest place. If this area lies outside of one side of the image, the texel keeps its old value. The border of the last square is always written, because mountains behind it read it. This needs no state between frames and changes no visible pixel. A margin covers the filter and the middle of spray.

The map ignores `Detail`. With it, clouds in a wind of 10 m/s changed texels by up to 2.9 of 255 steps (p99.9) beyond the change
of the exact shade, above the limit of 2, and every sample needed a lookup more.

All texels lie on a grid that is fixed to the planet, in powers of two of its radius. A moving camera adds texels at the border and never changes one in use. Neighbouring squares blend, and the finest one fades out before the texel size doubles, so neither a walk nor a climb shows a step. Only when the centre of the map crosses to another of the six charts, one around each planet axis, do all texels change at once. The centre lies where the light of the ground below the camera passes the clouds, so a low sun finds fine texels too.

## Shader twin

`Shaders/CloudLayers.hlsli` repeats `CloudLayerField`. `CloudLayerConstants` holds its 160 bytes of input. The CPU field
calculates the noise that the shader reads from its textures, so both differ by their filter. Before the textures the twin
ran on a software Vulkan device against the CPU field with 65,536 points in three layers: the density differed by at most
0.0003 (scale 0 to 1), the optical depth towards the sun by at most 5.5 percent and the light by at most 0.7 percent. The
larger values come from rounding at cloud edges. With the small cells and calculated noise the density of the middle
storm layer differed by at most 0.0006 at 65,536 points. The small cells belong to the column map, so a march sample costs no
more than before. On that device the pass for the map took 8 to 58 percent longer in three views, the image 0 to 9
percent, which is within the noise of that device.

## Not covered

- Native D3D12 output and installed game use.
- Shafts of light, softer ambient light below a deck and rain below a cloud. [Lightning](lightning.md) lights the layers from inside.
- Absorption by the drop size and colour of real clouds. All wavelengths have the same extinction.

## Sources

- [WMO International Cloud Atlas, levels](https://cloudatlas.wmo.int/en/some-useful-concepts-levels.html): heights of the
  low, middle and high level and the genera in each.
- [R. Wood, Stratocumulus Clouds](https://atmos.washington.edu/~robwood/papers/reviews/sc_review_revised_single.pdf):
  thickness mostly 200 to 500 m, optical depth from below 1 to above 20 in overcast fields.
