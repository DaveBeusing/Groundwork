# Shared resource and material boundary (G01–G06)

G04/G05 design handoff, 6 December 2026. Groundwork master `5a20da3999bf7ca90e5122f489187f0e31f7f493`, WYU master `a3000b061dacfb2730f7e9f727412a923880f3e6`; both defaults and targets are `master`. PR #289 is merged. Native integration remains with the G01 owner; no native file handoff or implementation approval is claimed.

## Reuse and capability gaps

| Concern | Existing mechanism | Boundary |
| --- | --- | --- |
| Materials | `MaterialPalette`, `PbrMaterialDescriptor`, `MaterialTextureReference/Set` | Canonical nonzero terrain `ushort` IDs differ from `PropModel.Material` uint batching keys; never cast between them. |
| Streaming | `D3D12TextureHandoff/Owner`, `GpuTextures` | Reuse existing reservations, per-slot sequences, mip tiers and 32-slot capacity; no second prop/terrain manager. |
| Bindings | `GpuTerrainMaterialSet/Upload`, shared shadow/material heap | Native rows currently sample base color, normal, roughness and metallic; portable AO/emissive references do not imply native support. |
| Attributes | Packed geometry, GLB WORB/GWVA sidecars | `RenderMesh` has no public prop UV/tangent sidecar route. Cooked attributes do not establish live textured props. |
| Provenance | `eng/StaticGlbCooker` GWMAT/GWVA/GWTX manifest, source/license/hash and dependency graph | Reuse clean/incremental cooking; preserve occlusion texture strength explicitly. No second manifest or runtime online import. |
| Passes | `Passes/RenderPlanValidator`, initialized subresources and generation-aware IDs | Whole-buffer pass declarations are not byte-range geometry updates; UAV/indirect changes belong to G01. |

## Common handoff semantics

Align with G01's shared GPU scene design revision 1: GPU `(slot:uint32,generation:uint32)` references are renderer-epoch-local, nonzero when valid, and distinct from canonical object identity. A complete zero pair is null; generation exhaustion never wraps into a live identity. These are design requirements, not an installed GPU Scene or a new ID allocator. The corresponding [G01–G03 design in PR #291](https://github.com/DaveBeusing/Groundwork/pull/291) requires separate review and integration; neither PR authorizes the other lane's native implementation.

| Handoff | Required data | Validation/owner |
| --- | --- | --- |
| G03 geometry → G01/G04 | Stable canonical object key, scene/geometry/backing generation, vertex/index offset/length/stride, first index, signed base vertex, bounds, terrain/content revision | G01 owns layout. Check arithmetic, range, alignment, actual index/vertex bases and capacities. Adapt existing packed storage. |
| G05 material → G01 | Presentation material slot/generation, immutable descriptor and cooked semantic IDs, binding revision | Explicit adapters map terrain palette IDs and prop/submesh GWMAT identities to the shared presentation table. Fallback on missing mapping. Native descriptor indices/pointers never enter canonical data or cooked assets. Concrete public resolver awaits owner agreement. |
| Changed ranges → G04 | Exact acknowledged base and target revision/generation; bounded sorted/coalesced slot intervals and corresponding validated byte ranges | Reserve range storage/staging first; reject stale/out-of-bounds inputs. Missing base or overflow uses bounded full resynchronization or authorized predecessor. Never silently drop updates or overwrite GPU readers. |
| Frame latch | Authorized world/view, terrain/collision publication, origin, renderer/device epoch, geometry/material/binding and optical revisions | Existing render owner resolves one immutable snapshot for shadows, terrain, props and future indirect draws. Late completions wait for another boundary. Existing revocation/first-content/receipt authority stays intact. |
| Retirement | Exact allocation, descriptor slot/table/heap version, staging and scratch custody; last copy/draw/Present use | Portable references have no fence authority. Existing owner assigns fences, settles credit once and quarantines uncertain execution. |

Batch compatibility fixes pipeline, topology, geometry views/strides, root bindings, sidedness and material policy. Preserve visibility/LOD/material ordering and shadow eligibility. ExecuteIndirect references the same snapshot as CPU draws and retains separate terrain/prop qualification. Material/camera/weather-only changes request no bricks, canonical revisions or geometry rebuilds.

## Admission, memory and pressure

Reuse the atomic visual reservation vector before dispatch/allocation: request/worker/result slots, source, decode/scratch, cooked payload, copy-footprint staging, actual aligned native bytes, descriptors and heap versions. Include resident predecessor, candidate and retiring overlap; transfer credit without gaps. Cancelled workers remain charged until drained. Keep protected movement/edit/recovery envelopes and current texture/prop upload quanta/arbitration unchanged.

Report separately: CPU source/payload/scratch; actual copied bytes; copy-footprint staging; driver-aligned backing; persistent geometry/textures/descriptors; frame-transient/history; semantic live/staged/retiring generations. Existing `D3D12ResourceDiagnostics` / `GpuResourceObservations` live/retained custody categories are disjoint accounting categories, not synonyms for residency states. Do not double-add overlapping categories; report retained reason and unknown-size flags.

Logical mip demotion releases no backing bytes. Staging settles after last copy; resources/descriptors/heaps after last GPU read. Failed/unassigned signals and synthetic fence sentinel grant no reuse. Stop/resize/recovery retain existing quarantine and confirmed-removal rules. Scratch reuse needs settled CPU/GPU consumers. Transient targets still need initialized ranges and fence custody; apparent disjoint pass lifetimes do not authorize aliasing under the current validator.

Under pressure coalesce demand, service protected work, retain usable lower mip/current material or pre-reserved fallback, and bound optional retries. No unbounded descriptors/history/scratch or blocking optional waits. Proposed resource-vector changes require an owner-reviewed admission amendment.

## Evidence before structural optimization

Merged `docs/validation/wp16-prop-performance.md` already records cached ordering/counting scratch and reference reuse: zero dense metadata over 4,000 candidate frames; LOD metadata 1,721,920 B versus 1,664,032,000 B; zero uploads in all 1,870 unchanged-coverage/LOD consecutive frames. Native backing is 4,259,840 B and maximum upload 32,000 B in that diagnostic source-overlay fixture. These are not installed qualification results. Reuse this work; PR #285 owns its further runtime/performance work.

`benchmarks/guides/Tex03MipResidency.md` measures committed backing/copy traffic and predecessor retirement; it does not compare placed suballocation or observe OS residency budgets. No measured allocator benefit is established. Keep committed mip-tier replacements; no speculative suballocator, transient aliasing, bindless or virtual textures.

Before such a change, coordinate an exclusive experiment with the recovery lane. Preserve exact source/package/driver/workload/raw failed attempts. Compare equal content/quality: allocation count, useful/aligned/wasted bytes, fragmentation, live/staged/retiring peaks, descriptors/heaps, upload calls/bytes, CPU preparation/record and GPU copy/pass/frame p95/p99, protected-ready latency, edit churn and fence-delayed reuse. Require measured benefit within current budgets and reviewed lifetime rules; no new threshold is adopted here.

## Normal mapping, lighting and asset integration

Use one opaque linear metallic-roughness descriptor for terrain/props/vegetation. Base color/emissive decode sRGB; normals/AO/roughness/metallic are linear. Terrain retains canonical triplanar mapping. UV props consume checked GWVA normal/tangent inputs: normalize normal, orthogonalize tangent, `bitangent = handedness * cross(normal,tangent)`, handedness exactly ±1; positive green follows bitangent. `MaterialTangentBasis.TryCreate` supplies this portable validation, not a vertex upload pipeline. Invalid/missing basis needs deterministic asset rejection or disabled normal mapping in the future consumer. For nonuniform transforms use inverse-transpose normals, transformed/reorthogonalized tangents and reflection-adjusted handedness; current cooker requires baked transforms.

Keep visual revision separate from saved catalogue semantics, and geometry hashes separate from material/texture hashes. Preserve AO texture strength and identify unsupported maps. Current opaque support does not authorize alpha/two-sided vegetation. Shadow visibility shares the geometry/material snapshot and existing quotas.

IBL #215 retains qualified PBR/mip, cooker and sky prerequisites. Plan common environment identity/orientation, linear sun/sky irradiance, prefiltered-specular/BRDF data and one final exposure/display transform with G06. Current GWTX single-layer 2D RGBA8/BC1 is not HDR/cube support. New formats require bounded validated cooking/lifetime extensions.

Portable tests establish numeric contracts only. Native UV material binding, environment resources and GPU Scene need the central owner's handoff, affected native correctness tests, reviews and CI. Preserve #161/#162, #113/#114, #111/#112 and all feature activation gates; installed composition stays WYU #67. See [optical contract](optical-composition-contract.md) and [G07 follow-up](simulation-scalability-follow-up.md).

## Cooked input implementation · 6 December 2026

The [portable GWMAT/GWVA readers](../../src/Groundwork.Rendering/Assets/README.md)
now validate existing cooked bytes into immutable vertex attributes and the shared
PBR descriptor, preserving all six texture references and AO texture strength.
The existing cooker exercises those consumers before publication, including
cache reuse. G01–G03 confirmed hash/count/recipe pairing and later resolution into
its epoch-local slot/generation and exact latched descriptor/heap snapshot.
No native file ownership was transferred. A parsed asset is not a GPU-ready binding;
prop uint keys still cannot be narrowed to terrain ushort IDs. Native UV material
sampling, admission/accounting, unsupported AO/emissive shaders and installed
qualification remain open. No start, performance or activation gate changes.

## Opt-in native opaque prop UV binding · 6 December 2026

The next implementation uses the existing **volume** prop renderer. Supply both
`D3D12PropAsset.NearAttributes` and `FarAttributes` from checked GWVA inputs,
with normals, UVs and tangents matching each mesh. Missing one side, wrong counts,
transparent models or terrain-mapping sidecars on attributed meshes are rejected.
Omitting both retains the existing color path. Positive uniform instance scale and
quaternion rotation preserve the authored tangent handedness; no nonuniform transform
or alpha/two-sided vegetation support is introduced.

Attach the existing `D3D12PropCells` and `D3D12TextureHandoff` to the same volume
renderer. Publish a complete immutable cut with `PublishMaterials(view,
terrainPalette, propPalette, targets)`: both palettes use the same nonzero visual
revision. Include the current terrain palette even when changing only props; use
an empty terrain palette when there are no terrain materials. Prop entries use
`PropMaterialPaletteEntry(uint key, descriptor)` and targets use
`D3D12TextureSlot.ForProp(key, semantic)`. Keys `0`, `65537` and `uint.MaxValue`
remain distinct from terrain `ushort` IDs. The descriptor's exact texture reference
must match each target. Request, complete and install using the existing bounded
texture handoff; parsing/cooking alone never grants native readiness.

For example, after obtaining the renderer's authorized `view`:

```csharp
var props = new PropMaterialPalette(revision,
    [new PropMaterialPaletteEntry(propKey, material)]);
var target = new D3D12TextureTarget(
    D3D12TextureSlot.ForProp(propKey, MaterialTextureSemantic.BaseColor),
    sequence, material.Textures.BaseColor!);
stream.PublishMaterials(view, terrainPalette, props, [target]);
```

Publish all six referenced targets when present. Base color and emissive use sRGB
SRVs; normal, roughness, metallic and AO use linear SRVs. Samples multiply their
numeric factors, including AO texture strength; packed normal-alpha roughness is
supported. Pending maps use numeric factors. Unknown keys use untextured magenta,
including when valid key zero has resident maps. This is direct GGX lighting and
existing fog, without new IBL, HDR, shadow-receiver or environment qualification.

The 36-byte normal/UV/tangent sidecar lives in the same prop geometry arena and is
included in retained source, upload-slice and actual native backing accounting.
Terrain and prop materials share the existing 32 targets/descriptors and combined
32 material entries. The two aligned terrain/prop constant resources reserve from
the same native ceiling; replacements and retiring predecessors remain charged.
The prop CBV has a 16-byte header, separate 80-byte fallback and 32 80-byte rows;
its ring stride is 2816 bytes. The root signature uses 51 DWORDs.

One outer immutable material snapshot latches the prop palette and exact texture
slot/generation/heap identities through existing recording/retry custody. Sampled
resources and constants retain target-local fence tracking. No central render owner,
mesh geometry, frame-admission or background-reuse authority is replaced. PR #285
remains a separate unmerged optimization lane; its GpuProps changes must be reconciled
against these draw bindings when integrated. This implementation changes no #226
runtime, installed-reference, performance or default-activation gate.
