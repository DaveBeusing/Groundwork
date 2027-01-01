# Terrain grain

`VolumeCamera.TerrainGrain` adds procedural fine structure to terrain that has
only vertex colors. It is off by default and needs `VolumeCamera.Sunlight`.
Frames without it take the previous shader path, and their constants and
pixels stay the same. Terrain with a material or with mapped terrain materials
ignores it, as do props. The static single-texture test route shares the
untextured lighting and therefore shows the grain on top of its texture.

**Pattern.** The pixel shader adds four layers of gradient noise with structures of
about 67, 17, 4 and 1 cm. Their exact gradients tilt the shading normal, and
their values change the brightness by at most about 46%. The mean brightness
stays about the same. The 17 cm layer has rounded ridges, which give the surface edges without hard lines.
The noise lives on two cubic lattices half a step apart. A pixel needs four corners
of them, where a cube has eight. The lattices are tilted against the terrain axes,
so walls along an axis show no squares.

**Rock.** `VolumeCamera.TerrainRock` adds three structures. Beds of 50 and 12 cm
differ in tone and end in narrow ledges. They lie across the canonical X axis with
a dip of 19 degrees and bend with the coarse grain. Cracks follow the zero surface
of a slow noise, with a width of 1 to 5 cm. Ground along a bed shows neither. Strong
vertex colors count as mineral: they break up into soft veins and specks. The host
rock between them keeps nearly half of the color, like rock stained by weathered
ore. Weak colors stay as they are. The strength of the vertex color scales all
of it, and it fades with distance like the grain. Ledges fade earlier than the tone of
their beds, and veins turn into their mean color. It repeats after 256 m too. The
code stands alone in `TerrainRock.hlsli`.

**Cliffs.** `VolumeCamera.TerrainCliffRadiusMeters` gives steep ground a structure
that is visible from 200 m to some kilometres, where the grain has faded out. It holds the
radius of the planet at the foot of its mountains. Zero, the default, adds nothing.

- Ribs of 43 and 11 m with gullies between them follow the fall line.
- Beds of 19 and 5.5 m differ in tone and end in ledges. They follow the height with a
  dip of six degrees, and the ribs bend them. Ledges show in some parts of a wall only.
- Broken faces of about 8 and 3 m each have one tilt and one tone. They are the cells of two
  nested lattices, bent by noise, so their edges are sharp like those of real rock.

The structure begins where the surface is 32 degrees steep and is complete at 57 degrees. Level
ground stays as it is and costs one comparison. The strength of the vertex color scales
it like the grain. Ribs and ledges fade out between four and 1.3
pixels, and the broken faces with their hard edges between four and two. The ribs and faces repeat after 2,048 m,
and the tones of the beds after 128 beds.
The normal and the tone change, but no outline, shadow or collision. A light at the eye shows no cliffs.
A planet may have a radius of at most 65,536 m, because the shader needs the distance
to its center in single precision. The code stands alone in `TerrainCliffs.hlsli`. A caller with a
structure of its own passes a larger footprint to leave out the small parts. Ground textures do so:
with them, only the share of rock has cliffs, and the texture shows what is smaller than two metres.

**Strength.** The opacity of the vertex color scales the tilt and the brightness
of all layers. 255 gives the full structure, 0 leaves the surface smooth and
skips all layers. A terrain color policy can keep snow and sand smoother than
rock, and the strength blends between vertices like the color. The built-in
palette uses 255. Frames with grain write an opacity of one, so the strength
does not reach the scene color.

**Fixed place.** The pattern depends on the canonical position alone. The
renderer passes the origin of the local frame modulo 256 m, and every layer
repeats after 256 m. A new render origin or a terrain edit therefore does not
move it. The grain changes no geometry, depth, shadow or collision.

**Distance.** Each layer fades out before its cells become smaller than two
pixels, measured with the screen derivatives of the position. Distant terrain
and surfaces at a grazing angle therefore do not flicker, and no layer runs
where it cannot be seen.

**Light.** Shadows use the untilted normal. Direct light also fades out over
the last 7 degrees before a face turns away from the sun, so tilted normals
collect no light there.

**Light at the eye.** `RenderSunlight.EyeRangeMeters` turns the direct light into a
head lamp 25 cm to the right of the eye and 30 cm above it. Every pixel takes its
own direction to the lamp, and at the range half of the light is left:
`range² / (range² + distance²)`. It lights untextured terrain and untextured props.
It has no shadows, neither of terrain nor of clouds. Materials take it as parallel light against the view.

**Transport.** The lane that selects the route also carries the rock option and
the range in whole metres. With a range, the direction holds the place of the
lamp. The offset uses three unused constants of the untextured terrain shader.
With cliffs they hold the whole origin, and the opacity of the tint holds the radius.
The root signature, the pipelines and the vertex format stay the same. The noise needs no texture and no buffer.

On the reference machine the earlier noise with eight corners took 0.19 ms for the
pass below. The noise with four corners is not measured there yet. Therefore the
option stays off by default. The proposed limit at 1920x1080 is 0.15 ms for a
terrain pass whose ground fills the screen. The foreground route draws the
terrain twice, so a frame pays it twice. `benchmarks/Measure-OpticalEffects.ps1`
shows it as `terrainUs` of `ground-grain` minus `ground`. `ground-rock` adds beds,
cracks and veins. Its proposed limit is 0.30 ms for the same pass, grain included.
`layers-cliffs` minus `layers-grain` shows the cliffs in the same way, with a wall that
fills the screen and all parts visible. It is not measured on the reference machine yet. The
proposed limit is 0.30 ms. Cliffs stay off by default.
