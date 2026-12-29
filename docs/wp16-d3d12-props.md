# WP16 D3D12 prop cells

Attach a dedicated D3D12PropCells stream to a volume renderer before starting it. Supply immutable near and far meshes and separate placement and residency quotas. Publish the installed volume's renderer epoch, terrain revision and coverage generation with the eligible cells and the conservative invalidation set. Complete or stage each worker request after the worker exits and releases its terrain lease. The render owner installs a ready cell as a unit.

The terrain frame and prop visibility use the same installed volume generation. A mismatched publication suppresses props in that frame. For matching publications, the portable admission layer carries forward unaffected cells where the producer can prove coverage and support samples remain valid.

The renderer shares geometry across cells and issues one indexed instanced draw per model, material and LOD group. Camera changes and rebases rewrite the visible-reference table and reuse the geometry and instance payload. Props depth-test against terrain and use the same distance fog. Terrain shadows keep their existing opt-in behavior.

Each frame reserves space for all possible visible references within the 2 MiB upload limit. Asset meshes are deferred as units if the remaining space runs out. Cells upload in record-aligned slices into space charged to pending records, alongside the active resident payloads. The owner can record draws for several complete replacements in the same frame. It publishes their bindings, LOD decisions and statistics after the accepted command list executes and its queue signal is assigned. An aborted list preserves the resident view and placement credits. An identical retry of the same sequence can reuse mapped bytes while retaining their original upload charge. If a changed prop cut cannot fit within the retry's remaining upload allowance, the owner defers prop draws and lets authorized terrain submit. Optional native initialization failures on a healthy device disable props for that renderer while terrain rendering continues. Its fixed native arenas are capped at 64 MiB, with a separate conservative admission estimate for CPU storage. The arenas stay in GPU custody until the existing fence retirement or confirmed device-loss path releases them.

The renderer tests cover grouped color and depth, rebase without new mesh or instance payload, residency saturation, asset upload deferral, and pixel readback from the first Present after a live terrain edit. The Windows workflow requires the WARP instancing readback. The full WP16 performance gate, prop-specific resize and device-loss qualification, and the WYU vegetation route remain open.

## Packed selection

Prop streams use packed frame selection. `GROUNDWORK_WP16_PACKED_SELECTION=0` restores the per-instance selection for streams created afterwards. Each staged cell also keeps its translations and scales as columns grouped by model, about 21 bytes per instance. The bounding box of each cell's instances of one model decides visibility and LOD for all of them at once. Only where that box crosses a frustum plane, the range or an LOD distance does a frame evaluate instances, four at a time. It writes only the references that differ from the last frame and skips cells whose selection, position in the table, payload and offset are unchanged. Selection, order, LOD state, upload accounting and draws match the per-instance selection. The additional memory is charged against the existing CPU limit. A stream that fits this limit only without it keeps the per-instance selection.

The alternating CPU screen compares selection, reference build and change scan for both paths:

```powershell
$env:GROUNDWORK_WP16_PACKED_SCREEN = '1'
dotnet test tests/Groundwork.Rendering.D3D12.Tests -c Release --filter "FullyQualifiedName~OptInPackedSelection" --logger "console;verbosity=detailed"
```

The dense route screen repeats the cells and camera phases of the installed dense route for the packed path, with retained and with evicted CPU caches. Both are diagnostics. They do not qualify the 500 µs gate, which covers the native route including draw recording. The packed selection [passed that gate](https://github.com/DaveBeusing/Groundwork/issues/114#issuecomment-8188048239) on the reference machine on 29 December 2026.
