# Air in front of terrain

`RenderSky.Haze` draws the air of the sky also in front of terrain, props and water, so distant ground takes the color of the
sky at any time of day. It is an unqualified preview. It is opt-in and needs the [scene color output](scene-color-output.md).
Without a value the frame has no extra pass, and its pixels do not change.

## Calculation

The `SkyHaze` pass covers the screen once. It reads the depth and follows each ray from the camera to the surface with the
functions, the constants and the sun of `Sky.hlsl`. The color of the surface is dimmed for each channel, and the light of the
air comes on top.

- **Same as the sky:** a surface at the end of the air gets exactly the samples of the sky that it hides. Nearer terrain has
  less air in front of it than the sky beside it, so a distant ridge stays darker than the sky, as in nature. By day, the ground
  at the horizon of a planet of 4 km has about 60 % less light of the air than the sky above it for an eye at 2 metres, and
  22 % less at 30 metres.
- **Ground, flight and orbit:** there is one calculation for all heights, without a volume, a history or a limit of distance.
- **Samples:** the sky takes eight. Rays shorter than twice the smaller scale height take four, and rays shorter than half of
  it two. Dense air shortens these limits.
- **Order:** the pass runs after the opaque surfaces and the water, before sky, transparent props, rain and interface.
  On the foreground route it follows the copy of the water, when the sky of that image is drawn already. It leaves out pixels without a surface.
  The light of a flash on the ground comes first, so the air dims it.
- **Clouds and fog:** the foreground composite already integrates the air up to the terrain that it draws. There the pass
  reaches only the pixels outside of the coverage proof. Over the session globe and over ground to the horizon the composite
  owns every surface, and nothing is drawn. The composite takes more samples, so the light of the same air differs by 1 to
  2.3 % by day and by about 4 % with the sun at the horizon.

A small planet can have such dense air that near ground looks misty. `RenderSkyHaze.ClearMeters` keeps surfaces
nearer than this clearer. From that distance on the air is real, and there is no edge. It does not apply to the
foreground composite. Keep it below the distance to which that proves its coverage, or an edge shows there.

`SkyHazeReference` in the tests is the CPU reference of the shader. The first frame with haze creates one pipeline and no buffer. If that
fails, the renderer goes on without haze and does not try again.

## Accuracy

The reference with the samples of the shader against an integral with 600 steps and 100 sun samples, for cameras from 2 metres
to space:

| Air | Sun at 20 degrees and above | Lower sun and dusk |
| --- | --- | --- |
| Planet of 4 km, air of 112 m | 2.0 % | 3.5 % |
| Planet of 4 km, air of 320 m | 2.4 % | 3.0 % |
| Planet of 6360 km, air of 100 km | 5.7 % | 7.7 % |

Below three degrees the error is a share of the brightest sky in view. More samples would part the terrain from the sky, which has the same error.
A camera that rises from 2 to 3000 metres in steps of 0.1 % sees no change above 0.3 % from one step to the next.

## Limits

- The GPU limit is 0.2 ms in 1920x1080. On the reference laptop the pass takes 62 µs by day and 33 µs at night from
  the air, and 99 and 67 µs above ground that fills the image. `benchmarks/Measure-OpticalEffects.ps1`
  reports the pass as `hazeUs` in the rows `air-haze` and `ground-haze`.
- Mountains cast no shadow into the air. Only the planet does.
- The distance fog of the scene stays separate. A host that turns haze on has to turn off a fog that stands for the same air.
- Transparent props get no haze. Under water, and with a second scene in the frame, the pass does not run.
- The distance comes from the depth buffer. With a very small near plane, far surfaces get coarse steps.
- The diagnostic snapshot grows by 8 bytes for the new pass, also without haze.
