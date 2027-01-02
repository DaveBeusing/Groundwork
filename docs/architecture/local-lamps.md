# Local lamps

Refs #624. `VolumeCamera.Lamps` and `RenderScene.Lamps` light terrain, props and water with many lamps at once. They are off by
default: a scene without lamps allocates nothing for them, records the same passes and constants, and keeps its pixels.
The option is an unqualified preview. On the reference laptop at 1920x1080, 64 visible lamps add 0.23 ms to one terrain pass, and drawing the maps of four lamps again takes 0.07 ms over terrain without props. On water that fills the image, 64 lamps cost 0.23 ms by day and by night, measured without reflections; the limit is 0.30 ms.

## What a lamp describes

| Value | Meaning |
| --- | --- |
| `Position` | metres from the local render origin |
| `Color` | linear RGB at one metre, in the scale of `RenderSunlight.Direct`, at most 4096 |
| `RangeMeters` | from 0.1 to 200; here the light has faded to exactly zero |
| `Direction`, `ConeDegrees`, `InnerConeDegrees` | a cone by its whole angles, with the full light inside the inner one; zero and 360 degrees shine to all sides |
| `CastsShadow`, `ShadowStartMeters` | terrain and props stop the light, except inside a cube of this half edge around the lamp |
| `Id` | names the same lamp in later frames, so that it keeps its shadow while it moves |

Lamps are values of one frame. A host that changes one passes a new array. A scene takes up to 1024 lamps and needs an
identity world. Wrong values reject the frame, like those of every other light.

## Light

With the distance `d` and the range `r` a surface gets

`Color * (1 - (d/r)^4)^2 * cone^2 / max(d^2, 0.01) * max(0, normal · toLamp)`

The inverse square keeps lamps physical, and the window ends them without an edge. Nearer than 10 cm the light stays the
same, because a lamp is no point. The sum ends at 4096, which is white in every exposure and fits the half floats of the
scene.

- Terrain without a material takes its normal, with the ground texture or the grain and the snow on it.
- Props without a material take the plane of the drawn triangle, which faces the eye, as in
  [prop-sunlight.md](prop-sunlight.md). They do not need `PropSunlight`.
- Materials answer a lamp with the same reflection as the sun, so metal shines.
- Water reflects a lamp like the sun, with the slopes and the roughness of its waves. Foam and ice scatter the light with
  their own color. The open water between them scatters none, so a dark sea stays dark beside the reflection. The ground
  below shallow water carries its light up through the water.
- A lamp below the surface lights the ground, but not the surface. Seen from below, the surface shows no lamps.
- [Reflections from the image](scene-reflection.md) replace only the sky in the water. The light of the lamps comes on top of them.
- Fog lies over the light. Cloud shade does not touch it.

## Cells

`RenderLampGrid` sorts the lamps on the CPU into 16 x 9 tiles and 24 slices of depth. The first slice ends at 0.5 m, the
last one starts at 200 m, and each one between them is 1.31 times as deep as the one before. The cells of a lamp form a
box, so each column, row and slice holds one bit for each lamp. The lamps of a pixel are the bits that its three sets share.
This needs 13,936 bytes for a frame and no list of a limited length for a cell.

The image shows at most 256 lamps. Of more, those with the least `brightness / (1 + d^2)` at the camera stay dark. Equal
ones keep the order of the host, so the choice does not depend on chance. `D3D12ResourceSnapshot.Lamps` and `DroppedLamps`
report the numbers of the last frame.

CPU time on a cloud machine, without an allocation per frame: 9.5 µs for 64 lamps, 35 µs for 256 and 117 µs for 1024, of
which 256 are shown. The limit is 100 µs for 64 visible lamps.

## Shadows

The four strongest visible lamps that ask for a shadow get one. The others shine through everything. A lamp keeps its
shadow until another one is half as strong again, so shadows do not jump between equal lamps.

- All maps lie in one atlas of 3072 x 2048 texels, 24 MiB, with a row for each lamp and a square of 512 texels for each
  side of the cube around it. It exists from the first frame with such a lamp. Cones draw only the sides that they reach.
- A row is drawn again when its lamp moves or changes its range, or when terrain or props near it change. Color and power
  do not matter, so a lamp can flicker without a new map. A row that the image does not need keeps its map until another
  lamp takes it.
- Props cast as they do for the sun, with their masks, fades and blended meshes, if their asset casts shadows. They do not
  need `PropShadows`. Leaves with an [outline](prop-sunlight.md#textures-on-props) cast it in every map of a lamp while `PropSurfaces`
  shows them. Plants in the wind cast the shadow of a plant at rest.
- `ShadowStartMeters` keeps the body of the lamp out of its own light. The default is 5 cm.
- Props appear and fade with the distance to the eye. A map remembers how far the eye can move before
  that matters, and is drawn again beyond it. Inside a fade this happens every 25 cm.
  A prop that changes its mesh, wherever it stands, draws the maps again, as it does for the sun.
- The filter takes three by three texels with smooth weights. A receiver is lifted along its normal by the reach of that
  filter, about 2.4 texels at most. At 5 m a texel is 2 cm wide, so a gap of up to 5 cm can stay between an object and its shadow.

Should the atlas not fit into memory, the lamps keep their light without shadows.

## Transport

The buffer lies in the upload heap, with a part for each frame and scene. Its raw view has a fixed place in every block of
ground descriptors. Terrain and props read it at `t2, space2` and the atlas at `t3, space2`. Without lamps the view is empty and reads as zero, and the
shader skips the lamps after one load.
Water reads a part of the buffer that belongs to it alone, through a root descriptor, and finds the atlas behind its own textures. Without lamps it
reads zeros behind its constants. Should the buffer not fit into memory, the scene is drawn without lamps.

## Proof

`RenderLampGridTests` holds the cells against the loop over all lamps, exactly, for random cameras and lamps.
`LocalLampTests` holds the WARP picture of terrain and untextured props against the same sum in every pixel, and the light on
materials against the sun from the same side. `RenderLampShadowTests` holds the place on the atlas that the shader computes
against the matrices that draw it. `LocalLampShadowTests` holds the shadow of terrain and props against rays, for every side
of the lamp, and counts the maps that are drawn again.
`LocalLampWaterTests` holds open water, lakes, ice and the simple sea against the same sum
in every pixel, and the shadow on ice against rays. The rows `ground-water` and `ground-water-lamps` of `Measure-OpticalEffects.ps1`
measure the lamps on water.

## Not done yet

- Wet ground weakens the light of a lamp like that of the sun, but lamps have no reflection in puddles.
