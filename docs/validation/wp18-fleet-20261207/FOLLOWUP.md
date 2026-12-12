# Later closure checkpoint � 8 December 2026

[Current diagnostic/correctness evidence](../wp18-fleet-20261208/CHECKPOINT.md) records the zero-hold correction,385 passing Voxels tests, actual normal-GC/control observations, real six-generation overlap, rotating first-pass diagnosis and explicitly uncredited late cold controls. Timing and full WP18 acceptance remain BLOCKED. The historical reports below are retained at their original identities and are not final-candidate evidence.

---

# Latest follow-up at c28b334: still NO-GO

Exact source `c28b334234022bf3c1e753e326dd896260766884`. All **370 local Voxels tests passed**; this correctness evidence does not waive qualification. The [latest complete 5x10000 campaign](c28b334-campaign/report.json) supersedes the older timing observations below without replacing their provenance. It completed in the coordinated **7 December 2026 23:40-23:45 UTC** window, before **23:44:20 UTC**. No new measurements were run for this archive.

| Full serialized host step, 50000 samples/terrain | p95 ms | p99 ms | Timing repetitions | Held active body-ticks | Physics-read/Prepare bytes by repetition |
| --- | ---: | ---: | --- | ---: | --- |
| Plane | 1.1394 | 1.4693 | all 5 NO-GO | 4.2102% | 0 / 0 / 0 / 0 / 0 |
| Slope/wall | 0.5969 | 0.7821 | all 5 PASSED | 70.0808% | 0 / 5800 / 0 / 7976 / 7976 |

Unchanged timing limits are p95 <= 1 ms and p99 <= 2 ms. Slope timing passes do not qualify successful active simulation while most active body-ticks remain held failures. Final snapshot digests agree across all five repetitions for each terrain. Plane's observed zero deltas do not establish the overall zero-allocation gate.

The [6bbb01d EventPipe diagnostic](6bbb01d-eventpipe/report.json) retains a 6216 B plane Prepare delta. The [latest c28b334 allocation-events diagnostic](c28b334-allocation-events/report.json) retains a **positive 5976 B plane Prepare delta**, zero slope delta, unchanged thread identity and complete stage reconciliation. Diagnostic elapsed times are not qualifying timing data. The isolated Envelope enum **256 B control was fixed**; it is **not a proven cause of the residual**. No residual bytes are subtracted, clamped or relabeled.

The latest raw trace contains 1,339,970 sampled allocation events, **zero matching allocation records** in the declared exact-thread QPC windows. The [independent join source and result](allocation-attribution/independent-join/result.txt) check inclusion at both endpoints and the midpoint of all 20000 ranges, with zero endpoint failures; two explicit boundary controls also check endpoint exclusion and wrong-thread rejection. **4503 sample-profiler events** overlap the exact-thread windows, supporting the clock/thread join. This is diagnostic attribution evidence, not proof of allocation absence or the residual's cause. Unresolved sampled type IDs, sampling gaps and metadata margins remain explicit; these windows surround the read observation and do not isolate Prepare alone.

[Manifest](latest-evidence-manifest.json) records SHA256, byte size and archive-relative or absolute local paths for reports, chronological gzip data, raw traces, decoder source/build, decoded outputs and independent-join evidence. Raw .nettrace files and ETLX caches stay local; the small decoder/join sources and join result are archived. Decoder uses Microsoft.Diagnostics.Tracing.TraceEvent 4.0.0. Existing historical evidence remains below.

Full memory/construction/retirement peak qualification, terrain-request attribution, edit/coverage timing, installed provenance and playable/live-versus-playback qualification remain **BLOCKED**. Allocation cause and zero-allocation qualification remain **BLOCKED**. All runtime/default/qualification gates, including #226/#214, remain unchanged.

## Final attempt ledger addition

- c28b334 final coordinated 23:40-23:45 UTC campaign on 7 December completed before 23:44:20 UTC; both terrains completed five 10000-tick repetitions. Separate 6bbb01d and c28b334 trace diagnostics remain bound to their own report/binary hashes. No new measurements were needed or taken for this documentation archive.

---

# Follow-up evidence at 87efc9f: still NO-GO

Exact candidate `87efc9f9bc5dd4afd49a56d7fdf49950ffca746e`. All 367 Voxels tests and 29 targeted fleet/collision cases passed. Independent code/security source reviews passed. These are correctness results; they do not waive qualification.

The completed [second 5x10000 campaign](87efc9f-campaign/report.json), in the coordinated 22:31-22:40UTC window, preserves both terrains' identical final snapshot digests across five repetitions. Plane aggregate p95=1.2323ms,p99=1.8508ms; four repetitions fail at least one timing threshold. Slope aggregate p95=.6978ms,p99=1.277ms; repetition 4 fails (1.23/2.06ms). Held fractions remain 4.2102%/70.0808%; cached errors do not qualify successful active simulation. Allocation totals remain nonzero: plane512,512,512,256,5928B; slope5528,256,512,512,512B. Raw chronological gzip samples and SHA256 values accompany each report.

The separate [allocation-stage diagnostic](87efc9f-allocation/report.json) records 10000 ticks/terrain with additional probes, so its elapsed times are not qualifying data. Its original A5-A0 counters are unchanged. Plane: 5760 B, consisting of768B admission+4992B Prepare across three ticks. Slope: 512 B admission across two ticks; zero Prepare. Every stage sum reconciles; threads remain unchanged. Collection counters do not change inside those individual rows, but comparing with previous rows exposes the post-GC relationship. That correlation does not establish a cause. The proposed Envelope/Enum cache cause awaits an isolated counter control; the 4992 B residual remains unexplained. No counter is subtracted.

The [earlier be408a6 short diagnostic](be408a6-diagnostic/report.json) is preserved separately and cannot replace either complete campaign.

## Attempt ledger

- Early 32-warm/64-sample single-query scans were exploratory and uncoordinated; never credited as qualification.
- The first sustained-load harness stopped on a slope BudgetExceeded hold. Later harnesses retained those exact holds explicitly instead of changing kernel limits.
- Early replay hashes before IncludeFields and actual sleeping-support validation are incomplete historical diagnostics; excluded from current evidence.
- A pre-22:00 diagnostic launch was stopped during verification, before measurement, and retained as interrupted/uncredited.
- Source 735d800 and 076bf674 correctness runs were interrupted for subsequent conservative pruning changes; partial results are not final-candidate evidence.
- be408a6's coordinated short diagnostic, 87e8bce's full campaign, 87efc9f's allocation diagnostic and 87efc9f's full campaign all completed. Their separate source/binary hashes and raw files remain bound to their own candidates.
- Time prints inside MSTest correctness cases are not qualification. Another coordinated chat reported a brief PNG conversion at 22:31:31-22:31:38UTC; only correctness tests ran locally in that interval, before the actual benchmark build and all allocation/timing measurements.

No native GPU/installed/playback, edit/coverage timing, complete peak-memory or zero-allocation GO is claimed. #226/#214 and all runtime/default/qualification gates remain unchanged.
