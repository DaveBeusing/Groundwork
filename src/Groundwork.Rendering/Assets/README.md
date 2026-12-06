# Cooked material and vertex inputs

`CookedMaterialReader` and `CookedVertexAttributesReader` consume the existing
StaticGlbCooker GWMAT/GWVA version-1 sidecars. They do no file/network access,
texture decoding, native allocation or renderer publication. Load bounded bytes
and reserve worker/payload capacity outside simulation/render recording first.
Keep the borrowed input stable until each read returns.

```csharp
var materialError = CookedMaterialReader.Read(gwmatBytes, declaredMaterialSha256,
    new CookedMaterialLimits(16 * 1024, 6 * 1024 * 1024), out var material);
var attributeError = CookedVertexAttributesReader.Read(gwvaBytes, declaredAttributesSha256,
    geometryVertexCount,
    new CookedVertexAttributeLimits(16 + RenderMesh.MaximumVertexCount * 36,
        RenderMesh.MaximumVertexCount * 36, RenderMesh.MaximumVertexCount), out var attributes);
// Admit neither result unless its error is None and the bundle/geometry pairing is current.
```

Expected digests are the existing manifest's 64 lowercase file SHA-256 values,
without an `sha256:` prefix. `SourceSha256` identifies the cooked sidecar, not the
original GLB. Hashes establish content identity, not trusted authorship. Geometry,
source/license/recipe and primitive-to-material association remain the existing
bundle's responsibility. The readers introduce no second manifest or registry.

GWMAT parsing has a 64 KiB maximum source ceiling plus a caller-selected smaller
cap and fixed schema/depth/field counts. It rejects duplicate, absent, unknown or
wrong-type fields, unsupported versions and invalid finite ranges. Six nullable
map slots become the existing `MaterialTextureSet`; base color/emissive require
sRGB interpretation and other maps require linear interpretation when their GWTX
bytes are later validated. `CookedMaterial.Textures` preserves each map's cooked
asset ID, GWTX file digest/declared byte count and embedded source digest. Declared
file names must equal the digest plus `.gwtx`; no supplied path is opened. Those
metadata values do not prove that the referenced file exists or matches its
asset ID: validate its bytes with `TextureCooker.ReadCooked` and
`MaterialTextureReference.MatchesBinding` before texture admission.

`PbrMaterialDescriptor.OcclusionTextureStrength` preserves the GWMAT value in
[0,1], defaulting to 1 for ordinary descriptor construction. It is distinct from
scalar `AmbientOcclusion`; the future shader interpretation is
`1 + strength * (sampledOcclusion - 1)`, multiplied by scalar AO. Adding this
portable property does not add native AO/emissive-map support.

GWVA validates header, optional flags, exact geometry vertex count, checked byte
layout, full digest and all values before allocating output arrays. Source budget
includes the 16-byte header; decoded budget counts attribute float-array bytes,
not object headers or GPU storage. Maximum vertices remain RenderMesh's 98,304;
all three arrays need at most 3,538,944 decoded bytes. Normals are finite/nonzero;
tangents require normals, exact ±1 handedness and a nondegenerate basis under
`MaterialTangentBasis`. Authored vectors are preserved, not silently normalized;
repeated finite UV coordinates outside [0,1] are valid. Missing optional arrays
are empty and do not claim a usable normal-map basis.

The cooker validates both clean and reused sidecars with these same consumers
before atomic bundle publication. Its original/incremental byte-identity and
malformed-source tests remain applicable; full-material fixtures add all six
maps, non-default AO texture strength and mirrored tangents.

G01–G03 confirmed the input boundary: immutable attributes/materials are tied to
mesh count, cooked hashes and recipe, then a later native adapter resolves them
into renderer-epoch-local slot/generation and one immutable frame-latched material,
descriptor and heap set. Asset validity is not upload, residency or fence readiness.
Terrain ushort identities and prop uint batching keys remain distinct. Native prop
bindings/shaders, current 32-slot capacity, upload accounting, installed qualification
and activation are unchanged. See the [shared boundary](../../../docs/architecture/shared-resource-material-contract.md).
