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
