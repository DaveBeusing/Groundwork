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

## Sky, ground and leaves

`VolumeCamera.PropGroundReflectance` adds light from two sides. It is off by default, needs `PropSunlight`, and is the share
of its light that the ground gives back. [#586](https://github.com/DaveBeusing/Groundwork/issues/586)

- **Above and below:** a surface that faces up gets the ambient light of the scene, so it stays as bright as the ground
  beside it. One that faces down gets what the ground gives back of the ambient light and of the sun. Walls get the mean.
- **Leaves:** the opacity of the vertex color of an opaque prop marks them. 255 is wood or stone, 0 a leaf. Mesh, instance
  and scene opacity multiply. A leaf lets yellow-green sunlight through when the sun stands behind it, and 60 % of its
  sunlight depends on the height of the sun alone, as in a crown where leaves light each other. Upright blades of grass
  therefore come close to the ground at noon. The scene always gets an opacity of one from these props.
- **Transparent props** need their opacity and keep the plain sunlight.
- **Transport:** three more constants that untextured props left at zero hold the direction up and the light from the ground.
  No new draw, pipeline or vertex format. `PropSkyLight` is the CPU reference, and a WARP test compares the image.
- **Limits:** the ground counts as sunlit everywhere, so undersides in deep shade are a little too bright. Terrain and props
  with a material keep one ambient light from every side.

The GPU time on the reference machine is not measured yet. Therefore the option
stays off by default.
