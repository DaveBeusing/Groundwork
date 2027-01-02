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

The light comes onto the finished ground, before clouds, fog and the water around the camera. So these dim it, and clouds take light of their own. Foreground clouds keep a second image of the world, and one pass lights both. The composite of cloud layers reads the ground anyway and lights it there, so the pass only lights the second image, or is left out without one. `LightningGround.hlsli` holds the light for both places. It finds the place and the slope of each pixel from the depth and multiplies the image by the light of the flash over the light of sun and sky. So every surface takes the flash with its own color, and no terrain or prop shader changes. The light falls with the distance to the middle of the bolt. Rain and snow add the light at the camera.

## Clouds

Each flash adds one light to the march of the [cloud layers](cloud-layers.md). No second march and no sample is added. Droplets scatter the light so often that it reaches a place from all sides. So it has no direction and no shadow, and fades with the distance to the line from start to end: a quarter is left at half its length, a twenty-fifth at its whole length. A dense cloud right beside the flash is as bright as a white surface there. Nearer clouds stand dark in front of it.

`LightningBolt.InClouds` and `InCloud` are the CPU reference of `LayeredFlashLight`. Without a flash the constants are as before, and a count of zero skips the light.

`TemporalCloudLayers` keeps three of four pixels from the last frame. In the frames of a flash and the first one after it, the light of these pixels comes from the pixels that this frame marched. Only the detail of the last frame stays, and where the light changes a lot, not even that. So a flash is there at once and leaves no trail, and the clouds around it stay sharp.

## Limits

- Only `RenderSky.CloudLayers` lights up. `RenderSky.Clouds`, air and ground fog stay dark.
- The shade of a cloud does not hide the flash from another one behind it.
- Transparent props drawn after a sky without the optical composite do not take the flash.
- Ground in shadow counts as lit by the sun, so it takes up too little of the flash by day.
- Distance fog of the scene brightens together with the ground. Clouds, air and ground fog do not.
- Far away, one step of the depth is larger than a pixel, and the ground counts as level.
- Clouds never cover a bolt. `HiddenPart` is the only veil.

Proposed limit on the reference laptop: 0.10 ms at 1920 x 1080 during a flash and nothing between flashes. `lightningUs` of `benchmarks/Measure-OpticalEffects.ps1` reports the pass on the ground and the one of the bolts. The light in the clouds, and on the ground behind cloud layers, is part of the time of the composite. Measured there on 2 January 2027, mean of five runs: 68 µs by day and 74 µs at night for the whole flash.
