# Smoke

Refs #629. Opt-in through `RenderScene.Smokes` and `VolumeCamera.Smokes`, unqualified preview. Needs the [scene color output](scene-color-output.md). `SmokeVolume` is the CPU reference of `Smoke.hlsl`.

## Use

A `RenderSmoke` is a place, a radius, an age, a life and a seed. The same values always give the same image, so the host stores nothing and a paused age stands still. `Puff` bursts out, slows down, rises and thins. `Column` stands above a source, and new gas follows until `EmitSeconds`. `Albedo` and `Thickness` make steam, dust or soot.

A frame draws up to 32 clouds of a list of up to 256. Clouds outside the image do not count. With more, the smallest in the image go first. Without a visible cloud there is no pass, and no resource is created before the first one.

## Shape

Eight balls move by a closed formula of age and seed. Their smooth union, cut by billowy noise, is the density. The noise is one 64³ texture that the graphics card fills once. It repeats, drifts with the gas and grows with a puff.

## Light

Each cloud has a grid in its box: 24³ cells, and 16³ or 8³ for a cloud that is small in the image. A cell holds the optical depth through all clouds to the sun and to the sky, and the part of the sun that the shadow maps let through. Light scattered up to four times follows two directions, ahead and back. Each further time keeps less direction and passes deeper. Billows are finer than the grid, so the noise darkens the gaps between them. With a head lamp, the way of the view is also the way of the light.

## Rays

1. A ray is split where it enters or leaves a cloud. In one part the same clouds overlap, and their extinction and light add up before the step, as the [optical contract](optical-composition-contract.md) asks. The clouds are sorted by their values, so the order of the list changes nothing.
2. The length of a step follows the size of the billows and the extinction. A ray ends at the scene or when 1 % of the light is left.
3. One ray serves four pixels. It also stores where the smoke starts and how much of it lies in front of the scene. A pixel takes only neighbours that ended at the same place in the smoke, and otherwise gets its own ray.
4. The start of a step differs between four neighbours and stays the same over time. A start that changes with each frame would flicker without temporal anti-aliasing.

## Order and limits

Smoke follows the clouds and ground fog of the sky and the water, and comes before engine plumes, particles and rain. These passes do not sort against each other. So layers of clouds or ground fog never cover smoke, and a plume behind smoke shines through it. The fog of the scene does cover it.

- The ground gets no shade from smoke.
- Terrain shadows reach 64 m, and a cell of the grid blurs them.
- The shade of cloud layers on the ground misses on smoke, so it can stand too bright below a dark sky.
- Local lights and the glow of fire are missing.
- The grid rounds the sharp side of a very thick ball with constant density. Smoke has no such side.

Memory: 4 MiB for grid and noise, and 4 bytes for each pixel of the scene, 8 MiB at 1920 x 1080.

Proposed limits on the reference laptop: 0.80 ms at 1920 x 1080 with smoke over half of the image, 0.25 ms for an explosion 30 m away. `layers-smoke-many` shows 32 clouds at once, and no limit covers them yet. If missed, lower the samples of the light grid first, then the steps of a ray. `smokeUs` of `benchmarks/Measure-OpticalEffects.ps1` reports all three.
