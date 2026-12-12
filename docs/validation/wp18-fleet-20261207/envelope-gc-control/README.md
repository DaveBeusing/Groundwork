# Confirmed post-GC quota-validation allocation

The isolated [raw counter report](report.json) records eight warmed and eight post-GC repetitions for SpinWait, direct Enum.IsDefined, the actual Envelope lookup, class/interface casts and an explicit 64-byte heap control. Collections occur outside the measurement. No counter is subtracted.

At c27b6dd, every post-GC Envelope lookup and direct Enum call allocates 256 B. All warmed lookups, casts and SpinWait controls report 0; the positive control reports 64. The regression test fails its unchanged zero-byte Envelope assertion.

The correction validates the exact five-entry table using an unsigned bounds check. Every supported class still returns its own envelope; negative values, 5, IntMin and IntMax retain ArgumentOutOfRangeException. No envelope, quota, reader capacity or admission gate changes. With that source correction, both focused tests pass and all post-GC Envelope lookups report 0; direct Enum still reports 256 B. This confirms a real metadata allocation path rather than dismissing the original counter.

The before/after original TRX files remain in the worktree artifacts/test-results/envelope-before and envelope-after directories, with their SHA256 values recorded here. They are local evidence, not immutable CI/package proof. Required CI will cover the final PR head. The unrelated 4992 B Prepare observation is not explained by this result and is not subtracted. Earlier latency, contact and peak-memory NO-GO/BLOCKED findings remain applicable to their measured snapshots.
