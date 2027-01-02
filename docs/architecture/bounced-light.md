# Bounced light

`RenderScene.BouncedLight` and `VolumeCamera.BouncedLight` replace the even ambient light by the light that really arrives:
from the part of the sky that is open, and from the ground around that the sun or a lamp lights. Caves get dark with their
depth, daylight falls in at the mouth, a gorge is darker at its floor, and a red wall colors the rock across.
It is an opt-in preview. Without a value, or with a strength of zero, the frame has no extra pass and no extra resource,
and its pixels do not change. [#621](https://github.com/DaveBeusing/Groundwork/issues/621)

## Input

- **Strength:** 0 to 1, how much of the even light it replaces.
- **Sunlight** is needed. `Direct` lights the ground that gives light back, `Ambient` is the light of an open sky, and
  `PropGroundReflectance` tells what comes from below the horizon. A lamp at the eye (`EyeRangeMeters`) counts like the sun.
- **Lamps:** of `RenderScene.Lamps` the one that is strongest at the eye gives light back too, such as a head lamp, with its range and
  cone. The others light the ground as before and add nothing here. Ground stops its light, also without `CastsShadow`.
- **`D3D12DiagnosticsOptions.BouncedLight`** prepares the surface with every terrain generation. Without it the
  camera value has no effect.

## Surface

The rays do not meet triangles but cells of one metre, `BouncedLightSurface`. A cell keeps the mean color and the mean plane
of the triangles in it, and which neighbors without surface are rock. The window has
128 cells per axis around the middle of the near terrain. Only bricks of 8 x 8 x 8 cells with ground take memory: about 0.2 MiB for hills with a cave, and at most 2 MiB. Above that limit the frame keeps
its even light.

The cells form in the background. That took 18 to 22 ms for 130,000 to 150,000 triangles on a cloud processor. Neither the terrain
nor a frame waits for them: until they are ready, the light comes from the cells of the ground before, which lie on the same grid of
the planet. After a dig the light therefore follows a few frames later. The first ground of a planet keeps its even light until then. A generation that shares all near triangles with the one before also shares its cells.

## Probes

Three cascades of 32 x 32 x 32 probes lie 1, 2 and 4 m apart around the eye, so they reach 16, 32 and 64 m. A probe takes
32 bytes: light from six sides around the local up, the open distance along both ways of the three axes, and a tag that
names its place. Places stay fixed in memory while the cascades follow the eye, so a step of the eye needs new light only at the side it moves to.

- **Update:** 1024 probes per frame with 64 rays each. New places come first, then ground that an edit changed, then all others
  take turns. Only probes close to ground take part, up to 20,000 in the test scenes, so each gets new light after about
  20 frames.
- **Several bounces:** a ray that meets ground takes the sun there, tested with a second ray, and the light of the probes
  from the update before. Every round adds one bounce.
- **Dropped frames:** a frame that never reaches the graphics card gives its probes and its surface back to the next one.
- **Still views:** the renderer does not reuse an old image while this light is on, because the light goes on changing.
- **Two passes:** `TraceCS` writes results beside the probes and `StoreCS` copies them, so no probe reads light of its own frame.
- **No leaks:** a pixel uses the eight probes around it. A probe counts only within its open distance and in front of the
  surface. Probes inside rock move into the air beside it, or do not count at all.
- **No history in the image:** the light belongs to places and not to pixels, so the picture has no noise and no trails.

Terrain and props read the probes in their own shaders, as the ambient term. Shadow, grain, wet ground and plants keep
their own rules. [Ambient occlusion](ambient-occlusion.md) adds what is smaller than a cell.

`BouncedLightProbes` and `BouncedLightSchedule` are the CPU reference. A WARP test renders 24 frames and compares the
image with it. Portable tests compare the reference with exact light paths through the same rock.

| Scene | Error of the mean light | Mean error per face of 1 m |
| --- | --- | --- |
| Cave mouth | -8 to +7 % | 11 to 20 % |
| Gorge | -5 to +8 % | 3 to 9 % |
| Room with a window of 4 x 3 m | -9 to +14 %, up to +39 % with walls on whole metres | 19 to 44 % |
| Open slope of 15 to 60 degrees | -6 to -1 % | |

The ranges cover sun and sky only, several places on the grid, among them walls exactly on whole metres, and random
turns of the scene. The absolute error in the room is small: the exact light there is 3 to 4 % of the open sky. A
closed room takes at most 0.1 % of the light outside through its walls of one metre in the mean, and 2.6 % at its worst face. After a dig the
light has reached 72 % after 10 frames and 97 % after 30. A lamp in a closed room is 5 to 10 % too bright in the mean, and 10 to 12 % off per face.

## Cost

- **GPU memory:** about 9 MiB with two frames in flight, in the `Terrain` ledger. The first frame with the effect creates it. If that
  fails, the renderer goes on with the even light and does not try again.
- **GPU time:** the proposed limits are 0.60 ms for the update and 0.20 ms for reading it, at 1920x1080 on the reference laptop. On
  2 January 2027 it took 0.30 ms for the update and 0.20 ms for reading, a little above the limit. Since then probes that add less than
  a hundredth are not read, which is not measured yet, and neither is the lamp. `benchmarks/Measure-OpticalEffects.ps1` reports the update as
  `bouncedLightUs` in the effect `ground-bounced`, and `terrainUs` there against `ground` shows the reading. `ground-bounced-lamps`
  adds the lamp: compare it with `ground-lamps`. Above the limit the rays get halved once. If that is not enough, it stays opt-in.

## Limits

- **Closed rooms with walls of one metre seen from far away:** single faces can be much too bright. With the eye 22 m away, 22 of
  60 random rooms had at least one face above 5 % of the sky light, 71 of 17,280 faces in all. The brightest reached about 95 %.
  From 8 m or from inside it was 3 rooms and at most 12 %. About half of these faces see no known probe and take the even light.
- **Turning lamps:** the light of a head lamp comes back about 20 frames later, so a fast turn of the head shows it as a soft glow
  that follows.
- **Cascades:** the issue proposed 32 x 16 x 32 probes at 1, 4 and 16 m. Up is not an axis of the grid on a planet, so all
  axes have the same size, and the surface ends at 64 m anyway.
- Beyond the window a ray sees the sky or, below the horizon, even ground. The far side of a hill does not darken anything.
- Props take the light but do not shade it and do not give light back.
- The cells know the vertex colors. Ground textures, snow, water and light that a surface emits do not change the bounced light.
- Terrain and props with their own physically based materials keep the even light.
- Walls that are thinner than a cell can let light through. Small openings count with the size that the cells give them.
- Places deep in a cave get almost black without a lamp. A host that already darkens its ambient light by depth has to
  stop doing so, or the cave gets dark twice.
