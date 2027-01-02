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
from one side add to it. Shadows are a [separate option](#shadows-on-props).

**Transport.** The option fills three constants that untextured props left at
zero. The vertex shader, the vertex format, the root signature, the pipelines and
the number of draws stay the same. Fading and transparent props use the same rule.

**Light from a planet.** `VolumeCamera.PlanetLight` adds the light of a planet to
the ambient part, see [planet-light.md](planet-light.md).
Combine it with `PropGroundReflectance` only if that leaves out the same ground, or its light counts twice.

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

## Shadows on props

`VolumeCamera.PropReceiveShadows` puts the shadows of terrain and of casting props on opaque props without a material. It is
off by default and needs `PropSunlight` and `TerrainShadows`. Without it no pipeline is created and no pixel changes.
[#590](https://github.com/DaveBeusing/Groundwork/issues/590)

- **Maps:** the two [terrain maps](../wp15-cascades.md) with the same bands, so a shadow runs on from the ground to a trunk.
  It blends from 22 to 26 m and ends from 60 to 64 m. Only direct sunlight is removed, also the part that passes through leaves.
- **Filter:** one gather per map instead of four. The edge is about half as soft as on the ground.
- **Own shadow:** the plane of the triangle gives the slope, as props have no normals. A distance of 0.1 m to the caster
  keeps a prop out of its own shadow, also where its near and far mesh blend in the map. Parts closer than that to each other
  cast no shadow on each other.
- **Depth range:** the option extends both maps by 40 m towards the sun, because a crown can rise above the range of the
  terrain. The depth of the terrain in the maps changes with it, its shadows do not beyond rounding.
- **Cost:** a second root signature and pixel shader for the same draws, both created in the first frame that needs them. If
  that fails, props stay lit as without the option. The proposed limit is 0.15 ms at 1920x1080 in a forest.
- **Limits:** props with a material and transparent props receive none. A caster is one frame behind the drawn prop.

## Textures on props

`VolumeCamera.PropSurfaces` shows one of the [ground textures](terrain-ground-textures.md) on each prop model that names it with
`D3D12PropAsset.Surface`, such as rock on stones and bark on trunks. It is off by default and needs `PropSunlight` and a device with
ground textures. [#609](https://github.com/DaveBeusing/Groundwork/issues/609)

- **Mesh:** `NearAttributes` and `FarAttributes` bring normals, texture coordinates and tangents. One unit of a coordinate is one
  repeat. Smooth normals round the edges of a coarse mesh, and coordinates let bark follow a trunk. Loose props keep their texture when
  they turn. The attributes take 36 bytes for each vertex.
- **Set:** a set holds up to two textures after the six kinds of ground, which only props can show.
- **Look:** the texture changes lightness and slope, and the color stays with vertex and instance. Mips end at a mean of zero, so a
  distant prop keeps its plain color. The larger copy for distant ground is not used.
- **Leaves:** where the opacity of the vertex color is one half or less, the mesh has no texture and keeps the plane of its triangle.
  One mesh can therefore hold a trunk and its crown. `D3D12PropAsset.LeafSurface` names a texture of their own.
- **Outline of leaves:** a texture with `GroundTexture.Cutout` holds an outline in its alpha. Pixels below 128 are cut away. The mean
  lies above, so distant leaves grow to their whole triangle instead of getting lost. Leaves then take their light from the normals of
  the mesh. Normals that point away from the middle of a crown make it soft, where the plane of each small leaf gives noise.
- **Shadow of leaves:** the near shadow map has the same outline. A texel of the far map is wider than most leaves, so it keeps whole triangles.
- **Draws:** the number of draws stays. The vertex shader of props with a material draws these models, so their depth is the one that
  the optical routes already check. Four pixel shaders serve plain, fading and shadowed props, and four more serve models with an
  outline. Only those lose the early depth test. They are created in the first frame that
  needs them. If that fails, or the set has no such texture, the prop stays plain.
- **Wind:** a textured model can have [`NearWind`](prop-wind.md). Plants that move have a vertex shader and pipelines of their own.
- **Cost:** one texture read for each pixel of wood, stone or a leaf with a texture. The proposed limit is 0.3 ms at 1920x1080 for wood
  and stone, and 0.3 ms more for leaves.

The GPU time on the reference machine is not measured yet. Therefore the option
stays off by default.
