# WP16 selected-group count reuse

Refs #114, #214, #210, [PR #300](https://github.com/DaveBeusing/Groundwork/pull/300) and [PR #285](https://github.com/DaveBeusing/Groundwork/pull/285). Updated on 12 December 2026.

## Ordinary integration disposition

The independent policy/performance review admits this bounded change for ordinary integration under ADR-0011. Final delivery still requires review of this final text and fresh required CI against the reconciled target. Full WP16 performance, the separate #214 runtime start and production qualification remain **BLOCKED**. No feature threshold or qualification requirement changes.

The existing selection already counts each model/material/LOD group. Native draw-range advancement reuses those counts through an internal read-only span, valid until the next selection. This structurally removes the second VisibleProp grouping scan in opaque and transparent recording. Empty groups retain their positions. Full-width material IDs, Shared-PBR, alpha-mask/material rejection, Volume optical guards, LOD, reference offsets, uploads and fence retirement remain intact. The patch adds no compact-reference or bulk-selection runtime, new arrays, render owner or fence authority.

The scoped review found no confirmed blocking regression introduced by this change. Historical broader WP16 findings remain attached to their original workloads and candidates. Their missing production qualification does not itself block this ordinary integration. The known-blocking-performance rule in ADR-0011 remains in force. The earlier blanket merge block in this report is superseded by this scoped disposition.

## Source and verification

The runtime/test candidate 18f8ceb2a6fcf0d528d1c99d0483907bb9e7389a was built with SDK 10.0.404. Its paired local native control was exact master 6427a98bcd0adc5663a85a65eac366ea1f86db89. These runs are not a comparison against every subsequent master revision. The later optical diagnostic snapshot adds eight bytes as documented by its own change. No earlier layout or qualification is transferred to that diagnostic revision. The current reconciliation target is 67c4808b4a012e0174d93625c3d51ad7594f36f8. Since c7bcb26b09387df668b7acb07af34e88add785b2, the target adds only experimental E0 tests, their shared test host, profile and CI workflow; shipping renderer code is unchanged. The four task runtime/test file hashes remain unchanged through this reconciliation. Earlier native results remain attached to control 6427a98 and candidate 18f8ceb. Current-target integration requires fresh required CI, rather than a new local native or performance campaign.

- **PASSED** for the earlier nine focused CPU cases covering real selection/count coherence and the three Volume optical guard fixtures, with zero skips. The 67c4808 reconciliation was rebuilt with SDK 10.0.404 and passed seven explicitly selected current cases: four group-count cases and all three optical guard methods, with zero skips. The initial reconciliation filter selected only four cases because the optical file belongs to partial PresentationSmokeTests; that TRX is retained, and the explicit method filter closes the gap.
- **PASSED** for 32 native cases, 16 per control/candidate arm, with zero failures, skipped or inconclusive results. Each arm ran one WARP allocation/pixel/retirement integration case, nine reference/retry/upload/fence/pixel cases and six explicit WARP/hardware UV/material cases.
- **PASSED** for six owned Windows Jobs. Suspended assignment preceded worker execution. Every Job reported exit zero and verified empty accounting before cleanup credit. The native runs finished at 12:24:20 UTC within the 12:35 cutoff.
- **PASSED** for independent code/security source reviews. UI/UX is **NOT APPLICABLE** because this optimization changes no interface or gameplay behavior.
- **PASSED** for required [CI 48973134817](https://github.com/DaveBeusing/Groundwork/actions/runs/48973134817), on actual merge checkout 0f4580e86fe3e883dfaf6b0728dc7cd993abc139. Its parents are master decf747327a157aba9c9553ebe4f65eb0aa36f2e and candidate 18f8ceb2a6fcf0d528d1c99d0483907bb9e7389a. Later required [CI 48977024612](https://github.com/DaveBeusing/Groundwork/actions/runs/48977024612) also passed on actual merge checkout 8a33aa70806c774a04d2dff0731e91c558f9c29e, with parents c7bcb26b09387df668b7acb07af34e88add785b2 and bc5ba8bc541ff44d81d524a1117a5e38387c4a4e. That tested tree equals the earlier candidate tree; it does not cover target 67c4808. Fresh required CI remains pending for this reconciliation and documentation change.

The first current CI attempt, [48971827403](https://github.com/DaveBeusing/Groundwork/actions/runs/48971827403), failed because a reflective optical fixture manually injected VisibleProp rows without preparing the matching selection counts. The correction uses actual bounded Publish/install/BeginFrame/SelectFrame and verifies count, model, full-width material, LOD and group counts. All original guard assertions and null command pointers remain. No runtime fallback scan or weakened assertion was introduced.

The first native filter selected nine parity cases per arm but omitted six UV/material cases because the source file belongs to partial PresentationSmokeTests. The omission was identified from actual TRX results and closed by two separately reviewed, bounded material Jobs using the actual method names. Earlier results and the filter gap are retained.

## Native counter and qualification limits

Each traced arm retains 30 scopes, 140 checkpoints and a SHA-bound completion receipt with zero export loss, pending records or thread mismatch. Both first-frame raw owner totals are positive at 20,144 bytes. Later observed measured sequences have zero raw totals. The original fixture intentionally leaves sequence 9 unavailable after query-ring saturation, then resumes at sequence 10. Neither initialization nor the unavailable sample is removed or relabelled as zero.

The existing test joins the original accepted whole counters, including publication before SubmitPropMeasurement. Raw post-submit abort and unavailable work remain separate. This proves bounded phase/pixel/retirement integration for the small fixture. It does not establish zero allocations for every native frame, zero query drops, object-allocation callback attribution, or the cause of the historical 7,856-byte observation. A nonrepeat in this fixture cannot exclude the historical larger-workload or sequence-1536 episode.

The original B3 and other recorded candidate episodes retain their positive 7,856-byte counter observations. Later before-arms in the historical retained-path/rank experiment also recorded that value. These historical reference arms are not the current master/control6427 arm. Their cause and the zero-warm-allocation qualification remain unresolved. The separately corrected cold equality observation from #304 remains distinct. Historical CPU p99 of 1,786.5 microseconds remains above the 500-microsecond WP16 target. Full WP16, installed/frame-time benefit and #214 admission remain unqualified. No threshold, default feature activation or production GO follows from this integration.

## Observed CPU component data

The raw-data and functional-parity audit **PASSED**. Timing is exploratory and was not isolated. Rendering confirmed Cloud/host build and preparation activity around 11:27–11:31 UTC, overlapping this observation. Its exact load timeline is unknown. The intended coordinated window did not establish isolation. These observations cannot support a causal total-tail regression, an isolated effect size or an exact speedup claim.

Four arms ran scan/counts/counts/scan from 11:27:41.452 to 11:31:02.487 UTC, using SDK 10.0.404, runtime 10.0.15, QuickJitForLoops=false and one binary. The WP16-shaped fixture has 53 cells and 52,001 instances, with 2,000 samples per phase/mode. Argument -1 applies no affinity pin. The Intel Core Ultra 9 285HX reports 24 cores and 24 logical processors. Actual process affinity masks were not sampled. The mixed fixture was not run.

The harness reuses only benchmark source from #285 head e15f3f55bc2b07f33d3be28933f5ec4a9d3f5d66 and the candidate Rendering assembly. Its DLL SHA256 is D04255EF0B02D9932B9966607843C3900DA34114DE12030EAD11E7F6883D3963. The measured source was uncommitted against exact base 95eb528e66badbc43974ad4410218e1219de20b1. This is separate from the later native pair and current target.

The independent audit reconstructed all 24 CSVs and 48,000 sample windows, verified every reported quantile and confirmed matching counts, serialized visible-output hashes and group checksums for all six phase/mode cases. All sampled CPU allocation windows were zero. This scope does not resolve historical native allocation findings.

The following grouping entries retain observed p50/p99 microseconds in run order. Diagnostic means the existing measured selection entry point ran before the grouping block.

| Phase / diagnostic / selected | Scan 1 | Counts 1 | Counts 2 | Scan 2 |
| --- | ---: | ---: | ---: | ---: |
| Inside / false / 52,001 | 263.6 / 454.3 | 0.3 / 1.6 | 0.3 / 1.4 | 268.3 / 464.2 |
| Inside / true / 52,001 | 270.2 / 455.2 | 0.4 / 2.0 | 0.5 / 2.1 | 260.9 / 420.8 |
| Boundary / false / 16,953 | 64.6 / 138.2 | 0.2 / 1.4 | 0.2 / 1.5 | 66.9 / 199.3 |
| Boundary / true / 16,953 | 62.3 / 105.3 | 0.2 / 1.4 | 0.3 / 1.6 | 65.7 / 176.4 |
| Rejected / false / 0 | 0.1 / 0.3 | 0.1 / 0.8 | 0.1 / 0.8 | 0.1 / 0.4 |
| Rejected / true / 0 | 0.1 / 0.3 | 0.1 / 0.4 | 0.1 / 0.8 | 0.1 / 0.3 |

Empty selections retain observed 0.1-microsecond medians, with count-arm p99 up to 0.8 microseconds versus 0.3–0.4 for scans. These descriptive values do not establish native significance or a causal improvement.

The full CPU harness interval includes selection, reference-origin reading and grouping. Its observed p95/p99 microseconds remain below, including the mixed tails.

| Phase / diagnostic | Scan 1 | Counts 1 | Counts 2 | Scan 2 |
| --- | ---: | ---: | ---: | ---: |
| Inside / false | 7984.1 / 12840.6 | 8067.4 / 9800.0 | 7302.6 / 8395.0 | 8868.7 / 11371.7 |
| Inside / true | 9200.3 / 13266.7 | 10331.0 / 13042.8 | 10701.7 / 13595.9 | 9104.2 / 10027.3 |
| Boundary / false | 3237.5 / 4980.4 | 3354.7 / 3936.6 | 3756.2 / 4201.4 | 4786.0 / 7215.4 |
| Boundary / true | 3838.7 / 4277.2 | 3710.2 / 4550.6 | 4541.2 / 4929.1 | 4157.8 / 5021.6 |
| Rejected / false | 479.9 / 589.3 | 580.0 / 858.4 | 561.5 / 727.0 | 601.1 / 901.2 |
| Rejected / true | 884.7 / 1169.5 | 800.4 / 843.9 | 916.9 / 1250.0 | 986.0 / 1261.5 |

Some count-arm total tails exceed scan-arm values. For example, measured inside-selection p95 is higher in both count arms, and the second count arm's p99 exceeds both scans. The overlapping load prevents causal attribution. These observations establish neither a confirmed task regression nor qualified total-render improvement. No component quantiles are added or subtracted. These intervals exclude D3D12 calls, GPU execution, native owner publication and installed acceptance, and cannot substitute for the 500-microsecond render-CPU endpoint.

Retained local evidence under m01-group-count-reuse includes the four component stdout reports and 24 CSVs, source/binary snapshots, independent component audit, failed and successful CI logs, six native TRXs, both Job manifests, copied phase traces/completion receipts. Raw process/world paths stay local. Historical c037e10 verification remains attached to its original records, including the prior 17-case TRX SHA256 789D0D86CAB4CAF20F1895A65C8A3A3B86F662CBFE2C395F5A42A77BAF68F9B7. These earlier records are not relabelled as current-target qualification.

## Remaining #285 disposition — 15 December 2026

Source/evidence inspection against master
`5bf6d0795bbfc5663992118036b1995e9ed1c6da` retains the #300 group-count reuse
(`bd3f12ae`) and #304 cold equality/phase correction (`4580b3dc`) as delivered.
Do not regenerate either optimization. The draft #285 head
`e15f3f55bc2b07f33d3be28933f5ec4a9d3f5d66` remains historical; it conflicts with
current master and its older CI does not qualify an integration with this target.

| Remaining part | Disposition |
| --- | --- |
| Compact references | Retain as a bounded extraction candidate if current fallback memory/preparation remains a measured bottleneck. The old 20-byte versus 72-byte native-selection payload saves 2,704,052 bytes at 52,001 slots, but its coupled old evidence does not establish an isolated current-runtime speedup. No extraction is implemented here. |
| Whole-cell runs | Defer the coupled proof/run implementation. Old native pair improvements coexist with a mixed scalar regression; transplanting that CPU architecture is not justified while structural GPU scaling is being evaluated. Preserve the frozen implementation and adverse evidence. |
| Scalar hot loop | Keep current master. Old `NoInlining` isolates the bulk-only `RecordCell` introduced by #285; copying the attribute alone is not a master optimization. Any future extraction must independently verify affected scalar tails. |
| Historical 7,856 bytes | Unresolved; retain positive observations and zero-warm-allocation qualification gap. Standalone counter/callback separation and #304's distinct cold 88-byte correction do not attribute or eliminate the native historical event. No subtraction, filter or waiver. |

The final old clean pair CPU p99 is 1.7865 ms versus 2.0091 ms, still above the
unchanged 0.50 ms gate. GPU p95/p99 <=2/3 ms, relative GPU, uploads, memory, draw,
lifetime and installed/protected-work requirements remain binding. WP16 remains
unqualified and #214 retains its independent start conditions. No new CPU
architecture, native campaign, profiler, default activation or issue closure is
implied by this disposition. See the separately proposed [E1 experiment](../architecture/native-gpu-e1-profile.md).
