# Lightning

Refs #640. Opt-in through `RenderScene.Lightning` and `VolumeCamera.Lightning`, unqualified preview. Needs the [scene color output](scene-color-output.md). `LightningBolt` is the CPU reference of `Lightning.hlsl`.

## Use

A `RenderFlash` is a start in the cloud, an end, an age and a seed. The same values always give the same bolt and the same brightness. A frame holds up to four. Without a visible flash there is no pass, and no resource is created before the first one.

`RenderLightning.Brightness` lowers the change for players who are sensitive to flashes, and `Calm` replaces the strokes by one slow swell of half the brightness. `Level` tells the host how bright a flash is now.

Set `Light` to zero where no light gets in, such as in a cave. The flash has no shadow map.

## Bolt

The way is split at the middle, the middle moves to the side, and both halves get half of the shift, seven times. Six branches and four twigs start from it. They only carry the first stroke. A ribbon is never narrower than one and a half pixels, and fainter instead. `HiddenPart` fades the part inside the cloud.

## Strokes

One to three strokes follow each other within 0.3 s, and each fades within a few hundredths of a second. The last one glows on. After 0.9 s nothing is left. The brightness is a function of the age alone, so the frame rate does not change it. A host that starts flashes at least 1.3 s apart stays within three flashes a second, the usual limit for sensitive viewers (WCAG 2.3.1).

## Ground and rain

The pass follows the finished scene. It finds the place and the slope of each pixel from the depth and multiplies the image by the light of the flash over the light of sun and sky. So every surface takes the flash with its own color, and no terrain or prop shader changes. The light falls with the distance to the middle of the bolt. Rain and snow add the light at the camera.

## Limits

- Clouds and sky do not light up yet. That step adds one light to the march of the cloud layers.
- Ground in shadow counts as lit by the sun, so it takes up too little of the flash by day.
- Haze in front of the ground brightens together with it.
- Far away, one step of the depth is larger than a pixel, and the ground counts as level.
- Clouds never cover a bolt. `HiddenPart` is the only veil.

Proposed limit on the reference laptop: 0.10 ms at 1920 x 1080 during a flash and nothing between flashes. `lightningUs` of `benchmarks/Measure-OpticalEffects.ps1` reports it.
