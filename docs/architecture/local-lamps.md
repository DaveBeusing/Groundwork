# Local lamps

Refs #624. `VolumeCamera.Lamps` and `RenderScene.Lamps` light terrain and props with many lamps at once. They are off by
default: a scene without lamps allocates nothing for them, records the same passes and constants, and keeps its pixels.
The option is an unqualified preview, because its GPU time on the reference machine is not measured yet.

## What a lamp describes

| Value | Meaning |
| --- | --- |
| `Position` | metres from the local render origin |
| `Color` | linear RGB at one metre, in the scale of `RenderSunlight.Direct`, at most 4096 |
| `RangeMeters` | from 0.1 to 200; here the light has faded to exactly zero |
| `Direction`, `ConeDegrees`, `InnerConeDegrees` | a cone by its whole angles, with the full light inside the inner one; zero and 360 degrees shine to all sides |
| `Id` | names the same lamp in later frames; nothing reads it yet |

Lamps are values of one frame. A host that changes one passes a new array. A scene takes up to 1024 lamps and needs an
identity world. Wrong values reject the frame, like those of every other light.

## Light

With the distance `d` and the range `r` a surface gets

`Color * (1 - (d/r)^4)^2 * cone^2 / max(d^2, 0.01) * max(0, normal · toLamp)`

The inverse square keeps lamps physical, and the window ends them without an edge. Nearer than 10 cm the light stays the
same, because a lamp is no point. The sum ends at 4096, which is white in every exposure and fits the half floats of the
scene.

- Terrain without a material takes its normal, with the grain and the snow on it.
- Props without a material take the plane of the drawn triangle, which faces the eye, as in
  [prop-sunlight.md](prop-sunlight.md). They do not need `PropSunlight`.
- Materials answer a lamp with the same reflection as the sun, so metal shines.
- Fog lies over the light. Cloud shade does not touch it.

## Cells

`RenderLampGrid` sorts the lamps on the CPU into 16 x 9 tiles and 24 slices of depth. The first slice ends at 0.5 m, the
last one starts at 200 m, and each one between them is 1.31 times as deep as the one before. The cells of a lamp form a
box, so each column, row and slice holds one bit for each lamp. The lamps of a pixel are the bits that its three sets share.
This needs 13,888 bytes for a frame and no list of a limited length for a cell.

The image shows at most 256 lamps. Of more, those with the least `brightness / (1 + d^2)` at the camera stay dark. Equal
ones keep the order of the host, so the choice does not depend on chance. `D3D12ResourceSnapshot.Lamps` and `DroppedLamps`
report the numbers of the last frame.

CPU time on a cloud machine, without an allocation per frame: 9.5 µs for 64 lamps, 35 µs for 256 and 117 µs for 1024, of
which 256 are shown. The limit is 100 µs for 64 visible lamps.

## Transport

The buffer lies in the upload heap, with a part for each frame and scene. Its raw view has a fixed place in every block of
ground descriptors. Terrain and props read it at `t2, space2`. Without lamps the view is empty and reads as zero, and the
shader skips the lamps after one load. Should the buffer not fit into memory, the scene is drawn without lamps.

## Proof

`RenderLampGridTests` holds the cells against the loop over all lamps, exactly, for random cameras and lamps.
`LocalLampTests` holds the WARP picture of terrain and untextured props against the same sum in every pixel, and the light on
materials against the sun from the same side.

## Not done yet

- No lamp casts a shadow, so light passes through walls and ground. The four most important lamps will get maps in one
  atlas.
- Water does not read the lamps.
- Wet ground weakens the light of a lamp like that of the sun, but lamps have no reflection in puddles.
