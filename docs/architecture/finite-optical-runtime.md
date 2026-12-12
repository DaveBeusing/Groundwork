# Finite optical runtime and procedural aurora

Refs #190, #191, #192 and WYU #80. This opt-in implementation extends the existing fixed-order renderer. It does not activate GPU Scene/compute/indirect submission or accept a general render graph. Existing sky-only output remains the fallback.

## One immutable input and output boundary

`RenderSky.Optical` selects a full-frame 64- or 128-sample profile and shared exposure. `RenderSky.Aurora` supplies a unit magnetic-to-planet quaternion, explicit simulation seconds, seed, activity and finite metre shell. The field is planet-bound; camera motion/rebase never changes seed or time. Zero activity emits nothing. WYU owns any storm schedule; the renderer has no storm, clock, radio or hazard authority.

One RGBA32F opaque target preserves linear material output. The same canonical D32 depth has R32-typeless backing and an R32 shader view. The final `OpticalComposite` pass reads initialized scene colour/depth, reconstructs positive ray distance from the exact RH perspective projection and oblique-ray cosine, and writes the existing RGBA8 output with one exposure/tone map. Covered legacy draw-fog is bypassed only in local draw constants; the original authorized `RenderFrame` remains unchanged.

The initial native branch requires explicit `ReferenceBody=true` on a standalone fixed-reference renderer. It declares an opaque spherical reference body and a fixture with no pre-near-plane occluders; its far projection must cover the entire finite optical domain. Streamed volume, planet, session-world and region-replacement owners reject this caller flag and report `UnsupportedCoverage` through the legacy route. Depth==1 and a nominal radius cannot authorize current-world no-hit coverage. A real immutable owner-derived coverage handoff is still missing, so general WYU-volume optical delivery is BLOCKED.

Coherent reference inputs bind the existing canonical `PropOrigin`/`PropEye`, inverse-view local eye, sky eye, FOV, orientation and sun direction. A direct scene supplies explicit `RenderOpticalProfile.SceneOrigin`. Canonical metadata takes precedence. Unrepresentable local positions, camera mismatch, inside-planet cameras, transparent prop streams and follow-on scenes select the declared legacy/unsupported route rather than guessing depth. Generic inverse-view roundoff is bounded to four represented float increments with a 1mm floor; canonical volume eye conversion uses one increment. No depth or terrain publication decision belongs to this observer.

## Local coefficients, finite work

Coextensive local extinction and source coefficients are summed before the homogeneous exponential step. Front-to-back radiance and RGB transmission accumulate through finite, sorted shell/atmosphere intervals. Aurora is an emission-only local source. It receives eye-to-sample atmospheric attenuation, excluding atmosphere behind the emitter. Opaque depth and the planet clip the integration. No alpha layer or whole-ray attenuation is substituted for this calculation.

The standalone reference profile admits at most twelve boundaries and eleven intervals, including cloud shells. The separate Volume sky profile retains at most eight boundaries and seven intervals. Both retain 64/128 total view samples and four nested atmosphere solar samples per view sample. A mechanical remaining-sample counter preserves the total cap despite floating-point apportionment. There is no transmission-only early exit, unproved skipping, history, reduced-resolution reconstruction or ping-pong target. The reference cloud provider is described below; terrain-relative fog and general current-world foreground cloud/fog admission remain unimplemented and unqualified.

The authored seeded field has evolving narrow magnetic ovals, folded longitude, irregular rays, smooth finite altitude endpoints and independent emission. It is not a measured geomagnetic forecast. Integer temporal harmonics repeat after 4096 simulation seconds; pause repeats the identical input. The reference profile uses a 4096m planet, 64m base and 96m thickness, rather than copying terrestrial kilometre constants. Generic shell limits are validated relative to the selected radius.

The native integrator filters only unresolved `ray^8` modulation toward its exact phase mean `12870/65536`, preserving the existing `.03 + .97*power` mean emission at a fixed footprint. Resolved detail is unchanged below a half-radian phase footprint; averaging transitions smoothly over one cycle. The shader estimates pixel diameter from uniform view derivatives before divergent traversal and bounds march-segment longitude variation using the closest projected magnetic radius. Meridional surface rays therefore do not inherit an isotropic step blur. This is a local differential footprint approximation, not an exact pixel integral or a source-support/visibility certificate. The point field, narrow oval envelope, finite shell, sample caps and resource contracts are unchanged. Updated 64/128-step images, native cost observations and independent visual review remain required before accepting the quality change.


## Admission and custody

Initial full-frame admission is capped at 2,073,600 pixels. The logical HDR colour uses 16 bytes/pixel; its actual aligned allocation is queried before creation and capped at 36MiB aligned backing; standalone reference upload constants use a 336-byte payload in each of three 512-byte aligned ring slices. The separate Volume sky profile preserves its original 256-byte prefix and raster extension within its own 512-byte slices. Both retain the existing frame retirement gates. Two permanent SRV slots extend the existing renderer-controlled heap. No second texture/material owner exists. Actual backing, including constant-buffer alignment, is reported in the existing resource ledger under `Optical`; 36MiB is not a claim about total driver or process memory and is not an approved performance budget.

The admitted opaque emissive limit is 1e30, leaving headroom for the maximum exposure and finite accumulation; normal-map strength is capped at1,000,000 in this optical profile. Values outside this profile choose legacy before recording; the general material API is unchanged. FP32 preserves high finite source radiance before attenuation instead of clipping it to a half-float range.

Normal and HDR-format PSOs have independent owning field and registry references. The registry retains at most 32 pairs; partial preparation cleanup cannot invalidate or reuse registry pointers. All resources/peers remain under existing draw/Present fences, quarantine, idle resize and confirmed-removal rules. There is no new fence authority.

Missing/denied optional targets or pipelines select legacy before recording; a lazy or retry preparation failure allows one bounded legacy attempt using the same canonical frame. Existing first-content authorization stays intact. The actual `OpticalStatus` is published with the existing signalled `FrameSequence` resource snapshot, not by an owner-thread consumer callback. Legacy atlas/fused/damage certificates do not cover the optical state and are excluded.

## Evidence and remaining gates

Portable field/ray tests, pass declarations, WARP/NVIDIA readbacks and injected preparation failures are recorded at their exact candidate identities. Early native images at 321x181 establish a prototype only. Subsequent 18-case WARP/NVIDIA checks include 1080p readbacks, while the actual source-host interaction demonstrates pause/resume and surface/orbit controls. The corrected host exits with zero debug warnings/errors/corruption and zero live children. These are bounded correctness observations; final review/CI, WYU package integration, combined cloud/fog and installed/reference qualification remain separate gates. Historical Night Sky, E/G/WP15/WP16/R09 results retain their original scope. No default activation or #226/#214 GO is granted.

Actual optical frames conservatively mark the existing orbital capture record incomplete until explicit optical-profile admission. Geometry, matrix, execution and final Present identities remain truthful; a merely requested legacy fallback retains ordinary capture completeness. This is diagnostic scope control, not a new opacity or fence authority.

The optical source cap is 1e30: at maximum exposure16, FP32 transmission flushed below its minimum normal value contributes less than 2e-7 linear radiance per bounded opaque source term. This is a declared numerical bound, not a legacy-material restriction.

The full-frame optical colour target uses canonical zero clear matching its optimized clear value. No-hit pixels obtain their background from the optical sky composite; legacy ClearColor remains unchanged.

## Reference cloud coefficient integration

The optional `RenderSky.Clouds` consumes the bounded portable Cumulus/Stratus `CloudProfile` in the existing standalone `ReferenceBody` optical path. Cloud input without that profile, including `VolumeSky`, is invalid: the authenticated RGBA8 sky-only route cannot supply foreground cloud transmittance. World-owner reference-body denial remains unchanged. The native reference field requires feature size/radius at least 0.0001 to bound normalized FP32 noise coordinates; portable field authoring is unchanged.

The reference-only CBV extends the unchanged 256-byte common prefix by 80 cloud bytes, using three 512-byte aligned ring slices under existing frame fences and actual allocation accounting. Ordinary 240-byte sky root constants and the separate Volume optical ABI are unchanged. Twelve bounded shell endpoints give at most eleven intervals; total 64/128 view and four nested atmosphere-light samples remain fixed. Cloud extinction and supplied local source sum with atmosphere/Aurora before the common homogeneous step and one tone map. The source is caller-evaluated local lighting, not implemented sun/sky lighting or self-shadowing. There is no history, unproved skipping, extra terrain request, texture owner or render pipeline.

Cloud native correctness and visible reference evidence are separate from current-world foreground delivery, WYU integration and feature/performance qualification. No default activation or new approved timing budget is implied.
