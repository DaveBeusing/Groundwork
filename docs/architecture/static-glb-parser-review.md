# Static GLB parser dependency review

Issue: Groundwork #213, roadmap #210. Scope: offline static asset tool only.

## Selected dependency

`SharpGLTF.Core` is pinned to exact NuGet range `[1.0.7]`; `packages.lock.json` fixes the package SHA-512. Package metadata pins upstream commit `acbc151e70d65ceb8bec24fa95f0067d0e5ed933`, author Vicente Penades, MIT license. The net10.0 assembly has no transitive packages. Core provides schema/content validation without Toolkit geometry generation, rendering or image-decoding dependencies. The existing deterministic byte encoders remain Groundwork-owned.

Sources reviewed: [package](https://www.nuget.org/packages/SharpGLTF.Core/1.0.7), [read settings](https://github.com/vpenades/SharpGLTF/blob/acbc151e70d65ceb8bec24fa95f0067d0e5ed933/src/SharpGLTF.Core/Schema2/Serialization.ReadSettings.cs), [read context](https://github.com/vpenades/SharpGLTF/blob/acbc151e70d65ceb8bec24fa95f0067d0e5ed933/src/SharpGLTF.Core/Schema2/Serialization.ReadContext.cs), [accessor validation](https://github.com/vpenades/SharpGLTF/blob/acbc151e70d65ceb8bec24fa95f0067d0e5ed933/src/SharpGLTF.Core/Schema2/gltf.Accessors.cs).

## Trust and limits

Groundwork checks the GLB header/chunks, JSON size/depth/duplicates, all collection and accessor counts, buffer offsets and embedded resources before invoking the parser. Sparse accessors, external/data URIs and extensions are rejected before it runs. The stream-only `ModelRoot.ReadGLB` uses a throwing satellite resolver; no path/directory loader, image decoder callback or JSON rewriting is enabled. Strict validation checks references and content, including POSITION bounds, indices and normal attributes. Parser errors are replaced with a constant diagnostic so attacker-controlled names do not enter logs. The platform PNG decoder is still downstream of PNG dimensions/chunk/inflate checks.

NuGet's vulnerability audit, including transitives, reported no known vulnerable packages on 2026-12-03. This is a point-in-time advisory check, not a proof of absence of defects. The dependency is limited to `eng/StaticGlbCooker`; runtime projects and NuGet engine packages do not reference it. Re-review sources, limits, lockfile and fixtures before changing the version.

## Validation and compatibility

Targeted tests cover strict schema rejection, malformed offsets/indices, external paths, input counts, bounded PNG inflate, deterministic bytes, geometry/texture independence and cache fallbacks. Original Boulder 01 LODs and the construction block preserve exact WYU WORB geometry hashes. Manifest additions are optional for existing v1 consumers. This work reuses the material and texture contracts behind #161/#162 and the merged Groundwork #221 / WYU #116 solution, rather than introducing a parallel runtime format.

The optional previous bundle is a trusted local incremental-build cache. Texture source/recipe, content hashes and GWTX validation protect against stale or accidentally corrupted data; they do not authenticate a malicious cache producer. Clean cooking remains the validation route for externally obtained bundles. Sources remain untrusted on both paths and go through identical bounded validation.
