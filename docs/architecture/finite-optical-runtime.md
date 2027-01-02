# Finite optical runtime and procedural aurora

Refs #190, #191, #192 and WYU #80. This opt-in implementation extends the existing fixed-order renderer. It does not activate GPU Scene/compute/indirect submission or accept a general render graph. Existing sky-only output remains the fallback.

## One immutable input and output boundary

`RenderSky.Optical` selects a full-frame 64- or 128-sample profile and shared exposure. `RenderSky.Aurora` supplies a unit magnetic-to-planet quaternion, explicit simulation seconds, seed, activity and finite metre shell. The field is planet-bound; camera motion/rebase never changes seed or time. Zero activity emits nothing. WYU owns any storm schedule; the renderer has no storm, clock, radio or hazard authority.

One RGBA32F opaque target preserves linear material output. The same canonical D32 depth has R32-typeless backing and an R32 shader view. The final `OpticalComposite` pass reads initialized scene colour/depth, reconstructs positive ray distance from the exact RH perspective projection and oblique-ray cosine, and writes the existing RGBA8 output with one exposure/tone map. Covered legacy draw-fog is bypassed only in local draw constants; the original authorized `RenderFrame` remains unchanged.

The initial native branch requires explicit `ReferenceBody=true` on a standalone fixed-reference renderer. It declares an opaque spherical reference body and a fixture with no pre-near-plane occluders; its far projection must cover the entire finite optical domain. Streamed volume, planet, session-world and region-replacement owners reject this caller flag and report `UnsupportedCoverage` through the legacy route. Depth==1 and a nominal radius cannot authorize current-world no-hit coverage. A real immutable owner-derived coverage handoff is still missing, so general WYU-volume optical delivery is BLOCKED.

Coherent reference inputs bind the existing canonical `PropOrigin`/`PropEye`, inverse-view local eye, sky eye, FOV, orientation and sun direction. A direct scene supplies explicit `RenderOpticalProfile.SceneOrigin`. Canonical metadata takes precedence. Unrepresentable local positions, camera mismatch, inside-planet cameras, transparent prop streams and follow-on scenes select the declared legacy/unsupported route rather than guessing depth. Generic inverse-view roundoff is bounded to four represented float increments with a 1mm floor; canonical volume eye conversion uses one increment. No depth or terrain publication decision belongs to this observer.

## Local coefficients, finite work

Coextensive local extinction and source coefficients are summed before the homogeneous exponential step. Front-to-back radiance and RGB transmission accumulate through finite, sorted shell/atmosphere intervals. Aurora is an emission-only local source. It receives eye-to-sample atmospheric attenuation, excluding atmosphere behind the emitter. Opaque depth and the planet clip the integration. No alpha layer or whole-ray attenuation is substituted for this calculation.

The standalone reference profile admits at most twelve boundaries and eleven intervals, including cloud shells. The separate Aurora-only Volume sky profile retains at most eight boundaries and seven intervals; the authenticated cloud variant uses twelve boundaries and eleven intervals. Both retain 64/128 total view samples and four nested atmosphere solar samples per view sample. A mechanical remaining-sample counter preserves the total cap despite floating-point apportionment. There is no transmission-only early exit, unproved skipping, history or ping-pong target. Only the opt-in [reduced clouds](#reduced-clouds) reconstruct from a lower resolution. The reference cloud provider is described below; terrain-relative fog and general current-world foreground cloud/fog admission remain unimplemented and unqualified.

The authored seeded field has three thin folded sheets along the evolving magnetic oval, irregular rays from four seeded octaves of closed value noise, a sharp lower border, smooth finite altitude endpoints and independent emission. Bright rays start lower and reach higher. A faint diffuse glow surrounds the main sheet. It is not a measured geomagnetic forecast. Integer temporal harmonics repeat after 4096 simulation seconds; pause repeats the identical input. The reference profile uses a 4096m planet, 64m base and 96m thickness, rather than copying terrestrial kilometre constants. Generic shell limits are validated relative to the selected radius.

The sheets are thinner than many march steps, so the native integrator evaluates the average of a step instead of a point. A sheet narrower than the step or the pixel widens at constant integrated emission. The ray pattern and height are read where the linearized view ray meets the sheet, so a step neither skips the sheet nor smears its rays. Rays that run along a sheet keep their own position and filter instead. Each noise octave has a mean of one in expectation and fades to one between half a cell and one and a half cells of footprint, which keeps the average emission. The shader estimates pixel diameter from uniform view derivatives before divergent traversal. `AuroraField.TrySampleSegment` is the CPU reference; a zero direction, length and pixel give the point field. This is a local differential footprint approximation, not an exact pixel integral or a source-support/visibility certificate. The finite shell, sample caps and resource contracts are unchanged. Native cost observations and independent visual review remain required before accepting the quality change.


## Admission and custody

Initial full-frame admission is capped at 2,073,600 pixels of the scene. A larger window needs a smaller [scene extent](scene-color-output.md#scene-extent). The logical HDR colour uses 16 bytes/pixel; its actual aligned allocation is queried before creation and capped at 36MiB aligned backing; standalone reference upload constants use a 384-byte payload in each 512-byte aligned ring slice. The separate Volume sky profile preserves its original 256-byte prefix and raster extension, with cloud constants at byte432, fog at560 and depth/fine bounds at688. Foreground-only supplementary prefix planes occupy96 bytes at768, ending at864 within1024-byte aligned slices. The current two-frame ring therefore requests2048 logical upload bytes instead of1536; actual aligned backing is queried and charged, without increasing any resource cap or adding a resource. Both retain the existing frame retirement gates. Five permanent SRV slots extend the existing renderer-controlled heap. No second texture/material owner exists. Actual backing, including constant-buffer alignment, is reported in the existing resource ledger under `Optical`; 36MiB is not a claim about total driver or process memory and is not an approved performance budget.

The admitted opaque emissive limit is 1e30, leaving headroom for the maximum exposure and finite accumulation; normal-map strength is capped at1,000,000 in this optical profile. Values outside this profile choose legacy before recording; the general material API is unchanged. FP32 preserves high finite source radiance before attenuation instead of clipping it to a half-float range.

Normal and HDR-format PSOs have independent owning field and registry references. The registry retains at most 32 pairs; partial preparation cleanup cannot invalidate or reuse registry pointers. All resources/peers remain under existing draw/Present fences, quarantine, idle resize and confirmed-removal rules. There is no new fence authority.

Missing/denied optional targets or pipelines select legacy before recording; a lazy or retry preparation failure allows one bounded legacy attempt using the same canonical frame. Existing first-content authorization stays intact. The actual `OpticalStatus` is published with the existing signalled `FrameSequence` resource snapshot, not by an owner-thread consumer callback. Legacy atlas/fused/damage certificates do not cover the optical state and are excluded.

## Linear scene output

With `D3D12DiagnosticsOptions.SceneColorOutput`, the two Volume profiles write linear radiance over the
shared scene target, and the [scene output](scene-color-output.md) applies the only tone curve. The sky
profile then allocates no RGBA8 color. Statements about RGBA8 endpoints and the local tone map describe
the default route, whose shaders and resources are unchanged.

### Reduced clouds

`RenderOpticalQuality.ReducedClouds` is an opt-in level for the linear scene output of both Volume profiles. The other
levels and every other route keep their shaders and resources. Without clouds, without linear scene output, or when a
reduced resource cannot be prepared, the frame uses `FullResolution128`.

A private draw at the start of `OpticalComposite` integrates clouds and air at a quarter of the width and height, with
up to 128 samples for each texel. It writes scattered light, the luminance of the air part, RGB transmission and the mean
transmission in front of the middle of the aurora shell. The composite interpolates these values for clear-depth pixels. Aurora,
ground fog, stars and the solar disk stay at full resolution, so thin sheets and points keep their shape.

- **Terrain edges:** a texel integrates the ray of a clear pixel. Opaque pixels never read the reduced targets.
- **Terrain below the clouds:** without ground fog, an opaque pixel in front of the clouds and the aurora takes 3 to 32
  samples through air, as many as the change of the density along the ray needs. A low sun at either end keeps 32. The
  result stays within one display step of 32 samples for an atmosphere up to 0.048 planet radii high and rays up to 0.2
  radii long. Beyond that, a deep sun or bright ground at night can differ by up to three steps. Every other opaque pixel
  keeps 32 samples.
- **Hard edges of the medium:** the composite compares its four texels on a scale close to the display encode. Pixels
  with a difference above 0.05 integrate at full resolution. The edge of the atmosphere against space needs this.
- **Ground fog:** clear rays use the short fog integration in front of the other media. The media do not mix inside the
  fog range, which is some metres deep on a ray of kilometres.
- **Memory:** two RGBA16F targets take about 2 MiB at 1920x1080. Both together stay below 4 MiB of aligned backing in the
  `Optical` ledger. They follow the depth target on resize and wait for idle before release. There is no history.

The image limits against `FullResolution128`, in steps of the displayed 8-bit image, are a mean of 0.5 and a 99.9th
percentile of 4 for each view. The GPU time on hardware is not measured yet, so no time target is claimed.

### Cloud layers

`RenderSky.CloudLayers` draws the [cloud layers](cloud-layers.md) instead of `Clouds`. It is opt-in and needs
`CloudLighting`, a Volume sky and the linear scene output. Without that output the admission refuses with
`UnsupportedProfile` and the frame keeps its plain sky. `Clouds` keeps its shaders' results and its resources. Shell
overlap, near clearance and tile coverage are checked with the lowest base and the highest top of all layers.

Two further composites, `VolumeCloudOpticalLayered` and `VolumeForegroundOpticalLayered`, replace the shared interval
integration, because equal steps cut dense layers into visible slices:

- **Clear air:** ten steps for each interval between shells.
- **Layers of an interval:** the radius at a quarter of the interval decides, not the one in the middle. A ray that grazes
  a shell has its lowest point in the middle. Rounding there could drop all clouds of the ray and leave a dark dot.
- **Clouds:** 64 or 128 density samples for the whole ray. A coarse step is 1.5 percent of the distance, at least a
  tenth of the layer and at most a fifth of a cell. Where a step ends in a cloud, four bisections find the edge, and
  the march continues from there with half steps.
- **Shared budget:** all intervals with clouds share the samples. When the rest of the ray needs more steps than are left,
  all steps grow alike, so the search still finds the edges of far clouds. Each later interval keeps two samples in
  reserve. Without this plan a thin layer around the camera took the samples of all clouds behind it, which then showed
  level steps and blocks. A flat ray gains little height in a step, so it does not resolve the thickness of a thin layer.
- **Deep inside:** below 7 percent transmission a cloud keeps the optical depth to the sun of its last sample. Below
  3 percent a dense cloud counts as endless and the march ends. Against the full march this changes the mean by at most
  0.2 and the 99.9th percentile by at most 3.4 of 255 display steps in the views checked. It saves 10 to 31 percent of
  the noise corners.
- **End:** the march stops below 0.4 percent transmission. The last 12 samples always reach the end of the interval.
- **Other media:** aurora, stars and the solar disk are attenuated by the clouds in front of them. Ground fog lies in
  front of the layers.
- **Aurora:** the samples keep their places. One test for each group of eight samples skips the group if no sheet or glow
  can lie within reach. The bound uses the rate of the distance to the sheets along the ray and a limit for its change.
- **Ground fog:** six samples instead of twelve. Against 64 samples the 99.9th percentile stays below two of 255 display
  steps in the views checked.

The constants take the last 160 bytes of the existing 1024-byte slice. The place of the column map takes 32 bytes of the
unused cloud values.

Two textures hold the noise of the [density](cloud-layers.md#noise-textures). Both are prepared with the first frame that
draws layers, 10 MiB together in the `Optical` ledger, and stay until the renderer closes. If they cannot be prepared, the
frame keeps its plain sky.

- **Columns:** a compute pass inside `OpticalComposite` writes a map of 1024 x 1024 texels in every frame with layers.
- **Bulges:** a second pass writes a volume of 128 x 128 x 128 bytes once. A rejected command list does not count.

`ReducedClouds` has no effect on layers. A trial at a quarter of the width and height missed the limits above: seven of
eight views had a 99.9th percentile between 5 and 92, because dense clouds have hard edges everywhere. A stricter
refinement threshold still missed them and sent up to half of the sky back to full resolution. Half resolution would need
about 8 MiB, twice the memory cap.

On 29 December 2026 layers cost 4.2 ms by day and 3.0 ms at night above clear air, at 1920×1080 on an RTX PRO 5000 Laptop.
Aurora and ground fog added 4.1 ms and 3.8 ms to that, before the two savings above. The proposed limit for clouds is
0.75 ms and is missed.

On 30 December 2026 the noise textures were measured on the same machine, in three runs before and three after:

| `OpticalComposite`, ms | Day | Night |
| --- | ---: | ---: |
| layers | 13.3 to 7.3 | 8.1 to 5.4 |
| layers over four frames | 7.0 to 3.9 | 4.3 to 3.1 |

From the orbital globe layers take 53 to 61 percent less. The GPU clock dropped during the day views, so compare the
columns and not the absolute times with other days. The limit of 0.75 ms stays missed.

The composite evaluates stars, galaxy and nebulae only where at least 1/524288 of their light comes through clouds and
air. In three night views this left 52, 78 and 2 percent of the pixels, the last one under a storm. No pixel changed in
five test views. On the GPU this saves only about 0.02 ms.

The same measurement split `layers` over four frames by day into 0.12 ms for the noise map, 2.31 ms for the march, 0.36 ms
for the resolve and 1.14 ms for the composite. The GPU clock was low in these views. One run at a higher clock took 2.06 ms
by day and 1.61 ms at night for the whole pass.

### Cloud layers distributed over four frames

`RenderOpticalQuality.TemporalCloudLayers` is an opt-in level for `RenderSky.CloudLayers`. The other levels never use an
earlier frame. It needs `VolumeSky` and the linear scene output. Three steps replace the march of the composite for clear
pixels:

1. **March:** one of four pixels, at half the width and height. The place in each block of two by two changes with every
   frame. This pass also stores the mean distance of the visible cloud.
2. **Resolve:** a marched pixel keeps its value. Every other pixel takes its value from the last frame. The distance gives
   the way back through the motion of the camera, and each layer adds its own wind.
3. **Composite:** as before. Aurora, fog, stars, the solar disk and terrain keep the current frame and full resolution.

A pixel does not trust the last frame blindly:

- In a moving view only the detail comes from the last frame. The mean over the marched neighbours is replaced by their current
  mean. Otherwise slow changes of light show the two by two blocks as a grid of dots.
- Where both means differ by more than a twentieth of the display range, the last frame shows another place. It then fades
  out, because its detail would leave dots around thin far clouds.
- The value stays within the range of the marched neighbours, widened by half of that range. In a still view, ground keeps its
  value without this limit, for at most three frames. A change of light too small to drop the last frame can show for that long.
- Between two and five pixels of motion in one frame the last frame fades out. Near clouds change their shape too fast.
- An opaque or outside pixel in the last frame has no value. Beside an edge the pixels with a value count alone, if they hold
  more than half of the weight. Without a value and without a marched neighbour the composite marches the pixel itself. Opaque
  pixels always do that, with one exception.
- Over the orbital globe, ground that ends below every layer uses the three steps too, if the camera is above the base of the
  lowest layer. A clear pixel then never takes a value
  from ground, and ground only takes one from ground at a similar distance. Mountains and a craft inside or above a layer march
  themselves and store no value. A craft below every layer counts as ground, and its distance keeps it apart from the terrain
  behind it. Beside a silhouette, where some of the marched neighbours look past the ground, a pixel takes its value of the last
  frame as a whole or marches itself.

The whole last frame is dropped after any submitted frame without this level, and when the world, extent, lens, planet
radius, seed, wind axis or cell size changes. A turn of more than 30 degrees, travel or wind of more than one cloud cell, and
a jump of coverage, shape, altitude or light in one frame do the same. Clouds are then soft for up to four frames. A rejected
command list never becomes the last frame. Terrain edits need no reset, because depth is always the current one.

The level uses seven targets: 58 MiB at 1920×1080, with a cap of 64 MiB. They stay until the extent changes. If they are not
available, the frame marches every pixel. Views from a hill down on the ground through clouds gain little, since those pixels
are opaque. A flight over the orbital globe does gain, see above.

Trial with these shaders against the full march, 128×72 pixels of a narrow view, steps of the displayed 8-bit image:

| View | Mean | 99th percentile |
| --- | --- | --- |
| Still, after four frames | 0.01 | 0 |
| Slow walk | 0.27 | 3.8 |
| Turn, 0.05 and 1.5 degrees for each frame | 0.76, 0.54 | 12.5, 8.4 |
| Flight below, beside and above heaps, 0.8 to 1.5 m for each frame | 0.95 to 1.13 | 16 to 20 |
| Flight through a heap | 1.71 | 32 |
| Wind, 0.45 m for each frame | 0.92 | 14 |

The table was taken before the noise of the layers changed and before the exchange of the mean. The errors in motion lie on
cloud edges. The full march also changes there from frame to frame: its last image, moved in the same way, differs from the
next one by 1.0 to 1.3 on average in flight and by 4.7 inside a heap.

Trial over the orbital globe, heaps with veils of ice above, 160×90 pixels of a narrow view, displayed steps for ground
pixels. The first frame without history is given for comparison:

| View | First frame, mean and 99.9th percentile | Fifth or sixth frame |
| --- | --- | --- |
| Still, 125 m, 17 degrees down | 0.42, 7.6 | 0.03, 0.1 |
| Still, 300 m, 30 degrees down | 3.29, 61 | 0.03, 0.1 |
| Still, 300 m, towards the limb | 3.51, 63 | 0.03, 0.1 |
| 125 m, 1 m for each frame | 0.32, 7.3 | 0.29, 7.1 |
| 300 m, 5 cm for each frame | 3.29, 61 | 1.23, 46 |
| 300 m, 0.7 m for each frame | 2.77, 58 | 2.58, 61 |

Fast flight high above the clouds therefore keeps soft cloud edges, as clear pixels do.

On 29 December 2026 three runs on an RTX PRO 5000 Laptop at 1920×1080 compared this level with the full march of the same
build. It needed 46 to 47 percent of the time by day and 50 to 53 percent at night, and 44 to 54 percent with aurora and
ground fog. The middle run gave 6.0 against 12.7 ms by day and 4.2 against 8.5 ms at night. Absolute times differed between
runs by up to a factor of 1.9, so only ratios within one run are reliable. They do not show whether the proposed limit of
0.75 ms for clouds is met.

On 31 December 2026 four quiet runs on the same machine (old, new, new, old) measured the step from a full march to the
three steps for the ground of the globe. The middle values of this level in milliseconds, whole pass and composite alone:

| View | Whole pass | Composite |
| --- | --- | --- |
| Globe, inside the layers | 2.73 to 2.10 | 1.51 to 0.30 |
| Globe, above | 5.70 to 3.34 | 3.72 to 0.32 |
| Globe, orbit | 6.73 to 2.87 | 5.52 to 0.31 |
| Globe, below the layers | 2.13 to 2.37 | 0.45 to 0.30 |
| World, day | 3.94 to 4.57 | 1.11 to 1.13 |
| World, night | 3.03 to 3.44 | 1.01 to 1.02 |

The losses came from the march, although no pixel of the world marched more. The driver needs about a quarter more time for a
shader that can also end at ground. That shader is therefore separate now and runs only over the globe above the lowest base.
Everywhere else the march is the earlier shader again, instruction for instruction. The gain in the other globe views and the
return to the earlier times are not measured again yet. The resolve keeps about 0.05 to 0.1 ms of the loss.

Consecutive renderers of one `D3D12DeviceSession` share the root signature and the march, resolve and foreground composite
pipelines of this level. The session keeps them until it ends. On 30 December 2026 the first flight after a fresh build
stopped for 1600 ms on the reference machine when it changed from the ground to the globe. The driver took 1571 ms of that to
compile the march and the composite again, although the ground renderer had already compiled both. Targets, noise and history
still belong to one renderer.

The foreground composite of a single cloud layer and aurora is shared in the same way for linear scene output. With
`VolumeForegroundOpticalPreview`, a renderer that draws only sky pixels compiles it too, along with its first sky frame, even
while aurora is dormant by day. The
ground can then keep the cheaper pass for sky pixels, and the globe still finds the pipeline ready. This includes a ground that
draws `ReducedClouds`, because the globe can draw the same clouds with `FullResolution128`.

With the same option and scene output, the session also keeps the pipelines of the scene output, the volume sky composite, the
sky itself and both cloud noise passes. On the reference machine the globe compiled them again in every flight, for about
15 ms with a warm driver cache. The color pipelines of terrain without textures, its shadow, props with their fade and the shadows on them are kept
together with their optical peers, and each renderer registers the pairs again. On 2 January 2027 a change to the ground took
404 ms on the reference machine. The driver needed 267 ms of that for the terrain pipelines alone, although the same process
had created them before. A flight one minute later needed 6 ms for them.

The session keeps the pipelines of water, rain, snow, prop shadows and ambient occlusion too, without an option. A renderer creates them with its
first frame that needs them, so the ground compiled them again after every flight, within the change that the player waits for.
Prop shadows with the mip tail preview have another sampler and stay with their renderer. An effect that adds a pipeline of
its own should keep it in the session in the same way.

### Clouds and aurora over the orbital globe

A session renderer with an immutable globe (`CreateWithSessionMeshes`, `CreateWithSessionFixedOrbitalRegion` and
`CreateWithSessionTexturedMeshes`) draws `RenderSky.CloudLayers`, the single layer of `RenderSky.Clouds` and
`RenderSky.Aurora` too, alone or together. The camera may stand below, inside or above every layer, and clouds cover the
ground behind them. A game that shows them near the ground can therefore keep them when it changes to the globe. The
request is the same as in the world: `VolumeSky`, `VolumeForeground`, linear scene output and the foreground preview
option.

The globe meshes are the complete drawn scene. Its depth buffer therefore holds every occluder, and the route needs
neither fine terrain coverage nor tile bits. It keeps the ordinary scene behind rays that miss all media. The admission
refuses, and the frame keeps its plain sky, when:

- the view, lens, eye or sun of scene and sky differ, or the world matrix is not the identity;
- the far plane is nearer than the farthest terrain that the eye can see over 90 percent of the planet radius;
- props are attached, or the meshes do not belong to such a session.

Ground fog stays without effect on this route. The far plane test assumes that all terrain lies below the clouds and the
aurora. The caller remains responsible for the globe to match the current world, as for the drawn terrain itself.

## Fine-prefix boundary refinement

The foreground preview retains the original32x18 tile mask unchanged and adds
six sufficient affine halfplanes for clear-depth pixels. This removes the tile
quantisation from eligible fine-prefix boundaries rather than extending a tile
across missing terrain. Each certificate is rebuilt from the actual admitted
camera, final actor-enlarged envelope and inward fine bounds; diagnostics never
provide its inputs. Non-foreground and opaque-D32 paths are unchanged.

Let `E` enclose both inverse-camera and native eyes, `n` be the existing integer
support normal, and `r` the outward source-support distance `support - n.E`.
The restricted profile requires `r.Lo > 0`, an eye strictly inside fine support,
and the entire fine box strictly inside the actual homogeneous far plane with
its existing vertex-rounding margin. Otherwise the supplement is disabled.
The source support is inflated for the bounded native sample-position graph and
fine bounds are shrunk for that graph; no coverage guard is removed.

For each coordinate, interval coefficients enclose
`((U_i-E_i)*n-r*axis_i).q` and `((E_i-L_i)*n+r*axis_i).q`.
Their strict positivity proves both positive support direction (sum an axis
pair) and the complete eye-to-source-exit segment inside fine support. The
CPU encloses both ideal raster rays and rounded native rays, screen rounding,
coefficient packing and precise native evaluation including FTZ/FMA allowances.
Each packed plane carries its outward evaluation error in its fourth scalar;
the shader requires the evaluated plane strictly greater than that error.
Uncertain, nonfinite or disabled planes grant no supplementary pixel.

The final clear-depth weight is the maximum of the existing tile transition
and an inward fade inside the six-plane intersection, using the same
resolution-bounded band (at most16 logical pixels) as the old mask. Thus the
old mask is an exact union/fallback, not replaced by a convex approximation.
Depth, source/currentness, actor/near-clearance, resource ownership, retirement,
sample caps and terrain-request rules remain unchanged. No history is added.

## Ground to the horizon

Distant terrain that [continues to the horizon](../../src/Groundwork.Voxels/VolumeStreaming.md) spans several kilometres. At such distances the
rounding ledger of the exact depth proof exceeds the 8 cm between a near plane and the eye, so the proof would refuse every
pixel and leave the ground without air. Near window and sheet are then all visible ground, as the globe is for an orbital
session, and the stored depth is every occluder. The composite reads it as a plain perspective depth. Ground fog still
applies. The far plane must lie behind every vertex of the sheet, or the frame keeps the exact proof.

## Declared sky above the horizon

A raised eye soon looks over the top of the fine terrain box, while the opaque envelope is still higher. Then almost no
ray proves its prefix, and clouds stay in a few tiles at the edge of the view. `RenderOpticalProfile.ClearDepthIsSky`
lets the caller vouch for these pixels. It requires `VolumeForeground` and is off by default.

With it, a clear-depth pixel also gets the weight `smoothstep(h, h + 0.03, mu)`. `mu` is the cosine between ray and
zenith, and `h` the horizon of the planet radius seen from the eye. The final weight is the maximum of this one, the tile
transition and the prefix fade. Rays below the horizon and pixels with a stored depth keep their own proof. The tile mask,
the prefix planes, the admission of the frame and all its refusals stay the same. The renderer does not check the
declaration: terrain that is missing above the horizon, or cut by the far plane, gets clouds drawn in its place.

## Evidence and remaining gates

Portable field/ray tests, pass declarations, WARP/NVIDIA readbacks and injected preparation failures are recorded at their exact candidate identities. Early native images at 321x181 establish a prototype only. Subsequent 18-case WARP/NVIDIA checks include 1080p readbacks, while the actual source-host interaction demonstrates pause/resume and surface/orbit controls. The corrected host exits with zero debug warnings/errors/corruption and zero live children. These are bounded correctness observations; final review/CI, WYU package integration, combined cloud/fog and installed/reference qualification remain separate gates. Historical Night Sky, E/G/WP15/WP16/R09 results retain their original scope. No default activation or #226/#214 GO is granted.

Actual optical frames conservatively mark the existing orbital capture record incomplete until explicit optical-profile admission. Geometry, matrix, execution and final Present identities remain truthful; a merely requested legacy fallback retains ordinary capture completeness. This is diagnostic scope control, not a new opacity or fence authority.

The optical source cap is 1e30: at maximum exposure16, FP32 transmission flushed below its minimum normal value contributes less than 2e-7 linear radiance per bounded opaque source term. This is a declared numerical bound, not a legacy-material restriction.

The full-frame optical colour target uses canonical zero clear matching its optimized clear value. No-hit pixels obtain their background from the optical sky composite; legacy ClearColor remains unchanged.

## Reference cloud coefficient integration

The optional `RenderSky.Clouds` consumes the bounded portable Cumulus/Stratus/Cirrus/Cumulonimbus `CloudProfile` in the standalone `ReferenceBody` path or the separately authenticated below-layer `VolumeSky` path. Cloud input without either explicit profile is invalid. The RGBA8 Volume route admits only sky rays; it cannot supply foreground cloud transmittance. World-owner reference-body denial remains unchanged. The native reference field requires feature size/radius at least 0.0001 to bound normalized FP32 noise coordinates; portable field authoring is unchanged.

The reference-only CBV extends the unchanged 256-byte common prefix by 128 cloud bytes, using the existing frame ring with512-byte aligned slices under existing frame fences and actual allocation accounting. Ordinary 240-byte sky root constants are unchanged; Volume cloud constants follow the unchanged padded raster extension at byte432. Twelve bounded shell endpoints give at most eleven intervals; total 64/128 view and four nested atmosphere-light samples remain fixed. Cloud extinction and supplied local source sum with atmosphere/Aurora before the common homogeneous step and one tone map. The existing authored source remains additive. Optional `RenderSky.CloudLighting` provides bounded sun RGB, isotropic sky RGB, single-scattering albedo, finite light distance and 1-8 cloud light samples. Its unit sun direction must match the canonical sky; null preserves the earlier source-only arithmetic. Native view density still uses 16 lattice corners. Optional `CloudIllumination.LightDensityQuality.ShapeOnly` replaces detail by its mean only for light samples (8 corners); Full remains the default. Bit8 of the existing cloud identity count word selects the approximation, while the low8 bits retain the independently capped light count. The formation blend extension makes the cloud payload128 bytes and reference constants384 bytes; the reference stride remains512 bytes. This noise LOD supplies no empty-space or remaining-source certificate. Up to 8 extra cloud density evaluations plus 4 existing atmosphere solar samples occur per view sample (12 total nested samples maximum), with a 64/128 total view cap. The same atmosphere solar transmission is reused for cloud illumination rather than tracing atmosphere again. Cloud transmission clips its midpoint quadrature to the outer cloud shell and declared distance; the portable reference uses the declared distance directly. Both are approximations, not conservative empty-space proofs or complete terrain shadow estimates. Planet shadow applies to sunlight, while authored sky illumination remains caller-owned. No multiple scattering is claimed. The shade of `CloudLayers` on the ground is a separate pass, see [cloud-layers.md](cloud-layers.md#shade-on-the-ground). Native subnormal coverage is unsupported and selects fallback before preparation, avoiding a flushed zero divisor. There is no history, unproved skipping, extra terrain request, texture owner or render pipeline.

Cloud native correctness and visible reference evidence are separate from current-world foreground delivery, WYU integration and feature/performance qualification. No default activation or new approved timing budget is implied.


`GroundFogField` adds a portable revision-bound local fog provider for ValleyMist and MountainHaze. Regional radial-altitude support is separate from height above caller-supplied admitted terrain. Missing/stale sample coverage returns zero without requesting bricks. Sum its local coefficients with other media before shared integration. It has no native binding or terrain-footprint authentication; it does not authorize ReferenceBody or current-world coverage. Actual foreground admission still needs the existing HDR owner and an immutable world/revision/footprint-bound terrain-height handoff. The current VolumeSky RGBA8 no-hit raster certificate cannot grant that authority.


## Authenticated below-layer world clouds

A requested `VolumeSky` cloud profile selects a separate shader variant under the existing owner, source-publication, actor, camera, near-plane and raster-tile guards. The effective eye and every admitted opaque vertex envelope must lie strictly inside the innermost requested cloud or active Aurora shell, with the existing scale/domain reserve. The inner ball is convex: no admitted opaque-hit segment can pass through that shell. Cameras inside/above a layer and geometry reaching it conservatively use the complete legacy frame. This scope does not admit foreground clouds or fog.

Only actual clear-depth pixels in certified raster tiles receive the shared atmosphere/cloud/Aurora integration and one tone map. Opaque and uncertified pixels load the original RGBA8 value exactly. Integration retains the authenticated unnormalised raster ray; lighting uses its unit direction and segment lengths multiply by its norm. The new variant recomputes atmosphere locally rather than attenuating the already integrated legacy sky. The Aurora-only variant retains its previous algorithm. A supplied zero-coverage cloud profile keeps the cloud variant and admission domain, avoiding a weather-dependent atmosphere-approximation switch.

Optional normalized four-formation weights morph one bounded noise chart, with the anisotropic scale applied before periodic wrapping. Optional bounded chart-cell advection overrides absolute-time wind displacement; game-owned exact tick reduction can therefore preserve phase at large clocks while weather weights change. Both extensions are nullable and preserve legacy single-formation inputs. They add no terrain queries, cache, history or resource owner.

The extra shader pipeline is prepared lazily. Preparation failure selects the existing legacy submission; an existing in-flight target/root remains owned and usable for retry. The color backing retains its9MiB aligned cap and constants retain their existing frame-fence ownership. These implementation boundaries alone do not establish native, desktop, installed-package or performance acceptance; evidence must cover the final candidate.

### Inward certified-sky transition

The Volume sky composite blends toward the saved legacy RGBA8 colour only inside
already-certified, exact clear-depth pixels. Opaque and uncertified pixels retain
their original early return. The weight uses the L-infinity distance to the nearest
in-frame uncertified tile rectangle, with exact integer partition boundaries. It
is zero on the first adjoining pixel and reaches one within a band capped at16px
and half the minimum tile extent minus its boundary pixel. A fixed3x3 mask-bit
neighbourhood suffices for that cap. Certified-to-certified boundaries and viewport
edges do not fade. Resolutions whose minimum tile extent is below3px preserve the
previous composite because no nonzero inward band fits.

This is a spatial presentation transition between two already-tone-mapped outputs,
not an extra medium, physical extinction, reconstructed HDR or a second tone map.
The exact legacy and optical endpoints are retained at weights zero and one. No
neighbour colour/depth lookup, wider coverage, changed terrain request, extra
constant/resource/owner or retained history is introduced. Full-frame admission
loss and temporal changes of the certified domain still select the existing
fallback; this transition does not solve those separate cases.


### Internal opaque replay foundation

The offscreen-only opaque replay fixture retains legacy RGBA8 output, clears and
rebuilds the existing depth for HDR opaque replay, and discards unsupported
composite pixels. Opaque and alpha-cutout props reuse one prepared selection,
payload/reference write and immutable material cut in both draws; only inline
fog constants differ. Missing bindings or a stale cut reject the optional command
list before execution, followed by the existing bounded legacy fallback. No new
instancing storage or pass identifier is introduced. Transparent props, follow-on
scenes, shadows and current-world owners remain unsupported; terrain-aware fog
and foreground world authentication remain separate work.

Its three named legacy preparation passes extend fixed inline diagnostics from
15 to 18 observations. Each `D3D12PassObservation` is 8 managed bytes: this adds 24
bytes to each snapshot and 72 retained bytes across `ResourceDiagnostics._state`,
`_published` and `_passes`. The existing raster-observation accounting remains four
observation values (device pending, diagnostics pending, state and published).
The layout guard retains the historical 1032-byte snapshot baseline at 81839c7,
adds the existing raster observation and the explicit 24-byte pass-table delta,
and preserves the zero-allocation assertion for warmed raster capture/publication.
These are reference-free inline values; no heap allocation after warmup, GPU
backing, resource limit or residency budget increase is authorized by this change.

### Foreground sample placement

The foreground variant clips each ray to the convex region that holds all fog: the
four chart sides and a sphere above the highest prepared column. The range is widened
beyond the arithmetic error, so the density is zero outside it and is not evaluated
there. Its two ends join the sorted boundaries, for at most fourteen boundaries and
thirteen intervals. The fog range is some metres on a ray of kilometres. It receives
its share by length plus an eighth of the unchanged 64/128 total. Before, shallow rays
could skip the fog completely, which left a hard edge above the horizon.

An opaque hit ends inside the fine terrain box and uses a quarter of the samples, at
least 32. Sky rays keep the full count. The fog density still applies the outward
margins of its chart position and altitude, now as fixed margins around plain
arithmetic instead of per-operation intervals. Rays without fog and with a clear depth
keep their previous result. These changes alone establish no performance acceptance.

The prepared height is the highest ground of a wide cell, so most real ground lies below
it. The fog keeps its full density down to one profile height below that level and fades
out over the next one. Scene depth clips the ray at the real ground. The fog also fades
over one whole prepared cell towards the field edge and towards missing data. The portable
`GroundFogField` takes the exact terrain height and therefore keeps its zero below ground.

### Engine-issued terrain-height metadata

One optional 4096-byte lease reservation retains a sparse 16 by 16 North-chart
upper-height field derived from the installed immutable meshes. A cell needs the
unchanged radial fine-domain cone proof and projected surface coverage. A covering
triangle must stay outside the requested minimum radius. Its distance from the centre is
bounded along the chart axis and along its first vertex, because the axis alone rejects
all ground a few hundred metres away from the pole. Besides
the original single-triangle witness, a bounded triangle-union proof accepts a
strict interior witness only when no possible union boundary touches the cell.
Only exactly shared canonical edges with two robustly opposite-side triangles
cancel; uncertain, unmatched, folded or nonmanifold edges remain boundaries.
Upper heights still include every overlapping triangle, independently of witness
eligibility. There is no density sampling, terrain request or retained mesh copy.

The union reserves its temporary edge array from existing baseline CPU credits
before allocation: at most 196608 entries of 56 bytes plus a 4096-byte allowance,
11014144 bytes total. Scratch retires in `finally`; denial or allocation failure
preserves the original sparse results. The existing 1048576 overlapping-candidate
visit cap includes the original height scan and remaining union checks. Sorting,
edge traversal and rejected AABB comparisons have separate finite bounds from
65536 triangles and 256 cells; the visit count is not total operations.

The allocation-free coarse export requires all sixteen children of each 4 by 4
cell, takes their maximum and rounds the result upward to F32. It preserves the
original double footprint and an explicit validity mask. This is a geometric
upper envelope, not exact terrain height or a conservative fog-density bound.
Generation matching alone supplies neither lease liveness nor current-frame
authority. Native lookup and the authenticated foreground handoff remain separate.
