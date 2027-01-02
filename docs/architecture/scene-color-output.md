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

Optional [rain](rain.md) blends into the scene target directly before the `SceneOutput` pass, and before the rain [smoke](smoke.md) and then [lightning](lightning.md). Optional [water](water.md) follows the opaque passes. Optional [ambient occlusion](ambient-occlusion.md) darkens them before the water, or [light between near surfaces](near-light.md) takes its place. The optional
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
- Not qualified: hardware timing with clouds, aurora and ground fog, installed game route, visual acceptance and default activation.
