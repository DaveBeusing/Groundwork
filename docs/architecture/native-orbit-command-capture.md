# Native orbital command capture

Refs #210, #212, #226. Diagnostic capture is opt-in and does not authorize or change visibility, frame admission, materials, resources or retirement. The existing uncullable B, charged-lease Solid-Core producer and current-world host admission remain the authority/reference.

Set `D3D12DiagnosticsOptions.OrbitalCapture` to a bounded `GpuOrbitalCaptureTrace` before attaching a renderer. A host may attach a 64-hex sidecar digest through `RenderFrame.OrbitalCaptureBinding`. This digest is diagnostic data, never proof authority. Null preserves normal execution; malformed metadata cannot enable horizon rejection. Capture metadata is excluded from retained-color cache identity.

## Observed native scope

Records are published only after the actual command list is executed and its queue signal succeeds. Each recording attempt resets its scratch state; rejected/retried attempts cannot publish a successful submission. The key is owner lifetime plus queue fence: sequence alone is insufficient because resize, exposure and appearance changes can redraw the same sequence.

Each record contains the actual submitted frame, native target dimensions, recording/submission QPC, process/native-thread IDs, geometry identities, actual terrain WVP, shell bounds, evaluated horizon policy, per-group frustum/horizon/damage/submission/unknown masks, actual terrain color draws/triangles and separate fused sky accounting. Fused selection and draw branches are observed without a second synthetic culling pass. The separate marker is never a horizon occluder target.

Full retained-color reuse has no fresh geometric decision. It records the actual physical color-source sequence/fence and remains incomplete for fresh rejection observations. Partial/unsupported paths, missing decisions, invalid bindings and capacity loss are explicit. Consumers must verify lineage and source identity or retain unknown; they must never turn absent observations into zero rejections.

The queue is single-producer/single-consumer and preallocated. The GPU owner does not wait on consumers, invoke host callbacks, serialize, write files or retain terrain leases/GPU/COM resources in records. Concurrent attachment and overflow are counted. The consumer must drain the queue and preserve all attempts and drops.

## Geometry and PBR identity

`OrbitalCaptureIdentity.ComputeGeometrySha256` identifies the complete ordered immutable source, including material appearance inputs. `ComputePositionIndexSha256` separately identifies raw positions, indices and translations. These raw layouts may differ after legitimate material preparation.

`ComputeTrianglePositionsSha256` expands each group's indices into oriented triangle positions, applies the actual binary32 translation and normalizes only cyclic corner rotation. It preserves winding, group boundaries and triangle order. This binds native group indices to an independent source-triangle oracle without falsely rejecting an equivalent indexed/expanded PBR layout. It is not a grouping-independent cross-arm geometry or material equivalence certificate.

## Endpoints and qualification limits

Execute plus successful signal is not GPU completion, Present or physical display. A Present join additionally needs actual PID/native-thread/fence/QPC brackets, unique matching and the recorded actual swap-chain lifetime. A zero lifetime remains unavailable. Native Present instrumentation remains separate; physical scanout requires an independently measured endpoint. Requested switches, host eligibility and a sidecar digest alone cannot establish actual authoritative C.

The consumer must bind a real current-world certificate, exact source/destination epoch and publication, actual geometry/material and expected public frame to these native observations. Native masks must be checked against an independent conservative triangle oracle. Missing or borderline authority remains unknown. Full-phase host/GPU/residency costs, equal-quality material verification, installed provenance, the complete paired A/B/A/C matrix and original R09 clearance remain required.

This change supplies measurement capability only. #226 runtime and #214 activation remain NO-GO. Historical 134.6177/72.4709 ms failures are not resolved or waived.


## Request scope and actual Present linkage

Null frame binding means no orbital capture request; it cannot fill the queue during preceding near/surface phases. Non-null malformed bindings are recorded as incomplete with the unsafe string removed. A new accepted unrequested draw clears diagnostic buffer lineage and render mapping, without changing its pixels or normal cache policy.

A native Present reserves its own queue fence. It must not be equated to a render fence or inferred with a numeric increment. Optional Present marker fields copy the actual last accepted render owner/sequence/fence from the physical buffer before DXGI advances the buffer index. Combine that tuple with the actual swap-chain lifetime, PID/thread and QPC bracket. Zero/ambiguous mapping remains unavailable and never proves physical display.

The retained-color WARP fixture explicitly selects the existing flat fused prototype (`GROUNDWORK_TWILIGHT_PREVIEW=1`, `GROUNDWORK_SKY_REUSE_BACKGROUND=1`, `GROUNDWORK_SKY_SCATTERING_ATLAS=1`, `GROUNDWORK_SKY_FUSE_TERRAIN=1`, `GROUNDWORK_SKY_FUSED_FLAT=1`). Non-flat Atlas fusion additionally requires the supported VRS profile and viewport; absence of that profile is not a cache defect. Flat lineage evidence does not qualify non-flat VRS/PBR retention.
