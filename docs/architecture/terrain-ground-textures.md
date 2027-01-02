# Terrain ground textures

`VolumeCamera.GroundTextures` shows up to six kinds of ground, such as grass,
rock, sand and snow, on terrain that has only vertex colors. It is an
unqualified preview and off by default. It needs `VolumeCamera.TerrainGrain`,
`VolumeCamera.Sunlight` and a device with
`D3D12DiagnosticsOptions.GroundTextures`. Otherwise the terrain shows the
[terrain grain](terrain-grain.md) as before. Terrain with a material, mapped
terrain materials and props ignore it. Props have [their own option](prop-sunlight.md#textures-on-props).

**The color stays with the terrain.** A texture holds no color of its own. It
holds the slope of the surface, a lightness and a height, all linear RGBA8.
The lightness scales the vertex color, separately for red, green and blue. The
mean of slope and lightness must be zero. `GroundTextureSet` checks that, and
the renderer takes out what rounding has left in the smallest mip, so
distant ground keeps the exact color of the terrain and the globe.

**Choice of the kind.** The opacity of the vertex color names two kinds and the
share of the second one in sixteenths (`GroundTextureSet.Blend`). 255 names
none. The vertex shader turns the byte into six weights, which blend between
the vertices. The vertex format, the meshes and their memory stay the same.
Frames with textures write an opacity of one. A terrain color policy must
return kinds only when its frames use them, because the grain reads the same
byte as its strength. The same holds for the colors of a `PlanetDistantSurface`:
with textures their top byte must come from `GroundTextureSet.Blend` or be 255.

**Where kinds meet.** The pixel shader shows the two strongest kinds. The
weight of the third one is taken from both, so no texture appears at once. The
higher texel wins within a narrow range, so stones stay above the grass.

**Projection.** Each texture is projected along the axes of the planet, along
at most two of them for each pixel. Up to 30 degrees from an axis there is only
one, which stretches by 15 % at most. It therefore has no seam and no stretched cliff. Every texture repeats a whole number of times in 256 m, and the renderer
passes the origin of the local frame modulo 256 m. A new render origin or a
terrain edit does not move it. Two coarse layers of the grain noise hide the
repeats. Geometry, depth, shadows and collision stay the same.

**Scattered pieces.** `GroundTexture.Scattered` shows a kind in pieces on a grid of
triangles with two corners for each repeat. A hash of the canonical corner gives each
piece its own shift and turn, and slopes turn with it. The two strongest pieces
blend in a narrow line that follows the height of the texture, so stones stay
whole. The mix is scaled by the length of its shares and keeps its contrast. About
two thirds of the pixels need one sample instead of two. Where a repeat covers fewer
than 16 pixels, the kind turns back into the plain texture, and below eight pixels it costs
nothing. Between these sizes a pixel reads both, so up to three samples instead of one.
Use it for ground without a direction. Planks, sand with ripples or snow with wind ridges would turn.

On a patch of 64 m the likeness of ground one to four repeats apart falls from 1.00
to below 0.02. Mean brightness changes by at most 0.6 % and contrast by at
most 0.9 %, also when high texels are light. `ScatteredGroundReference` in the
tests is the CPU reference. A kind that leaves the value off keeps its pixels.

**Real depth.** `GroundTexture.ReliefMeters` lets stones, cracks and roots stand out of the
ground near the eye and hide each other. The view ray is followed through the
height of the texture, in 4 steps from above and up to 12 at a flat angle, and then
meets a straight line between the last two heights. The color, slope and height of that place are shown.
Five steps toward the sun add small shadows; the head lamp shines along the view and throws none.
The middle of the texture lies on the surface, and no height is more than 3 cm
above or below it, so feet, tools and blocks stand where they seem to. Geometry, the
depth of the image, shadow maps and collision do not change, and the outline of a hill stays smooth.

Alpha holds the heights compressed, so that rare high stones keep their shape:
`GroundTexture.ReadHeight` is the definition. The depth belongs to the strongest kind. It fades
out between 5 and 8 m, at view angles between 14 and 6 degrees above the ground, where another kind reaches an
equal share, where the projection changes, and where pieces or the larger copy
give way to another size. With scattered pieces it follows the strongest piece and ends at the line
to the next one, which takes 18 % of the depth on average. A kind that leaves the value off keeps its pixels.
`GroundReliefReference` in the tests is the CPU reference. For stones of 5 cm
half of the places lie within 2 mm of a march with 4,000 steps, also at a flat angle.
There, a narrow stone can be missed now and then.

**Rock structure.** With `VolumeCamera.TerrainRock` the third kind also shows the
beds, cracks and veins of the [terrain grain](terrain-grain.md). Their strength is
its share, so gravel or soil on rock covers them. The other kinds ignore the
option. The texture replaces the slope and light of the fine grain layers.

**Cliffs.** With `VolumeCamera.TerrainCliffRadiusMeters` the third kind also gets the
[ribs and ledges](terrain-grain.md) of distant walls, scaled by its share. Parts
smaller than 8 m are left out, because the texture and its larger copy show them.

**Distance.** Mips and 4x anisotropic filtering remove the structure before it
becomes smaller than a pixel. A kind can name a copy of its texture that is
several times larger. The copy takes over just before the texture turns flat, so
rock keeps faces and cracks at a distance. Only the narrow band between both
reads them together.

**Memory and upload.** All textures share one array. Six textures of 512 texels
with their mips take 8.4 MB. The device uploads them once, before its first
frame, and a `D3D12DeviceSession` keeps them for its next renderers.
Such a session shows one set for its life and refuses another one.

**Shader size.** The grain and the textures share `ApplyTerrainStructure`. Cliffs, rock,
noise and the read of a kind each occur there once, with loops over the layers and the two
kinds, because their code is long and every terrain view compiles it. Add a new effect to
this path and not as a copy. `TextureShadowTerrain.ps.dxil` holds 57 KB, and 92 KB with
copies. Shaders of props contain none of it.

**Cost.** A pixel samples one or two projections, and twice as many where two
kinds meet or where a larger copy takes over. On the reference laptop at
1920x1080, near ground with two kinds for every vertex adds 0.14 ms to a terrain
pass, and 0.27 ms with the rock structure. The limit without that structure is
0.3 ms. `benchmarks/Measure-OpticalEffects.ps1` shows it as `terrainUs` of
`ground-textures` minus `ground`. The foreground route draws the terrain twice,
so a frame pays it twice. Steep ground with two projections and the change to the
larger copy are not measured, and neither are cliffs on textures.
Scattered kinds have the limit of 0.15 ms more with ground over the whole screen.
`ground-textures-small` is the costly case, where a larger copy takes over in the middle of the image.
On the reference laptop they take 0.07 and 0.09 ms more. The ground of these views has one projection.
Depth has the limit of 0.25 ms more while looking at the ground, `ground-textures-deep` minus
`ground-textures`. On the reference laptop it takes 0.14 ms. With scattered pieces, `ground-textures-deep-scattered`
minus `ground-textures-scattered`, it takes 0.15 ms. Rays that followed both pieces took 0.31 ms.
