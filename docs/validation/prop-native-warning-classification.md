# Native prop diagnostics and warning classification

The optional native diagnostics snapshot copies warning, error, and corruption details once at shutdown, before `ReportLiveDeviceObjects`. Existing totals, discarded-message counts, live-object counts, and qualification gates remain unchanged. No warning filter or suppression is introduced.

`D3D12DebugMessages.Details` contains at most 64 chronological relevant messages in a read-only collection. `DetailsOmitted` counts further retrieved relevant messages. Each record owns its numeric native ID, enum name, category, severity, and bounded description. Descriptions are restricted to the returned native buffer, decoded from at most 4096 bytes, capped at 1024 characters, and stripped of control characters. `DescriptionTruncated` and `DescriptionUnavailable` expose loss explicitly. Failed retrievals and invalid message-header sizes contribute to the existing `Discarded` count. No message details are allocated per frame.

`EnablePropMeasurements` is an explicit default-off diagnostics option. The diagnostic-detail test deliberately uses the default-off path; measurement-enabled verification belongs to the prop measurement tests.

## Targeted evidence

On 2026-12-03, `NativeDebugDetailsTests` passed four test cases: description bounds/control sanitization, bounded truncation, and a two-frame native prop draw on WARP and hardware. Both native runs reported four warnings, zero errors/corruption/discarded messages, zero live child objects, and complete descriptions. The exact output is retained locally in `artifacts/native-debug-details/david.beusing_L-KOLDBEUSING_2026-12-03_23_54_46_net10.0.trx`.

| Native ID | Count per adapter | Description and classification |
| --- | --- | --- |
| 820 `CLEARRENDERTARGETVIEW_MISMATCHINGCLEARVALUE` | 2 | Resource creation omitted an optimized clear value. Native output explicitly says clearing still reaches the requested value and can be slower. This is a pre-existing performance/configuration warning, produced once for each independently allocated offscreen color target in the two-frame test (`GpuReadback.cs`, `RenderOffscreen`). |
| 1328 `CREATERESOURCE_STATE_IGNORED` | 2 | Native output says requested `GENERIC_READ` is ignored and buffers are effectively created in `COMMON`. This is a pre-existing resource-state configuration warning; the two prop buffers request `GENERIC_READ` in `GpuProps.cs`, `InitializeProps`, using the selected mesh upload heap. The capture proves the native state adjustment, not a corrupt asset or a device failure. |

Adapters: Microsoft Basic Render Driver (software, driver `10.0.26100.9711`) and NVIDIA RTX PRO 5000 Blackwell Generation Laptop GPU (hardware, driver `32.0.15.9653`). These IDs were observed before any renderer correction; this instrumentation changes neither resource creation nor rendering.

The earlier WYU dense legacy/cooked runs each reported three aggregate warnings without IDs. One clear warning plus two buffer-state warnings is a plausible explanation, but matching the aggregate count does not establish identity. The full WYU qualification must record the new detail snapshots and classify those exact three messages. Until then, their exact identity remains unverified. Warning counts remain visible and existing gates are not relaxed.

Run the focused checks with the repository .NET SDK:

```powershell
dotnet test tests/Groundwork.Rendering.D3D12.Tests/Groundwork.Rendering.D3D12.Tests.csproj -c Release --filter FullyQualifiedName~NativeDebugDetailsTests --logger 'console;verbosity=detailed' --logger trx --results-directory artifacts/native-debug-details
```

Run native tests serially with other GPU qualifications. The two native test rows require the Windows D3D12 debug layer; they do not silently pass when it is unavailable.
