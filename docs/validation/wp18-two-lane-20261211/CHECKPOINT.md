# Bounded two-lane experiment · 11 December 2026

**Implementation: PASSED bounded correctness; adoption: CHANGES REQUIRED.** This is an explicit opt-in experiment for PR #302, not a default runtime change or WP18 qualification.

## Frozen contract and identity

The approved Core/Jobs contract and x64 layouts are frozen in [the contract](../../architecture/wp18-synchronous-batch-contract.md), [freeze receipt](../../architecture/wp18-synchronous-batch-freeze.json) and accepted [profile refinements](../../architecture/wp18-synchronous-batch-profile-refinements.md). Canonical committed contract SHA256: `8B76BC4B90004F6BC7F0A7C0D45E2F935CCF9888A89F59E8F4EDAAC652354107`.

Actual executable source: `f8cf3cd1940920b511271e101d3815d991151ae1`; actual default/target/master: `d4cf29e51c9831074ad380bbe856213338d85a07`. Four product DLLs are bound by SHA256/length and read-locked through each child. The archive retains all build, test and experiment attempts, including failed analyzers, the zero-selected-test attempt and the full-suite timeout. Existing historical allocation positives and prior serial timing remain unchanged.

Two resident commandless ordinary Jobs reuse existing Core admission, scheduler, quotas and settlement. Three locally scoped C02 reads use the exact committed cut. Workers write disjoint existing proposal/cache backing; one owner performs the original ordered merge and atomic Core publication. Unknown read-release outcomes retain the Core pin and Fleet-wide custody. No second solver, pool, commit authority, terrain authority or native runtime is introduced.

## Verification

- Complete Core suite: **96 PASSED**, zero skips; targeted new contracts: 14 PASSED.
- Complete Jobs suite: **39 PASSED**, zero skips; targeted batch contracts: 14 PASSED.
- Targeted Fleet suite: **30 PASSED**, zero skips. Final complete Voxels attempt: **BLOCKED**, killed at its retained 180-second parent limit; no full-suite pass is claimed.
- Locked Release prototype build and short `--batch-proof`: PASSED. The proof includes normal callback failure and a private deliberately hidden actual-return witness; it does not pretend an unknown infrastructure release was successful.
- Separate chronological sequence: both original fixtures have 10,000 actual 32-byte prefixes, serial and parallel byte-identical; four hosts released. Parallel arms each dispatched 10,000 batches.
- Allocation positive controls: detected owner/prepare/both-worker allocations and a separate completion-tail-only allocation. No positive values were subtracted, clamped or suppressed.
- One normal-GC control per fixture/path: 10,000 measured ticks after 256 warmups. Every measured row retained 128 adopted active changes, zero holds; all reported raw owner/prepare/worker intervals and final observed tails were zero. This scope does not resolve historical allocation positives.

| Fixture | Path | p95 ms | p99 ms | Timing |
| --- | --- | ---: | ---: | --- |
| Plane | Serial | 2.0751 | 2.6735 | NO-GO |
| Plane | Two lanes | 2.1645 | 7.3568 | NO-GO |
| Slope | Serial | 5.6969 | 8.7925 | NO-GO |
| Slope | Two lanes | 6.3847 | 13.5723 | NO-GO |

Limits remain p95 <=1 ms and p99 <=2 ms. Two lanes do not improve these controls, so no five-repetition campaign followed. These simultaneous-source controls are separate from the retained earlier D7f serial evidence; no unexplained cross-run difference is assigned a cause.

Bootstrap census: **UNVERIFIED**. Frozen input/output are 19,488/17,440 B. Declared incremental reservation is 372,800 B, aggregate reservation 7,273,200 B within 8 MiB. Whole-host initialization allocated 57,682,224 B; private/working-set observations are 78,712,832/104,374,272 B. Those observations do not establish feature-retained backing, actual stack/handle/CLR-worker costs or admitted overlap peak.

## Independent reviews and remaining gates

Separate independent code/architecture and security source reviews PASSED on `f8cf3cd`; independent source-only CLI UX PASSED, graphical UI NOT APPLICABLE. Independent offline evidence review rechecked four-DLL bindings, raw counters/quantiles, positive controls and decoded prefix equality; it confirmed negative timing and missing actual-memory evidence. No reviewer rerun is claimed.

The complete local Voxels suite remains BLOCKED; required CI must cover the delivered PR head and current base. Earlier PR CI at `3046f9a` does not cover this experiment. Timing, actual physical peak, timed edit/coverage/lifecycle matrix, protected movement/FirstEdit, integrated CPU-frame comparison, full five-by-10,000 qualification, merge approval, actual master package and regular-pin playable WYU consumer remain open. #214/#226 remain NO-GO. No package/pin/default/gate change or merge is delivered by this checkpoint.

P2 defensive hardening: a successfully transferred registration must never be reused by its former trusted composition caller. Duplicate factory aliases can stop the existing registration because that caller already held stop authority. This is misuse outside the one-use transfer precondition, not an untrusted multi-factory guarantee; a future consumed guard is separate work.

[Immutable manifest](manifest.json): 86 entries, 28,921,502 original bytes, 2,089,104 gzip bytes; SHA256 `DC53E6AECBB6BAC460700571EC1ECED32A3533DAAE218D7C92A33AEB852ABCAC`. Every stored/original hash and gzip roundtrip was checked during archival.
