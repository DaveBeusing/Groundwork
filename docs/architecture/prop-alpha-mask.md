# Prop alpha-mask binding

Refs #114 and #162. This optional prop-only material contract reuses the existing immutable palette, shared texture owner and material PSO. Terrain material descriptors, terrain opacity proofs, current-world admission and resource/fence authority are unchanged.

A `PropMaterialPaletteEntry.AlphaMaskCutoff` is null for ordinary opaque material or a finite value in[0,1] with a BaseColor texture. The cutoff belongs to palette equality and visual revision. `D3D12PropAsset.AlphaMaskRequired` additionally declares that both opaque LODs have complete matching GWVA. It cannot be combined with the separate transparent-blend path.

A required mask group draws only with the matching mask entry, exact current prop BaseColor target/reference and native ready device/epoch/slot/generation, plus the material PSO. Missing maps, stale identities, unavailable PSOs or asset/entry mismatch skip that group before the ordinary opaque fallback. This does not wait for readiness or grant protected-work admission. Other groups keep their original reference offsets; existing opaque assets keep their numeric fallback.

The existing material row remains80bytes, constant stride2816bytes and root budget51DWORD. Offset76, formerly padding, holds an enabled high bit and the nonnegative cutoff float bits. The shared material pixel shader samples BaseColor RGBA once and applies `clip(alpha-cutoff)` before shading. Passing fragments retain opaque depth writes; discarded fragments write neither colour nor canonical depth. Missing-row payload remains opaque.

GWMAT-v1 import remains opaque. This first adapter supplies the prop-only mask policy separately; a glTF-MASK import requires an explicit future schema extension. The existing Point/Wrap, SampleLevel0 material sampling remains unchanged. Screen-derived mip selection and final foliage-art quality are not supplied by this slice. The optional offline alpha-coverage recipe below prepares mip data; it does not change current SampleLevel0 runtime selection. Props can cast shadows with their mask ([prop casters](../wp15-cascades.md#prop-casters)). They do not receive the terrain shadow map.

New shader revisions need their own actual WARP/NVIDIA pixel/depth and lifetime evidence. Do not transfer c037-specific capture/pixel qualifications or general optical coverage. Planned targeted checks cover cutoff/revision validation, unchanged layout, both LODs, spatial holes with depth, rebase, missing/retired maps, PSO denial and opaque fallback preservation. Builds and native execution await the coordinated validation slot.

## Optional coverage-preserving mip cook

`new TextureCookRecipe(TextureColorSpace.Srgb, TextureSemantic.Color, mipCount) { AlphaMaskCutoff = .5f }`
opts TGA32-generated RGBA8 colour maps into alpha-test coverage preservation. Use the same cutoff in the
prop palette. This new cook option accepts either signed zero, or a finite cutoff from the smallest
positive normal F32 value (1.17549435e-38) through1. Positive subnormal cutoffs are rejected by cook and
read because shader flush-to-zero could change their alpha-test result. Existing runtime cutoff policy
is unchanged. Null keeps byte-identical recipe-v1 output; normal/data maps and supplied BC1 prefixes
reject this option. Source SHA256 is unchanged, while the cooked asset ID covers the recipe and payload.
Recipe v2 adds one IEEE754 cutoff word after the layout-length word (offset116); the existing manifest,
importer, texture formats and mip records remain unchanged. The reader accepts v1 and v2, validates the
cutoff and source/format/semantic combination before allocation, and rechecks the full asset hash.
Earlier readers reject v2; publish and consume a verified supporting package before cooking consumer assets.

The top mip and all RGB channels stay unchanged. Each lower mip uses the existing semantic filter,
then a deterministic 256-bin histogram selects an alpha scale with the nearest achievable passing-texel
fraction to the original top level. Passing means normalized RGBA8 alpha >= cutoff, matching clip equality.
Ties prefer unchanged alpha. Equal-alpha texels remain equal; no dither or fabricated spatial detail is added.
Consequently very small mips or uniform alpha groups may not represent the exact source coverage. This is
global texture coverage, not an independently preserved atlas-chart silhouette or a filtered-screen guarantee.
The extra scratch is1024 stack bytes per adjustment, with no second decoded image or runtime resource.
Existing source/decoded/cooked limits include the four-byte recipe extension. Runtime residency, shadows,
LOD selection, installed foliage appearance and performance qualification remain separately required.
