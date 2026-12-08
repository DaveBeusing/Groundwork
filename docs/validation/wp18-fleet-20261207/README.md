> Latest evidence: [c28b334 follow-up](FOLLOWUP.md) and [SHA256/size manifest](latest-evidence-manifest.json). 370 local tests passed; plane timing and residual allocation remain NO-GO/BLOCKED. Historical campaign below is preserved.

# WP18 full static-fixture campaign: NO-GO

Candidate `87e8bce35d09a34deb877ede0d331bd3f482aa78`, based on master `75ea198d061fc08451624a16276edacf8ffdf020`. The [report](report.json) records exact fixture geometry digests, inputs in the matching benchmark source, query limits, binary hashes and the Windows x64/.NET10.0.15/Ultra9 285HX environment. The coordinated exclusive CPU window was 7 December 2026, 22:00-22:15UTC; the bounded full process completed successfully before 22:14:33UTC. No concurrent local builds/tests or native/GPU measurements were admitted in that window. Raw gzip files are chronological; their SHA256 values are in the report. Report SHA256: `7D1F2DF0D0F5AF6B5C6B5BFC59EC829805F865CD11051BB0CCDE2ABA647EFACC`.

Each terrain ran five independent repetitions of 10000 measured ticks after 256 warmups. Every fixture first actually validated and settled 1024 sleepers in 236 ticks, then checked an unaffected zero-query tick before adding 128 sustained spinning active bodies. Exact frozen body inputs and actual finite wall/seam probes accompany the report. The active grid is not a wall traversal route. The experiment contains no timed terrain edits, lost-coverage schedule, render playback, native renderer or installed consumer; it cannot qualify those requirements.

| Full serialized host step, 50000 samples/terrain | p50 ms | p95 ms | p99 ms | held active body-ticks |
| --- | ---: | ---: | ---: | ---: |
| Plane |0.8593|1.7032|2.3032|4.2102%|
| Slope/wall |0.3579|0.5691|0.7685|70.0808%|

**NO-GO.** Every plane repetition fails at least one unchanged timing limit (p95 <= 1 ms, p99 <= 2 ms). Slope timing passes in every repetition, but most active body-ticks are frozen failures; caching those failures does not qualify successful active simulation. Both terrains produce identical final snapshot digests in all five repetitions. Paired 128-tick verification also compares the complete recorded sequence, but no complete 10000-tick sequence hash is claimed.

The full physics-read/prepare bracket recorded nonzero bytes: plane `512,512,512,512,5928`; slope `512,512,256,512,7816`. The zero-allocation gate is **NO-GO** until attributed and corrected or independently proven to be measurement/runtime bookkeeping. Short zero-allocation tests and64-tick diagnostics do not replace this observation. No bytes are subtracted or thresholds relaxed. Complete host allocation includes a separate 3368 bytes/tick of Core/publication/harness work; this is not relabeled as kernel allocation.

Memory records distinguish observed retained cache arrays/fixed fleet storage from reservations and unmeasured construction/retirement peaks. The admission envelope can reserve more than 8 MiB of incremental cache capacity across all six fixture credits; no full peak-memory GO is claimed. Terrain-request attribution, edit/coverage timing, live-versus-playback frame limits, protected movement/edit pressure, installed provenance and comprehensive qualification remain **BLOCKED**.

BudgetExceeded state and logical work remain identical to the uncached algorithm. Reports distinguish logical sweeps, executed sweeps, cached failures and held bodies. Status histograms describe committed body states, not newly executed contact events. Source reviews approve correctness/security only. These observations block milestone/production qualification and provide no #226/#214 activation or default change.
