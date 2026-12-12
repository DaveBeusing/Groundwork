# Shared optical composition (G06)

Refs #189–#192, #111, #112, #210. Portable design, numerical reference and the separately coordinated opt-in [finite native runtime](finite-optical-runtime.md); shared changes follow the [resource/material boundary](shared-resource-material-contract.md). The legacy catalogue pilot and new finite optical prototype retain separate evidence; cloud/fog providers and history reconstruction remain open.

## Radiance and transmission

Use scene-linear HDR RGB before exposure/tone mapping. An ordered ray interval produces premultiplied in-scattered/emitted radiance `L` and RGB transmittance `T` in [0,1], mapping far-end radiance to `L + T * background`. Alpha is not transmittance. For disjoint front/back intervals compose `(Lf + Tf * Lb, Tf * Tb)`; empty interval is `(0,1)`. Apply exposure/display transform once after optical composition.

For **coextensive media**, sum local extinction `sigma = sum(sigma_i)` (m⁻¹) and source radiance per metre `j = sum(j_i)` before integrating the common interval. At constant coefficients over distance `d` metres, `T = exp(-sigma*d)` and `L = j/sigma*(1-T)` per channel, continuously `L = j*d` at zero extinction. Source includes local emission and declared sun/sky scattering approximation, not already integrated radiance. Use a stable thin-optical-depth evaluation. Overlapping whole-layer images cannot be treated as ordered disjoint intervals.

`Optics/OpticalComposition` is the allocation-free homogeneous CPU reference. Callers must bound the supplied span before calling; it does not impose a profile media cap, trace rays or evaluate heterogeneous density/multiple scattering. Invalid data/unrepresentable HDR returns false; callers must check success. A future heterogeneous integrator samples summed local coefficients with bounded quadrature. Tests cover zero/dense/tiny extinction, pure emission, RGB attenuation, overlap, split-interval equivalence, order, background blocking and numeric failure.

Assign each physical term once: molecular/aerosol atmosphere, cloud droplets, declared regional/terrain-relative fog, local aurora emission and any declared aurora extinction. Shared sun/sky illumination and planet shadow use the canonical opaque-lighting inputs. Reuse a bounded light-transmission estimate only within its tested profile/domain; do not integrate full atmospheric extinction separately in each feature and multiply again at composition.

## Depth and surface-to-orbit coordinates

G01 supplies authorized opaque depth covering terrain and props, depth convention/validity, projection/inverse projection, camera-relative origin and canonical double planet/camera inputs. Reconstruct ray distance in metres: raw device depth and forward-view depth are not distance along oblique rays. Clip intervals to nearest valid opaque surface and planetary occluder. Invalid/stale depth selects declared safe fallback, never an empty-space proof. Cave walls block celestial/emissive light behind them; no-hit rays retain finite far/shell bounds.

Compute shell entry/exit in a stable camera-relative frame after canonical double subtraction. Use continuous fields below/inside/above layers, at grazing rays and into orbit. Radial altitude differs from height above admitted local terrain. Ground fog needs bounded revision-bound terrain-relative fields; no global-Y approximation or camera veil. Missing field coverage requests no bricks. Catalogue/background share celestial orientation/epoch and avoid duplicate stars. Celestial visibility is separate from exposure so night terrain stays dark.

## Bounded work and quality

Each future opt-in profile declares finite limits before dispatch/allocation: source/field extent/bytes, active media/regions, interval length, view/light samples, empty-space traversal visits, pass/draw/dispatch count, reduced-resolution extent, reconstruction taps, history count/bytes, upload quantum, CPU scratch, aligned GPU bytes and descriptor/heap overlap. Reject over-cap profiles. Skipping needs conservative current field bounds. Early termination needs declared transmission/error tolerance **and a remaining source-radiance bound**; low transmission alone cannot bound arbitrarily bright aurora. Bound nested light sampling too.

Evaluate reduced-resolution integration with depth-aware reconstruction; reject cross-surface taps at cave/terrain/prop boundaries and preserve small blockers. Report effect-alone and combined error/cost. Use explicit workload-qualified profiles, without instantaneous frame-time tuning or silent limit reduction. Proposed fixture targets (cloud 0.75 ms, fog 0.25 ms, IBL 0.30 ms p95) are not adopted budgets; combined budgets require separate acceptance.

## History validity and resource lifetime

Optional history keys include renderer/device epoch, authorized world/view/restored-session identity, terrain/depth revision, canonical camera/projection/FOV, output/integration extents, quality/profile/material/light/field revisions and time continuity. Matching keys only admit reprojection checks: reject disocclusion, depth/normal disagreement and out-of-neighborhood radiance/transmission. Advect cloud history with declared wind/evolution or reject changed-density samples.

Camera cuts, rebase, world/view/epoch changes, Save/Continue, invalid depth, FOV/resolution/quality changes and pause/resume discontinuities reset history unless a tested transform preserves validity. Reset is the initial safe rebase policy. Denied history uses bounded current-frame result/fallback and never delays protected first content. Retire backing and exact descriptors after last use instead of immediately reusing them.

Reuse fixed-order pass declarations, import generation/state validation, texture admission and owner fences. G01 owns pass IDs, HDR/depth/history bindings and barriers. Declare reads/writes and initialized subresources; latch one resource/depth/light/optical snapshot. Reduced-resolution resources need an explicit extent contract: current validation requires matching frame-texture extents. Do not weaken that validator or assume cube/UAV/history support exists.

Existing sky shaders already tone map into opaque output; Package E blends view-depth tint in terrain shading. Preserve defaults. A future HDR path explicitly bypasses covered legacy extinction/final transforms and compares disabled/legacy output; appending alpha-blended volumes cannot satisfy physical composition. Catalogue/aurora portable/asset development may proceed independently of clouds/fog, but visible delivery still needs native integration and per-feature gates.

## Qualification

Retain E/G/WP15/WP16/protected terrain limits and #189–#192 activation gates; WYU #67 owns the full installed matrix. Cover surface/ascent/orbit, inside/outside layers, valleys/ridges/caves, grazing rays, rapid turns, edits/rebase, pause/resume/restore, stale completions, resize, pressure, upload/signal failure and device loss. Record exact package/installer/source, settings, actual CPU/GPU pass/frame p95/p99, Present separately from display, uploads and aligned live/staged/history/retiring/retained overlap. Measurements are exclusive and coordinated with recovery. Portable arithmetic is neither visual nor performance qualification.

## Catalogue sky preview implementation boundary

The #189 pilot extends the existing fixed sky pass, not the render graph or opaque HDR boundary. An immutable optional `RenderCelestialSky` carries a versioned built-in catalogue, unit celestial-to-planet quaternion and independent stellar/background radiance multipliers. It participates in `RenderSky` value identity and the frame-latched constant preparation. Unknown versions, nonfinite/out-of-range gains and invalid rotations fail ordinary frame admission. Null preserves the existing seeded sky.

Prepared catalogue data is compiled into shader constants with a finite angular index; no runtime network, asset allocation, new heap, descriptor, upload, history or retirement authority is introduced. One bounded cell lookup visits at most 23 candidates out of 925 stars. The extended diffuse galactic model is separately authored and has no point stars. These contributions enter `L_atmosphere + T_atmosphere * L_celestial` in linear RGB, respect the existing planet/opaque depth occlusion and receive the existing single sky output transform. Daylight visibility is separate from terrain lighting and scene exposure. The conservative first profile excludes the atlas/fused optimizations whose sparse coverage certificates describe the legacy procedural stars.

Sky constants extend from 40 to 48 DWORDs; matching standalone/atlas shader layouts and the existing 256-byte fused slice are updated together. Lookup/atlas roots remain below the 64-DWORD native limit. This concrete sky input extension is within the user's visible-preview request; it accepts no new HDR/cube texture format or full render graph. Shared opaque-scene HDR, depth/history reconstruction, coextensive cloud/fog and aurora remain unimplemented here. Their existing contracts and feature gates still apply.

## Coordinated finite native prototype

The [finite runtime](finite-optical-runtime.md) implements a bounded full-frame linear scene-colour/canonical-depth/composite branch and a seeded local aurora source. This supersedes implementation-absence wording for that explicit opt-in branch only. Existing sky-only fallback, feature gates, existing owner/fence custody and G01 authority remain unchanged. No general HDR, cloud/fog, history or production qualification follows from the prototype.

## Portable cloud density provider

`Optics/CloudField` supplies deterministic, allocation-free local coefficients for
initial Cumulus and Stratus radial profiles. It evaluates exactly two trilinear
value-noise octaves (16 lattice corners) inside a finite shell. Feature size is
0.01 to 1e9 metres, the common spatial repeat is 64 feature cells, and each wind
component is bounded to 1024 m/s. Time is reduced before wind multiplication;
identical seed, canonical position and simulation time preserve a paused field.
Unit-density RGB cloud extinction and already evaluated local source are finite,
nonnegative and capped at 1024 per metre; these authoring caps adopt no GPU budget.
Density remains in [0,1] with continuous empty shell boundaries. Invalid recipes
or positions fail with zero output. No terrain query or retained resource exists.

The caller sums these cloud coefficients with atmosphere, fog and Aurora source
before shared integration. This provider performs no light tracing, interval
skipping, self-shadowing, exposure or tone mapping. It does not certify opaque
coverage or authorize general foreground native admission. Cloud lighting,
additional formations, traversal/reconstruction, native binding, actual WYU
weather integration and visual/performance qualification remain open under #191.
