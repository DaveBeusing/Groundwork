# WP16 D3D12 prop cells

Attach a dedicated D3D12PropCells stream to a volume renderer before starting it. Supply immutable near and far meshes and separate placement and residency quotas. Publish the installed volume's renderer epoch, terrain revision and coverage generation with the eligible cells and the conservative invalidation set. Complete or stage each worker request after the worker exits and releases its terrain lease. The render owner installs a ready cell as a unit.

The terrain frame and prop visibility use the same installed volume generation. A mismatched publication suppresses props in that frame. For matching publications, the portable admission layer carries forward unaffected cells where the producer can prove coverage and support samples remain valid.

The renderer shares geometry across cells and issues one indexed instanced draw per model, material and LOD group. Camera changes and rebases rewrite the visible-reference table and reuse the geometry and instance payload. Props depth-test against terrain and use the same distance fog. Terrain shadows keep their existing opt-in behavior. Props can add their own [shadows](wp15-cascades.md#prop-casters) to them.

Each frame reserves space for all possible visible references within the 2 MiB upload limit. Asset meshes are deferred as units if the remaining space runs out. Cells upload in record-aligned slices into space charged to pending records, alongside the active resident payloads. The owner can record draws for several complete replacements in the same frame. It publishes their bindings, LOD decisions and statistics after the accepted command list executes and its queue signal is assigned. An aborted list preserves the resident view and placement credits. An identical retry of the same sequence can reuse mapped bytes while retaining their original upload charge. If a changed prop cut cannot fit within the retry's remaining upload allowance, the owner defers prop draws and lets authorized terrain submit. Optional native initialization failures on a healthy device disable props for that renderer while terrain rendering continues. Its fixed native arenas are capped at 64 MiB, with a separate conservative admission estimate for CPU storage. The arenas stay in GPU custody until the existing fence retirement or confirmed device-loss path releases them.

The renderer tests cover grouped color and depth, rebase without new mesh or instance payload, residency saturation, asset upload deferral, and pixel readback from the first Present after a live terrain edit. The Windows workflow requires the WARP instancing readback. The full WP16 performance gate, prop-specific resize and device-loss qualification, and the WYU vegetation route remain open.

An optional preview [skips props behind the ground](architecture/hidden-props.md).

## Packed selection

Prop streams use packed frame selection. `GROUNDWORK_WP16_PACKED_SELECTION=0` restores the per-instance selection for streams created afterwards. Each staged cell also keeps its translations and scales as columns grouped by model, about 21 bytes per instance. The bounding box of each cell's instances of one model decides visibility and LOD for all of them at once. Only where that box crosses a frustum plane, the range or an LOD distance does a frame evaluate instances, four at a time. It writes only the references that differ from the last frame and skips cells whose selection, position in the table, payload and offset are unchanged. Selection, order, LOD state, upload accounting and draws match the per-instance selection. The additional memory is charged against the existing CPU limit. A stream that fits this limit only without it keeps the per-instance selection.

The alternating CPU screen compares selection, reference build and change scan for both paths:

```powershell
$env:GROUNDWORK_WP16_PACKED_SCREEN = '1'
dotnet test tests/Groundwork.Rendering.D3D12.Tests -c Release --filter "FullyQualifiedName~OptInPackedSelection" --logger "console;verbosity=detailed"
```

The dense route screen repeats the cells and camera phases of the installed dense route for the packed path, with retained and with evicted CPU caches. Both are diagnostics. They do not qualify the 500 µs gate, which covers the native route including draw recording. The packed selection [passed that gate](https://github.com/DaveBeusing/Groundwork/issues/114#issuecomment-8188048239) on the reference machine on 29 December 2026.

## Fading

`new D3D12PropCells(..., new D3D12PropFade(TimeSpan.FromSeconds(0.4), 0.15f))` makes opaque props appear and disappear gradually. Without this argument there is no fade, no extra pipeline and no extra memory, and the stream draws as before.

- **Time.** A cell that had no instances fades in over `Duration`, starting with the first frame that draws it. A replacement keeps the state of the cell it replaces, so an edit does not hide resident props. An evicted cell disappears at once and fades in again when it returns. `TryStage(..., fadeIn: false)` shows a new cell at once. Use it when another cell showed the same props until now, or when an object must not dissolve.
- **Distance.** Props fade out over the last `DistanceFraction` of their model range. The fade ends one scaled model radius before the range, so every part of an instance is gone before its origin leaves the range. A model that is larger than its range does not fade by distance.

A dissolving pixel shader discards a growing share of the pixels. The remaining pixels are the exact opaque prop with its depth, so props need no sorting. The pattern depends only on the pixel, and the clock is read once per recorded cut, so a foreground replay discards the same pixels.

The selected references of a cell are contiguous inside each model, material and LOD group. A fading cell is drawn separately with its own root constants, and neighbouring cells with the same progress share a draw. References, instance payload, upload bytes and vertex shaders do not change. Settled cells inside the full range keep the ordinary pipeline. A cut that would need more than 2,048 separate runs is drawn without a fade. Frames with a running time fade do not preserve their color for reuse. A caller that renders only on demand must keep rendering until the fade has ended.

Transparent props and the diagnostic compact selection do not fade or blend. If a fade pipeline cannot be created for lack of memory, props appear at once.

## Blending between the meshes

`new D3D12PropAsset(...) { BlendsMeshes = true }` changes a model gradually between its two meshes. Without it a prop changes its mesh within one frame, at `NearEnter` on the way in and at `NearExit` on the way out. With it, both meshes are drawn between these distances, and every pixel belongs to exactly one of them. The share of the near mesh falls evenly from `NearEnter` to `NearExit`. It depends only on the distance from the eye to the instance, so a camera at rest sees a still image, and a replaced cell continues at the same share. The stream needs a fade, because both use the same pipelines.

- **Shadow.** A caster computes its shares from the same distance in the same frame. Both meshes draw into the map with complementary patterns, so together they leave no gap.
- **Cost.** Each prop in the range is drawn on its own, once per mesh. It adds one reference and counts twice in `Draws` and `Instances`. At most 256 props blend in a frame, and the references never exceed `ResidentInstances`. Above either bound the model with the most props in its range changes at once in that frame, then the next one. Leave the option off for models that stand close together, such as grass.
- **Limits.** Streams with the per-instance selection change meshes at once. So do models whose fade pipeline cannot be created.
- **Pattern.** `PropFadeThreshold` in `PropFade.hlsli` is the only source of the pattern for fades and blends, in the picture and in the shadow maps.

A CPU model of this rule used the tree meshes of WYU 1fde00a at 1080p, walking at 4.5 m/s and 60 Hz. In the frame of the hard change, 55 % of the pixels of a conifer and 59 % of a broadleaf tree changed visibly. With blending no frame changed more than 5.4 %, and the walk alone reaches 4.7 %. In the two densest known places, at most 21 props in view were in their range. These are not GPU times or native images.

Far meshes can be replaced by [volumes](architecture/prop-far-volume.md), which keep the blend and the fade.

## Fade measurement

The opt-in GPU comparison draws 1,024 overlapping props at 1920×1080 with the fade off, settled, half finished in time and spread over the distance. It alternates the order over five pairs of 2,000 frames and prints one JSON line per run:

```powershell
$env:GROUNDWORK_WP16_FADE_SCREEN = 'Hardware'
dotnet test tests/Groundwork.Rendering.D3D12.Tests -c Release --filter "FullyQualifiedName~OptInPropFadeGpuScreen" --logger "console;verbosity=detailed"
```

`Warp` instead of `Hardware` only checks that the command works. The comparison is a diagnostic and has not been run on the reference machine yet. Use an exclusive measurement window.

## Wind

`D3D12PropAsset.NearWind` and `VolumeCamera.PropWind` let the near meshes of plants sway with their shadows. Without both nothing changes. See [plants in the wind](architecture/prop-wind.md).
