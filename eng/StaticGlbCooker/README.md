# Static GLB cooker

The Windows command-line importer converts a bounded subset of [glTF 2.0 GLB](https://registry.khronos.org/glTF/specs/2.0/glTF-2.0.html) into immutable geometry, material and texture files. It uses the platform PNG decoder after checking dimensions, chunk boundaries and decompressed scanline lengths. Groundwork's `TextureCooker` creates the final texture envelopes. A finished bundle contains no GLB or PNG source and can be distributed for offline consumption.

## Build and run

From the Groundwork checkout, with its pinned .NET SDK:

```powershell
dotnet restore eng/StaticGlbCooker/StaticGlbCooker.csproj --locked-mode
dotnet build eng/StaticGlbCooker/StaticGlbCooker.csproj --no-restore -c Release
& ./artifacts/bin/StaticGlbCooker/release/StaticGlbCooker.exe 'source.glb' 'new-output-directory' 'source-identity' 'CC0-1.0'
& ./artifacts/bin/StaticGlbCooker/release/StaticGlbCooker.exe 'updated.glb' 'new-revision-directory' 'source-identity' 'CC0-1.0' 'new-output-directory'
python eng/Test-StaticGlbCooker.py artifacts/bin/StaticGlbCooker/release/StaticGlbCooker.exe
```

Supply the asset's reviewed identity and license expression. Both become part of the manifest. Use the same identity and license for different copies of identical source files. The tool requires a new destination and publishes the completed directory by renaming a staging directory on the same volume. A validation error leaves any earlier output intact.

## Supported input

- One embedded BIN buffer with indexed triangle primitives. Each primitive has float POSITION and may have float NORMAL, TANGENT and TEXCOORD_0. The optional scene has one identity root node per mesh. Bake transforms before export. Geometry remains Y-up in the glTF coordinate convention.
- Opaque, single-sided metallic-roughness materials with optional embedded, noninterlaced 8-bit RGB/RGBA PNG input and repeat/linear sampling. glTF's packed channels are split into grayscale roughness, metallic and occlusion textures. Textured primitives require TEXCOORD_0. The normal image preserves the glTF tangent-space channels.
- GLB source ≤ 64 MiB, its JSON ≤ 2 MiB with depth ≤ 32, up to 32 meshes and 64 primitives. Aggregate limits are 500,000 vertices and 1,000,000 indices, with Groundwork's per-mesh limits applied in addition. Images are ≤ 8 MiB and 1,024 pixels per dimension. Bundle output including its manifest is ≤ 64 MiB.
- External resources, URI images, extensions, skinning, morph targets, transforms, and unsupported accessor or image encodings are rejected. The test script generates its own source fixtures and needs only Python's standard library.

## Bundle format

The versioned manifest records the whole-source SHA-256, settings, importer version, primitive-to-material bindings and hashes for all cooked files. Output paths derive from content hashes. Texture records include the embedded PNG hash and canonical Groundwork texture asset ID. A texture-only edit leaves geometry and vertex-attribute hashes unchanged.

An optional previous bundle lets the cooker reuse unaffected geometry and attribute files without running their encoders. The importer bounds and validates each candidate's current payload identity and compares its canonical values directly with the current source. It ignores manifest-supplied file paths. Absent, stale, corrupt, and semantically different candidates fall back to clean encoding. Reuse counts are reported on standard error and do not appear in the manifest, so a reused bundle is byte-identical to a clean cook. Textures and material descriptors are still cooked each run. Output is always a complete atomic bundle with independent files.

- `.worb` uses the existing WYU WORB 1 header, mesh positions and triangle indices.
- `.gwva` uses the `GWVA` magic followed by version, vertex count and a flags word, each little-endian uint32. Flag bits 0, 1 and 2 identify packed float32 arrays for normals, UV0 and tangents, written in that order with three, two and four components per vertex respectively.
- `.gwmat` is the versioned JSON PBR descriptor and texture binding.
- `.gwtx` is the Groundwork canonical cooked texture envelope.

WYU's existing WORB path can consume geometry from the bundle. Material and attribute sidecars still require an installed consumer integration for these bundle formats and the original Boulder 01 authoring/decimation workflow remains a separate source preparation step.
