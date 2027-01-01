# GPU time per optical effect

Measures what clouds, cloud layers, the aurora and ground fog each add to the optical composite, and what rain and water cost, at 1920×1080. Run it on the designated reference workstation only, with unchanged driver and power settings and no other GPU load.

```powershell
./benchmarks/Measure-OpticalEffects.ps1 -MachineLabel reference-candidate -OutputDirectory ./artifacts/optical-effects
```

Each of the three runs starts a fresh test process and records 24 frames per effect. The order of the effects reverses every second frame. The first pass over all effects warms up and is not counted. Debug Layer and DRED are off. The hardware run selects NVIDIA.

`-StableClock` holds the GPU at a fixed clock with `ID3D12Device::SetStablePowerState`. Use it to compare two builds: without it, unchanged effects took up to 1.9 times as long in another run of the same build. It needs the developer mode of Windows and ends with the process. The fixed clock is below the boost clock, so its times do not show the speed in use. Never compare them with times without it. `metadata.json`, each run and `summary.json` record the setting.

- `world-day` and `world-night` use the installed terrain with the foreground route. `air` is the same frame with an empty fog and no other effect, and `aboveAirUs` is the median above it. The effects run one at a time, then `layers-aurora-fog` together. `layers-temporal-stars` adds the full night sky, which has no light by day. `layers-detail` and `layers-temporal-detail` are `layers` and `layers-temporal` with `CloudLayers.Detail` at 1. `layers-temporal-aurora` and `layers-temporal-fog` add each medium separately to `layers-temporal`, so their incremental costs can be compared without attributing the combined row to either one. `layers-temporal-aurora-fog` retains the combined view; its delta need not equal the sum of the separate deltas.
- `globe-below`, `globe-inside`, `globe-above` and `globe-orbit` draw broken layers, the same layers over a sea, and a closed deck around the orbital globe. `globe-down` looks down below the layers, so the sea fills the screen. There, `layers-water-ice` closes the ice over the whole screen, and `layers-water-lake` replaces the sea with a lake. They have no air comparator, so only their total counts.

`summary.json` holds the median over the runs of each run's median and p95. For cloud layers `noiseUs`, `traceUs`, `resolveUs` and `compositeUs` split the total; trace and resolve belong to the temporal route. The timestamps bracket the `OpticalComposite` pass alone. They leave out the terrain, shadows and scene output. `rainUs` is the `Rain` pass on its own. It is not part of the total. Rain is off except in `layers-rain` with ordinary and `layers-rain-heavy` with full strength, both over open ground. `layers-snow-heavy` is the same pass at full strength with snow alone. `waterUs` adds the color and depth of the water in both opaque passes, also outside of the total. Water is off except in the effects with `water` in their name. In the world views it lies half a metre below the camera, over the globe one metre above the ground. `terrainUs` is the last terrain pass on its own; the foreground route draws the terrain twice. `ground` and `ground-grain` look down at near ground without and with terrain grain.

Stop when a run fails, a frame falls back to another route, or the adapter changes; the script then writes no summary. Do not repeat runs until a limit is met. The limits and the decision for each effect are recorded in the issue that asks for the measurement.
