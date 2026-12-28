# Cloud layers

Refs #191 and DaveBeusing/wyu#81. `CloudLayers` describes up to three cloud layers at once with shapes that follow
real cloud genera. It is opt-in and stands beside `CloudProfile`, whose field, shader and pixels are unchanged.

This contract covers the density field, its lighting and the shader twin. The renderer does not call them yet: admission
and the composite pass belong to the [finite optical runtime](finite-optical-runtime.md) and follow separately.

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
field. Base, thickness, cell size and streaks move the noise pattern or the shell, so keep cell size and streaks fixed for
a layer; storms cluster several cells on their own. Real heights do not fit a small planet, so the caller compresses altitude and keeps the optical depth. That
keeps the brightness of a deck and the darkness of a storm base.

## Density

1. A column value on the layer base decides whether a cloud stands there and how high it grows. It mixes cellular
   noise with a broad field. The base is flat, heaps get domed tops.
2. The column is spread to an even distribution, so `Coverage` is the covered share. Tests hold it within 0.1 for
   heaps, rolls, sheets and streaks at 15, 40 and 70 percent. At one, every column keeps at least a tenth of its depth.
3. Three octaves of cellular noise carve the volume: bulges outside, wisps at the base. The density ends inside the
   layer, so a camera can stand below, inside or above it.

One view sample costs at most 48 lattice corners per layer it lies in, 24 for the column and 24 for the carving.
Outside a cloud it stops after 24. Light samples leave out the carving. The existing field costs 16 (8 in the
light-only option), so the cost per sample inside clouds is higher. Only a hardware measurement can qualify it.

## Light

The direct part is scattered once towards the eye, as in `CloudLighting`. A diffuse part stands for all further
scattering. It uses the two-stream transmission of a cloud that absorbs nothing, `1 / (1 + 0.75 (1 - g) tau)` with
`g = 0.85` for water droplets. An optical depth of 10 lets 47 percent of that light through and one of 80 lets 10 percent.
Without this part, a dense deck would be black from below. Its scale of 0.6 is authored by eye.

## Shader twin

`Shaders/CloudLayers.hlsli` repeats `CloudLayerField`. `CloudLayerConstants` holds its 160 bytes of input. The twin
ran on a software Vulkan device against the CPU field with 65,536 points in three layers: the density differed by at most
0.0011 (scale 0 to 1), the optical depth towards the sun by at most 3.5 percent and the light by at most 0.5 percent. The
larger values come from rounding at cloud edges.

## Not covered

- GPU time, native D3D12 output and installed game use.
- Shadows of clouds on terrain, rain below a cloud and lightning.
- Absorption by the drop size and colour of real clouds. All wavelengths have the same extinction.

## Sources

- [WMO International Cloud Atlas, levels](https://cloudatlas.wmo.int/en/some-useful-concepts-levels.html): heights of the
  low, middle and high level and the genera in each.
- [R. Wood, Stratocumulus Clouds](https://atmos.washington.edu/~robwood/papers/reviews/sc_review_revised_single.pdf):
  thickness mostly 200 to 500 m, optical depth from below 1 to above 20 in overcast fields.
