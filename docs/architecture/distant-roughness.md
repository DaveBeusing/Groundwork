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

The roughness is the fourth root. The factor divides the slopes before. The full size, green, blue and alpha stay as
they are. Textures count as repeating, so edges of a map that does not repeat can turn slightly rougher. The calculation
uses only operations that IEEE 754 rounds exactly, so every processor cooks the same bytes, and the asset ID names both
inputs and both numbers.

**Result.** `WidenedRoughnessTests` compares a pixel with 256 samples of the full size for footprints of 2 to 64 texels:

| | Wet rock | Ice |
| --- | --- | --- |
| Middle of the highlight before | 0.9 to 14.1 times | 0.9 to 17.9 times |
| Middle of the highlight after | 0.95 to 1.06 times | 0.92 to 1.09 times |
| Light over all directions after | 0.87 to 0.98 times | 0.98 to 1.01 times |
| False change between two frames | 15 % of before | 13 % of before |

**Limits.** One round lobe cannot repeat the shape of every highlight. The table ends at a slant of 46 degrees. Distant
ground is mostly seen flatter: at 69 degrees, strong bumps lose about 24 % of their light and ice 3 to 9 %. A part of it
may belong to the comparison, which knows no bumps that hide each other. No other roughness keeps both the light and the
middle, so a better match needs a change of the shader. The 3 % that issue 628 asks for stay open for rock. The faint
rim far from the middle can be too bright or too dark. Stretched footprints at a flat view count as round. Ground
textures and the procedural grain have no highlight yet and need their own step, see [issue
628](https://github.com/DaveBeusing/Groundwork/issues/628).
