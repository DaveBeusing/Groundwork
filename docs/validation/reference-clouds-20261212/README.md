# Reference cloud interaction — 12 December 2026

Refs #191. This is the existing fixed-geometry Groundwork source preview, not a WYU world or installed/performance qualification. Production source at `13b4c2b29013f90cea84ec1bd29e95add19a5840` was frozen after the successful build; the binary was built before that commit metadata stamp from byte-identical source files.

Actual launch: `Groundwork.AuroraPreview.exe --clouds stratus --activity 1 --quality 64 --paused --seconds 300`. Adapter: NVIDIA RTX PRO 5000 Blackwell Generation Laptop GPU; Debug Layer and DRED enabled. The optical snapshot repeatedly reported `Ready` with advancing frame/fence identities.

| Actual interaction | Retained image |
| --- | --- |
| Initial Stratus at held time zero | [Stratus](01-stratus-paused.png) |
| C cycles to clouds off, same held camera/time | [Clouds off](02-clouds-off-paused.png) |
| C cycles to Cumulus, same held camera/time | [Cumulus](03-cumulus-paused.png) |
| Space starts animation, with no camera input | [Early frame](04-animation-start.png), [later frame](05-animation-later.png) |
| Space pauses the shared clock | [Paused](06-paused-35s.png); repeated logs hold `t=35.750s paused=True` |
| F2 selects the fixed-reference orbital view while paused | [Orbit](07-reference-orbit.png) |

Escape completed ordered shutdown with exit0, settlement Released, no fault/incomplete cleanup/device removal, and zero debug warnings/errors/corruption/live children. An initial capture attempt found no screenshot target; refreshing and activating the returned window recovered capture. No failed capture is counted as visual evidence.

Separate targeted native fixtures passed once on WARP and once on NVIDIA, zero skips. They check Cumulus/128 zero-cloud identity, depth clipping, pause, advection, Aurora overlap, ring reuse, unsupported feature-size fallback, resize/restore, rebase and resource retirement. The actual interaction above additionally exercises Stratus/64. It is not an independent quantitative mixed-medium image oracle or a performance comparison.

The local cloud source is authored, not computed sun/sky lighting or self-shadowing. The initial density profiles can appear haze-like; final formation quality, additional cloud types, lighting, skipping/reconstruction, current-world foreground admission, terrain-relative fog, exact packaged WYU integration and all installed/reference/default gates remain open. No shipping Cumulus/art-direction or milestone acceptance is claimed. Raw logs and test TRX files remain in the coordination workspace under `artifacts/reference-cloud-ui-20261212/` and the checkout's `artifacts/cloud-reference-evidence/`.
