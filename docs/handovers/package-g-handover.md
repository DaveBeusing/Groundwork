# Package G Windows integration handover

## Share packed terrain index bindings

Every region already stores its meshes in one immutable upload buffer, but the
color loop rebound a different mesh-local index view before every indexed draw.
Packing now records `FirstIndex = indexOffset / indexStride`; the color loop
binds the whole resource once per index-format run. For each draw,
`resourceBase + FirstIndex * indexStride` is exactly the previous view address.
Four-byte section alignment admits R16 and R32, and the exact resource width
(not allocation padding) bounds the view. Vertex views, base vertex zero,
indices, draw order, visibility and the fused host's three-index tail remain
unchanged. The cache starts Unknown on each `MeshGeometry.Draw`, including
FollowOn and retries; nonindexed draws preserve IA index state. Shadows retain
their mesh-local binding helper. There is no repacking, extra native resource,
shader, root signature or public API. Managed immutable metadata adds one uint
per packed mesh and one resource base per geometry.

[bgfx's D3D12 immediate path](https://github.com/bkaradzic/bgfx/blob/master/src/renderer_d3d12.cpp)
caches the complete index view and selects each draw's start index.
[Diligent's D3D12 context](https://github.com/DiligentGraphics/DiligentCore/blob/master/Graphics/GraphicsEngineD3D12/src/DeviceContextD3D12Impl.cpp)
tracks committed index-buffer state and invalidates it on index-format changes.
Groundwork applies this binding reuse within one synchronous geometry draw,
avoiding a persistent cache across unrelated passes. The address transformation
uses the existing [D3D12 start-index contract](https://learn.microsoft.com/en-us/windows/win32/api/d3d12/nf-d3d12-id3d12graphicscommandlist-drawindexedinstanced).

The main loop also emits the vertex binding and nonindexed draw directly,
instead of calling the old per-mesh helper and rechecking an already nonzero
draw count. Thus the changed managed emission/code layout also affects
nonindexed meshes: the full measured improvement is not attributable solely
to fewer index binds. For all-R16 visible sets the source emits 1 binding
instead of 9 or 97; this is a source-derived command count, not a native trace.
Mixed-format runs rebind on R16/R32 transitions. Draw/triangle counts stay fixed.

The 3 December fixed CPU comparison uses real WARP targets and production
`TryRenderWithPresentReadback`: allocator/list reset, terrain and readback-copy
recording, Close and the existing post-Close rejection. No list executes or
signals the queue. Debug-disabled timing uses 64 preallocated moving views,
4,096 warm-up calls and 40 batches of 512 recordings per case. All eight fixed
ABBA/BAAB processes reuse the same fixture and shared dependencies; only the
renderer DLL differs. Every batch confirms all 512 closed-list callbacks, so
an earlier rejection cannot masquerade as recording. The 1,600 batches retain
all 819,200 measured recordings and all tails, with zero measured thread
allocations. Affinity is 4, tiering/ReadyToRun disabled, .NET 10.0.15 on the
Core Ultra 9 285HX workstation. Medians average the middle two batch values;
p95/p99 use nearest rank. Units are batch-average ns/recording, not individual
frame-latency percentiles.

| Visible workload | ABBA median ns/recording, parent → candidate | BAAB median ns/recording, parent → candidate |
| --- | ---: | ---: |
| One indexed quad | 2996.19 → 2941.02 (−1.84%) | 2934.96 → 2908.01 (−0.92%) |
| Nine indexed quads | 3504.20 → 3279.00 (−6.43%) | 3463.96 → 3302.93 (−4.65%) |
| 96 indexed chart tiles + marker | 9959.86 → 7073.34 (−28.98%) | 9371.78 → 6972.46 (−25.60%) |
| Expanded 96 tiles + marker, no index binds | 8424.41 → 6920.90 (−17.85%) | 7739.84 → 6984.18 (−9.76%) |
| Nine indexed quads, eight culled | 3214.36 → 2928.61 (−8.89%) | 3046.19 → 2919.53 (−4.16%) |

All four 97-indexed candidate process medians and p95 values are below all four
references; p95 improves 30.45%/28.10% by order. The corresponding pooled median
is −27.00%. Expanded meshes have the same native draw/binding counts in both
versions yet improve, limiting attribution to the index-binding change alone.
Single-mesh arms overlap. The culled-case ABBA candidate contains a 108.00 µs
batch-average maximum and p99 +242.00%; reverse p99 is −57.25%, pooled +183.14%.
Nothing is excluded or rerun to remove that spike, and there is no tail-wide
or hardware-driver CPU-cadence claim. The 97-mesh fixture uses the public fixed
orbital region contract: 96 tiles × 512 triangles plus a separate marker,
with horizon testing disabled. It measures recording, not GPU terrain work.

Both frozen builds pass eight targeted WARP cases without skips, including
mixed R16/R16/nonindexed/R32/R16 at nonzero offsets with referenced indices above
65,535, culling the first mesh, rebase, resize, FollowOn, indexed fused tails in
both widths and horizon/marker controls. An untimed debug smoke confirms native
Close followed by rejection and zero Execute/signals. Five complete RGBA/float
depth captures match byte for byte per adapter on WARP and NVIDIA (ten pairs).
Both NVIDIA processes pass without skips. These are offscreen samples, not
screenshots or physical-display/installed gameplay evidence. No GPU timing,
whole-frame improvement, complete #112 budget pass or WYU pin change is claimed.

Measured parent `e22b1eb` has renderer SHA-256
`5D8BF06F1E55928AB4E4DB07BBA5A9445D0337D72B584B54BA6D9D3E55A9DE40`;
the candidate after integrating #267 (`69de32a` plus fixture `d4a5c463`) is
`5B76D5501FB3528A9F60ABC45D3F0B25B21901691B96B6A8D19AC9E41A49F017`.
All 41 shared DLLs and all 59 embedded shader programs match; #267 changes
DrawShadow outside the unshadowed measured path. Raw receipts, full captures,
controlled binaries and analysis are preserved under local
`C:/Users/david.beusing/AppData/Local/Temp/groundwork-shared-index/` and
`artifacts/shared-index-binding/`.
Integration onto master `082ed7d` (#269) leaves this index/draw implementation
unchanged. Its zero-source solar change affects only two embedded programs,
`Preview.Sky.ps.dxil` and `Preview.SkySunlit.ps.dxil`; the other 57 match the
measured candidate. Neither changed sky program runs in the unshadowed/no-sky
CPU comparison or the mixed-index captures. The final affected build and all
13 targeted WARP/CPU cases pass without skips, adding shadow-to-color state
handoff and the reflection-based frustum controls. All five final full WARP
captures still match the parent exactly. Independent code/methodology, separate
security and source/offscreen UI/UX reviews cover this scope.
The immutable local archive is
`C:/Users/david.beusing/AppData/Local/Temp/groundwork-shared-index-evidence.zip`,
SHA-256 `E1D3714184542E03180E27FCA9442BFA26DAF3E4DF66E4FA8D9382B623BF6E0D`.

## Prepare shadow draw bounds once per cascade

`DrawShadow` previously repeated the cascade reciprocal and absolute light axes
through a separate intersection call for each mesh. Its guarded entry now stays
inlineable, while the drawing core prepares these values once. X-first rejection,
inclusive `<=`, NaN rejection, mesh order and `DrawMesh` calls are unchanged.
Empty/invalid calls return before preparation. This adds no cache, allocation,
shader, resource or device-admission change. Cached shadow maps already skip
drawing, so this optimization applies only to actual cascade redraws.

[Filament's culler](https://github.com/google/filament/blob/main/filament/src/Culler.cpp)
prepares absolute plane normals before its batched box loop.
[Godot's inclusive AABB test](https://github.com/godotengine/godot/blob/master/core/math/aabb.h)
rejects axes before later tests. Groundwork keeps its existing scalar arithmetic
and reuses only cascade-invariant values; it does not adopt either engine's
representation or different floating-point comparisons.

The 3 December CPU diagnostic compares master `7387162` with implementation
`4c5ddcb`. It calls actual production `DrawShadow` using a real WARP device,
allocator/list, shadow PSO/root signature, DSV and uploaded indexed triangle
meshes. No COM stub or GPU execution is used. Close/reset/rebind/upload occur
outside each measured batch; only production calls and loop/checksum observation
are timed. Admitted batches contain 128 calls, rejected batches 4,096 and
invalid/empty batches 16,384, fixed across arms. Thirty-six cases cover two
bases, supported region sizes 1/4/9, inside/X-outside/Y-outside/mixed/invalid/empty.
All-empty public regions produce zero packed entries, without fabricated data.

Fixed ABBA then BAAB retains all 1,440 accepted `G-*` samples, with initial
calibrated batch counts reused. Configuration: .NET 10.0.14, Intel Core Ultra 9
285HX, affinity mask 4, tiering/ReadyToRun disabled; Microsoft Basic Render
Driver WARP 10.0.26100.9711. Shared loaded dependencies are byte-identical.

| Nine meshes | ABBA median ns/call, parent → candidate | BAAB median ns/call, parent → candidate |
| --- | ---: | ---: |
| Axes, inside | 565.27 → 515.32 (−8.84%) | 579.67 → 525.92 (−9.27%) |
| Oblique, inside | 599.92 → 547.10 (−8.80%) | 567.82 → 493.77 (−13.04%) |
| Axes, mixed | 372.90 → 296.03 (−20.62%) | 332.33 → 297.27 (−10.55%) |
| Oblique, mixed | 352.62 → 299.84 (−14.97%) | 351.20 → 282.55 (−19.55%) |

All four-/nine-mesh categories have strict process-median separation in both
series. Single-mesh tradeoffs remain: ABBA axes inside costs +4.93 ns (+8.06%)
and X rejection +2.11 ns (+34.60%); reverse X rejection costs about +0.2 ns (+3%).
Other single cases overlap or vary; single-mesh mixed is the same layout as inside.
Empty calls improve from 0.66–0.74 to 0.475–0.529 ns in this observation loop.
No universal or tail gain is claimed: a retained mixed-nine candidate batch
reached 1.548 ms versus reference 0.684 ms; these are bounded 128-call batch
maxima, not per-call latency percentiles. Samples/tails are never removed.

The initial and early-guard-only variants retain their 2,880 diagnostic samples.
JIT evidence showed the larger drawing body lost the old entry's inlining and
added roughly 4 ns to empty calls. The final tiny guard is inlined before the
private core call. Exact per-mesh admission booleans (168), aggregate results,
inputs, batch counts and checksums match across arms; timed allocations are zero.
These booleans do not measure native command counts or full-image equivalence.
The unchanged drawing source and three targeted WARP/fitting/readback tests
cover the tested output behavior; all 59 measured shader resources are exact.

Debug smokes preserve 170 matching baseline upload warnings of the exact
`CREATERESOURCE_STATE_IGNORED` class. These precede recording; every recording
scope has zero new warnings/errors/corruption. Global errors, corruption,
discarded messages and live children are zero. Existing project diagnostics
permit logged setup warnings; no product guard or filter is weakened. The
initial global-warning-zero smoke failure is retained, not described as clean.

Evidence supports hot multi-mesh CPU recording throughput on this runtime/driver,
not complete shadow-pass/renderer costs, GPU/frame/WYU gains or the combined
WP15 CPU-p99 budget. Independent code/render/methodology and separate security
reviews pass. Interactive UI/UX is unaffected; consumer pin and full qualification
remain unchanged. Integration of #265/#266/#268 leaves the measured shadow-draw methods intact;
the integrated affected build and three targeted tests pass without skips.

Frozen renderer SHA-256 values are `57D4B938F089760F0416CC40802EBE37682B5F25EE78FBE38716CD73785F5234`
and `6B0ADB99F31BD7EB65752F6A27C2DBA174358AC79599916DA549A30C48F14C55`.
Local `C:/temp/ShadowDrawEvidence.zip` retains all 24 processes (4,320 samples),
complete fixtures, source/binary/JIT harness evidence, diagnostic scopes,
analysis scripts, package manifest/verification and targeted TRX.
Archive SHA-256: `0EAA3760F34FAE6627A89DEE5B304621C82372550A41F7165B53C485528665EB`.

## Let standalone Direct sky initialize frame color

Sky-only Twilight Direct frames previously cleared the entire RGBA target and
then overwrote every pixel with the fullscreen sky. The pass plan now declares
the sky as the complete first color writer and retains the depth-only clear.
Recording moves the existing PRESENT/COMMON-to-RTV transition to the sky stage;
depth still clears to exactly 1 and uses the existing read-only LESS_EQUAL test.
Copy, readback and Present keep their original final states. The internal clear
observer counts actual recorded native clears, not just graph declarations.

Admission requires no scene or follow-on and an enabled Twilight Direct path,
excluding Lookup and SolarTable. The existing fullscreen triangle, full viewport
and scissor, single sample, all-channel write mask, disabled blending and opaque
pixel programs establish complete coverage. Both Direct and its optional Sunlit
program write every pixel; a failed optional PSO retains Direct. A rejected
recording never publishes partial output. Terrain fusion and its activation
receipt remain separate, as do sky-off, legacy, Lookup and preserved-color paths.
No shader, image formula, resource, PSO or public API is added.

[Unity URP's camera initialization guidance](https://docs.unity.com/en-us/engine/7000.0/manual/cameras/urp/camera-components-reference/camera-component-reference)
permits uninitialized color only when subsequent rendering covers every pixel.
[Filament's frame graph](https://github.com/google/filament/blob/main/filament/src/fg/PassNode.cpp)
derives initial discard from writer history and honors imported-target retention.
Groundwork applies that coverage/lifetime principle with its existing D3D12
barriers. `Discard` here is a graph load declaration, not a new native
`DiscardResource` command or a blanket removal of clears.

Targeted WARP and NVIDIA readbacks compare every RGBA/depth sample for 15 pairs
per adapter: Direct, Lookup and legacy paths across four sky poses, followed by
a sky-off frame. Tests include 1×1 and odd portrait/landscape extents, different
clear colors, Sunlit and generic Direct selection, native clear counters and
resource-ledger use counts. The eligible Direct pairs have no color clear and
match exactly; controls retain their clear. Four plan cases cover invalid
coverage and the readback/Present terminal combinations. The integrated affected
build and 14 targeted tests pass without skips on master `7387162` plus this
change. Present is graph coverage here, not measured physical scanout.

The engine uses sky-only frames for `TrySubmitVolumeMask` while terrain
publication is held. This change removes one redundant native command from
eligible frames without changing their image or advancing terrain publication.
It does not qualify an installed WYU route or change a consumer package pin.

The 3 December CPU comparison uses real WARP targets, allocator/list reset,
normal `TryRenderWithPresentReadback` preparation, sky and copy recording,
native Close and the existing post-Close rejection hook. No list executes or
signals the queue. An untimed debug smoke checks six closed lists, zero
Execute/signals, clear counts and Direct/Sunlit selection. Measurement disables
debug, GPU timers and the clear observer; both modes use the same post-Close
counter. Each batch asserts all 1,024 closed lists, excluding early rejection.
Each order has 40 batches × four arms × three categories, after 4,096 warm-up
recordings per arm. The same 64 varying preallocated frames repeat in each arm.
The fixed ABBA and reverse BAAB retain all 960 batches / 983,040 recordings with
zero measured thread allocations. Median means the average of the middle two
batch values; p95/p99 use nearest rank. These are batch-average nanoseconds per
recording, not individual frame-latency percentiles.

| WARP CPU category | ABBA median ns/recording, clear → sky initializes | BAAB median ns/recording, clear → sky initializes |
| --- | ---: | ---: |
| Night Direct | 2915.72 → 2850.24 (−2.25%) | 2959.81 → 2866.31 (−3.16%) |
| Day Sunlit | 2884.28 → 2851.07 (−1.15%) | 2951.66 → 2991.60 (+1.35%) |
| Sky-off, identical commands | 1891.94 → 1942.43 (+2.67%) | 1935.06 → 1979.10 (+2.28%) |

Both candidate night-arm medians are below both references in each order;
night batch p95 changes −3.73%/−8.18%. Day tails remain severe and mixed
(batch p95 +83.70%/−8.17%, maxima up to 40.22 µs/recording), with no exclusions.
The unchanged control quantifies nonzero variation: only the observed warm
WARP night recording difference is repeated, not a general CPU or cadence gain.
The test host inherits affinity mask 4 with tiering and ReadyToRun disabled on
the Core Ultra 9 285HX / .NET 10.0.15 workstation. GPU execution, hardware-driver
CPU recording, submission, physical Present and terrain throughput are outside
that CPU measurement.

Native NVIDIA RTX PRO 5000 Blackwell Laptop / driver 596.53 GPU diagnostics use
the same frozen renderer in both modes, 1920×1080 moving inputs, 40 warm-ups and
400 measured frames per arm/phase. Each fixed ABBA/BAAB process has 9,600 frames;
all 19,200 are retained. Clear counters, sky parameters and Sunlit selection
match their expected mode. The full-frame interval ends before copy. Results
do **not** establish a repeated GPU gain:

| Phase | ABBA GPU-frame p95/p99 change | BAAB GPU-frame p95/p99 change |
| --- | ---: | ---: |
| Night | −6.72% / −5.81% | +1.56% / +0.28% |
| Twilight | −0.10% / −0.46% | +0.17% / −0.07% |
| Day | −0.23% / −0.75% | +0.19% / +0.28% |
| Solar disk | +0.24% / +0.38% | +0.18% / +1.25% |
| Ground | −0.11% / −0.56% | +0.11% / −0.17% |
| High-sun limb | +0.07% / +0.11% | −0.61% / −0.37% |

Sky-draw p95 rises 5.86% for pooled night and about 0.83–1.27% elsewhere;
removing a clear also changes render-target work preceding the draw. The pooled
night frame −2.92% is not confirmation because reverse order changes sign.
An initial GPU timing attempt failed after rendering all frames because its
arbitrary clear color disagreed with the target's zero optimized clear value,
overflowing the debug queue. Its failed TRX/log remain preserved; the original
fixture did not persist its raw timings before failure. A bounded eight-frame
diagnostic identifies only ID 820 mismatch warnings. Correcting the fixture
to zero changes no renderer code; both subsequent orders pass with zero debug
messages. Readback tests independently keep contrasting clear colors.

Independent code, measurement, security and source/offscreen UI/UX reviews pass.
No installed frame-budget, physical display or complete #112 acceptance is
claimed. The CPU renderer SHA-256 is
`941D37A99A1E1864F14BF9CD938AFDF9C6421592D0EFFC4B7E29B65F276E4A59`;
the earlier GPU fixture uses
`5D67F88783AFEB6A34195AF7D8B10601D8496E1C0AEC4A666E82132F31269698`
before the unrelated #264 cascade-fitting integration. All 59 embedded shader
programs are exact between these builds; the covered no-scene path never
enters cascade fitting. Source, fixtures, raw JSON, analysis and TRX remain in
local `artifacts/sky-only-initialization/` and
`C:/Users/david.beusing/AppData/Local/Temp/groundwork-sky-only-initialization/`.
The final integrated build on `202859f` / master `c621ea1` (#265) and all
15 targeted WARP/plan tests pass without skips. The additional orbital predicate
is outside this no-scene path; all 59 final embedded shaders still match.
The complete local archive is
`C:/Users/david.beusing/AppData/Local/Temp/groundwork-sky-only-initialization-evidence.zip`,
SHA-256 `2D22EA6BFB0BA00EA3858E9FF2FBAB0422C0478EF9B656B4EBB8446B18EC23E6`.

## Share cascade fit preparation before the cache lookup

`PrepareShadows` fits the near/far bands before checking its submitted-depth
cache, so even cache hits reconstructed the same camera eye, FOV tangent,
aspect factor and canonical-origin projections twice. `FitCascades` now prepares
these immutable values once on the stack. Each band retains its original
clipping, center, radius, canonical summation, round-to-even texel snap and float
casts. Both-invalid bands return defaults before accessing a null origin;
one active band keeps the existing origin requirement. The three private
arithmetic helpers are inlined to avoid structure-passing/call overhead.
No persistent cache, allocation, public API, device guard, shader, resource
lifetime or shadow quality changes are involved.

[Filament's shadow manager](https://github.com/google/filament/blob/main/filament/src/ShadowMapManager.cpp)
prepares scene-dependent directional-light information before its cascade loop.
[Three.js CSM](https://github.com/mrdoob/three.js/blob/dev/examples/jsm/csm/CSM.js)
prepares the light orientation and its inverse before iterating cascades.
Groundwork applies the same per-pair lifetime principle while retaining its
existing canonical coordinates, clipping and texel-grid arithmetic.

The 3 December CPU diagnostic compares frozen master `0ae3be9` with implementation
`ccbd7cb0`, on .NET 10.0.14 / Intel Core Ultra 9 285HX, affinity mask 4 with
tiering/ReadyToRun disabled. Typed emitted loops invoke the actual old `Fit`
twice or the new `FitCascades` once and observe the same components. Each of four
categories contains 64 varying, production-valid scenes: both bands, near only,
far only, neither. Camera, light basis, aspect/FOV and canonical-origin/rebase
inputs vary outside the timed loop. No fitting algorithm is copied into the
harness. Fixed ABBA/BAAB processes reuse the initial calibrated call counts.

| Band validity | Controlled ABBA median ns/pair, parent → candidate | Controlled BAAB median ns/pair, parent → candidate |
| --- | ---: | ---: |
| Both valid | 56.27 → 28.59 (−49.19%) | 53.12 → 27.17 (−48.86%) |
| Near only | 35.17 → 24.49 (−30.36%) | 35.81 → 23.70 (−33.82%) |
| Far only | 33.97 → 24.72 (−27.22%) | 33.63 → 23.89 (−28.95%) |
| Both invalid | 12.88 → 10.26 (−20.30%) | 12.51 → 9.59 (−23.32%) |

The accepted `C-*` receipts retain all 160 batch samples; every candidate sample
is below every reference sample within each category. Only the renderer differs
in these controlled fixtures; loaded shared dependencies match exactly. All
256 exact scene results and 26 exception/clip-edge controls match across runs,
and timed allocations are zero. Three targeted tests pass without skips,
including fitting/clipped/null-origin cases and existing depth-boundary and
shadow direction/split/rebase/replacement readback assertions. These are not
full parent/candidate image captures. All 58 measured shader resources are exact.

The initial helper-call implementation is rejected and retained: single-band
cases cost 29–35% more despite a 4–7% two-band saving. JIT evidence identified
extra `Fit`/`Snap` calls. Final controlled codegen has one `Tan`, the existing
null-origin throw path and no arithmetic-helper calls (1,362 native bytes).
The intervening `F-*` series had an additional rebuilt `Groundwork.Rendering.dll`
hash and is retained as diagnostic evidence, not acceptance. Correcting that
fixture changed no code, harness, scenes or call counts. No samples are removed.

These are hot CPU component throughput measurements including traversal and
output-observation overhead, not per-call latency percentiles, complete
`PrepareShadows`/recording costs or frame/GPU/WYU improvement. The absolute
two-band saving is only about 26–28 ns here; inlining and benefit depend on the
runtime/JIT. Independent code/render/methodology and separate security reviews
pass. Interactive UI/UX is unaffected. Full #112/#113 and WYU qualification
remain open; there is no consumer-pin or default-activation change.

Renderer SHA-256 values are `790E6C802646DAA399396D27A174284C54D2CE22FCA0F7940B45CADBF5BC3044`
and `A7F55F21BE9A48C446796AA0F316DDA90057399A9680EDEF96BD9A5D0620547A`.
Local `C:/temp/ShadowFitEvidence.zip` preserves all 24 processes (480 samples),
the rejected/diagnostic/controlled fixtures, source/binary/JIT harness evidence,
analysis scripts, package verification, patches and targeted TRX.
Archive SHA-256: `C7CC591D89032560E76E57429DFA6EC14766E5D2E4C2626BB0C6B9D94FFFB6BE`.
Integration onto `88ed4dd` (#262) and `7398f26` (#263) leaves the measured fitting source unchanged;
its separately reviewed additional SingleAxis shader is outside this comparison.
The integrated affected build and the same three targeted tests pass without skips.

## Specialize certified single-axis terrain sampling

Triplanar material sampling issued three texture reads even on exact axis-aligned
triangles, whose other two blend weights are zero. The immutable upload now
certifies every referenced triangle: its three vertices must have the same
canonical signed ten-bit axis normal and mapping state. Any mixed, diagonal,
missing or noncanonical data keeps the original path. Empty batches do not
qualify a region by themselves. This is a conservative certificate, not a
dominant-axis approximation or a blend-sharpness change.

A single additional Twilight Appearance pixel program samples the existing
active signed UV once per material map. It supplies that finite UNORM value to
the unchanged RGB, alpha and normal blend expressions. The generic programs
retain their three original reads. The specialization applies only to admitted
identity-world, unshadowed standalone terrain frames without sky; sky, fused,
shadowed, transformed and mixed-normal routes retain their original selection.
All 58 predecessor shaders remain byte-identical on the diagnostic base.

The generic PSO is prepared first. An optional additional owner PSO shares its
root signature; healthy-device OOM/unsupported creation is latched once and
retains the generic material path. Other errors still propagate. Binding checks
the current geometry and frame permission again, including after a warm PSO
and mesh replacement. The additional PSO is released before its shared root.
There are no new targets, descriptors, texture formats or public switches. The
extra upload certificate scans triangle indices and one PSO can remain resident;
cold preparation cost, driver backing and upload-time budgets are not qualified
by warm GPU measurements.

[Godot's material generator](https://github.com/godotengine/godot/blob/52535d7ab25322f0c8e19d59c4f39913ea9f297c/scene/resources/material.cpp)
accumulates three weighted texture projections. [Unreal's aligned material functions](https://dev.epicgames.com/documentation/en-us/unreal-engine/texturing-material-functions-in-unreal-engine)
provide planar and three-axis outputs. Groundwork preserves its general blend
and chooses the one-plane program only when uploaded geometry proves it exact.
A first dynamic per-pixel certificate was rejected: all six native diagnostic
cases slowed by roughly 6–13%, despite fewer texture reads. Those original
9,600 samples and captures are retained separately; the compiled variant avoids
that new branch in the general program.

The final diagnostic uses the RTX PRO 5000 Blackwell Generation Laptop GPU,
driver 596.53, at 1920 × 1080 with Debug Layer and DRED. Eight fixed ABBA/BAAB
processes retain all 19,200 measured frames: separate and packed maps, each with
one-, two- and three-axis geometry, 40 warmups and 400 samples per case/process.
Only the one-axis cases bind the specialization (440 observed bindings including
warmup); mixed cases bind it zero times. Materials are resident before timing,
the camera is static, and no sky or shadow pass runs. Raw retired terrain/frame
timestamp edges precede readback transfer. Percentiles use nearest rank.

| Layout / geometry | Terrain p95 old → new (µs) | GPU frame p95 old → new (µs) | Frame p99 old → new (µs) |
| --- | ---: | ---: | ---: |
| Packed / one axis | 56.256 → 54.464 (−3.19%) | 61.120 → 59.360 (−2.88%) | 63.104 → 61.312 (−2.84%) |
| Separate / one axis | 59.936 → 60.320 (+0.64%) | 64.896 → 65.248 (+0.54%) | 66.400 → 67.264 (+1.30%) |
| Packed / two axes | 55.936 → 56.032 | 60.864 → 60.928 | 62.432 → 62.688 |
| Packed / three axes | 55.936 → 56.352 | 60.800 → 61.216 | 62.464 → 62.880 |
| Separate / two axes | 59.840 → 60.032 | 64.800 → 64.864 | 66.368 → 66.464 |
| Separate / three axes | 59.840 → 59.904 | 64.832 → 64.896 | 66.112 → 66.688 |

Packed one-axis terrain/frame p95 improves 3.03%/2.94% in ABBA and 3.46%/2.98%
in BAAB. Every candidate process beats every reference process for that case.
The separate layout has no measured gain; its small overhead is retained.
Mixed fallback frame-p95 variation is at most 0.69%, with the original program
and GPU commands. All samples, maxima and reverse clock/power telemetry are
preserved; there are no exclusions or clock-normalized values. This establishes
a scoped warm packed-material benefit, not a general planet-rendering speedup.
Radial planet normals usually do not qualify. No installed WYU, moving image,
physical display, CPU, upload-time, cold pipeline or full-route result follows.

Validation is **PASSED** for the affected Release builds and seven integrated
CPU/WARP cases without skips. The certificate tests indexed triangles, signed
axes, mixed corners/mapping, absent/noncanonical data and ignored unreferenced
vertices. Replacement and warm-state tests render eligible → mixed → eligible
→ sky → shadow → transformed → eligible on one owner, with specialized binding
counts `1,1,2,2,2,2,3`. Both healthy-device creation failures keep the generic
mapped pipeline and attempt the optional creation only once. All 68 matched
320 × 180 RGBA/depth pairs across WARP/NVIDIA are exact, covering signed axes,
mixed normals, packed/separate maps, fog, emission and mapped PCF shadows.
All 34 integrated WARP captures also match the diagnostic candidate exactly.
Independent code, security and source/readback UI/UX reviews cover the change.

Frozen renderer SHA-256 values are baseline
`CF2CDDEA638F07EEEB1B3FCA70500B831ACF72EEF14948B8F6E2EE669BE78E03` and candidate
`CA6FCB3AB5FD4556D47E42A39ADA99BB6499BE0BC1476F0909F76A0131BE4F7C`.
The reference has the `d82aeda` shader set; its earlier CPU shadow code cannot
run in the unshadowed timing fixture. Before delivery, integration onto
`0ae3be9` incorporates #259's sky preparation, #260's shadow union and #261's
Lookup compute change. Only Lookup compute differs between diagnostic and
integrated GPU resources; it cannot run in these no-sky timings. The added
single-axis program is byte-identical. Integrated shadow readbacks cover the
combined CPU shadow changes. Reproduction scripts and summaries are retained
under local `artifacts/single-axis-material/`, with binaries/raw captures in the
corresponding temporary diagnostic directories. Complete #112/#113 acceptance
and package-consumer qualification remain open.

The local diagnostic archive is
`C:/Users/david.beusing/AppData/Local/Temp/groundwork-single-axis-evidence.zip`,
SHA-256 `68E2089FBA757B136B112E08A4355B59A36E4D5982B06E03038A45C891457C34`.
It includes shared dependencies, frozen variants/test DLLs, raw rejected and
accepted series, captures, integrated receipts, sources and reproduction notes.
It is not a distributable engine package.

## Share projections within the shadow depth union

On a submitted-depth cache miss, `ShadowDepth` previously called the cascade
intersection predicate again after near rejection. Both cascades use the same
light basis: X center/extent projections are now shared, and Y is computed only
if either X interval admits the mesh. Absolute basis vectors and reciprocal
radii are prepared once per invocation. Admitted meshes retain the original
Z projection and min/max reduction order. Inclusive comparisons and NaN
rejection are unchanged. Far X is evaluated even when near would admit, a
tradeoff covered by the near-hit controls. Drawing, cache publication, device
admission, shaders and resource ownership are unchanged; no scratch array,
persistent cache or allocation is added. Exact submitted cache hits already
bypass this scan and receive no benefit from this change.

[Filament's culler](https://github.com/google/filament/blob/main/filament/src/Culler.cpp)
hoists plane coefficients/absolute normals before its batched NEON box loop.
[Godot's inclusive AABB test](https://github.com/godotengine/godot/blob/master/core/math/aabb.h)
rejects axes before later tests. Groundwork combines per-invocation invariant
preparation with lazy axis work in its existing scalar depth union; neither
engine's representation or floating-point comparisons are substituted.

The 3 December CPU diagnostic compares frozen master `d82aeda` with implementation
`9837295`, using .NET 10.0.14 on an Intel Core Ultra 9 285HX, affinity mask 4,
and disabled tiering/ReadyToRun. A normal WARP device and real supported regions
of 1/4/9 meshes are created/uploaded outside timing. The loop directly calls
the production `MeshGeometry.ShadowDepth`; JIT logs confirm this. There is no
copied predicate, fake owner, private upload bypass or native rendering in the
timed loop. Eight fixed ABBA/BAAB processes retain 1,920 samples across 48 cases
(two light bases, three sizes, eight layouts/validity controls). All later arms
reuse the first full arm's calibrated call counts; no samples are excluded.

| Nine meshes, axes basis | ABBA median ns/call, parent → candidate | BAAB median ns/call, parent → candidate |
| --- | ---: | ---: |
| Near hit | 135.15 → 82.10 (−39.25%) | 131.01 → 83.66 (−36.14%) |
| Far only after near X rejection | 231.57 → 80.59 (−65.20%) | 180.49 → 83.67 (−53.64%) |
| Far after near Y rejection | 245.46 → 85.19 (−65.29%) | 231.28 → 87.94 (−61.98%) |
| Both outside X | 190.54 → 28.79 (−84.89%) | 103.07 → 31.88 (−69.07%) |
| Mixed | 175.66 → 68.55 (−60.98%) | 134.06 → 72.14 (−46.19%) |

Oblique-basis BAAB reductions for these cases are 35.11%, 53.84%, 60.91%,
72.40% and 44.95%. Every four-/nine-mesh candidate process median is below every
reference process median within both series, including one-valid/both-invalid
controls. Single-mesh controls are weaker: axes near-hit BAAB is almost flat
(−0.43%); oblique `mixed/1` increases from 17.513 to 18.149 ns (+3.63%, 0.636 ns),
with conservative slowest-candidate/fastest-reference +12.70%. A single-mesh
mixed fixture necessarily has the same layout as its near-hit case. Five
BAAB single-mesh cases lack strict block separation. Full block/sample ranges,
including baseline variation, remain in the archive. These are batch CPU
component throughput results, not per-call latency percentiles, complete
shadow preparation/recording costs, GPU or installed-WYU gains. External system
idleness is not independently established.

All 48 input sets, exact depth results, checksums and 192 untimed single-mesh
edge records match across all eight runs; timed allocations are zero. Only
the renderer differs between the shared dependency fixtures. All 58 embedded
DXIL resources are exact. The affected Release build and two targeted WARP
tests pass without skips, covering near-Y/NaN/invalid rejection followed by
far admission, both-invalid sentinels, boundaries, and existing shadow
direction/split/rebase/replacement readback assertions. These assertions are
not a full parent/candidate image comparison. Independent code/render/methodology
and separate security review pass. Interactive UI/UX is unaffected. Full
#112/#113 and WYU qualification remain open; the package pin is unchanged.

Frozen renderer SHA-256 values are `0412A7E7047214EF71A76802F095FA9F919C62673BC8E01BCF75E3F8A2A37F5A`
and `EB18EEE78AC987FAA087EAE157254FE8D6ACDB9293CB1FD65603484C69A4332B`.
Local `C:/temp/ShadowUnionEvidence.zip` contains both complete fixtures, harness
source/binary, JIT smoke evidence, all eight raw runs, analysis/resource scripts,
fingerprints, implementation patch, parent package manifest and targeted TRX.
Archive SHA-256: `D75D48A0D516F98A091D18E6565A57ABCC39927A18E7685EB3FC0A2F59F743A8`.
Integration onto `765eaa2` retains the measured method and test source unchanged;
its separately reviewed frame-sky preparation does not alter this depth scan.

## Skip fully shadowed PBR direct work

Twilight PBR previously evaluated view normalization and its GGX direct BRDF even
when the final shadow visibility was zero. Terrain-Appearance additionally read
normal/roughness maps whose values affect only that direct term. The existing
`evaluateDirect` condition now excludes exactly zero final visibility. PCF,
receiver derivatives, cascade blending and distance fade still run first;
positive partial visibility keeps the original shading path. Albedo, metallic,
ambient, occlusion, emission and fog retain their calculations. The six shadowed
Twilight PBR pixel programs change; all 52 other shader resources remain exact.
No additional shader variant, resource, draw or public switch is introduced.

The omitted direct expression is finite for admitted inputs: material scalars
are in [0,1], sunlight gains at most four, and the 0.08 roughness floor keeps
the GGX/Smith denominators positive. Consequently its zero-weighted contribution
cannot change the current UNORM output. The predicate deliberately retains the
old path for nonzero values, including anomalous negative/NaN visibility.
Receiver-plane derivatives precede the branch, and mapped reads use explicit
LOD. This is a contribution test, not a change to the shadow filter.

[Filament's directional lighting](https://github.com/google/filament/blob/main/shaders/src/surface_light_directional.fs)
also skips fully occluded lights when the material permits skipping lighting;
its custom surface functions can require different treatment. In contrast,
[Godot's forward lighting](https://github.com/godotengine/godot/blob/master/servers/rendering/renderer_rd/shaders/scene_forward_lights_inc.glsl)
deliberately avoids an attenuation branch for directional lights. That difference
is relevant: awaiting shadow visibility can reduce instruction/texture overlap
on lit pixels, so full-shadow, lit-but-shadow-enabled and mixed-PCF scenes must
be measured separately before claiming a benefit for Groundwork.

The 3 December 2026 diagnostic compares `00558da` with the shader implementation
committed as `b7c0b1f`. The RTX PRO 5000 Blackwell Generation Laptop GPU uses
driver 596.53. Eight isolated native processes run ABBA then BAAB, each with
three 1920 × 1080 scenes, 40 warmups and 400 measured frames per scene. All 9,600
samples are retained. The same test DLL and dependencies are used for both
renderer versions. Fence-retired timestamp edges measure terrain and the GPU
frame before readback transfer. The fixed, front-facing numeric PBR receiver has
nonzero sunlight and an offscreen caster; shadow maps are settled and reused in
measured frames. There is no sky draw or timed material-texture workload.

| Numeric PBR scene | Terrain p95 old → new (µs) | GPU frame p95 old → new (µs) | Frame p99 old → new (µs) |
| --- | ---: | ---: | ---: |
| Full shadow | 46.976 → 34.176 (−27.25%) | 51.968 → 39.072 (−24.82%) | 54.112 → 40.640 (−24.90%) |
| Mixed / PCF edge | 46.656 → 41.184 (−11.73%) | 51.520 → 46.112 (−10.50%) | 53.152 → 47.776 (−10.11%) |
| Lit, shadow-enabled control | 46.336 → 46.656 (+0.69%) | 51.264 → 51.520 (+0.50%) | 53.312 → 53.600 (+0.54%) |

Every full-shadow/mixed candidate process has lower terrain and frame p95 than
every reference process. The lit frame-p95 delta is +1.00% in ABBA and −0.25% in
BAAB; the small pooled overhead is retained. Reverse-run clock/power telemetry
is diagnostic only; no clock normalization or outlier exclusions are applied.
These are static offscreen numeric-PBR GPU measurements, not installed WYU,
moving-image, CPU, texture-path timing or cold shadow-map preparation results.

Validation is **PASSED** for the affected Release builds and targeted WARP/native
readbacks, with zero skips. All 54 matched 320 × 180 RGBA/depth pairs are exact:
numeric PBR and mapped materials on both WARP and NVIDIA, including separate
normal/roughness maps, packed normal-alpha roughness, fog and emission. Each
adapter verifies 42,624 receiver pixels in each numeric full-shadow and lit
scene, plus 151 partially shadowed PCF pixels in the numeric mixed scene. Native material-binding counters
verify the mapped fixtures actually use their resident textures and both shadow
maps. Their correctness evidence does not establish a mapped or fused GPU gain.
The numeric timing routine is unchanged by the later mapped-test addition.
Independent code, security and source/readback UI/UX reviews cover the change.
Physical display, full routes, package-consumer acceptance and complete #112/#113
qualification remain open; no feature defaults or package pins change.

Frozen renderer SHA-256: baseline
`03B1B4C896914BB208F87D85BFC1F773A132E39A26F2A44C63298D1A17CE7164`, candidate
`CF2CDDEA638F07EEEB1B3FCA70500B831ACF72EEF14948B8F6E2EE669BE78E03`.
Local reproduction scripts are under `artifacts/shadowed-pbr-direct/`; raw JSON,
TRX, binaries and captures are retained in the corresponding temporary evidence
directory and diagnostic archive. Those binaries retain their diagnostic build
metadata; the shader source and resource comparison bind the implementation to
the measured program.
The diagnostic archive is
`C:/Users/david.beusing/AppData/Local/Temp/groundwork-shadowed-pbr-direct-evidence.zip`,
SHA-256 `AB2DEB4760DA62BDE650090486F265E1EE9E780F5F348BF6B45C8B62B7FBA36D`.
It includes one shared dependency set, both renderer DLLs, the unchanged numeric
and additional mapped test DLLs, all raw receipts/captures, sources and reproduction
instructions. It is not a distributable engine package.
## Defer unused shadow-axis projections

`MeshGeometry.Intersects` previously projected a bounds center onto all three
shadow axes before checking X and Y. It now computes X first, rejects outside
its inclusive interval, and computes Y only for survivors. Z was unused here;
`ShadowDepth` still computes its depth projection for admitted meshes. Both
depth preparation and shadow drawing use the same predicate. No cache, shader,
resource lifetime, device admission or shadow-map quality changes are involved.
The original dot products and inclusive comparisons remain; negating `<=`
retains rejection of unordered NaN values.

[Godot's inclusive AABB intersection](https://github.com/godotengine/godot/blob/master/core/math/aabb.h)
similarly rejects separate axes early. [Filament's culler](https://github.com/google/filament/blob/main/filament/src/Culler.cpp)
instead batches plane tests for vectorization. Groundwork keeps its existing
scalar traversal and removes unnecessary projections rather than introducing
another bounds representation or speculative SIMD infrastructure.

The 3 December CPU diagnostic compares master `00558da4` with implementation
`d395af16`. An emitted typed traversal calls the actual private production
predicate, without copied math or reflection invocation in the timed loop.
Frozen renderer SHA-256 values are `313B62970FC1C530DCC26BB82A03B21105D8FAE38EF00CF80C0802D8AAFD1591`
and `00EE8068E4AD8F4EE670345127165373272B4C2324C5ADA655A1F1987E601EED`.
Each of eight processes records five samples per case, identical calibrated
traversal counts, .NET 10.0.14, disabled tiering/ReadyToRun and affinity mask 4.

| Bounds layout | Reverse BAAB median ns/predicate, parent → candidate (128 / 1024 meshes) |
| --- | --- |
| Inside | 13.14 → 11.43 (−13.02%) / 13.14 → 11.42 (−13.05%) |
| Outside X | 12.26 → 5.74 (−53.16%) / 12.43 → 5.83 (−53.07%) |
| Outside Y | 13.21 → 11.49 (−13.00%) / 13.31 → 11.50 (−13.63%) |
| Mixed/boundary | 12.94 → 9.35 (−27.75%) / 12.93 → 9.47 (−26.75%) |

Both candidate-process medians are below both baseline-process medians in every
reverse case. The first ABBA overlapped a local test build and was noisy:
inside/1024 and mixed/128 pooled medians regressed 17.80% and 7.93%; one parent
outside-Y sample reached 177.73 ns. All original samples remain in the evidence.
Exactly one predeclared reverse confirmation used the same DLLs and counts,
without another local build. External system idleness is not independently
proven. These are synthetic CPU component costs, including traversal/checksum
overhead, not frame percentiles or a measured WYU/GPU improvement.

All 4,608 per-element decisions and 96 special-value decisions match across
the eight processes; timed allocations are zero. All 58 embedded DXIL resources
are byte-identical. The affected Release build
and two targeted WARP tests pass without skips: analytic inclusive boundaries,
adjacent floats, invalid/NaN cascades, far-cascade admission, plus existing
shadow readback/direction/split/rebase/replacement coverage. Readback assertions
are not a complete parent/candidate image comparison. Independent code/render
and separate security reviews pass; interactive UI/UX is unaffected. No new
WYU package pin, installed build or full-route qualification is claimed.
Local `artifacts/shadow-intersection-work/evidence.zip` preserves both complete
DLL fixtures, harness source/binary, eight raw runs, analysis/resource scripts,
fingerprints, implementation patch, parent package manifest and targeted TRX.
Archive SHA-256: `2956EC9CC2DA8AD57CD3A784123CA7F82A80C79986C9A6257056E430118DF75D`.

## Share primary-frame terrain constants

Atlas damage projection, fusion admission, damage visibility and the eventual
terrain draw recomputed the same perspective matrix, world/view product, fog
payload and normalized sunlight. A lazy stack-local scope now prepares the
160-byte value once per primary `TryRender`, including recording retries.
Only these pure values are shared: resource readiness, bindings, visibility and
submission authorization are still evaluated at their existing points.
The target extent and primary scene are fixed within that call; FollowOn gets
its own scope, and every new frame/target starts fresh. Known full-color reuse
and scene-free frames avoid preparation. A zero-damage result discovered by
projection can still need one preparation. The read-only reference accessor
avoids copying the entire payload at every projection consumer; actual native
root-constant uploads retain their local value.

[Unreal's common view-uniform setup](https://dev.epicgames.com/documentation/unreal-engine/API/Runtime/Engine/FSceneView/SetupCommonViewUniformBufferPara-?lang=en-US)
centralizes shared view parameters. [Cesium's UniformState](https://github.com/CesiumGS/cesium/blob/main/packages/engine/Source/Renderer/UniformState.js)
uses dirty-derived view/model/projection matrices. Groundwork applies the same
reuse principle within one immutable scene snapshot, avoiding a persistent
cache key and cross-frame invalidation protocol.

The 3 December 2026 CPU diagnostic compares base `8104d47` with the final
preparation implementation. Reflection.Emit delegates call the actual private
production methods in frozen renderer DLLs; there is no copied matrix/fog/light
algorithm, native device or reflection invocation in the timed loop. Each
logical frame starts a fresh scope and uses one of 64 varying scenes. Earlier
consumers observe the projection matrix, and the final consumer observes all
40 floats. Two processes run six ABBA or BAAB rounds per consumer count,
one million logical frames per batch, on .NET 10.0.15 with tiering disabled
and process affinity mask 4. All 144 batches and measured checksums are retained;
each has zero measured managed allocations on the calling thread.

| Consumers per logical frame | ABBA median ns, old → new | BAAB median ns, old → new |
| --- | ---: | ---: |
| 1, ordinary-draw control | 67.3455 → 71.2088 (+5.74%) | 67.9095 → 67.1509 (−1.12%) |
| 2 | 86.2353 → 81.77135 (−5.18%) | 85.90875 → 77.9108 (−9.31%) |
| 4, damage/fallback component workload | 129.6333 → 104.5644 (−19.34%) | 130.03775 → 100.2170 (−22.93%) |

Every candidate batch is below every reference batch for two and four consumers
within each series. The single-consumer control has no repeatable benefit,
including a 3.86 ns increase in ABBA. These are isolated component throughput
measurements, including the observation loop, not frame-latency percentiles or
an installed-game speedup. The absolute four-consumer saving is only 25–30 ns.
Neither GPU timing nor complete #112 acceptance follows from this result.

Both processes check 1,024 exact 160-byte constant pairs across four extents,
64 scenes and four consumers. All 58 embedded shader resources are byte-identical.
The affected Release build and six strict-debug WARP cases pass, covering retry
reuse, distinct FollowOn constants/depth, fresh resized frames, scene-free work,
fog/rebase, indexed orbital fusion and damage/fusion visibility separation.
Five existing NVIDIA damage-versus-full-redraw cases also pass without skips,
including sky on/off, fused flat background and clear-only damage paths, after
integration onto the updated master. These are correctness checks, not GPU timings.
Independent code, security and source/readback UI/UX reviews pass. No physical
display, motion, installed WYU, package pin or full-route qualification is claimed.

The final source was integrated onto `a48b0e1` (#255); that change prepares shadow
depth bounds and does not change this pure function or its inputs. Measured DLL
SHA-256 values are recorded in the raw receipts; build metadata and the unrelated
shadow change distinguish the integrated DLL from those frozen binaries.
Local `artifacts/frame-terrain-constants/evidence.zip` preserves the frozen DLLs,
dependency set, harness source/binary, raw receipts, exploratory runs and TRX.
Archive SHA-256: `024827589E7FE1927A5CE5BDF0E883DEFDAF4DA12B3219294634F7D9F92D5F8D`.
The measured baseline renderer is `8F2607F440AC9CFB33F75287E827DF81EC39B8F0AFA35E9B481B669E18B8E52F`,
the candidate `48E81B143A2F8374274CDED9710645160178CE702E7251740FD73061D63E0C47`.
After extraction, run `dotnet bench-build/bin/Bench/release/FrameTerrainBench.dll <absolute extraction root>`
for ABBA, and append `reverse` for BAAB; use a copy to preserve the original receipts.
The accepted reports are `cpu-results-abba.json` and `cpu-results-baab.json`.

## Direct fully sunlit visibility

The Direct integrator evaluated its horizon square root, elevation division and finite-disk smoothstep at every view sample. It now checks once whether all eight samples have full visibility. The certificate is restricted to interior high-sun cameras, outer radius at most 1.125 and nearly unit sun direction. First/last sample positions bound the interval: with `R = outer + 0.0001`, their squared radii must be at most `R²` and their minimum sun projection must exceed `R * (diskSine + 0.00001) + 0.0001`. The norm is convex and projection affine; margins cover rounded interior positions rather than assuming exact floating-point convexity. Even allowing 0.00002 error in projection and radius leaves over 0.000075 projection slack at the largest disk. A nonnegative horizon only increases elevation, so the original filter is exactly one throughout this certified interval.

Certified rays use a dedicated fully lit loop in a separate `Preview.SkySunlit.ps.dxil` permutation. The renderer selects it only for Twilight Direct interior cameras with squared eye radius at least one, outer radius at most 1.125 and eye/sun projection above 0.5. Other Direct views execute the original pixel shader byte-for-byte; Lookup and Atlas keep priority. The GPU still certifies each selected ray, using the original mixed loop if uncertified. Both loops retain identical eight view/four solar samples, density, solar exits, transmission and accumulation. The small loop duplication is intentional; future sampling changes must keep both consistent.

The additional root/PSO pair is created only on first selected use and retained through the existing device-session immutable pipeline cache with independent owner/session COM references. Recoverable OOM/unsupported creation releases the partial pair and falls back to original Direct without retrying every frame. All other failures clean up before propagation. Each recording resets the diagnostic choice, including sky-off and Atlas paths. There are no new draws, textures, dispatches or public switches. One additional root/PSO may remain cached; driver backing and cold preparation/handoff costs are not qualified by the warm GPU measurements.

The [Direct sky session-retention contract](../architecture/package-g-direct-sky-retention-contract.md) specifies complete variant roles, native identity aliasing, diagnostic naming and final release. Mixed Direct variants must not be evaluated using a one-variant object count.

[Bruneton's solar transmittance](https://ebruneton.github.io/precomputed_atmospheric_scattering/atmosphere/functions.glsl.html) includes a finite-disk smoothstep across the horizon. [Hillaire's Unreal reference](https://raw.githubusercontent.com/sebh/UnrealEngineSkyAtmosphere/master/Resources/RenderSkyCommon.hlsl) selects solar work using directional coverage and ground visibility. Groundwork preserves its existing finite-disk approximation and uses only a sufficient saturation certificate; it does not substitute either reference's lighting formula. Unlike the Atlas offset guard, this Direct test runs before the loop and removes repeated horizon work on certified rays.

[Godot's physical sky](https://raw.githubusercontent.com/godotengine/godot/master/scene/resources/3d/sky_material.cpp) caches separate shader variants for optional night texture/debanding; Hillaire exposes compile-time fast-sky options. Groundwork likewise separates this specialization so its extra control flow and static code do not enter the normal Direct program. Two earlier globally applied variants had mixed regressions and are retained as rejected experiments, not pooled into final-candidate results.

The final RTX PRO 5000 Blackwell laptop GPU comparison (driver 32.0.15.9653, 1920 × 1080) uses eight processes in ABBA then predeclared reverse BAAB order. Every process warms 40 frames then measures 400 per phase: **19,200 timed frames**, 1,600 per version/phase, no exclusions. Recorded actual variant selection is true only for Day/Ground/high-sun-limb and false for the ordinary controls. Both orders reproduce Day/Ground gains; every candidate's p95 beats every baseline there. Day draw p95 is 165.344 → 159.488 µs, GPU-frame p95 173.408 → 167.200 µs. Ground is 166.016 → 159.936 µs draw and 176.256 → 170.368 µs frame.

| Phase | Pooled draw p95 | Draw p99 | GPU-frame p95 | GPU-frame p99 |
| --- | ---: | ---: | ---: | ---: |
| Night control | +1.88% | +2.73% | +1.65% | +2.30% |
| Twilight control | -0.03% | +0.32% | +0.03% | +0.43% |
| Day | -3.54% | -3.44% | -3.58% | -3.69% |
| Solar-disk control | +0.08% | +0.21% | +0.26% | +0.30% |
| Ground | -3.66% | -3.71% | -3.34% | -2.66% |
| High-sun limb | -1.90% | -1.81% | -1.55% | -1.42% |

Controls remain observations, not an all-phase gain claim. The byte-identical Night shader changes direction by order: ABBA draw/frame p95 +5.49%/+5.30%, BAAB −2.74%/−1.79%; the cause is unproven. Retained candidate-b high-sun-limb draw/frame p99 is 295.872/318.496 µs, while candidate-c is 163.200/175.264 µs. Day draw maximum increases from 267.552 to 457.984 µs and Ground from 169.728 to 462.816 µs despite improved pooled p99. High-sun-limb maxima are 778.304 µs baseline and 452.640 µs candidate. No worst-case, installed budget, physical-display or moving-image acceptance is claimed.

The final affected Release build validates 58 shaders with zero warnings/errors. The new permutation is byte-identical to the independently audited specialized loop; original Direct, Lookup and legacy are unchanged. The integrated parent `526713d` retains #253's separately verified Parallel Exterior shader change, which these Direct-only fixtures never dispatch. Eleven targeted WARP cases pass without skips: pipeline switching, session handoff/disposal, both recoverable failures, unexpected-error cleanup/retry, sky-off diagnostics, Atlas precedence and existing sky/depth/twilight regressions. All **56 RGBA/depth pairs** (28 per WARP/NVIDIA) match exactly, including a large-disk high-sun oblique limb control. Forward/Up remain orthogonal throughout motion. Fresh independent code review, separate security and source/readback UI/UX reviews, and independent raw-timing audit pass.

Local `artifacts/direct-sunlit-variant/evidence.zip` preserves final sources, binaries, all final raw data and both rejected series (17,600 timed frames separately), SHA-256 `B8F752B35834326EAAE2CAFAE2D4AEF710988313FDD2391954DAF2AB18E2445A`. Final measured renderer SHA-256 is `8F2607F440AC9CFB33F75287E827DF81EC39B8F0AFA35E9B481B669E18B8E52F`; baseline is `D52AE9C6780A198BB21F850142EB9AA2AF2AABDE5B76EC72F5AF58DB60DA749D`, the exact pre-variant Direct behavior from #251. Its missing #252 mesh-frustum and #253 Parallel Exterior changes cannot run in these sky-only fixtures. Installed WYU/package, cold handoff and full #112 qualification remain open.

## Skip empty Direct background composition

Direct Twilight already calculates `needsDepth` from the absence of ground and positive star or disk coverage. The final compositor previously tested only ground, evaluating a luminance dot product, three extinction clamps and four exponentials even when its complete contribution was zero. It now reuses `needsDepth` for that block. Contributors retain the original arithmetic, integration and transmission; derivatives remain earlier and unconditional. Lookup and legacy guards are unchanged. Coverage is nonnegative, validated light/depth inputs are finite and transmission/fade bounded, so the skipped add is zero. Any signed-zero difference stores identically in the existing RGBA8 UNORM output.

[Godot's physical sky](https://raw.githubusercontent.com/godotengine/godot/master/scene/resources/3d/sky_material.cpp) omits optional night-sky texture work when no texture is assigned; [Hillaire's Unreal reference](https://raw.githubusercontent.com/sebh/UnrealEngineSkyAtmosphere/master/Resources/RenderSkyCommon.hlsl) guards solar evaluation by directional coverage and ground visibility. These are comparisons of work selection, not identical transmittance algorithms. Groundwork's Atlas path already conditions background composition on required transmission. Reusing the existing Direct predicate avoids another quality threshold, cache, approximation or feature permutation.

Four isolated 1920 × 1080 ABBA processes on RTX PRO 5000 Blackwell laptop GPU, driver 32.0.15.9653, retain all 8,000 GPU samples, with 40 warmups and 400 moving-eye/camera/sun frames per phase/run. Pooled changes for these runs are:

| Phase | Draw p95 | Draw p99 | GPU-frame p95 | GPU-frame p99 |
| --- | ---: | ---: | ---: | ---: |
| Night | -12.51% | -10.71% | -10.99% | -9.58% |
| Twilight | -2.13% | -0.32% | -2.24% | -1.72% |
| Day | -1.95% | -1.75% | -2.06% | +0.17% |
| Solar disk | -1.81% | -1.65% | -3.12% | -2.10% |
| Ground | -1.66% | -1.94% | -3.13% | -2.78% |

Each candidate's p95 beats each baseline in every phase. Night is the clearest signal: even the slower candidate beats the faster baseline by 8.03% draw and 6.88% GPU-frame p95. The other phases' nearest draw separation is only 0.416–1.024 µs. Baselines A and D differ; the cause is unproven, so pooled magnitudes are not a generalized all-phase guarantee. No samples or outliers were excluded. Candidate solar-disk draw maximum is 261.504 µs versus baseline maximum 167.712 µs despite improved p99; ground maxima are 681.120 µs baseline and 348.128 µs candidate. Day frame p99 increases 0.166%. These data do not establish worst-case latency or installed WYU qualification.

Affected Release builds pass with 57 shader validations and no warnings/errors. DXIL independently confirms that only Direct `Preview.Sky.ps.dxil` changes, all 56 other shaders remain byte-identical, and the original four exponentials/dot execute only in the retained block. All 54 fixed RGBA/depth pairs match exactly (27 each on WARP/NVIDIA), including existing star attenuation, solar coverage, ground, shell and distant-limb cases. The three targeted WARP sky/depth/twilight regressions pass without skips. Independent code/DXIL/raw timing, security and source/readback UI/UX reviews pass. No tests or assertions were changed. Motion, physical display, installed budgets and complete #112 acceptance remain open.

Base is `3329f2c575b93fc9806041fe2f74d3682518910a`. Raw traces, all captures, TRX, fixtures and measured binaries are preserved locally in `artifacts/direct-background-coverage/evidence.zip`, SHA-256 `0634641244D8CEA018163CC3845C3D086DE2126FAF2C912C4896293A33377D62`. Renderer SHA-256: baseline `A5F730891C1E1283DDC14F5C260EC52D7E7CDB4AD309529837A8EE87C544E888`, candidate `D52AE9C6780A198BB21F850142EB9AA2AF2AABDE5B76EC72F5AF58DB60DA749D`. Later build metadata changes do not replace these measured identities.

## Share Direct ray impact between concentric spheres

Compiled Direct Twilight repeated `length(cross(eye, ray))`: once for an inward ground test and again for the atmospheric shell. The distance is independent of sphere radius. Direct now computes it once and supplies it to both intersections. Each radius retains its original factored discriminant, strict tangent rejection, signed stable root, product-of-roots division and sorting. Ground fast exits and integration clipping remain intact. Outward rays already needed this distance for the outer sphere. A separate Direct-only helper keeps the original `Sphere` implementation literal for Lookup, legacy and solar-ray fallback. Integrator samples, phase functions, star/disk work, resources and defaults are unchanged.

[Bruneton](https://ebruneton.github.io/precomputed_atmospheric_scattering/atmosphere/functions.glsl.html) represents concentric atmosphere boundaries using the common radial/view geometry and radius-specific discriminants. [Hillaire's Unreal reference](https://raw.githubusercontent.com/sebh/UnrealEngineSkyAtmosphere/master/Resources/SkyAtmosphereCommon.hlsl) similarly separates ray geometry from sphere radius. Groundwork reuses the common impact without replacing its existing cross-product/factored formulation with their quadratic expressions, preserving the established distant-limb precision rules. DXIL verifies one shared impact square root instead of two on inward non-surface rays; the two radius-dependent root square roots remain. Only `Preview.Sky.ps.dxil` changes among 57 resources.

Four isolated 1920 × 1080 ABBA processes on RTX PRO 5000 Blackwell laptop GPU, driver 32.0.15.9653, retain all 8,000 samples: 40 warmups and 400 moving-eye/camera/sun frames per phase and run. The added raised, downward-looking ground phase measures the removed work: pooled draw p95 167.712 → 167.040 µs (**−0.40%**), GPU-frame p95 177.184 → 176.288 µs (**−0.51%**). Both candidate runs beat both baselines on those two metrics. Ground draw/frame p99 change −0.44%/−0.12%. This supports a modest scoped gain, not a robust improvement in every phase.

| Phase | Pooled draw p95 delta | Pooled draw p99 delta | Pooled GPU-frame p95 delta | Pooled GPU-frame p99 delta |
| --- | ---: | ---: | ---: | ---: |
| Night | -0.94% | -0.41% | -0.51% | -0.14% |
| Twilight | -0.29% | -0.37% | -0.20% | -0.37% |
| Day | -0.19% | -0.08% | -0.02% | -0.25% |
| Solar disk | -0.17% | +0.53% | -0.02% | +0.52% |
| Ground | -0.40% | -0.44% | -0.51% | -0.12% |

No outliers were excluded. Candidate solar-disk draw maxima are 456.800/465.216 µs versus baseline maximum 170.528 µs; candidate-b day peaks at 745.344 µs and baseline-a ground at 474.624 µs. Their cause is unproven, and these timings do not establish worst-case behavior or eliminate stalls. The small other-phase pooled changes are observations rather than dependable per-run gains. Existing #112 installed/default-activation qualification remains open.

The final affected Release build passes with 57 shader validations and no warnings/errors. All 54 WARP/NVIDIA fixed-view RGBA/depth pairs match exactly (27 per adapter), including raised/downward ground rays, near-ground, space miss, 64-radius limb and outer-shell edge. The final four targeted WARP boundary/regression cases pass without skips. Independent code/DXIL/raw-timing, security and source/readback UI/UX reviews pass. No installed gameplay, dynamic-image or physical-display acceptance is claimed.

Baseline shader identity is the `8711f5a` set. Its saved renderer predates the C# mesh-only changes in #246; those paths cannot execute in these sky-only fixtures. Integration of #248 at `f6017ef` also affects mesh visibility only. Both variants use the same newly built test fixture/dependencies. Raw traces, all captures, TRX, fixtures and measured binaries are preserved in local `artifacts/direct-shared-impact/evidence.zip`, SHA-256 `D6805CF42B5D93CF481479882DB242E45F21992FFDD769A55537932F9DADB282`. Measured renderer SHA-256: baseline `A74D9D06E5D333E4E201CAB5AA661E431DC83FAC6AD5EF2F1631CE93EA368C9C`, candidate `C205E0374193901D1C4AFF38E41E36424F949CF5741BABF344FD2261D7E4241A`. Build metadata changes after integration; final shader identity links the delivered code to the measurements.

## Direct solar disk coverage bound

Direct Twilight now rejects zero-coverage solar pixels before evaluating their cross product and disk filter. The component sum of `fwidth(ray)` bounds its Euclidean length, so the conservative cone includes the original antialias support. For positive dot product mu, rejecting `mu <= 1 - bound² - 0.00001` implies `mu² <= mu` and therefore cross-product length squared exceeds the support squared. The slack covers normalized FP32 ray/sun arithmetic; wide bounds reduce to the original positive-dot check. Derivatives remain outside the branch and surviving pixels retain the original smoothstep. Sampling, stars, transmission, resources, Lookup and legacy paths are unchanged.

[Godot's physical sky](https://raw.githubusercontent.com/godotengine/godot/master/scene/resources/3d/sky_material.cpp) uses cosine-domain disk coverage; [Hillaire's Unreal reference](https://raw.githubusercontent.com/sebh/UnrealEngineSkyAtmosphere/master/Resources/RenderSkyCommon.hlsl) guards solar evaluation with a directional dot product. Groundwork retains derivative antialiasing and uses a conservative rejection rather than adopting their disk edges. [HLSL fwidth](https://learn.microsoft.com/en-us/windows/win32/direct3dhlsl/dx-graphics-hlsl-fwidth) and the [D3D arithmetic specification](https://microsoft.github.io/DirectX-Specs/d3d/archive/D3D11_3_FunctionalSpec.htm#22.10.19) support the bound. Compiled DXIL puts both disk square roots inside the new branch. Previously the cross-product square root was already behind the broader positive-dot test, while its cross arithmetic and AA square root preceded that branch; the optimization saves different work on the two rejected hemispheres.

On the RTX PRO 5000 Blackwell laptop GPU, driver 32.0.15.9653, eight isolated 1920 × 1080 processes used ABBA then BAAB, 40 warmups and 400 moving frames per phase/process. All 12,800 samples are retained. Relative pooled GPU timestamp changes are:

| Phase | Draw p95 | Draw p99 | Frame p95 | Frame p99 |
| --- | ---: | ---: | ---: | ---: |
| Night | -3.17% | -3.05% | -2.63% | -2.61% |
| Twilight | -1.50% | -1.24% | -1.38% | -1.10% |
| Day | -0.36% | -0.55% | -0.68% | -0.79% |
| Solar disk | -1.31% | -1.26% | -1.36% | -1.37% |

Each complete series also improves pooled p95/p99 in every phase. Individual candidate-c twilight/day draw p99 reached 156.384/218.976 µs versus baseline-a 124.640/168.864 µs. Other runs at identical inputs do not repeat this pattern; baseline-f also contains day spikes up to 514.304 µs. Their cause is unproven. These results establish a scoped throughput improvement, not elimination of stalls or a worst-case bound. No samples or runs were excluded.

Both adapters pass 21 fixed RGBA/depth poses, including min/max solar radius, frustum-edge sun and min/max FOV: all 42 old/new pairs are byte-identical. Another 40 Direct/Lookup cull captures at radius/FOV extremes are byte-identical. Three targeted WARP regressions pass. Builds validate all 57 shaders; only Direct `Preview.Sky.ps.dxil` changes. Independent code/DXIL, security and source/readback UI/UX reviews cover this ordinary integration. Readback does not establish physical display or moving-image quality. The measurement parent is `f13b5bf`; subsequent integration of `c96038a` changes C# fused visibility preparation only, with shader identity rechecked. Installed WYU/package and complete #112 acceptance remain open.

Local raw runs, TRX, captures and measured old/new renderer binaries are preserved in `artifacts/direct-solar-coverage/evidence.zip`, SHA-256 `E6AD5645B0EC8CC0A944BE6EC1EB360181D3EE26AD09F6A0F50FF5698C9C09CF`. Measured renderer SHA-256: baseline `578ACA565A9BA8AB67A3C71D3D625C102E9AB5B10D8BF91F5E2D4E0681BC306B`, candidate `A74D9D06E5D333E4E201CAB5AA661E431DC83FAC6AD5EF2F1631CE93EA368C9C`. Build metadata changes after integration; shader identity, rather than a new timing claim, links the measured code to the delivered shader.

The workstation replay covers both Far Horizon seeds from surface twilight through ascent, orbit, descent and Continue. The [Package G contract](../architecture/package-g-atmosphere-contract.md) defines the renderer and acceptance limits. Package G consumes the shared clock, canonical camera and local terrain fog from the [Package E handover](package-e-handover.md).

| Input | Tested identity |
| --- | --- |
| Groundwork master | `ec27ba372768085371e14f2cc37d6ffcec322a28`. [Windows CI](https://github.com/DaveBeusing/Groundwork/actions/runs/43469775303) |
| WYU master | `e80e97e7dd9a570a251b1ea6392ab1d0d059c4af`. [Windows CI](https://github.com/DaveBeusing/wyu/actions/runs/43477524089) |
| Groundwork package set | `0.1.0-dev.43469775303.1`. [Immutable archive](https://github.com/DaveBeusing/Groundwork/releases/tag/archive-groundwork-0.1.0-dev.43469775303.1-immutable) |
| Manifest SHA-256 | `287C42229DFA78B146A076890ED8D879C6F5195C047F9C42DB1A834829466CA3` |
| Integrations | [Groundwork #132](https://github.com/DaveBeusing/Groundwork/pull/132) · [WYU #55](https://github.com/DaveBeusing/wyu/pull/55) |

Both repositories were clean at the fetched master commits. Groundwork rebuilt its D3D12 tests from source. WYU used a fresh locked restore from the ten verified packages whose producer commit matches the tested Groundwork master. The verified consumer also ran the nine gameplay tests and the headless and controlled-fault lifecycle tests.

## Windows results

| Seed | Surface clock | First far presentation (flight tick) | Orbit (flight tick) | First near presentation on return (flight tick) | Continued environment tick |
| --- | ---: | ---: | ---: | ---: | ---: |
| 42 | 35500 | 659 | 2640 | 19797 | 56164 |
| 20261111 | 35500 | 543 | 2640 | 19917 | 56164 |

- Both seeds passed on WARP and NVIDIA RTX PRO 5000 Blackwell Generation Laptop GPU with Debug Layer and DRED. The flight route checked twilight, ascent and the far renderer handoff, orbit above the shell, the near renderer on descent, return of local fog, and touchdown. Continue matched the saved sky inputs. Handoff retained the session queue by design. Final settlement reported zero live child objects.
- The integrated desktop run compared 24 matched views on the presented 944 × 501 client surface across the two seeds, two adapters and two renderer handoff directions. Controlled horizon, solar disk and star views used the same eye, tick and projection across each pair. No compared RGB channel differed by more than one code value and the solar centroid stayed within one pixel.
- Eleven focused Groundwork D3D12 tests passed, covering clear fallback, Package E fog, scattering, twilight, seeded stars, limb, terrain occlusion, shell continuity and distant thin-shell hit/tangent/miss. The solar disk centroid stayed at (959.5, 539.5) across the 1920 × 1080 rebase on both adapters. All four DXIL shaders passed deterministic validation.
- With G disabled, the Package E flight regression passed on WARP and NVIDIA, including the edited landing pad, Continue, aborted-flight recovery and pre-install NTFS interruption.

## Reproduction and remaining qualification

### Reuse published shadow depth bounds

Cached shadow maps previously still scanned every packed mesh to reconstruct
their shared depth range before determining that both maps were cached.
`PrepareShadows` now reuses the already padded minimum and inverse depth when
the immutable mesh reference, light basis and both fitted cascades exactly match
the submitted keys. Both cascades must be valid and their stored depth ranges
must agree. Every other case retains the existing scan and key calculation.
Publication still follows successful execution/signaling; rejected recordings,
mesh disposal/replacement and shadow-resource release retain invalidation.
No additional cache, shader, GPU resource or per-frame allocation is introduced.

[Unreal's conventional shadow-map cache](https://dev.epicgames.com/documentation/en-us/unreal-engine/movable-light-mobility-in-unreal-engine#shadowmapcaching)
reuses work for unchanged geometry and lights; [Cesium's shadow state](https://github.com/CesiumGS/cesium/blob/main/packages/engine/Source/Scene/ShadowMap.js)
tracks light cameras, cascades and update state. Groundwork applies conditional
reuse to CPU depth metadata using its existing submitted two-cascade keys.

The comparison uses base `8104d4785f5f90463237d100ac5337328624a402` and
the implementation committed as `25b5d253084a2538bbf7ed5b35d1d1f4c8f419b2`.
An emitted typed loop calls the **actual private `PrepareShadows` method**;
WARP device initialization and initial map publication happen outside timing.
The timed loop has no rendering/submission, reflection invocation or boxing.
All arms pin the same public `Groundwork.Rendering.dll`; the requested parent
or candidate renderer is loaded separately. Actual loaded paths/hashes are in
each result, independently of the fixture inventory. Builds retain base-version
metadata. All 58 shader binaries are identical across the two renderer builds.

Twenty-one cases cover 2/9/97 meshes, unchanged and subtexel-snapped views,
changed light/projection, absent keys and each disabled cascade. The initial
unrestricted ABBA series had large process variation. One predefined ABBA
confirmation pins every process to affinity mask `4`, using the same DLLs and
original iteration counts, .NET 10.0.15, TieredCompilation/ReadyToRun disabled,
200 ms warmups and three retained timing batches per case. Counts were calibrated
on the parent toward 200 ms; candidate batches naturally finish sooner on hits.

| Cached preparation | Parent A → Candidate B (ns/call) | Parent D → Candidate C (ns/call) | Paired reduction |
| --- | ---: | ---: | ---: |
| 2 meshes, unchanged | 128.98 → 84.02 | 125.26 → 81.32 | 34.86–35.08% |
| 9 meshes, unchanged | 242.49 → 79.53 | 236.88 → 83.97 | 64.55–67.20% |
| 97 meshes, unchanged | 1748.61 → 79.67 | 1879.14 → 80.74 | 95.44–95.70% |

Subtexel hits repeat these savings. All 21 returned key/constant/kind
fingerprints agree across arms; all 504 timed samples across both series have
zero measured managed allocations. These are medians of batch-mean CPU
preparation times, not individual-call p99, complete recording/frame times or
installed WYU qualification. Savings apply to cache hits; changing light or
fits keeps the original scan. Miss cost is not claimed unchanged: the fixed
series' 9-mesh fit control adds 1.74/12.10 ns (+0.72/+5.12%). The first candidate
process has retained 97-mesh fit/near-disabled/far-disabled increases of
19.43/20.10/11.98%, while the reverse pair is approximately flat. The initial
series and every control/spike remain available; no samples are excluded.

The extended WARP readback passes cache counters, light/cascade changes, rebase,
mesh replacement, rejection/invalidation and exact full-frame color/depth
recovery. Repeated single-cascade cases still scan. Release builds pass; zero
debug errors/corruption/live child objects are recorded. The local diagnostic
archive `artifacts/shadow-depth-reuse/evidence.zip` contains both renderer sets,
the actual shared dependency, harness binary/source, both raw series and TRX;
SHA-256 `AB9FA564FA0ECB27764B9329564F08E11C8AB25BD81F9FD6034B9465813EA8E9`.
After extraction, set `DOTNET_TieredCompilation=0`, `DOTNET_ReadyToRun=0` and
`GROUNDWORK_SHADOW_BENCH_AFFINITY=4`, then run
`dotnet bench/bin/Release/net10.0/ShadowBench.dll --renderer <absolute renderer/parent-or-candidate/Groundwork.Rendering.D3D12.dll> --output <fresh JSON> --samples 3 --target-ms 200 --warm-ms 200 --counts <absolute parent-a.json>`
in alternating processes. This is diagnostic evidence, not a shipping package.

### Defer frustum error work until a negative distance

The CPU mesh-frustum predicate previously calculated its rounding allowance for
every visited plane. A nonnegative support-point distance cannot be less than
the negative allowance: the allowance is positive or NaN. The predicate now
calculates it only for finite negative distances, preserving the original
expression, strict rejection comparison and conservative margins there.
Signed zero, nonfinite distances and ambiguous/nonfinite allowances still keep
the mesh eligible. Full/damage visibility, fusion admission and drawing use the
same helper, with no additional state, allocation or shader changes.

[Cesium's plane classification](https://github.com/CesiumGS/cesium/blob/main/packages/engine/Source/Core/AxisAlignedBoundingBox.js)
and [Godot's convex-box tests](https://github.com/godotengine/godot/blob/master/core/math/aabb.h)
also classify boxes from signed plane/support distances. Groundwork retains its
extra floating-point allowance and avoids computing it when it cannot affect
the result, rather than changing the box representation or precision model.

On base `e0edeb3ecd9b4617e21d738a8f2d873f6f66eb9e`, a CPU-only harness
uses Reflection.Emit once to construct a direct-call loop around the **actual
private production predicate** in each renderer DLL. No predicate copy, GPU
device or reflection invocation occurs inside the measured loop. Four processes
run Parent–Candidate–Candidate–Parent, with 256 varying meshes per case, three
samples targeting one second each, and TieredCompilation/ReadyToRun disabled.
All seven per-mesh classification fingerprints and every timed checksum match.

| Predicate case | Parent A → Candidate B (ns/call) | Parent D → Candidate C (ns/call) | Paired reduction |
| --- | ---: | ---: | ---: |
| Inside-heavy | 23.856 → 11.511 | 26.592 → 16.293 | 38.73–51.75% |
| Outside-heavy | 14.595 → 9.523 | 17.008 → 10.948 | 34.75–35.63% |
| Intersecting / negative margin | 18.033 → 10.441 | 17.858 → 10.447 | 41.50–42.10% |

These are warmed production-predicate throughput measurements on .NET 10.0.15,
not integrated recording, frame latency or installed WYU qualification. All
samples and process variance are retained; no clock normalization or exclusions
are applied. Raw results, classification bytes, DLL hashes, the summary and the
reproduction harness are in `artifacts/frustum-error-work/`. The measured builds
retain base-version metadata; the candidate predicate is the implementation
committed as `ee706089662bcf8cf6573cf836b65d07a73e68e0`.

The local `artifacts/frustum-error-work/evidence.zip` archive includes both
measured renderer dependency sets, the harness binary/source and raw evidence;
SHA-256 `6B404C90C72E71175A0911C7B86D58B01D4A6ED093A6E8DAE2FA368C10B99182`.
It is a diagnostic archive, not a shipping package. After extraction, set
`DOTNET_TieredCompilation=0` and `DOTNET_ReadyToRun=0`, then run
`dotnet harness/FrustumBench.dll --renderer <absolute renderer/parent-or-candidate/Groundwork.Rendering.D3D12.dll> --output <fresh absolute JSON> --target-ms 1000 --samples 3`
in alternating processes. The measured candidate DLL SHA-256 is
`587285D77CD1E3A851D48C75804759CD23B4FE659A9702A399F27DBEF8092F21`;
the parent is `F0D3B2F5EB114B8D75EE1C219FF91A6A4416B014734C0D8C512007F80E9FAF2B`.

Seven targeted WARP cases pass, including eleven explicit zero/error-boundary/
nonfinite conditions through real fusion admission, plus clipping, camera
changes, marker visibility, damage fallback, rebase and packing-failure custody.
The affected Release build succeeds. Earlier compute-visibility-guard and
solar-width candidates were rejected for mixed/regressed GPU timings; their raw
results remain separate in `artifacts/compute-solar-visibility/` and
`artifacts/interior-solar-width/`. No changes from those candidates are delivered.

### Prepare immutable mesh visibility bounds during upload

`PackMesh` now prepares the frustum error magnitude and validated orbital bounds
once from the exact translated positions being uploaded. Frustum, damage and
fusion tests reuse that magnitude; horizon tests reuse the bounds rather than
revalidating the same two extrema on every visit. Camera-dependent planes and
the shell/camera horizon certificate remain recording-local. Replacement and
rebase create new packed geometry and therefore new bounds. Invalid bounds
remain fail-open, and the final orbital marker keeps its existing exemption.

The original minimum/maximum fields remain separate because the existing bounds
factory adds zero, which can change signed zero. The same expressions now run
at upload time; plane distances, rounding margins and shadow bounds are unchanged.
The tradeoff is 44 bytes of additional field payload per packed mesh, plus any
runtime padding, including prop asset meshes. A fixed orbital region contains
97 packed meshes; prop streams contain at most 96 asset meshes. This adds no GPU
resource, draw, upload or per-frame allocation.

[Cesium separates bounding-volume construction](https://cesium.com/learn/cesiumjs/ref-doc/BoundingSphere.html)
from [current-view visibility queries](https://cesium.com/learn/cesiumjs/ref-doc/CullingVolume.html);
[Unreal's primitive scene proxy](https://dev.epicgames.com/documentation/unreal-engine/API/Runtime/Engine/FPrimitiveSceneProxy?application_version=5.8)
also retains primitive bounds. Groundwork follows that lifetime separation while
retaining its existing conservative box tests and numerical safeguards.

On base `8711f5a1a1d0928414d4178c9ae12d260df5c85c`, the affected Release
build validates all 57 shaders. Six targeted WARP cases pass with no skips:
translated meshes and clip intersection, camera-matrix changes, failed private
mesh packing, visible/hidden orbital markers, damage-host fallback and fog rebase.
Raw execution evidence is in `artifacts/packed-visibility-bounds/`. This removes
repeated CPU work; it does not establish a timing gain or installed #112/#212
qualification. Feature defaults and shader code are unchanged.

### Share visibility preparation within a fused recording

Fused admission (`FindFusionBatch`) and its following mesh draw previously each
extracted the same clip planes and prepared the same optional orbital horizon.
For fixed orbital geometry, horizon preparation includes inverse-view recovery,
near-corner distances and the conservative shell certificate.

`TryDrawFusedTerrainSky` now prepares one stack-backed visibility context and
passes it synchronously through admission and drawing. The full frustum and
optional damage planes stay separate: a damage-host fallback searches the full
frustum and resets its skip receipt, while drawing keeps the original scissor
visibility. Standalone entrypoints still prepare their own context. Earlier
damage admission and shadow passes remain independent. A readonly ref struct
prevents retaining the stack spans in an owner or queued submission; each new
recording, camera, extent and mesh revision gets fresh inputs.

This follows the separation of per-view culling data from object tests in
[Unreal's FSceneView/FConvexVolume](https://dev.epicgames.com/documentation/unreal-engine/API/Runtime/Engine/FSceneView?application_version=5.8)
and [Cesium's CullingVolume](https://cesium.com/learn/cesiumjs/ref-doc/CullingVolume.html)
and [camera-dependent horizon occluder](https://cesium.com/learn/cesiumjs/ref-doc/EllipsoidalOccluder.html).
Groundwork keeps its existing plane arithmetic, numerical margins, shell proof
and marker exclusion. Only duplicate preparation is removed; no visibility
results or frame-to-frame cache are introduced.

On base `f13b5bfaa46281c0ee79aeaadc0b49392fa6269e`, the affected Release build
and 57 shader validations pass without warnings/errors. Five strict-debug WARP
cases pass: both index widths, visible/hidden orbital markers and the indexed
damage-host fallback. Counters verify one preparation for a successful fused
admission/draw pair, replacing the former two. Hardware fixtures additionally
check this count with materials, shadows, changed extents and actual sky output.
Raw execution evidence is kept in `artifacts/visibility-context/` and the PR.
This is a CPU work-elimination claim, not installed CPU/GPU timing or full #112
qualification. Shaders, GPU command selection and feature defaults are unchanged.

### Prepare the standalone graphics root only on demand

After #241/#242 separated graphics PSOs, common Prefilter preparation still
acquired their graphics root signature on pure Fused owners. The common cache
now contains only one compute root and two compute PSOs. A separate one-object
session cache supplies the standalone graphics root before either full-rate or
adaptive graphics preparation. Fused draws retain their own terrain root.

This follows the actual-path dependency selection discussed in
[Unreal PSO precaching](https://dev.epicgames.com/documentation/en-us/unreal-engine/pso-precaching-for-unreal-engine)
and [Godot pipeline preparation](https://docs.godotengine.org/en/stable/tutorials/performance/pipeline_compilations.html).
Preparing the standalone root eagerly avoids its first-use cost, but retains an
unused native object on pure Fused owners. The selected split removes that
acquisition while preserving complete device-scoped caches for later draws.
First standalone use can still create the root. No installed timing or native
driver-memory saving is claimed.

Optional root OOM/unsupported/invalid-argument failures select Solar without
discarding compute or VRS resources and do not retry native preparation every
frame. Other failures propagate after cleanup. Eight strict-debug WARP cases
pass on base `1b7dfa2d33808b73c7f5ac35d6c13b328010c6ee`, covering root failure,
exact Solar fallback, recovery on a later owner, shared root/pipeline identity
and final native release. Hardware fixtures additionally assert that Fused does
not acquire this root and that a later standalone draw does. Raw results are
tracked under `artifacts/graphics-root/`; execution evidence is recorded in the PR.
The shader ABI, algorithms, sampling and feature defaults remain unchanged.

### Separate VRS classification from standalone graphics

After #241 removed unused full-rate PSOs, Fused owners still acquired the two
adaptive standalone PSOs during rate-image initialization. Fused draws need the
classifier and rate image but bind their own terrain graphics pipelines. The
session now keeps the classifier root/compute pair separately from the two
single-draw graphics PSOs and the split-draw fine root/four graphics PSOs.
Debug diagnostics classify each group's actual root/PSO entries.

Standalone graphics are prepared only when selected, before chart commands.
Their optional OOM/unsupported/invalid-argument failure releases the partial
graphics group and selects full-rate Prefilter. It preserves the classifier,
rate image and submitted cache keys, which earlier Fused work may still use.
Device-removal and other failures propagate after graphics cleanup. Split-draw
mesh correction remains optional and is prepared after its fine-tile root.

As in [Unreal's used-versus-precached PSO tracking](https://dev.epicgames.com/documentation/en-us/unreal-engine/pso-precaching-for-unreal-engine)
and [Godot's feature-dependent pipeline preparation](https://docs.godotengine.org/en/stable/tutorials/performance/pipeline_compilations.html),
pipeline demand must follow the actual rendering path. Here the compute classifier
remains ready for Fused while unused standalone graphics are deferred. A later
standalone draw can incur first-use preparation; subsequent owners reuse the
complete cached graphics groups. No shader, sampling, quality or default changes
are needed. Pure Fused owners no longer acquire the two adaptive graphics PSOs;
this is not an installed timing or driver-memory qualification claim.

On base `1100a5c39d8d1179ca4abf8a8c00ee1c3bee0acb`, the affected Release build
and 57 shader validations pass without warnings/errors. Ten strict-debug native
WARP/NVIDIA cases and one session ownership probe pass with no skips. They cover
Fused-to-standalone-to-Fused transitions at a VRS-compatible extent, both partial
graphics failures, rejected recording, stable classifier/image identities, fused
material/shadow readbacks, split-draw reuse, WARP full-rate fallback and final
zero native child objects. Raw results are in `artifacts/rate-graphics/`.

### Prepare full-rate Prefilter graphics only when selected

After #239 separated Solar drawing from Atlas storage, the Prefilter setup still
acquired two full-rate graphics PSOs for every owner. Fused draws bind terrain
PSOs and adaptive draws bind their VRS variants, so neither uses that pair.
The shared Prefilter cache now contains only its two roots and two compute
PSOs. A separate complete graphics pair is acquired only for a standalone
full-rate draw, before recording chart work. Both roots remain prepared because
the adaptive graphics variants use the graphics root.

This extends dependency-based preparation, following the distinction between
required and merely cached PSOs in [Unreal PSO precaching](https://dev.epicgames.com/documentation/en-us/unreal-engine/pso-precaching-for-unreal-engine)
and the feature-dependent preparation described by [Godot pipeline compilation](https://docs.godotengine.org/en/stable/tutorials/performance/pipeline_compilations.html).
Preparing the unused pair earlier would retain first-use protection at the cost
of two PSOs on owners that never draw full-rate. The selected split avoids that
cost while retaining existing compute/adaptive preparation and session reuse.
A first actual full-rate draw may still create its graphics pair.

Optional OOM/unsupported graphics failures release the partial pair and select
the existing Solar path without recording a chart dispatch or discarding
compute/storage. Other failures propagate after partial-pair cleanup. Separate
session sets retain complete object groups and preserve Debug Layer object kinds.
Native checks cover owner handoff, partial failure, actual NVIDIA adaptive
drawing followed by a full-rate extent change, and fused terrain/material/shadow
readbacks with zero full-rate Prefilter handles. This removes two unused PSOs
from adaptive/fused owners; it is not an installed timing, driver-memory or
production-qualification claim. The rendering shaders and feature defaults are
unchanged by this split.

On integration base `ede8c3d921358cab03e5a0abb2c849535e197c5c` (including
#240), the affected Release build and all 57 shader validations pass with zero
warnings/errors. Eleven strict-debug native WARP/NVIDIA cases pass with no skips:
three WARP pair-lifetime/failure cases, one NVIDIA adaptive-to-full-rate case,
two existing Solar/Prefilter fallback cases and five fused material/shadow cases
from surface to exterior. Raw results are in
`artifacts/prefilter-graphics/integrated-prefilter.trx`.

### Prepare Solar pipelines only for table-only draws

Atlas storage acquisition previously also prepared the Solar root signature and
graphics PSO. Neither the prefiltered nor fused path binds these objects. The
selected solution separates shared storage from draw preparation: cold uploads
and ready storage borrowing do not acquire Solar objects; the table-only draw
prepares or borrows its session-cached pair immediately before binding it.
An owner reuses its acquired pair on later draws.

Optional out-of-memory or unsupported-pipeline failures release partial Solar
objects and select Direct without discarding the shared Atlas. A later
prefilter owner can still borrow that storage. Failed Solar preparation cannot
publish a successful Atlas draw; device-removal and other failures propagate.

This applies dependency-based preparation, consistent with the separation of
needed PSOs and cached variants in [Unreal PSO precaching](https://dev.epicgames.com/documentation/en-us/unreal-engine/pso-precaching-for-unreal-engine)
and the first-use/precompilation tradeoff in [Godot pipeline compilation](https://docs.godotengine.org/en/stable/tutorials/performance/pipeline_compilations.html).
Unlike broad prewarming, deferring this unused variant removes its preparation
from Prefilter/Fused owners entirely. A first actual table-only draw may still
compile it; no installed handoff or GPU-time improvement is claimed.

Targeted native checks cover cold uploads, ready Prefilter versus table-only
selection, repeated draws, exact Direct fallback RGBA/depth, session reuse,
partial-root cleanup after injected OOM/unsupported errors, reuse of the same
Atlas resources by a subsequent Prefilter owner, and final Debug Layer teardown.
This closes the redundant Solar preparation implementation item within #112;
the issue's installed reference and production qualification remain open.

### Standalone Atlas pipeline selection

`GpuDevice.DrawSky` previously prepared the Direct root signature and pipeline before selecting the ready Atlas path. Atlas then bound its own pipeline, leaving the Direct objects unused for that draw. The selected implementation prepares the Direct pipeline only when drawing the Direct fallback. Lookup prepares its required objects before its compute dispatch. Existing session caches and resource retirement continue to own the resulting objects.

The design follows dependency-based pipeline selection. Unreal's PSO documentation describes collecting variants needed by a component and retaining cached pipelines; Godot documents the cost of first-use compilation and the importance of deliberate precompilation. Here, removing an unused fallback acquisition reduces work on ready Atlas owners. A first actual Direct fallback still prepares the required pipeline, so this change makes no guaranteed latency claim for that first fallback. [Unreal PSO precaching](https://dev.epicgames.com/documentation/en-us/unreal-engine/pso-precaching-for-unreal-engine) · [Godot pipeline compilation](https://docs.godotengine.org/en/stable/tutorials/performance/pipeline_compilations.html)

The acceptance checks bind the optimization to actual native objects and output: a ready Atlas draw avoids Direct setup, an unsupported optical profile prepares the fallback, and accepted output and teardown remain correct. This implementation addresses redundant owner preparation under #112; the issue's complete shader-time and installed memory qualification remains open.

### Optical decode cache dependencies

The interior prefilter stores decoded scattering rows separately from its screen-space chart. `SkyAtlasPrefilterCS` derives those rows from the eye and solar coordinates produced by `SkyScatteringAtlasVS`. The optional lower fallback slab builds rays from the radial and solar basis. Neither computation reads the camera projection, viewport height or star seed. Previously the decode key retained those unrelated fields, causing repeated decoding after zoom, aspect, viewport or star changes.

`SamePrefilterDecodeInputs` now removes the entire forward/projection and right/aspect vectors, camera-up XYZ, star seed and viewport height from its comparison. It preserves the solar angular radius in camera-up W, eye, sun, optical parameters and fallback flags. The full chart and VRS comparisons retain every input. An accepted projection-only update therefore rebuilds the screen-dependent work while reusing resident optical rows. Rejected recordings cannot publish a new key, and returning from an exterior chart still rebuilds the interior rows that exterior rendering may have cleared.

Unreal's atmosphere reference separates transmittance and Sky-View LUT parameterizations by height and ray/light angles. Godot separately tracks changes which require updating its cached sky radiance. These support dependency-based caching; the exact excluded fields here follow the Groundwork shader dependency audit. [Unreal atmosphere reference](https://raw.githubusercontent.com/sebh/UnrealEngineSkyAtmosphere/master/Resources/RenderSkyCommon.hlsl) · [Godot sky cache updates](https://docs.godotengine.org/en/stable/tutorials/shaders/shader_reference/sky_shader.html) · [Bruneton optical parameterization](https://ebruneton.github.io/precomputed_atmospheric_scattering/atmosphere/functions.glsl.html)

Qualification checks require actual decode-reuse and full-dispatch counters, projection/viewport/star changes, rejected submissions, optical invalidation and exact rendered color/depth against rebuilt rows. This saves lower-row decoding when only excluded inputs change. Moving-eye and moving-sun performance and the complete installed #112 budgets require their existing separate qualification.

Targeted validation passed with 57 shader validations and zero Release build warnings/errors. Five strict-debug serial-prefilter checks and two strict-debug air-only checks passed with no skips. The four screen/seed perturbations matched rebuilt RGBA and depth bit-for-bit. Fused fallback-slab dependencies were audited in source; these standalone fixtures do not execute that slab.

### Specialize interior chart optical constants

Both callers of `BindSkyAtlasPrefilter` already require `IsSolarTableProfile`. The two interior compute shaders now use the same fixed optical constants and bounded density expressions as fused graphics. Camera, sun direction and permitted haze remain variable. The 112 m shell bounds the Rayleigh/aerosol exponents by 2.8/8; the removed cap at 80 cannot contribute. The existing root layout, profile/device guards, sample counts, accumulation order, resources and feature defaults remain unchanged. Other profiles and exterior compute keep their original code.

Unreal's atmosphere implementation separates work by path and reuses optical lookup tables; Godot exposes explicit sky-pass selectors. The applicable principle here is specializing only work covered by an existing admission contract, rather than reducing sampling quality. [Unreal atmosphere reference](https://github.com/sebh/UnrealEngineSkyAtmosphere/blob/master/Resources/RenderSkyRayMarching.hlsl) · [Godot sky passes](https://docs.godotengine.org/en/4.2/tutorials/shaders/shader_reference/sky_shader.html).

The 3 December 2026 diagnostic compares `8711f5a1a1d0928414d4178c9ae12d260df5c85c` with code commit `77c45df24279ea41b5afaa9a73c56a283a0cf2eb`. Renderer SHA-256 values are `EF09824E280D8AC4E00B7FDAB415AF22B2EB87BBE1A35F0854A524DB9E9846B1` before and `6E84E9799DB733F8F58263DFF2C64F9B8103E3984DAB03700450CD4F427FAD3A` after. On the RTX PRO 5000 Blackwell Generation Laptop GPU, driver `32.0.15.9653`, the existing strict-debug/DRED fused timing fixture ran at 1920 × 1080 with moving eye/yaw, fixed sun per phase and equal VRS. Process ABBA and a predeclared reverse BAAB confirmation each retain 38,400 measured samples: 40 warmups and 400 measured frames per internal block, four blocks per version/condition. Values below are medians of block quantiles, not pooled quantiles.

| Series / Surface Air-only style | Chart p95 before → after (µs) | Frame p95 change | Frame p99 change |
| --- | ---: | ---: | ---: |
| ABBA / Color | 14.432 → 13.312 (−7.76%) | +0.85% | +2.51% |
| ABBA / Shadow | 14.400 → 13.264 (−7.89%) | −3.92% | −3.91% |
| BAAB / Color | 14.496 → 14.064 (−2.98%) | −1.60% | −1.11% |
| BAAB / Shadow | 14.880 → 14.240 (−4.30%) | 0.00% | +0.56% |

This establishes a scoped Surface Air-only chart improvement, strongest for Color; it does not establish a repeated total-frame or installed-WYU budget gain. The first series is substantially driven by its first candidate process. Byte-identical exterior controls also vary: frame p95 −2.27…−0.08% in ABBA and −0.84…+3.35% in BAAB. BAAB ascent Air-requested Color frame p95/p99 increase by 2.71/4.88%. Read-only 200 ms clock/power telemetry in BAAB shows differing clock mixes and cannot resolve individual dispatch frequency; no clock normalization or frame exclusion is applied. The original ABBA A2 exported complete timings but failed its process-exit check. It remains separate; only its fresh successful replacement enters the primary comparison. Raw samples, launch/cleanup results, both summaries and telemetry are retained locally under `C:/temp/WyuInteriorChartDensityBenchmarks`.

Both affected builds pass all 57 shader validations. Only the two interior compute shaders change: static IR instructions fall from 5304/2572 to 4797/2389, with identical bindings and barrier counts. Twelve native image cases pass per version, without skips. Of 43 captured RGBA/depth pairs, 27 are bit-identical; the other 16 differ in 412 sky pixels by at most one RGB code value, within the existing tolerance. All terrain RGBA, alpha and depth are exact. After the CPU-bounds integration from #248, all 57 shader blobs and all captured image/depth bytes match the measured candidate; twelve integrated image cases and native chart reuse pass. Targeted invalid-input and WARP decode-reuse tests also pass. Independent code, security and source/render-data reviews found no blocking correctness findings; no live gameplay or physical-display assessment is claimed. Full #112/#42 qualification remains open.

### Skip certified empty exterior groups

The parallel exterior chart still executed its shared-memory reductions and ten synchronization sites when every ray in a group missed the atmosphere. It now rejects such work before any shared-memory access. A common separating plane outside the expanded atmosphere cone covers the group's affine 8 × 4 footprint, including halo knots and cell centers. The existing per-cell star, solar-disk and VRS certificate still decides the exact 20/0 classification; zero scattering and the padding-row clear are preserved. The predicate uses only camera constants and `GroupID`, so every lane takes the same branch. The normal path retains every barrier. Finite-radius and existing projection-amplification guards decline uncertain cases. A cheap facing test keeps planet-facing and tangent views on the original path, avoiding the first prototype's measured limb overhead.

Unreal's atmosphere reference rejects missing ray/atmosphere intervals before integration. FidelityFX uses tile classification to select expensive ray work. Those approaches motivated this conservative group certificate inside the existing dispatch. Microsoft's group-barrier rule requires uniform control flow, which is independently checked in the compiled shader here. Existing samples, resources, device checks and ownership are unchanged. [Unreal atmosphere](https://github.com/sebh/UnrealEngineSkyAtmosphere/blob/master/Resources/RenderSkyRayMarching.hlsl) · [FidelityFX tile classification](https://gpuopen.com/manuals/fidelityfx_sdk/techniques/stochastic-screen-space-reflections/) · [HLSL group barriers](https://learn.microsoft.com/en-us/windows/win32/direct3dhlsl/groupmemorybarrierwithgroupsync).

The 3 December 2026 diagnostic compares `e0edeb3ecd9b4617e21d738a8f2d873f6f66eb9e` with code `6c04b01a8f43b4b1e50c03b9511c8ddeed3de307`. Renderer SHA-256 values are `0A4F8A012E93A7FE2617BDEC727CF35A4360A765BF985806D876DB1FE286046A` before and `53B00F9F2414CE1CF64B521D9795629521405E2BAF98B5F6DD56764C0E76B2F6` after. The existing focused `NvidiaParallelSkySpaceCollects1080pDrawTimings` fixture uses `GROUNDWORK_SKY_PARALLEL_TIMING=1`, fixed phase suns and moving eye/yaw at 1920 × 1080 on the RTX PRO 5000 Blackwell Generation Laptop GPU, driver `32.0.15.9653`, with Debug Layer, DRED and equal VRS. Four process runs in before/after/after/before order retain all 12,800 measured samples. Each condition/version has four 400-frame blocks after 40 warmups per block. The following are medians of block quantiles, not pooled quantiles.

| View / kernel | Chart p95 before → after (µs) | Frame p95 before → after (µs) | Frame p99 before → after (µs) |
| --- | ---: | ---: | ---: |
| Space / parallel | 8.768 → 6.272 (−28.47%) | 32.496 → 31.552 (−2.90%) | 33.088 → 32.112 (−2.95%) |
| Limb / parallel | 12.976 → 13.120 (+1.11%) | 60.032 → 60.368 (+0.56%) | 61.568 → 62.224 (+1.07%) |
| Space / unchanged serial control | 3.168 → 3.440 (+8.59%) | 44.704 → 46.128 (+3.19%) | 45.600 → 47.152 (+3.40%) |
| Limb / unchanged serial control | 17.952 → 17.600 (−1.96%) | 76.144 → 75.488 (−0.86%) | 77.616 → 77.616 (0.00%) |

Every candidate Space-chart block has lower p95 than every baseline block: 6.080–6.496 versus 8.736–8.800 µs. Its chart p99 improves 28.26%. Space frame blocks overlap, so the aggregate frame improvement is weaker evidence than the repeated chart saving. Read-only 200 ms clock/power telemetry records different P0/P1/P2 mixes; the candidate chart remains faster in every block, while unchanged serial, VRS and draw work also varies. No clock normalization or frame exclusion is applied. These are offscreen component results, not installed WYU, Present, CPU or milestone qualification. Raw launches, cleanup receipts, samples, comparison and telemetry remain under `C:/temp/WyuEmptyExteriorGroupsFacingBenchmarks`.

Validation: the affected Release builds pass all 57 shader validations without warnings/errors. Only `Preview.SkyParallelExterior.cs.dxil` changes; 56 shaders, bindings and the 160-byte constant layout are identical. Compiled control flow verifies the uniform predicate, zero fast-path shared accesses/barriers and all ten normal-path barriers. Seven native candidate cases pass without skips; all 63 captured RGBA/depth pairs match the retained baseline byte-for-byte, including 24 at 1920 × 1080, mapped terrain/shadows and 1916 × 1076 partial tiles. Four targeted WARP cases cover normal residency, an outward 321 × 181 view, wide FOV and large aspect ratio. Independent code/numerical, security and source/render-data reviews pass. The original unrestricted group certificate and constant-folding experiments remain rejected with their raw evidence. Full #112/#42 qualification stays open.

### Bounded fused atmosphere densities

The fused interior fallback uses the exact profile admitted by `IsSolarTableProfile`: normalized outer radius `4208/4096`, Rayleigh height 40 m and aerosol height 14 m. Its clipped view samples and four positive Gauss nodes stay below the outer shell within roundoff, with a large margin below a normalized radius of 1.03. Finite-disk penumbra can place solar nodes below nominal ground, where the retained zero-height clamp applies. The largest density exponent is therefore below 9. The former upper cap at 80 never applied. Only fused interior pixel variants now omit that cap. Their solar height also folds `max(sqrt(max(r²,0))-1,0)` into `sqrt(max(r²,1))-1`, retaining zero height below ground. All eight view samples, four Gauss nodes, weights, accumulation, visibility, LUT decisions and the separate transmission cap remain unchanged. Broader profile admission would require reviewing this bound.

Hillaire's Unreal atmosphere reference evaluates bounded exponential Rayleigh/Mie density directly. Bruneton retains general density/domain clamps and computes radius along a clipped atmospheric segment. The selected specialization follows Groundwork's exact admission bounds while retaining the original expressions in its general standalone/compute paths. It differs from earlier shared-solar, paired-sample and wave experiments by leaving sampling and evaluation order intact. [Unreal medium density](https://raw.githubusercontent.com/sebh/UnrealEngineSkyAtmosphere/master/Resources/RenderSkyCommon.hlsl) · [Bruneton density and ray bounds](https://ebruneton.github.io/precomputed_atmospheric_scattering/atmosphere/functions.glsl.html)

DXIL inspection of `Preview.TerrainAtlasShadowSky.ps.dxil` shows static `FMin` 49 → 39 and `FMax` 64 → 60, with `Sqrt` and `Exp` counts unchanged. These loop operations can save up to 112 DXIL min/max evaluations when all eight view samples take Gauss integration; this is not a native-ISA instruction or runtime guarantee. Exactly six fused interior pixel resources change; the other 51 embedded shaders remain byte-identical.

The diagnostic ran on 2 December 2026 at 22:57–23:00 UTC, across local midnight, on the RTX PRO 5000 Blackwell Generation Laptop GPU, driver `32.0.15.9653`, at 1920 × 1080 with Debug Layer, DRED, Tier-2 VRS and actual fused draws. Hardware windows were coordinated with both other active chats. The existing moving-eye/yaw fixture used a fixed sun per phase and before/after/after/before binaries, with 40 warmups and 400 measured frames per internal chart-mode block. Across surface, ascent, exterior, Color/Shadow and both chart modes, 38,400 measured frames yield 1,600 samples per version/case. The demonstrated gain is specifically the surface Shadow cases, where every candidate block beats every baseline block for both draw and frame p95.

| Surface Shadow chart | Draw p95 before → after (µs) | Draw p99 before → after (µs) | Frame p95 before → after (µs) | Frame p99 before → after (µs) |
| --- | ---: | ---: | ---: | ---: |
| Original | 27.168 → 26.112 (−3.89%) | 28.608 → 27.360 | 54.048 → 52.544 (−2.78%) | 55.168 → 54.208 (−1.74%) |
| Air-only | 38.848 → 37.760 (−2.80%) | 40.480 → 39.296 | 61.856 → 59.968 (−3.05%) | 64.032 → 61.952 (−3.25%) |

Surface Color draw p95 is effectively flat (−0.26% / −0.18%). Ascent is mixed; no broad gain is claimed. Unchanged exterior controls increased at most 1.15% for frame p95 and 0.78% for frame p99. The fixture has sparse mapped terrain and does not qualify WYU's much larger native terrain workload or resolve its recorded route budgets.

The measured binaries are based on `1b7dfa2d33808b73c7f5ac35d6c13b328010c6ee`. Renderer DLL SHA-256 values are `A6595CC7B5B3F34A1C8AA558291494F5983C527F9A9F5E5C5DFF83CB5BE1CD59` before and `3BAC28B509BEC67CBF8661B2238CA4702E9250121373AF407EDF3CA6291AFC9C` after. Run names `baseline-e`, `candidate-f`, `candidate-g`, `baseline-h`, the saved binaries, complete raw timestamps, pooling script and TRX results are retained under `artifacts/atlas-gauss/`. An initial shared-expression version also changed five nonfused shader resources and was rejected before the isolated campaign. An uncompressed image export failed for lack of disk space; the failed TRX is retained, and the complete retry uses lossless GZip.

The old/new fused readback runs each passed six cases without skips. All 19 decompressed RGBA/depth payloads match byte-for-byte, covering 18,744,096 pixels across 160 × 96, 1916 × 1076 and 1920 × 1080. Cases include surface and ascent, low/negative and positive sun, lit/shadow materials, a long material prefix, exterior control and Air-only/fallback return. `GROUNDWORK_FUSED_SKY_CAPTURE_DIR` optionally writes dimensions and exact pixel/depth bits after completed readback; existing assertions are unchanged. Static parity does not establish a moving sunrise/deep-night sweep or physical display acceptance.

Integration base `e9d202a80bc2f38c69563ccfd1204a7f9d14fc89` includes #244's deferred standalone graphics root. The affected Release build passes 57 shader validations without warnings/errors, and all 57 rebuilt shader resources match the measured candidate exactly. Independent review confirms that fused bindings and GPU commands bypass the moved standalone root, preserving the applicability of the prior timings/readbacks. Those hardware results are from the measured binaries; #244's new root-ownership assertions were not rerun by this campaign. Code, security and UI/UX source/readback review cover the change. Feature defaults are unchanged. Complete #112 installed-game, CPU, memory, full-route and production qualification remain open.

### Direct star coverage rejection

Direct Twilight previously calculated the procedural star center, distance and antialiasing width before its final hash test returned zero. `Stars` now returns immediately for the 247 of 256 hash tags without a star. For admitted tags, a squared-distance guard also returns zero outside the widest possible filter support. The AA clamp limits that support to `0.045 + 0.1 = 0.145`; the squared guard `0.021026` leaves a margin above `0.145²`. Contributing pixels retain the existing center, distance, AA and smoothstep expressions. Quad derivatives are captured before either divergent branch. DXIL inspection confirms all six derivative instructions precede the hash branch and the three star square roots execute in the surviving block. The Atlas shader already uses this work-selection pattern. Lookup and legacy variants retain their prior code.

Godot's `PhysicalSkyMaterial` specializes its optional night panorama work and samples it through the atmosphere's extinction. Babylon's sky shader branches around the optional cloud scattering work. These are useful comparisons for selecting only needed shader work; Groundwork retains its seeded procedural sky and uses per-pixel zero-coverage proofs. Microsoft's derivative rules require the gradients to be computed outside varying flow control, which constrains where the new branches may go. [Godot sky material](https://raw.githubusercontent.com/godotengine/godot/master/scene/resources/3d/sky_material.cpp) · [Babylon sky shader](https://raw.githubusercontent.com/BabylonJS/Babylon.js/master/packages/dev/materials/src/sky/sky.fragment.fx) · [HLSL gradients and flow control](https://learn.microsoft.com/en-us/windows/win32/direct3dhlsl/dx-graphics-hlsl-tex2d-s-t-ddx-ddy)

The 2 December 2026 diagnostic compares `ede8c3d921358cab03e5a0abb2c849535e197c5c` with this change on the RTX PRO 5000 Blackwell Generation Laptop GPU, driver `32.0.15.9653`, at 1920 × 1080 with Debug Layer and DRED. The existing Direct timing fixture moves eye, camera and sun, with identical inputs across before/after/after/before runs. Each run has 40 warmups and 400 measured samples per phase. The following pools 800 samples per version/phase, 4,800 measured frames total. Both candidate runs have lower draw/frame p95 than both baseline runs in every phase. Renderer DLL SHA-256 values are `568C80BD1F18D344ED3B4B22F5A8D096B6F10AAD611FA3626D7B70D0FB28D747` before and `F561E69A2FD423C6197AC29D988CBDCA13C68A803BCF17C65384AF7197CE4522` after.

| Diagnostic phase | Draw p95 before → after (µs) | Draw p99 before → after (µs) | Frame p95 before → after (µs) | Frame p99 before → after (µs) |
| --- | ---: | ---: | ---: | ---: |
| Night | 40.896 → 39.200 (−4.15%) | 42.208 → 41.056 (−2.73%) | 47.488 → 46.112 (−2.90%) | 49.120 → 47.712 (−2.87%) |
| Twilight | 126.464 → 123.648 (−2.23%) | 127.520 → 124.416 (−2.43%) | 133.344 → 130.336 (−2.26%) | 134.400 → 131.200 (−2.38%) |
| Day | 171.360 → 168.288 (−1.79%) | 172.608 → 169.376 (−1.87%) | 178.496 → 175.552 (−1.65%) | 180.672 → 178.144 (−1.40%) |

Sixteen 320 × 180 RGBA/depth captures per adapter cover the previous shadow, solar, limb, shell and attenuation cases plus both cube-face seam directions, a pole, and star seeds zero and `uint.MaxValue`. WARP's 16 captures match exactly. On NVIDIA, 12 captures match exactly; each of four others has one RGB channel of one pixel higher by one code value. Every alpha and depth byte matches. These sparse quantization differences are consistent with floating-point rounding; no particular driver transformation was proven. Existing renderer comparisons allow one RGB code value as a precision tolerance, but that precedent is not a universal Package G production accuracy gate. All existing assertions remain unchanged. The zero-coverage proof and the passing star/attenuation fixtures support this ordinary integration.

Raw samples, image comparisons, original and measured renderer binaries, the pooling script and TRX results are retained under `artifacts/direct-star/`, runs `baseline-a`, `candidate-b`, `candidate-c`, `baseline-d`. Timing uses `GROUNDWORK_SKY_SHADOW_TIMING=1` and a distinct `GROUNDWORK_SKY_SHADOW_OUTPUT` directory per run. Of 57 embedded shader resources, only `Preview.Sky.ps.dxil` changes.

Before delivery, the branch was rebased onto `fbb93273b17225fda1bb6c0158f2afee16a5c853`, including #241's deferred full-rate Prefilter preparation and #242's separation of VRS classification from adaptive graphics. The diagnostic DLL identities above remain attached to their original `ede8c3d`-based binaries. All 57 shader resources in the integrated renderer match the saved measured candidate byte-for-byte, and all 32 integrated image/depth captures match that candidate exactly. The affected Release build passes 57 shader validations without warnings/errors. Six integrated strict-debug WARP/NVIDIA tests pass without skips: the two star/shadow cases and four existing scattering, stars, limb, rebase and per-pixel terrain compositing checks. The final integration evidence is `integrated-vrs-build.log`, `integrated-vrs.trx` and `integrated-vrs/` in the artifact directory above. Independent code/security and UI/UX source/readback review cover the change. Explicitly disabled Solar/Prefilter leaves the measured Direct GPU commands unchanged across integration. This is scoped offscreen Direct GPU evidence; installed-game, moving-image quality, Atlas, CPU, memory, physical display and complete #112 qualification remain open. Feature defaults are unchanged.

### Direct full-shadow integration

Direct Twilight previously evaluated eight view densities even when every sample's solar visibility was zero. It now skips that work only for a certified full-umbra interval with no nonzero star or solar-disk term requiring view transmission. Lookup and legacy shaders retain their previous integration; contributing Direct rays retain the same eight view samples, four solar nodes and accumulation order.

The certificate uses the first and eighth original midpoints. A shrunken cylinder around the sun axis and a rear half-space are convex, so their endpoint bounds cover the intermediate samples. With normalized coordinates, `R = outer + 0.0001`, disk sine `w`, and sample radius bounded by `R`, the cylinder threshold is `1 - R²*w*(2+w) - 0.0001`. The rear bound also covers the clamped horizon below unit radius. The path requires an interior eye, `outer <= 1.125`, a near-unit uploaded sun, bounded endpoints and the additional deep-night camera condition `dot(eye,sun) < min(-R*w-0.0001, -0.5)`. Uncertain cases execute the original loop. This proof applies to Groundwork's current Direct single-scattering model.

Hillaire's Unreal atmosphere reference separates planet shadow from accumulated view transmission. Bruneton likewise returns space-object transmittance independently and excludes shadowed scattering intervals for light shafts. Those designs support treating the two quantities independently; the convex certificate here follows Groundwork's finite-disk visibility equation. This shortcut would need reassessment if Direct gains additional light sources or multiple scattering. [Unreal shadow and throughput](https://raw.githubusercontent.com/sebh/UnrealEngineSkyAtmosphere/master/Resources/RenderSkyRayMarching.hlsl) · [Bruneton sky and light shafts](https://ebruneton.github.io/precomputed_atmospheric_scattering/atmosphere/functions.glsl.html#sky)

The 2 December 2026 offscreen diagnostic compares base `3daadb7bb3ffbb8b60f4d05e9a2b84f54bc125d8` with this change on the RTX PRO 5000 Blackwell Generation Laptop GPU, driver `32.0.15.9653`, at 1920 × 1080 with Debug Layer and DRED. `NvidiaDirectSkyShadowCollectsMoving1080pTimings` explicitly selects Direct and records retired draw/frame GPU timestamps while moving the eye, camera and sun. Each of four before/after/after/before runs has 40 warmups and 400 measured samples per phase. The following pools 800 samples per version/phase, 4,800 measured frames total. Renderer DLL SHA-256 values are `19FBCADFE3C2E943F76F2B7EDF5B98D3D8726339EFB12124D3788973DE310FFD` before and `FDE6222CB803D5D9610F9F5D91F21E262DA3BCB69184681C9F3296E773333B98` after.

| Diagnostic phase | Draw p95 before → after (µs) | Draw p99 before → after (µs) | Frame p95 before → after (µs) | Frame p99 before → after (µs) |
| --- | ---: | ---: | ---: | ---: |
| Deep night | 68.608 → 38.912 (−43.28%) | 70.176 → 41.472 (−40.90%) | 75.488 → 45.600 (−39.59%) | 77.120 → 47.712 (−38.13%) |
| Twilight | 124.960 → 126.304 (+1.08%) | 126.080 → 127.296 (+0.96%) | 131.840 → 133.088 (+0.95%) | 132.832 → 134.112 (+0.96%) |
| Day | 171.488 → 170.944 (−0.32%) | 172.672 → 171.872 (−0.46%) | 178.208 → 177.600 (−0.34%) | 179.424 → 178.720 (−0.39%) |

The initial broad certificate produced a +3.36% twilight draw-p95 increase; adding a camera-cylinder rejection still left +2.50%. Those versions were rejected. The final deep-night condition reduces that overhead and preserves the night benefit. Raw samples, renderer identities, rejected attempts, final runs `baseline-j`, `candidate-k`, `candidate-l`, `baseline-m`, the pooling script and TRX results are retained under `artifacts/direct-sky-shadow/`. Reproduce timing with `GROUNDWORK_SKY_SHADOW_TIMING=1` and a distinct `GROUNDWORK_SKY_SHADOW_OUTPUT` directory per version/run.

Final targeted validation is **PASSED** for the affected Release build with zero warnings/errors and 57 shader validations. Of 57 embedded DXIL resources, only `Preview.Sky.ps.dxil` changes; all 56 others, including Lookup, Atlas and legacy shaders, are byte-identical. Eleven 320 × 180 RGBA/depth captures on each of WARP and NVIDIA match the unchanged renderer bit-for-bit. They cover night, twilight, day, solar disk, shell edge, sub-surface eye, exterior eye, thick atmosphere, shadow boundaries and the largest accepted solar disk. Both adapters also verify that visible stars retain atmospheric attenuation. The three final diagnostic tests pass without skips. Independent code/security and UI/UX source/readback review cover the final change. The new captures verify fixed views; the timing probe does not establish moving-image or display quality.

The DLL hashes and GPU timings above identify the diagnostic binaries based on `3daadb7`. Before delivery, the change was rebased onto `0a483a9b4dbf61639c78341325f92b18c0d35e20`, which includes #239's deferred Solar pipeline preparation. The shader and test sources are unchanged. Independent code review confirmed that explicit `skySolarTable:false` skips the changed Solar calls and retains the same Direct GPU commands and timestamp boundaries, so the scoped GPU comparison remains applicable. The integrated Release build again passes 57 shader validations with zero warnings/errors. Six integrated strict-debug WARP/NVIDIA tests pass without skips: the two shadow/boundary checks and four existing checks for scattering, stars, limb, rebase and per-pixel terrain compositing, with Twilight explicitly enabled. All 22 integrated RGBA/depth captures also match the original baseline exactly. These integration results do not assert that the rebuilt DLL has the earlier diagnostic DLL hash.

This is a deep-night Direct optimization, including the Direct fallback when selected. It makes no Atlas, installed-game, CPU, memory, full-route or production-qualification claim. Feature defaults are unchanged and complete #112 qualification remains open.

### Fused sky camera coordinates

The fused interior pixel path called `SkyScatteringAtlasVS(0)` again for each ray reaching the volume lookup. Eye radius, radial direction, horizon angle, solar angle and atlas slice are constant across a draw. `TerrainAtlasVS` now calculates these values on its three synthetic background vertices and supplies four flat attribute slots to the interior pixel shader. Tangent values retain their float bits through integer transport. Per-ray classification, derivatives, integration and transmission remain in the pixel shader. The shared vertex shader skips the calculation for exterior eyes; exterior pixel shaders ignore the extra outputs. Terrain vertices initialize these outputs to zero.

Unreal's atmosphere reference and Bruneton reduce repeated scattering through low-dimensional optical fields; Groundwork already uses those fields. This change instead removes the residual camera-coordinate reconstruction from its fused sampling stage. It follows NVIDIA's advice to move primitive-invariant fragment work earlier in the pipeline. Extra vertex exports are a real tradeoff and are included in the measured draw and frame intervals. [Unreal integration](https://raw.githubusercontent.com/sebh/UnrealEngineSkyAtmosphere/master/Resources/RenderSkyRayMarching.hlsl) · [Bruneton parameterization](https://ebruneton.github.io/precomputed_atmospheric_scattering/atmosphere/functions.glsl.html) · [NVIDIA shader guidance](https://developer.nvidia.com/docs/drive/drive-os/7.2.5/public/drive-os-linux-sdk-ea/embedded-software-components/DRIVE_AGX_SoC/Graphics_Programming/OpenGL_ES_Programming_Tips/ShaderPrograms72.html)

The 2 December 2026 diagnostic compares base `0222995993779cb52ea3aa7773d6ea948df52f33` with this change. Renderer DLL SHA-256 values are `297E627BCA6ED2DA9E4B1BD607ECCB67452803396C032ED87582B0679F56055C` before and `6A130600953ED0EC15831E74BEBEFE6D0AD7C373DABD50F13B16035A6B365FF1` after. Hardware is the NVIDIA RTX PRO 5000 Blackwell Generation Laptop GPU, driver `32.0.15.9653`, at 1920 × 1080 with Debug Layer, DRED, Tier-2 VRS and actual fused Color/Shadow draws. The existing `NvidiaParallelSkySpaceCollects1080pDrawTimings` fixture ran with `GROUNDWORK_SKY_AIR_ONLY_FUSED_TIMING=1`. Four whole-program runs used before/after/after/before order and the fixture's internal chart-mode ABBA blocks, 40 warmups and 400 measured moving-eye/yaw frames per block. The sun is fixed within each phase. Each row below pools 1,600 retired GPU samples per version; 38,400 measured samples cover all surface, ascent and exterior controls. Raw JSON, TRX and the pooling script are retained locally under `artifacts/fused-camera-hoist/`.

| Surface chart / terrain style | Draw p95 before → after (µs) | Frame p95 before → after (µs) | Frame p99 before → after (µs) |
| --- | ---: | ---: | ---: |
| Air-only / Color | 38.592 → 36.000 (−6.72%) | 61.408 → 59.072 (−3.80%) | 63.488 → 60.736 (−4.33%) |
| Air-only / Shadow | 41.856 → 38.464 (−8.10%) | 64.992 → 61.600 (−5.22%) | 66.944 → 63.296 (−5.45%) |
| Original chart / Color | 24.096 → 24.864 (+3.19%) | 50.976 → 51.616 (+1.26%) | 52.608 → 53.248 (+1.22%) |
| Original chart / Shadow | 26.816 → 26.720 (−0.36%) | 53.760 → 53.472 (−0.54%) | 55.296 → 55.168 (−0.23%) |

This is a scoped benefit for the opt-in Air-only surface path, with a 0.768 µs p95 draw increase in the original-chart Color control. Across the ascent and exterior controls, the largest frame p95 increase was 1.80% and frame p99 increase 1.95%. Those diagnostic changes are within 2%; they do not establish installed-game budgets or a universal speedup. Feature defaults, sampling counts and quality gates are unchanged. No CPU, physical-display, memory, or full-route qualification is claimed.

Validation is **PASSED** for 57 shader validations, the affected Release build with zero warnings/errors, and six native readback cases with no skips. Cases include surface and ascent, a long material prefix, Air-only/fallback transitions and an added 4300 m exterior eye beyond the 4208 m shell. At 160 × 96, 1916 × 1076 and the transition fixture's 1920 × 1080, the existing independent standalone path checks exact terrain RGBA/depth, exact sky alpha, the established one-code-value sky RGB tolerance and the fused sky depth convention. Independent code, security and UI/UX source/readback reviews found no blocking findings. UI/UX review did not use physical display or gameplay observation. Complete #112 production qualification remains open.

Run WYU's `eng/Test-VerifiedGroundworkConsumer.ps1` against the exact archive, commit and manifest above. On an unobstructed Windows desktop run `eng/Test-ReferenceSky.ps1` for hardware and again with `-Adapter warp`. Set `WYU_PACKAGE_G=off` for `eng/Test-ProceduralFlight.ps1`. For Groundwork, run the D3D12 test project in Release with `GROUNDWORK_SKY_REQUIRE_DEBUG=1`, `ContinuousIntegrationBuild=true` and the filter `FullyQualifiedName~SkyReadback|FullyQualifiedName~InvalidSky|FullyQualifiedName~DistanceFog|FullyQualifiedName~ClearWritesTheExpectedRgbaAndDepth|FullyQualifiedName~AsymmetricWorldViewAndProjection|FullyQualifiedName~DepthReadbackPreservesTheNearCube`.

The workstation replay qualifies integration and pixel continuity. The contract's 1080p reference-class sky-pass and total-frame timestamps, matched-camera A/B, handoff, CPU and GPU memory budgets and WP11 pressure and production qualification remain open. [Groundwork #112](https://github.com/DaveBeusing/Groundwork/issues/112) · [WYU #42](https://github.com/DaveBeusing/wyu/issues/42) · [Groundwork #88](https://github.com/DaveBeusing/Groundwork/issues/88) · [Groundwork #89](https://github.com/DaveBeusing/Groundwork/issues/89)

## Share frame sky preparation

Damage-reuse admission, a later fused draw, a failed fusion followed by the standalone sky,
and recording retries can prepare identical sky constants more than once. A lazy,
stack-local `FrameSkyPreparation` now shares the 160-byte value within `TryRender`.
Every new frame and target gets a fresh scope; changing the diagnostic lookup mask
invalidates that scope even during a recording retry. Derived fused and adaptive
inputs remain local copies. Resource preparation, visibility and submission gates
still execute at their original points. The constant arithmetic and shader programs
are unchanged. Direct `out` filling and a read-only reference accessor avoid copying
the entire payload between preparation consumers.

[Unreal's common view-uniform setup](https://dev.epicgames.com/documentation/unreal-engine/API/Runtime/Engine/FSceneView/SetupCommonViewUniformBufferPara-?lang=en-US)
centralizes shared view parameters. [Godot's global shader uniforms](https://docs.godotengine.org/en/stable/tutorials/shaders/shader_reference/shading_language.html#global-uniforms)
share inputs across shader consumers. Groundwork uses the same principle of shared
view inputs, but keeps this pure CPU value local to one immutable rendering call;
it introduces no persistent cache, global shader state or cross-frame invalidation.

The 3 December 2026 fixed-affinity CPU diagnostic compares parent `00558da4` with
the final preparation implementation, subsequently integrated onto `d82aeda3`.
Reflection.Emit delegates invoke the actual private production functions from frozen
DLLs. Each logical frame varies one of 256 valid sky/extent combinations and creates
a fresh scope. An identical non-inlined sink reads all 160 bytes per consumer.
Four processes run A1/B1/B2/A2, five samples of one million scopes per case, for
Legacy/Preview and one through four consumers. .NET 10.0.15, affinity mask 4,
tiering and ReadyToRun disabled; all 160 samples have zero timed allocations.

| Consumers | Preview ns, old → new | Legacy ns, old → new |
| --- | ---: | ---: |
| 1, ordinary-draw control | 22.876 → 24.289 (+6.17%) | 22.583 → 24.509 (+8.53%) |
| 2, duplicate preparation | 45.72 → 39.88 (−12.78%) | 45.304 → 41.003 (−9.49%) |
| 3 | 68.63 → 46.08 (−32.86%) | 67.680 → 46.177 (−31.77%) |
| 4 | 91.90 → 52.58 (−42.78%) | 90.586 → 51.987 (−42.61%) |

Two-consumer savings repeat in both paired comparisons. The ordinary single-consumer
path costs 1.4–1.9 ns more; most successful fused or standalone draws have only one
consumer. Full retained-color reuse has none, and some damage paths have just the
admission consumer. Four consumers are a synthetic component stress case, not a
claim about every frame. This is a scoped reduction of duplicate CPU work, with
small absolute savings; it establishes no frame-latency, GPU, installed-WYU or route
budget improvement. Complete #112 qualification remains open.

All 256 complete payloads per mode match byte-for-byte across the four arms, as do
fallback-mask transition checks. Earlier copied-result and reference-only variants
were slower and are retained alongside the accepted direct-fill measurements.
Seven strict-debug WARP cases pass, including changed sky/extent, fresh frames,
Legacy/Preview/Lookup, a real recording retry and same-frame mask invalidation.
Five NVIDIA damage-versus-full-redraw cases pass without skips on the integrated
snapshot `116fca1`, with one preparation per participating damage frame. The native
job exited zero and drained at 17:41:17 UTC. Independent code, security and source/
readback UI/UX reviews pass. No interactive physical-display validation was needed
for this CPU-only change; UI controls and assets are unchanged.

Evidence is retained under local `artifacts/sky-frame-preparation/`: raw DirectFill
ABBA receipts, complete payload captures, analysis, rejected experiments and TRX.
The external evidence archive also includes frozen parent, measured candidate and
integrated test fixtures, emitted-delegate source/binary and implementation diff.
Its path and SHA-256 are in `evidence-archive.json`. After extraction, use
`dotnet bench-build/SkyPrepBench.dll --renderer <parent-or-candidate>/Groundwork.Rendering.D3D12.dll --output <new-json> --mode <baseline-or-shared> --iterations 1000000 --samples 5`
with `DOTNET_TieredCompilation=0` and `DOTNET_ReadyToRun=0`; preserve the original receipts.

## Certify wholly hidden orbital bounds

The existing horizon predicate tests eight box corners against the tangent plane
and cone. After the first corner passes its original checks, a private, non-inlined
helper can now certify the complete AABB and finish early. It uses the box-centre
bounding sphere and the exact AABB support along the camera axis. A failed or
uncertain certificate continues the remaining original corners, with their original
square roots, margins and comparisons. Early plane/cone rejection still precedes
the helper. No visible group, marker exception, shell certificate or publication
rule changes; this reduces CPU work for the same selected groups.

[Cesium's horizon-culling derivation](https://cesium.com/blog/2013/04/25/horizon-culling/)
uses the intersection of a tangent half-space and cone to reject hidden geometry.
[Three.js Box3.getBoundingSphere](https://github.com/mrdoob/three.js/blob/dev/src/math/Box3.js)
uses the box centre and half-diagonal radius as an enclosing bound. Groundwork
combines these ideas into a sufficient whole-box certificate, retaining its exact
corner predicate as fallback rather than changing the physical occluder or using
an approximate point in place of a box.

For planet-relative endpoints, let `c` be the box centre, `h` its half extents and
`a` the stored camera axis. Define `S` as the larger of camera distance and the
sum of maximum absolute endpoint coordinates, and `M = S * 1e-12`. Then:

- `maximumDepth = dot(c,a) + dot(abs(a),h) + M` bounds every old rounded corner depth.
- `radius = length(h) + M` bounds corner displacement, including rounding.
- `length(c-a*dot(c,a)) + radius` bounds every old rounded lateral distance.

The stored axis has squared norm below two, so the operator `I-aaᵀ` has norm at
most one, even with its small normalization error. A conservative error budget
for centring, support, projection and norms is below `128u*S`, where `u=2^-53`;
`M` supplies roughly `9000u*S`. The endpoint max/abs/sum arithmetic also makes `M`
at least every original corner margin by monotonicity. The helper requires both
`maximumDepth < tangentPlane-M` and the lateral bound below the original cone
expression evaluated at `(maximumDepth,M)`. Positive cone slope and floating-point
monotonicity make that expression no greater than any corner's original threshold.
Thus certification implies all eight original corners pass. Strict positive
comparisons retain fallback for uncertainty and nonfinite intermediate results.

The 3 December 2026 CPU diagnostic compares parent `7387162` with final production
implementation `3fea310`. One frozen typed harness invokes actual public
`OrbitalHorizon.IsOccluded` methods; geometry, reflection and horizon setup are
outside timing. Sixty-four scenarios cover deep hidden 1/9-box batches, early
plane/cone-visible batches, adjacent-ULP tangent points and 96 actual cube-sphere
tile bounds. The fixed geometry comes from 96 chart patches with 17 × 17 vertices
each. Its horizon results contain 1,826 hidden groups out of 6,144 tested.
The benchmark deliberately invokes the horizon predicate for every tile without
the renderer's preceding frustum rejection: it measures predicate throughput,
including the caller loop, not complete renderer traversal or a frame budget.

Final A5/B5/B6/A6 order uses five samples per case, .NET 10.0.15, affinity mask 4,
and tiering/ReadyToRun disabled. Each case first runs three warmup runs of
`max(64, iterations/8)` batch iterations, outside the measurements. Each batch
contains the row's 1, 9 or 96 predicate calls. Iterations per sample are
respectively 1,048,576;
131,072; 524,288; 262,144; 16,384; and 131,072 for the rows below. Both versions use
byte-identical harness and Core dependencies. Reported values are means of the
two per-process five-sample medians; they are not latency percentiles.

| Workload / groups per batch | Old → new ns/batch | Change | Paired changes |
| --- | ---: | ---: | ---: |
| Fully hidden / 1 | 64.236 → 19.275 | −69.99% | −70.71% / −69.27% |
| Fully hidden / 9 | 575.629 → 171.869 | −70.14% | −70.21% / −70.07% |
| Plane-visible control / 9 | 38.600 → 40.976 | +6.16% | +6.32% / +5.99% |
| Cone-visible / 9 | 73.843 → 74.915 | +1.45% | +1.54% / +1.37% |
| Fixed tile mixture / 96 | 2,709.641 → 2,138.849 | −21.07% | −21.90% / −20.23% |
| Tangent boundary / 9 | 323.805 → 370.098 | +14.30% | +14.34% / +14.25% |

The mixed batch saves 570.8 ns for 96 predicate calls. Costs are retained: plane
rejection is 0.264 ns/group slower despite unchanged early rejection arithmetic,
cone-visible costs 0.119 ns/group, and deliberately tangent point bounds cost
5.144 ns/group. No normalization or sample exclusion hides these costs. This is
a scoped CPU predicate improvement, with no GPU, frame, installed-WYU, route or
#112/#212 budget qualification. Feature defaults and the WYU package pin stay unchanged.

Two earlier implemented approaches are preserved separately: the per-corner
squared-comparison variant regressed 11–26%, and a looser L1 whole-box certificate
improved deep-hidden cases but left the fixed mixture flat. The final Euclidean
radius and tighter depth support produce the mixed benefit above. All 120 samples
per variant remain, 360 total across twelve processes; all exit zero. The final
120 samples allocate zero and all 384 complete field/geometry/decision entries
match across arms. No further confirmation series was selected after these stable
paired results.

Eight CPU cases pass without skips, including 28,812 public legacy-oracle bounds
comparisons across scales, rebases and relief, certificate-implies-original checks,
and adjacent-radius tangent transitions. Two existing WARP readback cases pass,
retaining terrain RGBA/depth and fused flat-sky/marker output against an unculled
reference. All 59 shader payloads are unchanged. Independent code/numerical,
performance-evidence, security and source/readback UI/UX reviews pass. No physical
display/gameplay observation or new hardware-GPU timing is claimed.

Local archive: `C:\Users\DAVID~1.BEU\AppData\Local\Temp\Groundwork-horizon-cone-evidence.zip`.
SHA-256: `751B94E6D8DEB1AC4AF602C57860C3362FD85B07129D78EE21BB21F4A7F1AB3F`. It preserves frozen parent/candidate runtimes,
all three variants, source, full raw results, process receipts, tests and analyses.
After extraction, reproduce the accepted summary with
`python bench-source/Analyze.py measurements A5,B5,B6,A6 summary-tightbox.json`.
The frozen runner is `bench-source/Invoke-TightboxAbba.ps1`; use fresh output names
when rerunning to retain the original receipts.

## Reduce orbital radius square roots

Orbital horizon preparation needs the largest transformed near-plane corner
radius. Fixed orbital region construction also needs the largest planet-relative
vertex radius. Both paths previously computed a square root at each element and
then selected the maximum. They now select the maximum squared distance first
and take one square root after the reduction. Scene preparation removes three
square roots per call. A 96-tile indexed shell removes 27,743 vertex roots; its
expanded equivalent removes 147,455. The triangle-interior proof still performs
its original 49,152 normal lengths. Region-shell work occurs at immutable region
construction, not every rendered frame.

[Three.js Sphere.setFromPoints](https://github.com/mrdoob/three.js/blob/dev/src/math/Sphere.js)
uses the same maximum-squared-radius followed by one square root.
[Cesium's horizon-culling derivation](https://cesium.com/blog/2013/04/25/horizon-culling/)
also keeps distances squared in hot visibility decisions. Groundwork adopts the
reduction principle without changing its horizon cone comparison, transformed
near-corner geometry, opaque-shell certificate, marker exception or margins.
It retains the existing fixed planet centre rather than deriving another centre
from a bounding box.

For accepted shell vertices, the existing finite float positions produce finite,
nonnegative binary64 squared distances. Correctly rounded square root is monotone,
so `max(sqrt(s))` equals `sqrt(max(s))`, including output bits. The squared-sum
expression order and final radius margin stay unchanged. Scene NaN/Infinity still
propagate to `TryCreate`, which rejects them with the same default output. The
inner triangle proof and `IsOccluded` are unchanged. No thresholds, resource
lifetimes, geometry publication contracts, feature switches or public API change.

The 3 December 2026 CPU diagnostic compares parent `0ae3be9` with implementation
`11b108e`. One typed harness calls the actual public production methods in frozen
Rendering assemblies; no copied radius algorithm is timed. Four complete closed
cube-sphere corpora use radii 1, 10, 4,096 and 1,000,000. Each contains 96 tiles,
49,152 triangles and either 27,744 shared vertices or 147,456 expanded vertices.
The end-to-end region case calls the actual `CreateFixedOrbital` constructor;
its disabled control traverses the same bounded region without horizon preparation.
Sixty-four ordinary and 64 slightly non-isometric camera cases exercise actual
scene preparation and consume the resulting horizon with a non-inlined sink.

Eight processes run fixed ABBA followed by one predeclared reverse BAAB, with
five samples per case: 256 shell/region calls, 32,768 disabled-region calls, and
1,000,000 scene calls per sample. .NET 10.0.15, affinity mask 4, tiering/ReadyToRun
disabled. All 320 samples, including the first series' large drift, remain retained.
Values below are means of the two per-process five-sample medians in each series;
they are component call throughput, not frame percentiles or renderer handoff.

| Workload | Original ABBA ns, old → new | Reverse BAAB ns, old → new | Reverse paired changes |
| --- | ---: | ---: | ---: |
| Scene, ordinary | 176.288 → 150.213 (−14.79%) | 162.351 → 149.766 (−7.75%) | −8.67% / −6.83% |
| Scene, non-isometric (affected path) | 180.851 → 150.241 (−16.93%) | 162.617 → 148.460 (−8.71%) | −8.62% / −8.79% |
| Shell, indexed | 1,103,026 → 1,261,127 (+14.33%) | 1,095,455 → 1,082,740 (−1.16%) | −1.09% / −1.23% |
| Shell, expanded | 1,681,927 → 1,792,198 (+6.56%) | 1,536,875 → 1,486,843 (−3.26%) | −3.36% / −3.15% |
| Complete region, indexed | 1,182,132 → 1,337,861 (+13.17%) | 1,105,784 → 1,084,533 (−1.92%) | −2.27% / −1.57% |
| Complete region, expanded | 1,756,310 → 1,490,290 (−15.15%) | 1,535,296 → 1,491,714 (−2.84%) | −2.93% / −2.75% |
| Disabled indexed, unchanged control | 417.145 → 338.411 (−18.87%) | 387.048 → 341.086 (−11.88%) | −7.23% / −15.62% |
| Disabled expanded, unchanged control | 414.075 → 333.444 (−19.47%) | 372.040 → 343.607 (−7.64%) | −0.65% / −13.45% |

Scene preparation improves in all four paired comparisons across both orders;
the reverse saving is 12.6–14.2 ns per call. This is the supported measurable
CPU-component benefit. Shell/region timing attribution remains limited: the
unchanged allocating controls still move 28–46 ns in reverse, and the original
indexed shell B1 median was 28.14% slower than its reference. No sample is excluded
or normalized by those controls. Keep the exact shell work reduction, but infer
no causal shell, region, handoff, GPU, full-frame or installed-WYU speedup from this data.
The non-isometric scene case executes the changed code and is not an unchanged
performance control. Full #112/#212 qualification remains open.

All 136 complete semantic entries match across all eight arms: radius bits,
private horizon fields and geometry fingerprints. Pure preparation has zero
measured managed allocation; region construction allocates the same 2,408 bytes
per call on both versions. Ten targeted CPU tests pass without skips, comparing
the frozen prior methods across indexed/expanded geometry, relief, scales,
translations, unused extreme vertices, non-isometric views and failure inputs.
Two existing WARP readback cases pass, retaining terrain colour/depth, sky and
marker behaviour against the unculled reference. All 58 original shader payloads
are unchanged; integrated #262 separately adds one material program. Independent code/numerical, measurement-evidence, security and source/
readback UI/UX reviews pass. No physical-display/gameplay observation or new
hardware-GPU timing is claimed. A failed new fixture assumption about constructing
nonfinite mesh translations is retained; the corrected test asserts the existing
constructor rejection rather than bypassing it.

The candidate is integrated onto `88ed4dd` (#262). That standalone material
specialization does not change the portable horizon methods or shell inputs;
the integrated horizon/sky/marker cases are rechecked on this final base.

Local evidence archive: `C:\Users\DAVID~1.BEU\AppData\Local\Temp\Groundwork-orbital-radius-evidence.zip`.
SHA-256: `4A2D70FF74F874134D5BD3C6B3AA5C47B52F89AEBD42254D986FAA7AF4544BBC`. It preserves all eight raw runs, process receipts,
frozen parent/candidate runtime directories, harness source, both analyses, prior
source and test fixtures. After extraction, run `python bench-source/Analyze.py measurements`
for ABBA and append `B3,A3,A4,B4 summary-reverse.json` for the reverse series.
To rerun, launch the matching `runtime-parent` or `runtime-candidate/OrbitalRadiusBench.dll`
with `--output <fresh-json> --samples 5 --scale 1` and both DOTNET flags set to `0`.

## Avoid lookup neighbor intersection roots

The diagnostic 256 × 128 Lookup compute pass classifies four cardinal neighbors
for its conservative fallback halo. Those neighbors need only the ground/air
class, but previously calculated the complete ground and outer-sphere roots.
They now reuse the existing full-resolution pixel classifier. Its body and
cross-product tangent arithmetic are unchanged: strictly interior eyes use the
class-only decision, while shell-boundary and exterior eyes retain the original
root path. The central ray still calculates its actual ground distance and runs
the original integration. Neighbor offsets, clamping, halo accumulation, fallback,
sample counts, resource sizes, barriers and feature defaults are unchanged.

[Bruneton's atmosphere implementation](https://ebruneton.github.io/precomputed_atmospheric_scattering/atmosphere/functions.glsl.html#RayIntersectsGround)
separates ground intersection predicates from boundary distances, while explicitly
warning about finite-precision horizon classification. [Unreal's atmosphere reference](https://github.com/sebh/UnrealEngineSkyAtmosphere/blob/master/Resources/RenderSkyRayMarching.hlsl)
uses ground/top intersections to bound actual integration. Groundwork therefore
retains its own robust cross-product predicate and full roots where distances are
consumed, rather than substituting a cheaper discriminant near the horizon.

For an interior eye, the outer roots straddle zero, so the positive clipped air
interval starts at zero. The existing surface-zero rule identifies exactly those
inward surface rays whose ground clip leaves no air. Otherwise an inward ground
hit has positive roots, and the same strict `distance < radius` predicates classify
tangents. Exterior eyes use the original function verbatim. This permits class-only
neighbor evaluation without changing the central ray's integration distance.

The 3 December 2026 diagnostic compares parent `765eaa2` with implementation
`ce9febb`, with a timing-only fixture correction at `8feac57`, subsequently
integrated onto `5d6463f` at `e8154d7`. NVIDIA RTX PRO 5000
Blackwell Generation Laptop GPU, driver `32.0.15.9653`, 1920 × 1080 offscreen,
Debug Layer and DRED enabled. Four processes run fixed A1/B1/B2/A2 order, each with
40 warmups and 400 moving-eye/yaw samples per phase. Each row pools 800 samples
per version, using nearest-rank percentiles. All 6,400 measured samples are retained
without exclusions. Both renderers use one byte-identical test DLL with the required
Lookup split-timestamp hook; the baseline renderer itself remains unchanged.

| Phase | Lookup compute p95 µs, old → new | Paired p95 changes | GPU-frame p95 µs, old → new | GPU-frame p99 µs, old → new |
| --- | ---: | ---: | ---: | ---: |
| Surface | 9.632 → 8.960 (−6.98%) | −7.33% / −6.95% | 48.736 → 48.192 (−1.12%) | 50.368 → 49.312 (−2.10%) |
| Twilight | 8.224 → 7.456 (−9.34%) | −9.34% / −9.34% | 45.472 → 44.896 (−1.27%) | 46.016 → 45.664 (−0.76%) |
| Ascent | 9.344 → 8.704 (−6.85%) | −6.51% / −7.51% | 51.104 → 50.624 (−0.94%) | 52.480 → 51.680 (−1.52%) |
| Exterior control | 8.320 → 8.224 (−1.15%) | −1.53% / −1.54% | 60.192 → 60.160 (−0.05%) | 61.728 → 62.368 (+1.04%) |

The interior compute gain repeats in both pairs and exceeds the control's roughly
1.5% p95 drift. Exterior control frame p99 increases 1.04% pooled, including +3.32%
in one pair; ascent frame p99 increases 0.43% in one pair. These tails are retained,
not removed. Compute timestamps cover the existing sky-start-to-compute-end
interval, including preceding GPU binding/setup commands, not a pure kernel-only
measurement. This improves only the explicitly enabled diagnostic Lookup path;
it does not qualify or enable Lookup for production, replace Direct/Atlas, establish
installed-WYU timing, or close the remaining #112 acceptance criteria.

There are 204 exact complete RGBA/depth baseline/candidate pairs: 34 poses × normal,
fallback-mask and restored output on WARP and NVIDIA. Poses cover day/night/twilight,
planet and atmosphere limbs, below/at/above shell boundaries, extreme FOV and far
orbit. Only `SkyLookup.cs.dxil` changes among 58 shaders; all 58 integrated shader
resources match the measured candidate. The affected Release builds have zero
warnings/errors, and four integrated strict-debug WARP cases pass without skips,
covering new boundaries, original oracle/freshness, timestamp retirement and
qualification exclusion. Both native image tests and all four timing processes pass
and drain their owned process jobs. Independent code, numerical, measurement,
security and source/readback UI/UX reviews pass. No physical display or gameplay
interaction is claimed; UI controls and assets are unchanged.

A baseline-only test failure from assuming opaque diagnostic alpha and a baseline
timing attempt without its required split hook are retained. The corrected image
fixture preceded the shader edit; the timing-only hook correction was applied to
the identical fixture on both sides. The baseline renderer hash remains unchanged;
the candidate rebuild changes assembly version metadata but preserves all 58 shader
payload hashes. Image and timing receipts retain their respective renderer identities.
Raw measurements, comparison scripts, complete captures, failures and frozen DLL
fixtures are preserved in the evidence archive recorded below.

Local archive: `C:\Users\DAVID~1.BEU\AppData\Local\Temp\Groundwork-lookup-neighbor-evidence.zip`.
SHA-256: `1241554169DEE37A0FAF78224A3C4B3EE36FD444BA5DCA1C7FD7E2CA4EF8EB5F`. Raw analysis is `measurements/Analyze.py`;
run it after extraction to reproduce all pooled and paired percentiles from the
four retained `Final*` runs. `Invoke-Timing.ps1` records the fixed sequence and
bounded test-process protocol; choose fresh output names when rerunning.

### Vectorize frustum support selection

The shared CPU mesh-frustum predicate now selects the support vertex with an
ordered `Vector4.GreaterThanOrEqual` mask and bitwise `ConditionalSelect`, replacing
three scalar coordinate branches. Both operands carry homogeneous W=1. NaN still
selects the minimum, signed zero still selects the maximum, and selected bound
bits are preserved. The distance Dot, negative/finite guard, lazy rounding allowance
and strict rejection comparison remain unchanged. No mesh/plane layout, cache,
shader, native resource, visibility policy or public API changes.

[Filament's Culler](https://raw.githubusercontent.com/google/filament/main/filament/src/Culler.cpp)
vectorizes plane/box work; [Godot's AABB tests](https://raw.githubusercontent.com/godotengine/godot/master/core/math/aabb.h)
use support points for convex classification. Groundwork applies the vectorization
principle to its existing support selection, retaining its conservative floating-point
contract rather than adopting a center/extent formula with different rounding.
The [.NET 10 Vector4 implementation](https://raw.githubusercontent.com/dotnet/runtime/v10.0.0/src/libraries/System.Private.CoreLib/src/System/Numerics/Vector4.cs)
provides ordered masks and bitwise selection without a platform-specific ISA dependency.

A fixed CPU ABBA then BAAB comparison on 3 December 2026 measures the actual private
predicate in parent `c621ea1` and implementation `a08e5f9`. An emitted direct-call
loop cycles 256 meshes; rotated-view and damage planes come from the actual plane
extractor before timing. Each of eight processes records five samples of 4,194,304
calls per case, three fixed warmups, affinity 4, .NET 10.0.15 x64, tiering/ReadyToRun
disabled, and identical frozen parent dependencies. All 400 samples and process
receipts are retained; all inputs, per-mesh classifications and checksums match,
with zero managed allocations. The combined column compares medians of arm medians.

| CPU predicate case | Old → new ns/call | ABBA / BAAB change |
| --- | ---: | ---: |
| Inside-heavy | 11.092 → 10.578 | −8.21% / −4.69% |
| Outside-heavy | 8.400 → 7.290 | −13.51% / −14.17% |
| Intersecting negative margin | 9.990 → 8.050 | −21.05% / −18.69% |
| Damage scissor | 9.110 → 6.750 | −28.07% / −24.67% |
| Mixed-sign planes | 13.030 → 10.320 | −23.16% / −17.43% |
| Rotated view | 10.570 → 10.310 | −6.22% / **+0.90%** |

Rounded absolute costs illustrate the nanosecond scale; raw values are retained.
The rotated case is mixed and has no repeatable gain claim. Nonfinite/extreme/error
sanity cases also retain all results. This establishes scoped CPU-predicate savings,
not integrated recording, frame latency, GPU timing or installed-WYU qualification.
Issues #112 and #212 retain their broader acceptance work.

Separate untimed JIT captures shrink the predicate from 272 to 180 bytes on the
measured machine: three scalar compare/branch blocks become compare/blend instructions.
Distance/error Dot and allowance instruction order remain identical. Four CPU oracle
tests exercise the actual private predicate against the frozen scalar implementation,
including all normal signs, scales, NaN/infinity/signed zero/subnormal values and ULP
allowance boundaries. Two existing strict WARP regressions cover full/damage visibility
and ambiguous/nonfinite clipping. All six pass without skips on integrated `4815019`;
the affected Release build has zero warnings/errors and all 59 shader payloads match
the parent. Independent code/numerical/measurement and security reviews pass; source
UI/UX review finds no changed interface flow. No gameplay or physical-display claim.

Evidence archive: `C:\Users\david.beusing\AppData\Local\Temp\Groundwork-frustum-support-selection-evidence.zip`.
SHA-256: `DC02DE85045F854B5902F4BD1617302C7282D9C604145B5126CA0A8FB1444225`.
The archive includes frozen renderers/shared dependencies, source/harness, all raw
samples, reproduction/comparison scripts, JIT captures, hashes and the six-test TRX.

## Evaluate the Direct aerosol phase before integration

The next bounded #112 implementation replaces the general power in the existing
Direct aerosol phase, retaining `max(1.64 - 1.6 * mu, 0.04)`, the 0.0286479 scale,
all eight view samples, four solar samples, clipping, transmission and source
accumulation. The shared Direct helper evaluates `0.0286479 * rsqrt(x*x*x)`.
For admitted normalized directions, x is approximately 0.04–3.24; its cube is
approximately 0.000064–34.013, safely positive, normal and finite. The phase stays
bounded near 3.581. This is the same real-arithmetic phase, with different FP32
rounding, not a new scattering approximation or a sample-count reduction.

[Unity's HG and Cornette–Shanks implementation](https://github.com/Unity-Technologies/Graphics/blob/master/Packages/com.unity.render-pipelines.core/ShaderLibrary/VolumeRendering.hlsl)
uses inverse-square-root arithmetic for the same exponent. In contrast,
[Godot's PhysicalSky material](https://github.com/godotengine/godot/blob/master/scene/resources/3d/sky_material.cpp)
uses a power in its HG denominator. Groundwork's existing interior Atlas path
also uses an inverse-root form. These comparisons motivate alternatives, not
performance equivalence across engines or atmosphere models. Groundwork retains
its own stronger forward clamp and fixed profile/constants.

### Compiler analysis and rejected alternative

The first implementation cubed `rsqrt(x)`, following the familiar evaluation.
The pinned DXC 1.9.2609.5 hoisted only its inverse root, sinking three cube/scale
multiplications into every contributing integration step. Its complete ABBA and
BAAB comparisons did not establish a useful general gain. All 19,200 measured
rows remain retained, including the unexplained candidate-C ground draw p95 of
285.664 microseconds; no causal claim or row exclusion is made.

The delivered form instead cubes the bounded argument before `rsqrt`. Actual
DXIL confirms that cube, inverse root and final scale dominate the eight-sample
loop in normal Direct and both loops in Sunlit. The former phase Log/Exp pair is
replaced by one Rsqrt. No `precise` annotation, new shader permutation, resource,
lookup, cache or API was added. Lookup, default/legacy and Atlas remain literal
unchanged programs: only the two Direct pixel binaries change among 59 shaders.

### Native verification and measured scope

Stable source/test snapshot `86f63172e777ac3db943436e8d0eeb5c900a652d` was measured
against master `082ed7df8b0b1e142ca369ecdba558fa5a2f3d3a`. The existing verified
#269 Release baseline binary was reused: `git diff bc67c41 082ed7d -- src tests`
is empty. The later integration base `f1ef5af7b1fb849dd04c0456dea61a15cdd28ecf`
includes #270's shared packed-index bindings. Those affect mesh command recording,
not the standalone, scene-free Direct image/timing fixtures. #271's pass-plan
cache change is integrated at `831be720691e0e0f2d34257b6c5b1e61d64bdfcb`.
It retains full-key validation and changes CPU lookup only, not sky constants or
native pass commands. The final integration target
`d7055cffdfce0020ca8aee9afee71c356532c0b0` also includes #272's readonly mesh-bound
borrowing, outside the scene-free Sky path. Integrated build/native checks cover
this composition. The owner closed #112 as completed on 3 December 2026 outside
this PR, without a new measurement record; this slice makes no expanded
qualification claim.
#201 remains a conflicting measurement draft. Relevant #112/#113/#161/#162/#210
requirements retain their acceptance scope. Independent code/DXIL, separate
security and native-image UI/UX reviews found no blocking source findings.

The affected Release build validates 59 shaders with zero warnings/errors.
Twelve targeted native WARP/NVIDIA tests pass without skips: aerosol-dominant
surface/ascent/orbit, maximum coefficients, forward and oblique/backward sun,
both disk bounds, normal Direct/Sunlit, zero source, twilight continuity, original
sky/rebase and pipeline handoff. Of 260 complete baseline/candidate RGBA/depth
pairs, 253 are exact. Only 19 of 45,144,432 RGB channels differ, each by one level;
alpha and all depth bytes match. RGBA8 output alone does not prove intermediate
shader finiteness; that conclusion uses the validated input bounds above.
Independent UI/UX review used unenhanced native images and source, not interactive
WYU execution. No navigation, input or application-state flow changed.

Four isolated A-B-B-A processes on the RTX PRO 5000 Blackwell Generation Laptop
GPU, driver 32.0.15.9653, use the existing moving-eye/camera/sun 1920x1080 Direct
fixture. Each process has six phases, 40 warmups and 400 measured samples per
phase. All 9,600 measured rows are retained; all 960 warmup executions are counted
but their raw values are not exported. There are no failed or excluded timing
rows. Pooled native query results have 800 samples per version/phase:

| Phase | Draw p95 before -> after, microseconds | Draw p99 delta | Offscreen frame p99 delta |
| --- | ---: | ---: | ---: |
| Day | 163.104 -> 162.720 | -0.12% | +0.63% |
| Raised ground | 163.072 -> 162.752 | +0.10% | +0.18% |
| High-sun limb | 165.120 -> 164.672 | -0.69% | -0.18% |
| Night control | 39.232 -> 38.784 | +0.39% | +0.07% |
| Solar disk | 166.656 -> 166.240 | +0.21% | +0.14% |
| Twilight | 121.952 -> 121.504 | -0.10% | -0.03% |

The lit draw p95 differences are small (0.20–0.37%), with mixed p99 costs and
control variation. Candidate-B day frame p99 is 171.168 versus baseline-A 168.000
microseconds; pooled day frame p99 costs 0.63%. Maxima and both process orders
remain in the raw evidence; no worst-case or universal speedup is established.
These offscreen workstation observations do not close installed/reference,
physical-display, driver-memory, R09 or full #112 qualification. Default activation
and the WYU package pin remain unchanged. Required PR CI must cover the final
integrated head; local evidence does not replace it.

Raw final and rejected captures/timings, DXIL dumps, assembly/provenance identities,
build logs, TRX files and the explicit manifest are retained locally as
`direct-aerosol-evidence-86f6317.zip`, SHA-256
`291A9E89DC5132D3932D6CD950270DB6DB50B60D7D3097D1EE42C8B3156C0D8B`.

## Omit zero-source Direct solar work

### Triage and design

The 3 December refresh used master `98e3b5d604b97a48ba973a87b7d19e515e42f4e9`,
which exists and is both default and PR target. Its required Windows check passed
in [run 47192272468](https://github.com/DaveBeusing/Groundwork/actions/runs/47192272468).
All 25 open engine issues were inspected, with detailed scope review of #112,
#210–#213 and the existing handovers. #267 merged during inspection and is in
this base; its shadow bounds work is not duplicated. #201 remains a conflicting
measurement draft, with no submitted reviews or unresolved threads; its six-file
diff retains the already integrated #208 marker lineage. No merge is proposed for it.
The live branch API listed master, the old C00 probe, two historical cold CI
branches and #201's source after #267's source was removed. Local remote refs
also retain historical entries outside the current fetch mapping; these are not
additional live branches. No historical branch was deleted by this work.

P0 remains #112/#210's installed reference and outstanding GPU/driver-memory and
display gates. #211–#213 are implemented, with qualification still open; #211's
mixed-brick homogeneous subregions are a separate portable optimization candidate.
#161/#162 retain qualification, while later GPU and weather stages retain their
prerequisites. The first bounded implementation selected here is redundant work
on the existing Direct zero-radiance input, not a claim that those gates passed.

`RenderSky` admits finite nonnegative radiance. At exactly zero, the former
Direct path still computed eight solar exits and up to 32 solar density nodes
before multiplying the scattering by zero. The new uniform source branch omits
that integral and solar-disk coverage. Visible stars retain exactly the same
clipped interval, eight midpoint view densities, accumulation order and extinction;
empty or ground-occluded background pixels need no integral. Positive radiance
uses the original integrator. CPU selection also avoids acquiring the Sunlit PSO
until a positive source actually contributes. There are no new pipelines,
resources, API values or persistent caches. Lookup, Atlas and default/legacy are
excluded by the shader guards.

The design follows source/contribution separation rather than reducing sampling:
[Bruneton's reference](https://ebruneton.github.io/precomputed_atmospheric_scattering/atmosphere/functions.glsl.html)
separates optical transmission from solar-scaled scattering, while
[Godot's sky material source](https://github.com/godotengine/godot/blob/master/scene/resources/3d/sky_material.cpp)
gates solar material work by light availability. These are architectural
comparisons, not claims that the implementations or atmosphere models are equivalent.
A separate zero-source PSO was rejected: the existing uniform branch avoids
additional resource custody, acquisition and retirement.

### Targeted verification and measured tradeoffs

Implementation snapshot: `bc67c41a820b744929ee2c6b6c9a735bf1950cb4`, against the
base above. The affected Release test build passed with zero warnings/errors and
59 shader validations. Only `Preview.Sky.ps.dxil` and `Preview.SkySunlit.ps.dxil`
changed; the other 57 shader binaries match. Eight targeted functional tests pass
without skips, covering zero-source extinction/occlusion on WARP and NVIDIA,
zero-to-positive-to-zero pipeline acquisition, session handoff, lit controls,
twilight continuity and original sky regression. Independent code and separate
security reviews found no blocking defects. Independent UI/UX review inspected
native readbacks and source: 116/116 complete RGBA/depth pairs match exactly
(30 zero-source and 28 lit pairs per adapter). No interactive WYU claim is made.

The fixed-camera NVIDIA RTX PRO 5000 Blackwell Generation Laptop GPU, driver
32.0.15.9653 comparison ran A-B-B-A at 1920x1080: four fresh processes, each with
four phases, 64 warmups and 256 retained query samples per phase. All 4,096 measured
rows are retained; all 1,024 warmup executions are counted but their raw values
are not exported. There are no failed or excluded timing rows. Times below are
native draw p95 in microseconds, in process order:

| Phase | Baseline A | Candidate B | Candidate C | Baseline D |
| --- | ---: | ---: | ---: | ---: |
| Zero source, night | 38.528 | 25.632 | 25.504 | 39.104 |
| Zero source, high sun | 160.704 | 24.512 | 24.640 | 161.216 |
| Lit night control | 37.312 | 37.664 | 37.984 | 37.632 |
| Lit day control | 160.096 | 162.304 | 162.944 | 161.344 |

Zero-source draw p95 improves 33.47–34.78% at night and 84.72–84.75% for high sun;
offscreen frame p95 improves about 31–32% and 83% respectively. Lit draw p95 costs
0.94–1.38% and lit draw p99 costs 0.79–1.14%. Lit offscreen frame p95 ranges from
-0.27% to +0.95%, p99 from -0.52% to +1.15%. These bounded workstation results
support this zero-source optimization; they do not establish installed-game,
physical-display, total resource-memory or complete reference-budget acceptance.
The normal positive-source frame and the default activation policy are retained.

Raw captures, all timing rows, build logs, test TRX files, shader comparison and
an explicit manifest are retained in local `zero-solar-evidence-bc67c41.zip`,
SHA-256 `58286D887AC3B029ADD673389A80180901A77625054FFE7F04EDA1D01CC30306`.
The manifest identifies the superseded initial overlapping capture export; the
116 authoritative pairs use disjoint zero/lit paths. An initial build exhausted
D:; only this task's generated build artifacts were removed, and successful
builds used C: artifact directories. Required PR CI and final branch checks must
cover the delivered head; this local record does not substitute for them.
## Borrow immutable mesh bounds during atlas damage calculation

Refs #112. In fixed-camera atlas reuse after geometry edits, `TryGetDamage`
previously copied each previous/current `PackedMesh` before projecting its bounds.
It now borrows array entries through local read-only references, using the same
default value for missing entries. Identity shortcuts, projection, clipping,
rectangle unions and failure outputs are unchanged. No cache, resource, shader,
public interface or persistent state is added.

The approach follows read-only bounds access used in
[Filament's culler](https://github.com/google/filament/blob/main/filament/src/Culler.cpp)
and [Godot's AABB interfaces](https://github.com/godotengine/godot/blob/master/core/math/aabb.h).
Their C++ reference/restrict semantics are not claimed equivalent to C# references;
the applicable idea is avoiding whole-record copies when reading immutable bounds.

Final source snapshot `a098b91aab659f83ee4799a903f17609dc93c902` (identical tree
at `47d34669b05f630832d4579ea7e85c320eaf4709`) includes #269/#270. Parent is
`15149e3f4481baba78b411e7ea0d0ae99941d43e`, merged as `f1ef5af`.
The incoming index-binding field grows the actual managed record from 152 to
160 bytes; the complete fixed comparison was therefore repeated on that layout.
The earlier 152-byte development series remains archived separately.
Final integration also retains #271's pass-plan cache. Its `GetPassPlan` lookup
is outside this measured method; `PackedMesh` and damage arithmetic are unchanged.

The final comparison calls the actual production method using two real
production-prepared WARP geometries, real reuse identities and the same frozen
harness/dependencies in both arms. No GPU commands are submitted in timing.
.NET 10.0.14, disabled tiering/ReadyToRun, affinity mask 4; fresh processes run
A-B-B-A then B-A-A-B, with identical call counts calibrated to a 50-ms target
on the first parent arm, five samples and 25-ms warmup per case. All 2,160 timed
samples are retained across 54 cases:
two projections, 1/4/9 meshes, moved/replaced/add/remove/style/offscreen/near-plane
fallback/unchanged/empty. Inputs, all five output integers (including partial
rectangles on false), checksums and zero allocations match exactly. All 108
per-order pooled medians improve, with every candidate block below both parent
blocks; all final sample maxima are also lower. These are batch throughput
samples, not per-call p99 latency measurements.

| Nine meshes, one edited | ABBA parent → candidate ns | BAAB parent → candidate ns |
| --- | ---: | ---: |
| Projection 0, moved | 842.47 → 381.67 (−54.70%) | 872.95 → 382.97 (−56.13%) |
| Projection 0, replaced | 860.95 → 379.35 (−55.94%) | 870.75 → 379.06 (−56.47%) |
| Projection 1, moved | 901.92 → 381.51 (−57.70%) | 883.58 → 379.82 (−57.01%) |
| Projection 1, replaced | 900.70 → 380.10 (−57.80%) | 871.46 → 378.34 (−56.59%) |

JIT listings show four static 160-byte copy sites become zero; method code is
879 → 745 bytes, with the same 168-byte caller. The affected Release test build
passes with zero warnings/errors. Five existing NVIDIA atlas-damage versus full
redraw image/depth tests pass without skips on the final layout. One earlier
WARP visibility/fallback test passed; it is not an image comparison. Independent
code/render, measurement and separate security reviews inspect the stable source
and retained evidence. Required PR CI must cover the delivered head.

This saves about 0.46–0.52 microseconds per measured nine-mesh calculation. It
does not establish frame, GPU, installed-WYU or complete reference-budget gains.
Unchanged frames normally bypass this calculation through full-color reuse;
do not treat that diagnostic control as a new common frame cost. #112 and
WYU #42/#67 qualification remain open; the consumer package pin is unchanged.
The original series' overlapping empty-control block and three increased sample
maxima are preserved rather than replaced by the cleaner final series.

Harness source/binary, frozen dependencies, both raw series, JIT listings,
independent reproduction analysis, source patch, build logs and test TRX files
are retained in local `C:/temp/DamageCopyEvidence.zip`, SHA-256
`16A78B1712916EC97F55D8B1FCAFCD640B297B300BC4C0AFA9BADE34D73699C5`.

### Reuse the last matching portable pass plan

The eight-entry render-plan cache previously searched from slot zero on every
lookup. A device-local index now tries the last successful slot first, requiring
both a non-null validated plan and the complete existing `GpuPassShape` equality.
Fallback scans the same eight entries by readonly reference, updating the hint on
a hit or successful insertion. Invalid shapes still pass through the original
validator, and the original round-robin replacement policy remains unchanged.
The hint adds one integer per device; it holds no plan/resource reference.
Symbolic plans remain immutable and native bindings are checked on every use.

[Filament's OpenGL state cache](https://raw.githubusercontent.com/google/filament/main/filament/backend/src/opengl/OpenGLState.cpp)
checks the current framebuffer/buffer identity before repeating state work.
[Godot's render-pipeline binding](https://raw.githubusercontent.com/godotengine/godot/master/servers/rendering/rendering_device.cpp)
validates the requested pipeline and returns early for the current identity.
Groundwork uses that temporal-locality principle for portable descriptions, with
complete key comparison rather than trusting a pointer or a partial/hash key.
Native binding validation and command emission keep their existing ownership.

The 3 December 2026 fixed CPU diagnostic compares parent `082ed7d` with runtime
`932f659`. A real WARP owner is constructed with debug/DRED enabled before timing;
no command lists are recorded or executed. An emitted typed loop calls the actual
private `GetPassPlan`, checks every hot return against the expected plan object,
and consumes a checksum. Full keys/plans and the 42 frozen shared-parent-directory DLL file hashes
match across versions; the file inventory is not a loaded-assembly manifest. Eight processes run ABBA then BAAB, affinity 4,
.NET 10.0.15 x64, tiering/ReadyToRun disabled. Each hot case has three fixed warmups
and five samples of 1,048,576 calls; cold samples use 256 distinct keys and no warmup.
The eight-entry capacity makes every cold call a real miss, including later samples.
All 320 samples are retained; the combined column compares medians of arm medians.

| CPU lookup case | Old → new ns/call | ABBA / BAAB change |
| --- | ---: | ---: |
| Stable slot 0 | 12.39 → 9.79 | −23.15% / −17.40% |
| Stable slot 1 | 17.45 → 10.07 | −43.35% / −41.95% |
| Stable slot 7 | 47.58 → 9.91 | −79.56% / −78.55% |
| Alternating slots 0/1 | 14.83 → 13.21 | −10.57% / −11.72% |
| Alternating slots 0/7 | 29.94 → 19.08 | −36.97% / −37.25% |
| Cycling eight keys | 30.29 → 18.51 | −40.22% / −38.59% |
| Same-size, alternating final field | 16.78 → 20.17 | **+18.43% / +19.73%** |
| Cold miss | 1742.58 → 1578.71 | −12.26% / −6.00% |

Hot lookups allocate zero bytes; cold creation retains the original 2,752 bytes
per call. Ordinary alternating keys differ in width, permitting early mismatch.
The adversarial same-size pair differs only in the final `SkyInitializesColor`
field: it costs a repeated **3.39 ns / 20.23%** combined. The hint is therefore
not a universal win. Results cover the combined hint/readonly-scan implementation
and include loop/identity-check overhead, not solely the hint instruction cost.
The measured GetPassPlan body grows 489 → 584 native bytes; the observation loop
is 285 bytes for both. These nanosecond CPU-component results establish no frame,
GPU, physical-display or installed-WYU gain and do not close #112 qualification.

Four new real-WARP-owner tests cover stable/alternating keys, invalid requests,
ring eviction, every shape field and material-array identity. Together with the
existing plan, sky-initialization and independent-target/live-binding checks,
13 targeted tests pass without skips on implementation base `082ed7d`. The affected
Release build has zero warnings/errors; all 59 shader payloads match that parent.
Independent code, test, measurement and separate security reviews pass; source
UI/UX assessment finds no changed interface flow. Integration of #270 changes
mesh binding/layout, leaving the measured cache function and key definition intact.

A preceding paired-frustum experiment is **not delivered**. Its 680-sample fixed
series retained a 161.13% full-reject-96 regression and 37.56% no-damage-preparation
cost despite other positive cases. Untimed checks confirmed identical classifications,
correct call counts and identical predicate code; the large wrapper-level cost's
cause remains unproven. Both broken initial harness smokes and their correction
are retained. No selected positive rows were used to accept that experiment.
Rejected archive: `C:/Users/david.beusing/AppData/Local/Temp/Groundwork-damage-frustum-rejected-evidence.zip`,
SHA-256 `16BB84F705ECE02DB4F371E2C24B77F18398B2DE0512EBF0551C4B18FD8D91E9`.

Delivered-candidate evidence: `C:/Users/david.beusing/AppData/Local/Temp/Groundwork-pass-plan-last-hit-evidence-final.zip`,
SHA-256 `45C0F4B6C51F7647E7BCAD059CF88196AD104256F9B1B3BB460013CA4FAD68BB`.
It preserves source snapshots, frozen renderers/shared dependencies, both harness
versions, raw samples, scripts, smokes, JIT captures, TRX and payload hashes.

The integrated candidate on master base "f1ef5af" also passes the affected Release
build and all 13 targeted cases without skips; the lookup implementation and full
key definition are unchanged. The additional TRX is retained at
"C:/Users/david.beusing/AppData/Local/Temp/Groundwork-pass-plan-evidence/integrated-verification/pass-plan-integrated.trx".
