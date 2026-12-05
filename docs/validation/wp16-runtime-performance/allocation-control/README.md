# Allocation-counter mechanism control sources

This bundle reconstructs the isolated Windows x64/.NET 10.0.14 V3 control used to investigate allocation-counter excess. It contains source and a driver template, not runtime binaries, private traces, or a qualification result. It does not attribute the historical WYU 7,856-byte observation. The V1/V2 rejected runs remain rejected; their events are not filtered or reclassified here.

## Files and integrity

`source-manifest.json` records SHA-256 values of the original private sources and the published copies. `private-reviewed-inputs.reference.json` preserves the private execution's input bindings, including the original profiler DLL hash; it is a reference, not approval of a reconstructed build. Most files are byte-for-byte copies. The driver is a separate path-redacted template with both original and published hashes recorded. The private originals were not edited.

- `probe/*.txt`: frozen V3 C# source, package-free project, SDK pin and empty build imports. The `.txt` suffix keeps documentation out of SDK compile globs.
- `profiler/`: exact native profiler, generated Callback2 no-op methods and DLL exports.
- `Exact-Allocation-Decode.py`: unchanged binary/receipt validation and closed-interval QPC correlation.
- `Direct-Owned-Children.py`: unchanged direct-child Win32 job library. Importing it launches nothing; the root controller stays outside its kill-on-close job.
- `Run-BgContext-Control-V3.py.template.txt`: private driver with `@ART_ROOT@` and `@DOTNET_EXE@` placeholders. Its historical UTC window, output name and review bindings require deliberate adaptation.

The local `.gitattributes` preserves exact source bytes across checkouts. Raw records contain process-local IDs, class addresses and OS thread IDs; keep outputs private and publish aggregate evidence separately.

## Reconstruction

Use a fresh private directory outside the repository. Arrange the files under an `ART` root as follows, removing `.txt` from the five files in `probe/`:

```text
ART/
  bg-context-repro-v3/{Program.cs,BgContextRepro.csproj,global.json,
                       Directory.Build.props,Directory.Build.targets}
  gc-neutral-profiler/{ExactAllocationProfiler.cpp,CallbackNoops.inc,
                       ExactAllocationProfiler.def,ExactAllocationProfiler.dll}
  Direct-Owned-Children.py
  Exact-Allocation-Decode.py
  Run-BgContext-Control-V3.py
  bg-context-reviewed-v3.json
```

Keep `UPSTREAM-LICENSE.txt` with the probe. Prerequisites are Python 3.14 on Windows, SDK 10.0.403 with runtime 10.0.14/x64, an x64 MSVC developer environment, and the .NET Framework SDK headers supplying `cor.h`, `corprof.h`, `ICorProfilerInfo5` and `GetObjectSize2`. The private reference used MSVC 14.52.37025, NETFXSDK 4.8 and Windows SDK 10.0.26100.0. No profiler installation or Registry change is required.

Build the profiler in its private directory from an x64 developer prompt; set `NETFXSDK_INCLUDE` to the installed header directory:

```bat
cl /nologo /LD /EHsc /std:c++17 /O2 /W4 /MD /I"%NETFXSDK_INCLUDE%" ExactAllocationProfiler.cpp /link /DEF:ExactAllocationProfiler.def /OUT:ExactAllocationProfiler.dll kernel32.lib ole32.lib
```

Materialize the driver template with absolute local values for both placeholders. Set a newly authorized UTC start/window and a fresh output name; retain its absolute deadline, minimum-budget checks, owned cleanup, masks and control gates. Re-review the materialized sources and generate `bg-context-reviewed-v3.json` from those reviewed files and the actual built DLL. Do not copy the historical reference binding unchanged: path adaptation changes the driver hash, and a rebuild can change the DLL hash. The driver builds the probe without shared compilation, then runs one owned child. It sanitizes profiler/GC/JIT environment settings before enabling only its own profiler. No build or run is implied by publishing this bundle.

The child profiler settings are `CORECLR_ENABLE_PROFILING=1`, `CORECLR_PROFILER={E120CF51-483E-44E4-B773-9566FA2A1167}`, its private absolute `CORECLR_PROFILER_PATH`, and a fresh absolute `GW_EXACT_ALLOC_OUTPUT`. They belong only to that child. The requested and verified masks are LOW `0x00800100`, HIGH `0`; `COR_PRF_MONITOR_GC`, EventPipe and stack-snapshot flags are absent.

## Data and acceptance

The probe emits 448 rows after its worker has joined: 32 baseline-empty controls, 32 known 80-byte controls, then 192 independent 80-byte anchor/empty pairs. Row kinds and indices are checked by the driver. Empty and positive methods keep their two counter reads and `SpinWait(100000)`. QPC boundaries are inside the three separate NoInlining probes. Opaque background-GC metadata reads occur outside them, with strict QPC tick fences before and after each probe. All same-thread envelopes are strictly disjoint; the decoder retains closed intervals and rejects boundary/coverage failures.

The native binary format is a 192-byte header (`<24Q`), followed by 48-byte records (`<QQQQIiII`: sequence, QPC, ClassID, size, OS-TID, size HRESULT, committed, reserved). A separate 64-byte completion receipt (`<8Q`) follows a fully written/flushed/closed data file. Header/receipt fields and validation are defined by the exact C++ source and `read_dump`; PID, masks, schema, counts, commit states, errors and clock coverage must all agree. File creation is exclusive. Missing or inconsistent receipts do not pass.

Baseline rows require counter 0 and zero callbacks. Known-positive controls require counter 80 and one 80-byte callback. Every background-phase anchor requires one 80-byte callback, while its counter may have an excess. Empty-window callbacks and counter deltas are both retained. Exit 1 preserves nonzero empty deltas as failed zero-allocation observations; exit 2 means invalid controls/runtime, and exit 3 means timeout, worker error or incomplete data. The driver records the child's original exit code separately from controller/cleanup success. Zero callbacks cannot validate missing, dropped or rejected data.

## Instrumentation limits and provenance

The exact profiler changes allocation helpers and scheduling. This is a new CPU execution, not replay of a historical native frame or performance qualification. No managed stacks or type-name resolution are included. QPC and counter reads are not atomic. A completed BGC index and collection counters provide context; explicit nonblocking requests alone do not prove the cause of an individual delta.

Only this standalone worker requests collections: one blocking setup collection before readiness, then at most 256 nonblocking Gen2 requests. Its reachable ring/roots/nodes occupy less than 27 MiB; that excludes unreachable pending collection, runtime/process overhead and the profiler's 48 MiB native buffer. Measurement is cooperatively bounded to 20 seconds plus a five-second join; an external owned-process timeout remains necessary for synchronous runtime calls. The reference driver uses a 30-second child wait and an absolute cleanup deadline.

The probe adapts the MIT-licensed [original standalone source](https://github.com/wieslawsoltes/ProGPU/blob/552a73ced2c27468e59a1415d5a658ee7ccf3197/eng/RuntimeAllocationProbe/Program.cs), copyright 2026 Wiesław Šoltés; its license is retained in `UPSTREAM-LICENSE.txt`. [Runtime issue 134724](https://github.com/dotnet/runtime/issues/134724), its [Windows reproduction comment](https://github.com/dotnet/runtime/issues/134724#issuecomment-5872603272) and [separate Linux profiler experiment](https://github.com/dotnet/runtime/issues/134724#issuecomment-6860559832) are external context, not evidence for the WYU case.

Profiler scaffolding was informed by the .NET Foundation MIT-licensed [Callback no-ops](https://github.com/dotnet/samples/blob/3810558800760fc39282cc939bac645735514209/core/profiling/eventpipe/src/EventPipeProfiler.h), [class factory](https://github.com/dotnet/samples/blob/3810558800760fc39282cc939bac645735514209/core/profiling/common/ClassFactory.h) and [exports](https://github.com/dotnet/samples/blob/3810558800760fc39282cc939bac645735514209/core/profiling/eventpipe/src/dllmain.cpp). The shipped no-op signatures were mechanically derived from the installed Microsoft SDK `corprof.h`; full SDK headers are not redistributed. Policy references at runtime commit `6aa72daa24f66c01c3d7b6a32519e9d21396deec` are [allocation flags](https://github.com/dotnet/runtime/blob/6aa72daa24f66c01c3d7b6a32519e9d21396deec/src/coreclr/inc/corprof.idl#L418-L427) and the [startup concurrent-GC condition](https://github.com/dotnet/runtime/blob/6aa72daa24f66c01c3d7b6a32519e9d21396deec/src/coreclr/vm/profilinghelper.cpp#L1313-L1329).

The Microsoft sample code license is retained in DOTNET-SAMPLES-LICENSE.txt and comes from [LICENSE-CODE at the pinned sample commit](https://github.com/dotnet/samples/blob/3810558800760fc39282cc939bac645735514209/LICENSE-CODE). The sample repository's separate documentation license is not substituted for its code license.

