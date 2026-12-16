# Rendered committed-edit observation

`PresentationSmokeTests.WarpVolumeAuroraCommittedEditRecordsRealOwnerPreparation`
uses the existing WARP Volume Aurora owner fixture at 64 fine bricks and 32 MiB,
then performs exactly one small remove edit through committed-base reuse.
It preserves real mask presentation, native readiness, Core publication,
frame presentation, next-BeginTick acknowledgment, and existing owner cleanup.
No fake native acknowledgment or product hook is added.

The `VOLUME_RENDERED_EDIT_OBSERVATION` JSON line records host-QPC CPU execution,
Stage packing, existing native preparation/readiness stages, packed versus
aligned native bytes, resource snapshots, retained event timing, and source
triangle counts classified by identical live read-only backing spans.
The diagnostic old-generation lease is released before native installation.
The optional trace is installed by the existing test-helper constructor before
initialization, preserving all callbacks. Initial and edit traces are retained.

The test is selected by the existing `FullyQualifiedName~WarpVolumeAurora`
required CI step. Existing fixture activity timeout is 60 seconds with a separate
15-second cleanup allowance. No local native execution is authorized by this
change. The same native invocation writes `volume-aurora-results/volume-aurora.trx`
under the runner temp directory. The scope-matched always-upload step retains
only that file as `volume-aurora-test-observations` for seven days, including
successful-test standard output and actual pass/skip outcomes. No extra test run
is introduced. CI 49697313392 passed 31/31 cases but retained no TRX; its
observation payload remains unavailable and is not reconstructed. Prior failed
runs 49691600280 and 49694703654 remain attached to their original source.

This is one real-owner bridge observation, not an A/B campaign. Geometry draws
from mapped UPLOAD/GPU_UPLOAD resources; these bytes and host timestamps are not
GPU copy timestamps, physical bandwidth, savings, p95/p99, or qualification.
No partial-upload/cache implementation or API/pin change is included.
