# Issue #340 portable ray oracle

**PASSED:** bounded portable correctness and failure-disposition proof. **INCOMPLETE:** equivalent mesh comparison. **NO-GO:** adoption or rendering-path selection. No native GPU execution was admitted or performed.

The exact-rational oracle traverses closed DDA cell intervals, isolates cubic trilinear roots with Bernstein subdivision, and returns explicit uncertainty or exhaustion instead of a false clear. It reuses #338 sampled bounds, with strict-sign ray skips so zero tangencies remain visible. Synthetic controls include inside starts, thin features, tied crossings, tangency, zero faces, materials, gradient normals, bounded depth, missing/disposed coverage and epoch/revision invalidation. Numeric conversion covers finite binary64 extremes and subnormals.

The public comparison uses normal Core publication, frame acknowledgement and immutable terrain leases. Four fixed sources use the same canonical source for a64-brick public mesh window and a one-brick oracle. Eight local rays per source are retained. The public mesh ray query enumerates triangles; it is a correctness/CPU diagnostic, not a fastest-qualified mesh rendering baseline. Setup scopes differ and are reported separately. Single query ticks include cold/JIT/order effects and establish no time advantage.

| Fixture | Rays | Oracle hits | Result |
|---|---:|---:|---|
|Plane|8|6|Two coincident zero-face rays remain Uncertain; largest common-hit depth difference0.000026429m; one material-policy difference|
|Cavity|8|8|Largest common-hit depth difference0.000026429m|
|Overhang|8|8|Largest common-hit depth difference0.500015259m; one material-policy difference|
|Edited cavity|8|8|Existing mesher rejects outward triangles at this resolution; all eight are oracle-only, NotCompared|

The edited cavity is an immutable fixture-specific carved replacement, not gameplay overlay propagation. The rejection is preserved with the exact source/message and cannot hide cleanup failure. Analytic trilinear gradient/cell material differ from MC/Transvoxel face-normal/negative-edge material policies; disagreements remain visible. Real overlay/halo preservation is separately covered by #338; it does not qualify this ray path.

`comparison-attempts.zip` retains the final full output and three earlier failed attempts: an invalid BeginTick observer call in the new host, recursive derived resource serialization, and the discovered mesh-representation rejection. The first two were corrected without changing Core or product contracts. Failure-injection controls verify store eviction/zero charge and primary/secondary exception preservation; runtime settlement remains mandatory. Maximum public CPU reservation512MiB is an isolated portable benchmark ceiling, not a native profile grant. Per-fixture used/peak logical counters, allocations, canonical353,032-byte oracle payload and1,168-byte derived metadata are in the raw rows; physical peak is not claimed.

Release build and oracle proof passed. The final comparison returned exit0 while explicitly reporting one rejected fixture and incomplete equivalence. Source/binary identities are in `identity.json`; independent math/code and security/lifetime reviews passed frozen source. Required final integration CI remains tracked on the PR. Fastest equivalent mesh rendering, equal-resolution/lighting image comparison, uploaded bytes/VRAM and paired native CPU/GPU tails remain unmeasured and require a separate exact native profile. No product renderer, density/material/collision/seam authority or package pin changed.