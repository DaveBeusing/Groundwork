# Heat and engine plumes

`BlackBody` gives the color and brightness of matter that glows because it is hot. `RenderScene.Plumes` and `VolumeCamera.Plumes` draw the jets behind engines with it. Plumes are an unqualified preview. They are opt-in and need the [scene color output](scene-color-output.md). Without them, or with every engine off, the frame has no extra pass and no extra resource, and its pixels do not change.

## Heat

`BlackBody` integrates the radiation of a black body with the color functions of the eye, once per process, for 128 temperatures from 500 to 12,000 K. The entries are evenly spaced in one over the temperature. Between them it interpolates the linear color and the logarithm of the luminance.

- `Color` has a luminance of one. Below about 1900 K the real color is redder than the display can show, so it is cut to the nearest one and keeps its brightness.
- `Luminance` is in cd/m2.
- `Glow` is linear radiance for a scene, for example for `PbrMaterialDescriptor.Emissive`. The host chooses the brightness at 2000 K. The steps are real: 1000 K gives a 170,000th of it, 3000 K 65 times as much.

The color is within 0.3 % between the entries, and within 1 % of values that were integrated at every nanometre.

## Plume

The host gives up to 16 plumes per frame: the middle of the nozzle exit from the camera in metres, the direction, the radius, the throttle and the pressure outside as a part of the gas pressure at the nozzle exit. Temperature, brightness, thickness and tint are optional. Positions from the camera stay exact at any place of a planet.

| | Sea level | Thin air | Space |
| --- | --- | --- | --- |
| Outside pressure | 1 | 0.05 | 0 |
| Length in nozzle radii at full throttle | 30 | 49 | 70 |
| Radius at the end in nozzle radii | 3.5 | 23 | 56 |
| Distance of the bright knots | 2.4 | 11 | none |

- **Shape:** a cone with a bulge behind the nozzle. The density falls with the cross section, so a wide jet is faint. In air, turbulence frays the edge. It moves with the time that the host gives and stands still with it. Its speed has a limit, so at 60 images per second it never seems to run back. Air denser than the gas breaks up the knots.
- **Light:** the gas emits and absorbs by its temperature and density. A dense core hides what is behind it, and a thin jet lets it shine through.
- **Ray:** it is cut to the cone that encloses the jet and to the depth of the scene. Then it takes 6 to 32 steps: few across the jet, more where it passes knots, where the radius of the cone grows, and behind the nozzle in thin air, where the gas is much narrower than the cone. The steps grow with the radius of the cone.
- **Drawing:** the inner sides of a prism around the cone cover each pixel once, also for a camera inside the jet. The far plane does not cut a plume.
- **Order:** the `Plumes` pass runs after sky, clouds and fog, before rain. Plumes blend from the farthest to the nearest.

`EnginePlume` is the CPU reference of the shader. A WARP test compares both for every pixel of six views.

The first frame with a burning engine creates a pipeline and an upload buffer of 4,352 bytes for each frame in flight, in the `SceneColor` ledger. If that fails, the renderer goes on without plumes and does not try again.

## Limits

- The proposed GPU limit is 0.15 ms for four engines over a quarter of the image in 1920x1080. An older version with 16 to 32 steps took 0.22 ms on the reference laptop. The current one takes 7.1 instead of 16.7 steps on average in that view and is not measured yet. `benchmarks/Measure-OpticalEffects.ps1` reports the pass as `plumesUs` in the row `layers-engines`.
- A plume does not light the ground or the craft. That needs local lights.
- Water does not dim a plume while the camera is below the surface, because the pass runs after the underwater pass.
- Hot air does not bend the image behind the plume.
- The distance fog of the scene covers a plume by the distance of its nozzle. Clouds and ground fog do not cover it.
- Plumes that cross each other blend in the order of their distance, not piece by piece. The ground does not turn a jet aside.
- The diagnostic snapshot grows by 8 bytes for the new pass, also without plumes.
