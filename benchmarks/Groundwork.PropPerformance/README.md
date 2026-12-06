# WP16 CPU and allocation diagnostics

This benchmark is not installed-reference qualification. It separates normal fused selection, diagnostic selection and reference-origin reading. Neither mode includes native draw recording or GPU time. See [the scoped report](../../docs/validation/wp16-runtime-performance.md).

Run only in an agreed exclusive measurement slot. Pinning applies solely to the benchmark thread. Select a documented logical processor from `Get-Wp17CpuSets.ps1`; processor12 was a performance core on the recorded host, not a portable default.

```powershell
dotnet build benchmarks/Groundwork.PropPerformance/Groundwork.PropPerformance.csproj -c Release
dotnet artifacts/bin/Groundwork.PropPerformance/release/Groundwork.PropPerformance.dll 2000 12 mixed <fresh-raw-directory>
dotnet artifacts/bin/Groundwork.PropPerformance/release/Groundwork.PropPerformance.dll 2000 12 wp16 <another-fresh-raw-directory>
```

Arguments: samples100–10000 (default2000), optional processor (default unpinned), fixture `mixed`/`wp16` (default mixed), optional raw CSV directory. Raw output files use CreateNew. Runtime quick-JIT-for-loops is false, matching the frozen diagnostic client. Record SDK/runtime, source, DLL hashes, topology, order and concurrent workloads. Use before/candidate/candidate/before with the **same benchmark binary, fixture and settings**. The baseline may lack the optimized internal origin reader; startup reflection binds its original reader instead. Reflection and serialization occur outside measured intervals. Visible SHA-256 is over serialized public fields, not struct padding.

A fifth argument selects an extra isolated diagnostic block: `none` (default, original interval), `scan` (old native group-range scan), `counts` (retained group counts), or `emit` (repeat public sorted-record emission for attribution). `groupTicks` covers only that block; optional totals include it once. These probes exclude D3D12 calls and cannot establish native render CPU or GPU acceptance. Scan/count checksums must match, along with visible hashes/counts. Emission repeats immutable fixture output; it does not simulate staging or installation.

The mixed fixture stresses model/material order and sparse identities. The WP16-shaped fixture has53cells and52,001instances using the scene's positions/model thresholds, sparse ordinals and probe planes; it is not the installed route. CSV totals are per-sample selection+origin-read intervals. Report them separately from the native500-microsecond gate.

## Exact allocation stacks

Use the installed VS allocation **Base** collector; Low uses sampling and cannot exclude rare events. Verify an unused numeric collector session before launch and stop only the session you created. A direct managed executable/dotnet launch was calibrated; a cmd-child launch did not capture allocations. Do not rely on a zero CLI exit code alone. Preserve the collector's Running/Stopped receipts and target PID.

Set `GROUNDWORK_PROP_ALLOCATION_TRACE` to a fresh absolute output filename, then use the existing opt-in prop measurement route. Scope records are preallocated; files are written only after measurement. Accept version2 only with its matching `.complete` receipt and zero dropped/pending records. A profile changes execution; its timing is not qualification evidence.

Offline decoding needs the installed `DhCorProfilerProvider.manifest.xml` plus cached TraceEvent4.0.0 and Diagnostics.NETCore.Client0.2.661903. The script does not install packages, download symbols, launch processes or delete files:

```powershell
./benchmarks/Groundwork.PropPerformance/Analyze-AllocationScopes.ps1 `
  -Etl <private-extracted-etl> -TargetPid <recorded-pid> -ScopeLog <scopes.log> `
  -ManifestPath <installed-profiler-manifest> -OutputDirectory <fresh-absolute-directory>
```

Use `-PackageCacheRoot` for a nonstandard NuGet cache. `-AllowLegacyV1` explicitly permits the old source634 capture without a completion receipt; it does not upgrade that source's evidence. The decoder compares exact raw/ETLX per-thread timestamp/size sequences, checks clock/loss/caps, and correlates exact owner-thread intervals. Nonzero counter deltas without callbacks stay unattributed. Raw ETLs can contain unrelated process/module metadata: keep them private and publish only vetted target summaries/stacks.

`Test-AllocationTupleCleanup.ps1` exercises the decoder's actual helpers and cleanup block with real hash objects and injected parse/cap/finalization/disposal failures. It does not open traces or start a renderer/collector. Both tuple tables release hashes on early failure as well as successful finalization.

## GPU pipeline counters

`GROUNDWORK_PROP_PIPELINE_TRACE=<fresh-absolute-file>` enables bounded statistics when prop measurements are enabled. It exports existing retired opaque/transparent query slots and pass-presence flags, without additional waits. Zero counters, pixel invocations and logical readback sizes must not be interpreted as visibility, unique pixels or physical committed memory. Source `5857edf` completed one targeted hardware run with 2,000 warm samples, no dropped samples and zero native warnings; this does not establish full performance qualification.

If collector export stalls, retain and hash the private raw files before recovery. Pause/detach only the recorded owned session/target. The documented session lifetime monitor (`update <owned-session> /lifetimeProcess:<owned-helper-pid>`) can remove that session when its helper exits; verify session absence. Never restart a shared collector service or stop foreign sessions to recover a capture. Missing packaged export or uncorrelated raw chunks remain blocked evidence even after resource cleanup succeeds.

The full installed campaign, verified package pinning and production/default activation remain separate. Do not change their definitions or thresholds to make these diagnostics pass.
