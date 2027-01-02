# Scene color output

`D3D12DiagnosticsOptions.SceneColorOutput` is an opt-in startup preview. Null keeps the default route, its shaders, formats and pixels unchanged.

## Reason

Material inputs, vertex colors, sunlight and fog are linear ([ADR-0009](../adr/ADR-0009-pbr-material-model.md)), and base color textures are decoded from sRGB. The default route writes the linear result to an `R8G8B8A8_UNORM` buffer without an sRGB encode. The display then shows it too dark. Values above one clip, and edges are not filtered.

## Route

1. Every scene pass writes one `R16G16B16A16_FLOAT` target with the [extent of the scene](#scene-extent). It takes 8 bytes per pixel, about 16 MiB at 1920 x 1080. Depth, geometry and draw order are unchanged.
2. The sky shaders write linear radiance instead of `x / (1 + x)`.
3. Fog below a sky is authored to match the display-mapped sky. The renderer applies the inverse of that mapping, bounded to four times reference white. Without a sky, fog stays linear as declared.
4. The `SceneOutput` pass applies the exposure, one tone curve and the sRGB encode, and writes the back buffer once. The curve is linear up to 0.8 and has a continuous shoulder above it. Midtones keep their material value and hue.
5. With `SmoothEdges`, the same pass filters high-contrast edges on encoded values. Flat pixels stay exact. This is a spatial filter. It does not recover detail below one pixel. Optional [temporal anti-aliasing](temporal-antialiasing.md) does, and replaces this filter. Stars are exempt: the sky marks them with alpha two, and the pass writes a display alpha of at most one.

`GpuDevice.EncodeSceneColor` is the CPU reference for the curve.

Optional [rain](rain.md) blends into the scene target directly before the `SceneOutput` pass, and before the rain [smoke](smoke.md) and then [lightning](lightning.md), and [particles](particles.md) before the rain, and [engine plumes](engine-plumes.md) before the rain. Optional [water](water.md) follows the opaque passes. Optional [ambient occlusion](ambient-occlusion.md) darkens them before the water, or [light between near surfaces](near-light.md) takes its place, and optional [haze](sky-haze.md) follows the water. The optional
[user interface](user-interface.md) follows this pass at the size of the window.

## Scene extent

`D3D12SceneColorOutput.MaximumScenePixels` is an opt-in limit for large windows. Null keeps the scene at the size of the
window. In a window with more pixels, every scene pass and its depth buffer use a smaller extent with the same aspect
ratio, and the `SceneOutput` pass enlarges the image. GPU time and target memory of the scene then no longer grow with
the window. Only the output pass does. A window within the limit keeps its exact pixels and shader path.

Clouds, aurora and ground fog need this. Their targets have a fixed limit of 1920 x 1080 pixels, and a larger scene falls
back to the plain sky. With a limit up to that size they stay active in every window.

The pass enlarges encoded values with a Catmull-Rom filter. The four nearest scene pixels bound the result, so edges do
not ring. `SmoothEdges` uses the same four pixels as the corners of its edge filter. The image is softer than a scene at
full size: at 5120 x 2160 and the limit above, one scene pixel covers about 2.3 x 2.3 pixels of the window. Overlays that
the host draws in their own windows are not affected.

A readback returns the window size. Its depth repeats the scene depth for the enlarged pixels.

## Image steps

`RenderFrame.Image` and `VolumeCamera.Image` add up to three steps between the scene and the display. Each one is off on
its own. Without a value, and in a frame that sets none of them, the output pass uses the shader and pipeline from before,
so its pixels are bit-identical. Captures that are compared leave the value out, which pins the exposure.

### Exposure that follows the image

`RenderAutoExposure` measures each frame and moves the exposure towards it. Nothing is read back to the CPU.

1. A compute pass takes one sample for each 2 x 2 pixels and sorts its log2 brightness into 128 bins from 2^-14 to 2^16. A
   sample spreads over the two nearest bins, so the result does not jump from bin to bin. The middle of the image counts
   four times as much as its border. Above about four million pixels the samples lie further apart, so at most 2^20 remain.
2. A second pass leaves out the darkest and the brightest tenth of the weight and takes the mean of the rest. The sun, a
   lamp or a dark frame hardly moves it.
3. The wanted exposure in stops, relative to the fixed `Exposure`, is
   `BiasStops + Strength * log2(0.18 / (brightness * Exposure))`, within `MinimumStops` and `MaximumStops`. `Strength`
   below one keeps a night darker than a day.
4. The exposure goes part of the way: `1 - exp(-elapsed / seconds)`, with `BrightSeconds` or `DarkSeconds`. The
   way depends on time and not on the frame rate. The first frame, a frame with another number of `Cuts`, and the first one after a frame
   without this value take the whole way at once.

The host passes its running time and the number of cuts so far. The renderer compares both with the last frame that it drew.
Not every accepted frame is drawn, because a newer one replaces a waiting one, and some are drawn twice. Neither changes
the speed or loses a cut. While the time stands still, for example in a pause, the exposure holds. It stays when the window
changes.

### Glow

`Glow` is the part of the light that spreads, from 0 to 0.5. Five images, each half as large as the one before, take it up
with a filter of 36 pixels. On the way back each one gets the same weight. The output pass mixes the result with the sharp
image before the exposure and the curve, and the same part leaves the sharp image. There is no threshold. The first step
weights each tap of the filter by `1 / (1 + brightness)`, so a single bright pixel does not flash while it moves. This step takes
some light away from such pixels. The edge filter works on the mixed values.

### Noise

`Dither` adds less than half a step of noise to each channel. Values that lie on a step stay exact, also black. The pattern
stands still, so still images stay still.

`ImageEffects` is the CPU reference for all steps but the noise. WARP tests compare every pixel with it. The first frame
with a step creates its pipelines and a buffer of 528 bytes. Glow adds an image of about 5.5 MiB for 1920 x 1080. Both are
in the `SceneColor` ledger. If that fails, the renderer goes on without the steps and does not try again.

## Clouds, aurora and ground fog

The authenticated volume routes of the [finite optical runtime](finite-optical-runtime.md) run with this option. Admission, coverage, sample caps and fallback are unchanged. Only the target and the last step of their shaders differ.

- The composite writes premultiplied linear radiance over the scene target before the `SceneOutput` pass. It applies no exposure and no tone curve of its own.
- Clouds and aurora in the sky (`VolumeSky`) blend in place. This route needs no second color target. Aurora without clouds adds only its own emission, so the pass does not integrate the sky a second time.
- Foreground clouds and ground fog (`VolumeForeground`) keep their separate `R32G32B32A32_FLOAT` target for terrain without fog. It exists only while that route is active.
- Pixels without a coverage proof keep the exact scene color, with one exception: ground fog in front of them still applies. The prepared fog field lies inside the fine terrain box and the depth buffer holds the nearest surface, so this short part of the ray is known without a sky or terrain proof. Without it, the fog would end in a clear band at the horizon. The fog-only result cross-fades with the full result where the proof ends. It uses 12 samples and blends with the mean of the three transmission channels.
- The presentation fade at a coverage boundary is linear in radiance instead of display values.
- Opaque materials that emit more than 32,768 select the existing fallback of the foreground route, because the half-float target cannot blend an infinite value.

## Limits

- The standalone reference body route has its own HDR target and tone mapping. It is off with this option, and its requests report the existing fallback status.
- The precomputed sky, its fused terrain route and the reuse of preserved back buffers write display values. The option uses the direct sky shaders instead. Their GPU cost must be measured on hardware before any default decision.
- The sky pipelines are compiled per renderer. Session pipelines target the default format.
- Frames without a sky clear to their declared color. The target is created with a black clear value, so such a clear can be slower. The renderer mutes the matching D3D12 performance advice for this clear only, because one message per frame would push out real ones.
- The diagnostic snapshot grows by 56 bytes for the new pass and resource owner, also when the option is off.
- The target and its pipeline are required while the option is on. A failed allocation fails like a failed depth target.
- Content tuned by eye for the default route appears brighter. Adjust `Exposure` before changing materials.
- The proposed GPU limit for all image steps is 0.25 ms at 1920 x 1080. It is not measured yet.
  `benchmarks/Measure-OpticalEffects.ps1` reports them as `imageUs`. The defaults of the exposure are not tuned on a game.
- The pipelines of the image steps are created on the render thread in the first frame that uses them.
- The image steps add 16 bytes to the diagnostic snapshot, also when they are off.
- Overlays that should keep their brightness must draw after the `SceneOutput` pass.
- Not qualified: hardware timing with clouds, aurora and ground fog, installed game route, visual acceptance and default activation.
