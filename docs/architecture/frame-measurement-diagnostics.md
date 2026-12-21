# Default-off asynchronous frame measurement

`D3D12DiagnosticsOptions.FrameMeasurements` accepts a caller-owned bounded
`D3D12FrameMeasurementTrace`; drain with `TryRead`. Null preserves the existing
path. Existing prop diagnostics and this option share one eight-slot, six-query
timestamp ring (48 queries,384 logical readback bytes), not a second heap or fence.
Trace capacity1..65536 is allocated once, with a reported conservative managed
bound. The ring's existing managed bound includes its enlarged slot metadata.
Logical readback bytes do not attest committed physical backing or driver-private
query metadata. No renderer quota or qualification cap is increased here.

Mode is explicitly `AsynchronousCommandList`, separate from the existing serialized
Sky/terrain test timer. GPU raw start/end ticks enclose the actual command-list
Record, including transitions and optional diagnostic readback (`ReadbackRecorded`).
They exclude their own resolve, other upload lists, DXGI Present and physical
display. The GPU clock frequency and QPC frequency are separate; no cross-clock
timeline or physical scanout claim follows.
If private test hooks additionally enable the legacy serialized timer, rows are
explicitly marked `SerializedLegacyTiming`/unavailable, never credited as this
asynchronous mode. This does not alter or relabel the old Sky callbacks.

OwnerBeginQpc is before successful-attempt frame acquisition and optional visual
work. RecordBeginQpc precedes allocator reset. SubmitEndQpc follows TrySubmitFrame
including its finally cleanup. ReceiptQpc is captured when the actual successful
draw fence is observed retired, before publishing. These are elapsed brackets,
including waits, not sampled active CPU time; earlier failed/busy loop turns and
host frame construction/admission are separate endpoints.

OwnerLifetime echoes the actual native orbital capture owner when attached,
otherwise0/unavailable. Its identity is scoped to the shared orbital capture trace,
never the volume renderer epoch. Sequence,DrawFence and SwapChainLifetime identify
the submitted attempt for native joins; the post-Present fence remains distinct.
Client code must use one canonical orbital capture trace and frame trace across
logical renderers and preserve actual identities instead of inferring them.
`OrbitalCaptureBound` records the actual command-list orbital recording request.
It is independent of generic timing validity. Near/unbound measurements remain
retained, but cannot certify an orbit-only cohort; consumers must not infer scope
from an absent journal row. A bound row missing its native orbital identity is
incomplete evidence, not an implicitly excluded near frame.

Only successful signals bind query slots. Mapping occurs after that fence, without
whole-queue idle or an added wait. Reset/rejected attempts release only unexecuted
slots; executed signal-failure slots remain quarantined until existing device
settlement. Stop drains retired rows, then marks remaining rows unavailable without
mapping or freeing uncertain resources. Buffer/ring drops and unavailable rows mean
incomplete evidence, never zero time. Read the trace drop count as well as cumulative
sample drops. Instrumentation overhead remains included. This is diagnostic
capture, not a performance improvement, installed reference or default activation.
