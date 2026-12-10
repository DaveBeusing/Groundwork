# Prop alpha-mask binding

Refs #114 and #162. This optional prop-only material contract reuses the existing immutable palette, shared texture owner and material PSO. Terrain material descriptors, terrain opacity proofs, current-world admission and resource/fence authority are unchanged.

A `PropMaterialPaletteEntry.AlphaMaskCutoff` is null for ordinary opaque material or a finite value in[0,1] with a BaseColor texture. The cutoff belongs to palette equality and visual revision. `D3D12PropAsset.AlphaMaskRequired` additionally declares that both opaque LODs have complete matching GWVA. It cannot be combined with the separate transparent-blend path.

A required mask group draws only with the matching mask entry, exact current prop BaseColor target/reference and native ready device/epoch/slot/generation, plus the material PSO. Missing maps, stale identities, unavailable PSOs or asset/entry mismatch skip that group before the ordinary opaque fallback. This does not wait for readiness or grant protected-work admission. Other groups keep their original reference offsets; existing opaque assets keep their numeric fallback.

The existing material row remains80bytes, constant stride2816bytes and root budget51DWORD. Offset76, formerly padding, holds an enabled high bit and the nonnegative cutoff float bits. The shared material pixel shader samples BaseColor RGBA once and applies `clip(alpha-cutoff)` before shading. Passing fragments retain opaque depth writes; discarded fragments write neither colour nor canonical depth. Missing-row payload remains opaque.

GWMAT-v1 import remains opaque. This first adapter supplies the prop-only mask policy separately; a glTF-MASK import requires an explicit future schema extension. The existing Point/Wrap, SampleLevel0 material sampling remains unchanged. Screen-derived mip selection, coverage-preserving cutout mips and final foliage-art quality are not supplied by this slice. Props currently neither cast shadows nor receive the terrain shadow map.

New shader revisions need their own actual WARP/NVIDIA pixel/depth and lifetime evidence. Do not transfer c037-specific capture/pixel qualifications or general optical coverage. Planned targeted checks cover cutoff/revision validation, unchanged layout, both LODs, spatial holes with depth, rebase, missing/retired maps, PSO denial and opaque fallback preservation. Builds and native execution await the coordinated validation slot.
