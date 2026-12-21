# WP16 prop performance correction · 4 December 2026

Refs #114, #213, #214; WYU #44, #67. Implementation: [PR283](https://github.com/DaveBeusing/Groundwork/pull/283). Consumer receipts and reproducible runner: WYU `docs/qualification/static-glb-prop-performance/README.md`.

## Delivered correction

- Cache deterministic cell ordering and stably group visible model/material/LOD references with bounded counting scratch. Preserve physical near offsets and ordinal tie order. Charge the complete scratch upper bound before admission under the existing 64 MiB limit.
- Preserve written reference cache across sequences within the existing idle/fence and arena lifetime. Keep per-sequence upload counters independent. Abort/retry and budget constraints retain their original strict assertions.
- Initialize GPU_UPLOAD buffers in COMMON (ID1328 CREATERESOURCE_STATE_IGNORED); ordinary UPLOAD keeps GENERIC_READ. No warning filter.
- Cache the cell-sort Comparison delegate (Array.Sort custom-comparer adaptation allocated 64 bytes on dirty sorts). Span.Sort uses that same cached delegate.
- Use a reentrant Monitor for the prop gate, with identical lock ordering and try/finally scopes, including all four explicit GpuDevice gate sites. The texture gate is unchanged. The real-gate cold-contention regression test changes from 56 bytes to zero.

The trial shader optimization was removed because measurements did not establish an attributable benefit. Cube.hlsl matches the integration base. Shared D3D12 edits were coordinated with the rendering stability path. This patch does not change Direct-retention, Session lifecycle, R09 handoff, physics, authoritative generation or cooker behavior.

## Evidence and limits

The existing installed WP16 campaign (90 runs / 180,000 measured frames) was reused, not repeated. The bounded follow-up uses source-overlay diagnostics, not immutable-package qualification:

| Observation | Result |
| --- | --- |
| Initial follow-up | 32,000 measured frames, dense/LOD, off/cooked, before/candidate/candidate/before |
| Before engine | `0f08229fdf706b3b18efb411d7b873b68b2e11a1` |
| Initial experimental source | `3a9b5600e0f032e498d4da0c549dbbdf51f66b2c`; identical tree to subject-corrected `63a555e58446053ff0c79cf403cedb0a4fd63011` |
| Final allocation-only follow-up | 4,000 measured frames, LOD/cooked, source `e5bd72726b56e4b5fce7efa64365f77e90fd7164` |
| Client | Frozen WYU `77e0962bad77a5ce3d6991373d78a4a44a399e9b`; 209 payloads verified before every process, exactly five declared engine DLL overrides |
| Dense metadata | Zero in 4,000 initial candidate frames; before rewrites 832,016 bytes/frame |
| Each LOD candidate | Metadata 1,721,920 bytes versus 1,664,032,000 before; unchanged payload total 640,000; all 1,870 unchanged-coverage/LOD consecutive frames upload zero |
| Budget scope | Native backing 4,259,840 bytes; accounted CPU maximum including producer/measurement 14,666,488 bytes; maximum candidate upload 32,000 bytes |
| Final combined CPU p99 | 7,856.2 / 8,618.8 microseconds; **500-microsecond gate still fails** |
| GPU | All initial paired relative gates still fail. Absolute candidate prop p99 406.528–889.632 microseconds <3 ms. Baseline drift prevents attributing shader savings; final allocation-only recheck has no paired GPU result. |
| Allocation | Initial pilot exposed 39 x64-byte events plus one8,104; recurring adapter allocation corrected. Final run1 frame102/sequence167=1,400 bytes and frame1927/sequence1992=7,856 bytes; run2zero. **Gate still fails; stacks missing.** |
| Native | Before:24 ID1328 warnings. Initial eight candidate and final two processes:zero warnings/errors/corruption/live children. |
| Pixels | Hash-bound first captures at1920x1080 have zero paired differing pixel bytes, including final LOD vs before. Full #67 close-view/owner approval remains open. |

Initial performance/visual observations do not become final-source qualification merely because the allocation fixes passed unit tests. Counter-only controls under GC pressure also produced nonzero deltas without explicit user allocation in the measured interval; runtime allocation versus bookkeeping is unresolved, not a gate waiver or proof of historical provenance.

## Source verification

At final rendering source e5bd727:163 portable Rendering tests passed;22 targeted D3D12/prop cases passed, zero skipped. These cover52,001-instance order,2,000-sample warm selection, changed-cell churn, gate contention, physical offsets, admission rejection, stale/abort/retry, exact reference/geometry pixels and upload boundaries. Native offscreen tests expect their four known ID820 swap-chain messages; those are distinct from the real-window zero-warning evidence. Local TRX: `prop-rendering-final.trx`, `prop-cold-path-green.trx`. Final integrated PR CI is separately authoritative for its tested head.

Current master `87ea7b9` (PR282 physics) was integrated unchanged after measurement, merge `1ccf49b4fdfba436bafc07756df002054f9e3c43`. The PR diff remains rendering/tests/documentation only. Reviews of the original rendering snapshot remain applicable to unchanged files; CI covers the integrated candidate.

## Recommendation

**NO-GO for #214 implementation. WP16 remains CHANGES REQUIRED.** CPU, relative GPU and warm allocation dependencies remain unmet. Next: allocation stack attribution, targeted recording/GPU-stage profiling, affected regression checks, then exact package and installed-reference qualification on required hardware plus WYU #67 acceptance. No GPU-driven instancing, ExecuteIndirect or default activation is introduced. Deterministic cooker/asset evidence is reused because those implementations and bytes did not change.

## Opt-in managed selector attribution

`PropSelectionPerformanceTests.OptInSelectorStageAttributionEmitsAlignedSamples`
shares only fixture setup with the existing selection control; its original
measured loop, warmups, assertions and summary remain unchanged. The additive
method is inconclusive unless `GROUNDWORK_SELECTOR_STAGE_ATTRIBUTION=1` is set
explicitly for an approved isolated CPU window. Normal CI must leave it unset.
After source review, required CI and a confirmed window, select only that method:

```powershell
$env:GROUNDWORK_SELECTOR_STAGE_ATTRIBUTION='1'
dotnet test tests/Groundwork.Rendering.D3D12.Tests -c Release --no-build --no-restore --filter 'FullyQualifiedName=Groundwork.Rendering.D3D12.Tests.PropSelectionPerformanceTests.OptInSelectorStageAttributionEmitsAlignedSamples' --logger 'console;verbosity=detailed'
```

The fixed cohort has 52,001 instances, 64 warmups and 2,000 aligned rows. JSONL
header/rows are emitted only after count, independent total-order and zero-allocation
checks. Existing visibility/LOD outputs are stored after each closing timestamp;
no additional per-sample timestamps are introduced. Visibility includes grouping;
preparation/classification remain outside those returned intervals. Total includes
BeginFrame and AbortFrame. These are elapsed wall times, not sampled CPU time or
an installed 500-microsecond gate. Do not sum stage quantiles. The diagnostic has a
60-second activity cutoff; its operator must retain the separate 90-second parent,
15-second cleanup and full 120-second admission reserve. One admitted invocation
supplies the aligned diagnostic; it does not authorize a repeated campaign or native
execution. Retain the raw JSONL/TRX and failures locally.

## Direct selection scratch hypothesis

Selection already owns and charges a resident-sized reference scratch array.
Recording accepted references there directly removes the intermediate selected
output-to-scratch copy; stable counting/scatter, all predicates and capacities
remain unchanged. This source-proven removed traversal is not a measured speedup.
Functional parity covers independent full/shrinking/empty order, group counts,
unused output tails, frame parity and allocation, alongside existing slot-reuse
and replacement/commit/abort controls. Neither 2,000-sample measurement is part
of these ordinary checks.

After final matched-source binding, reviews, CI and a separately coordinated
window, one balanced A/B/B/A exploratory screen may compare predecessor A and
candidate B. GO requires both matched pairs to have lower total p50 AND visibility
p50, with no total p95/p99 increase, exact parity and zero allocation. Otherwise
NO-GO: retain the predecessor and do not blindly retry. These are exploratory
decision criteria, not changed production limits or the installed 500us gate.
No native work, additional cache or resource authority follows from this change.

### Bounded decision · 21 December 2026

The single predeclared A/B/B/A screen passed on Windows with .NET SDK 10.0.403 /
runtime 10.0.14. A is `b149c792`; B is `c7d0ca52`. All four fresh processes passed
independent order/count checks and zero allocation, each with 64 warmups and 2,000
samples. Separate raw-data audit agrees; no samples were pooled or repeated.

| Pair | Total p50 (us), A → B | Visibility p50 (us), A → B | Total p95 / p99 change |
| --- | --- | --- | --- |
| A0 / B1 | 1111.0 → 858.9 (−22.69%) | 991.0 → 738.8 (−25.45%) | −37.65% / −30.17% |
| A3 / B2 | 1309.8 → 1165.6 (−11.01%) | 1158.8 → 1003.0 (−13.44%) | −3.34% / −6.61% |

**GO for this correction:** both pairs meet every original condition. Four
processes exited normally; owned job-empty and cleanup verified, no kill,
timeout or quarantine. Raw TRX/JSONL and bound source/build/CI evidence remain
local; run receipt SHA256 `12F4BA018020344DDDAC4FE09D01F290C9BC2D3932448ED0E097334C01245D23`.
The current target's #399 additions affect benchmark/CI only; selector, fixture
and measured binaries are unchanged. This bounded screen supports adoption of
this removed traversal, not statistical tails, the installed 500-us gate, GPU
performance or production qualification. Historical WP16 failures remain above.
