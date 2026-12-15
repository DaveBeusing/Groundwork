# Static GLB cooker

The headless Windows command-line importer converts a bounded subset of [glTF 2.0 GLB](https://registry.khronos.org/glTF/specs/2.0/glTF-2.0.html) into immutable geometry, material and texture files. SharpGLTF.Core **1.0.7** performs strict glTF schema/content parsing after the bounded Groundwork preflight; canonical extraction preserves the existing WORB/GWVA contracts. The parser is an exact-version, locked **offline-tool-only** dependency, with no new engine/runtime dependency. It uses the platform PNG decoder after checking dimensions, chunk boundaries and decompressed scanline lengths. Groundwork's `TextureCooker` creates the final texture envelopes. A finished bundle contains no GLB or PNG source and can be distributed for offline consumption.

## Build and run

From the Groundwork checkout, with its pinned .NET SDK:

```powershell
dotnet restore eng/StaticGlbCooker/StaticGlbCooker.csproj --locked-mode
dotnet build eng/StaticGlbCooker/StaticGlbCooker.csproj --no-restore -c Release
& ./artifacts/bin/StaticGlbCooker/release/StaticGlbCooker.exe 'source.glb' 'new-output-directory' 'source-identity' 'CC0-1.0'
& ./artifacts/bin/StaticGlbCooker/release/StaticGlbCooker.exe 'updated.glb' 'new-revision-directory' 'source-identity' 'CC0-1.0' 'new-output-directory'
python eng/Test-StaticGlbCooker.py artifacts/bin/StaticGlbCooker/release/StaticGlbCooker.exe
python eng/Test-StaticGlbFixtures.py artifacts/bin/StaticGlbCooker/release/StaticGlbCooker.exe
```

Supply the asset's reviewed identity and license expression. Both become part of the manifest. Use the same identity and license for different copies of identical source files. The tool requires a new destination and publishes the completed directory by renaming a staging directory on the same volume. A validation error leaves any earlier output intact.

## Supported input

- One embedded BIN buffer with indexed triangle primitives. Each primitive has float POSITION and may have float NORMAL, TANGENT and TEXCOORD_0. The optional scene has one identity root node per mesh. Bake transforms before export. Geometry remains Y-up in the glTF coordinate convention.
- Opaque, single-sided metallic-roughness materials with optional embedded, noninterlaced 8-bit RGB/RGBA PNG input and repeat/linear sampling. glTF's packed channels are split into grayscale roughness, metallic and occlusion textures. Textured primitives require TEXCOORD_0. The normal image preserves the glTF tangent-space channels.
- GLB source ≤ 64 MiB, its JSON ≤ 2 MiB with depth ≤ 32, up to 32 meshes and 64 primitives. Aggregate limits are 500,000 vertices and 1,000,000 indices, with Groundwork's per-mesh limits applied in addition. Images are ≤ 8 MiB and 1,024 pixels per dimension. Bundle output including its manifest is ≤ 64 MiB.
- Each mesh has at most 98,304 vertices and 147,456 indices, matching `RenderMesh`. There are at most 512 buffer views/accessors and 2,000,000 aggregate accessor records (including unused accessors), 64 materials/images/textures/samplers, 32 nodes and one scene. Decode uses at most 4 MiB RGBA plus the 18-byte TGA header per image operation, bounded PNG inflate scanlines, and a 6 MiB cooked texture limit. These offline limits do not increase WP16 runtime budgets.
- External resources, URI images, extensions, skinning, morph targets, transforms, and unsupported accessor or image encodings are rejected. The test script generates its own source fixtures and needs only Python's standard library.

## Bundle format

The versioned manifest records the whole-source SHA-256, settings, importer version, primitive-to-material bindings and hashes for all cooked files. Output paths derive from content hashes. Texture records include the embedded PNG hash and canonical Groundwork texture asset ID. A texture-only edit leaves geometry and vertex-attribute hashes unchanged.

An optional previous bundle lets the cooker reuse unaffected geometry and attribute files without running their encoders. The importer bounds and validates each candidate's current payload identity and compares its canonical values directly with the current source. It ignores manifest-supplied file paths. Absent, stale, corrupt, and semantically different candidates fall back to clean encoding. Reuse counts are reported on standard error and do not appear in the manifest, so a reused bundle is byte-identical to a clean cook. With `textureRecipeVersion = 1`, unchanged texture inputs also reuse bounded, hash- and format-validated texture payloads after checking decoded source identity and the complete texture recipe, including optional alpha-mask presence and exact cutoff bits. The current opaque embedded recipe cannot reuse a coverage-preserving v2 candidate, even when its pixels match. Changed maps are cooked through `TextureCooker`; material descriptors are cheap canonical dependency records and are regenerated. The optional previous directory is a **trusted local build cache** produced by this cooker: hashes detect accidental corruption but do not authenticate a cache author. Use a clean cook to verify externally received bundles; do not use untrusted bundles as build caches. A cache miss or incompatible recipe falls back to clean cooking. Output is always a complete atomic bundle with independent files.

- `.worb` uses the existing WYU WORB 1 header, mesh positions and triangle indices.
- `.gwva` uses the `GWVA` magic followed by version, vertex count and a flags word, each little-endian uint32. Flag bits 0, 1 and 2 identify packed float32 arrays for normals, UV0 and tangents, written in that order with three, two and four components per vertex respectively.
- `.gwmat` is the versioned JSON PBR descriptor and texture binding.
- `.gwtx` is the Groundwork canonical cooked texture envelope.

WYU's existing WORB path can consume geometry from the bundle. Material and attribute sidecars still require an installed consumer integration for these bundle formats and the original Boulder 01 authoring/decimation workflow remains a separate source preparation step.

## Portable consumer validation

The existing GWMAT/GWVA version-1 outputs are now consumed by the bounded,
hash-checked [portable readers](../../src/Groundwork.Rendering/Assets/README.md).
The cooker checks both newly encoded and reused attribute sidecars, and each
material sidecar, before atomic publication. All six texture semantics and the
separate AO texture strength are retained; a full-map fixture covers mirrored
tangents. This adds no output format, runtime parser dependency or native binding.
Zero/parallel tangent bases are rejected rather than being published as usable
normal-map inputs. Installed UV-textured props and descriptor admission remain a
separate native integration.

## Dependency and extension contract

The manifest retains format/importer version 1 for the existing WYU consumer. Additive `parser`, `textureRecipeVersion`, `dependencyGraphVersion` and `dependencies` fields identify this toolchain and its version-1 cooked-file graph. Every cooked file has one graph node. Material nodes depend on their distinct texture files; geometry, attribute and texture nodes are independent leaves. Primitive records bind geometry, attributes and material without making a material or texture part of the mesh hash. Source identity, license expression and whole-GLB hash remain provenance, not geometry cache keys. File ordering uses ordinal comparisons and output contains no paths, timestamps or cache-hit counters.

The authentic [Boulder and construction fixtures](../fixtures/static-glb/README.md) pin the WYU mesh hashes and generated GLB hashes. They test offline conversion of already prepared geometry, not upstream Blender decimation or installed visual/performance qualification. WYU #116 already provides the paired cooked consumer; the original #44/#67 installed WP16/PBR qualification remains separately owned. This tool changes no native D3D12 pipeline or voxel generation.

Future meshlets should be additional versioned derived files keyed by geometry plus vertex-attribute hashes and meshlet recipe. Future GPU residency belongs in a consumer that validates these manifests under existing upload/retirement budgets. Neither extension is implemented here.

See [parser dependency review](../../docs/architecture/static-glb-parser-review.md).
