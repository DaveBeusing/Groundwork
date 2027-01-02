# Distant roughness

A normal map shows its bumps only near the camera. Each smaller mip averages them, so its normals get flat and the
surface turns smooth: the highlight gets narrow and up to about 18 times too bright, and single pixels glitter when the
view moves. `TextureCooker.WidenRoughness` moves the lost slopes into the roughness of these mips.

**Use.** Cook the normal and the roughness map as before, pass both with the `NormalStrength` of their material and its
roughness factor, and use the result as the roughness map, or pack it with `PackNormalRoughness`. It is opt-in. Nothing
else changes: no shader, no pass, no texture and no memory. Only materials that sample mips gain from it. The result
depends on both numbers, so a material with other ones needs its own map. Props multiply the map with the `Roughness` of
their material, which is the factor. The product cannot exceed it, so 1 is best. Terrain replaces that value and always
has the factor 1. Materials without a roughness map need a constant one.

**Rule.** The squared GGX alpha counts as the spread of the slopes along both axes together. For a texel of a smaller
mip it is the sum of

- the mean squared alpha of all full-size texels below it,
- their mean squared slope against the normal that this mip shows, after the strength is applied,
- a twelfth of the squared slope to each of its four neighbors, because filtering between two texels blends their normals
  and loses a part of the difference. This is exact for texels that do not depend on each other. Long smooth waves count up
  to three times, but their part is small.

The roughness is the fourth root. The factor divides the slopes before. Red of the full size, blue and alpha stay as
they are. Green gets the roughness of every mip without the lost slopes, for the section below. Textures count as repeating, so edges of a map that does not repeat can turn slightly rougher. The calculation
uses only operations that IEEE 754 rounds exactly, so every processor cooks the same bytes, and the asset ID names both
inputs and both numbers.

**Result.** `WidenedRoughnessTests` compares a pixel with 256 samples of the full size for footprints of 2 to 64 texels:

| | Wet rock | Ice |
| --- | --- | --- |
| Middle of the highlight before | 0.9 to 14.1 times | 0.9 to 17.9 times |
| Middle of the highlight after | 0.95 to 1.06 times | 0.92 to 1.09 times |
| Light over all directions after | 0.87 to 0.98 times | 0.98 to 1.01 times |
| False change between two frames | 15 % of before | 13 % of before |

**Bump light.** Plain GGX takes the lost slopes for bumps that hide each other, so rough ground seen at a flat view loses up
to 28 % of its light. But the bumps of a normal map are in full light as long as they are drawn. Props can keep this light
with `PbrMaterialDescriptor.KeepsBumpLight`. It is opt-in, needs a widened roughness map that is not packed, and works where
props sample mips (`PropMipTailPreview`). The renderer refuses every other
roughness map. Packed maps have no channel left for the second roughness. Without lost slopes, as
in the full size, the shader takes its old path. `EvaluateBumpLight` in `DirectBrdf.hlsli` has three parts, and `BumpLight.cs`
is its CPU reference:

- Of all normals in the pixel, those around one bump send the light to the eye. Its slope is the slope of the halfway vector
  times the part of the spread that came from the map. The own roughness of the surface hides light around this bump, not
  around the mean normal.
- The more of the spread comes from the map, the shorter is the tail of the highlight, because slopes of a map have no long
  tails as those of GGX do.
- A bump can face the eye where the mean normal already turns away, so only the plane of the mesh ends the light.

Mean light over the whole sky against 256 samples of the full size, for a slant of 11, 46 and 69 degrees:

| | Wet rock | Dull rock | Ice |
| --- | --- | --- | --- |
| Plain | 0.72 to 0.98 times | 0.87 to 0.99 times | 0.94 to 1.00 times |
| With bump light | 0.98 to 1.01 times | 0.98 to 1.03 times | 1.00 to 1.01 times |
| Middle of the highlight | 0.95 to 1.08 times | 0.97 to 1.02 times | 0.99 to 1.07 times |

**Limits.** One round lobe cannot repeat the shape of every highlight. At a slant of 77 degrees bump light is off by up to
4.5 % on the fixtures, and up to 10 % too bright on dull rock with very strong bumps. Grooves and layers in one direction stay
far from round: with slopes of 4 to 1 and a slant of 69 degrees the light is 0.71 to 1.25 times the right one, and 0.52 to
0.97 times without bump light. So do not switch it on for strongly grooved maps without a look at them. The first table ends at a slant of 46 degrees, and
without bump light a flatter view loses more. The reference knows no bumps that hide each other, as the drawn normal map does
not either. The faint rim far from the middle can be too bright or too dark. Stretched footprints at a flat view count as
round. Ground textures and the procedural grain have no highlight yet and need their own step, see [issue
628](https://github.com/DaveBeusing/Groundwork/issues/628).
