# Sunlight on untextured props

`VolumeCamera.PropSunlight` lets props without a material show a sunlit and a
shaded side. It is off by default and needs `VolumeCamera.Sunlight`. Without it
every side of a prop gets the same light, and the constants and pixels stay the
same as before. Props with a material use their own normals and ignore it.

**Normal.** Untextured prop meshes have no normals. The pixel shader takes the
plane of the drawn triangle from the screen derivatives of its position. This
normal always faces the eye, so a thin leaf is lit on the side that is seen, and
the winding of a mesh does not matter. Blocks and stones get flat faces.

**Light.** The color is `ambient + direct * max(0, normal · sun)`, the same rule
as for terrain. A prop is therefore as bright as the ground beside it, and darker
than before where it turns away from the sun. Colors that already contain a light
from one side add to it. Props receive no shadows.

**Transport.** The option fills three constants that untextured props left at
zero. The vertex shader, the vertex format, the root signature, the pipelines and
the number of draws stay the same. Fading and transparent props use the same rule.

**Light from a planet.** `VolumeCamera.PlanetLight` adds the light of a planet to
the ambient part, see [planet-light.md](planet-light.md).

The GPU time on the reference machine is not measured yet. Therefore the option
stays off by default.
