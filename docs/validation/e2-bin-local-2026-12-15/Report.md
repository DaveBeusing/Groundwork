# E2 bin-local comparison: public duration aggregate

**GPU hypothesis: NO-GO. Production selection: NO-GO.** The isolated captured profile passed its correctness/resource/custody checks; it does not qualify a renderer, R09 recovery, installed/display behavior or default activation.

Captured source `bb3517a72d4e3bed903a465885efe55a6eeef15f`, tree `8d143ddbe7e0e879c999dd488541be670304a330`, was delivered by [PR356](https://github.com/DaveBeusing/Groundwork/pull/356) as `048a3f5daaf7ebd653b4a97e7c16dd2ef2cf7816` with that identical tree. [Required source CI49545379939](https://github.com/DaveBeusing/Groundwork/actions/runs/49545379939) passed at tested merge `855c8b2f1860cfade2368816be8e705664e026d3`, also the same tree. Those are runtime evidence identities, not this later documentation commit. The profile is24576slots/16bins/patch/all at256×256 RGBA8/D32. Hardware: NVIDIA RTX PRO5000 Blackwell Generation Laptop GPU, driver32.0.15.9653, runtime.NET10.0.15. Peer silence did not exclude unrelated system background.

WARP32rows/37submissions and hardware304rows/309submissions completed with exit0 and verified empty owned-job cleanup:336sample rows/346submissions overall. Existing reference/count/argument/status/guard/image/material/fallback checks passed. Hardware phase1 alone provides64samples per A/C/D/E arm,8paired blocks with8samples per arm/block. Warmup, drift, adverse, empty and replacement controls remain separate; their relative durations are retained in `durations.csv`.

|Arm|CPU preparation-to-submission median/max µs|GPU enclosing G0→G7 median/max µs|Direct G1→G6 median µs|
|---|---:|---:|---:|
|A|1332.600/10947.700|333.456/335.968|5.056|
|C|888.800/1829.800|443.568/2234.144|92.448|
|D|733.000/1905.100|433.392/2207.552|81.872|
|E|653.250/1559.800|521.872/2255.616|170.464|

E's GPU enclosing and direct G1→G6 medians are higher than A/C/D in all8paired blocks. CPU E is lower than A in8/8blocks, C in6/8 and D in5/8; pooled medians do not establish unanimous benefit. E bin-local/finalize stage medians are155.264/13.024µs. These stages perform unlike work from C/D. Totals use direct integer endpoint differences divided by the matching clock frequency, never summed stage quantiles. CPU/GPU clocks remain separate; G0→G7 excludes the separately recorded readback. There is no older-run pooling, causal attribution or p99 claim.

Each invocation counted/read53warning occurrences across two groups, retaining two representative descriptions locally, **not53individual texts**. Errors/corruption/discards/live children were zero. Aligned caller-native precharge was23461888bytes; CPU staging21199136+4194304=25393440bytes. Compiler/driver-private memory and physical residency remain unmeasured, so these are not physical/process-memory caps.

Original pre-native XML-validator failure, corrected29-control pass, first CRLF-related offline-summary rejection and compiler-pool cleanup context remain local and are summarized in `public-summary.json`. `durations.csv` contains336relative-duration rows; `paired-blocks.csv` contains120paired comparisons. Absolute timestamp bases, process identifiers, memory addresses, machine paths, raw receipts, helpers and archives are withheld. Private provenance hashes are identity references, not public download claims. Independent numerical/data and separate privacy/reachability reviews **PASSED** at `09b77f270352eb245b51de936583ae7c0c7ee214`; these were targeted inspections, not a comprehensive absence-of-secrets guarantee. Subsequent changes record review status only. V0: this derivative changes no runtime source or executable input and requires no local build/test/native rerun; mandatory PR CI remains a delivery gate.
