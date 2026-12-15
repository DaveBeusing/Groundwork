# Bounded offline audio mixer

`SpatialAudioMixer` accepts one command producer and one render consumer.
Construct the clip catalogue and output storage before rendering. Clips are
copied normalized mono float PCM matching the mixer rate; no decoder, file
loading, terrain queries or gameplay recipes run in the mixer. The catalogue
is capped at 64 clips, 480,000 samples per clip and 1,920,000 total samples.

The approved pilot uses 32 voices, 48 kHz and up to 256 stereo frames per
offline block. These settings are construction-time options with explicit
bounds; they do not prescribe a live device period or establish callback
performance qualification. Render can process smaller blocks and a device
adapter can split a larger negotiated device buffer. There is no resampling.

Commands take effect in queue order at the start of the next nonempty render
block. Admission snapshots a finite queue prefix, so concurrent producer
refill cannot extend render work. A full command queue returns false; the
producer decides whether to retry. `TryPlay` returning true means queued,
not necessarily admitted. Lower-priority newcomers are refused when full;
otherwise the lowest-priority, oldest voice is evicted. IDs never reuse a
previous value within the mixer. Stale stop/position commands do nothing.

`SetOutputSilenced` is a persistent output gate owned by the same command
producer, independent of FIFO admission. Each nonempty `Render` snapshots it
once before snapshotting the frozen command prefix. Observing a gate release
also acquires the producer's preceding queued Stop/settings admissions. A full queue and queued
unmute/play/gain commands cannot defeat the gate. Voices and sample clocks
still advance; releasing the gate preserves user mute and gain controls.
A change concurrent with a render snapshot takes effect by the next render
block. Already submitted device audio is unaffected; this is not an endpoint
flush or an instantaneous physical-speaker silence guarantee. The gate belongs
to the mixer and remains set across device loss and reopen.

Caller coordinates must share one frame. Listener right is normalized at
ingress. Point emitters use linear radius falloff and equal-power stereo pan;
there is no occlusion, HRTF or Doppler. Gain controls are 0..1. Independent
bus and master gain plus mute multiply the voice gains. Muted, distant and
zero-gain voices still advance their sample clocks. Final stereo output clips
to -1..1. One-shots end exactly after their last sample, including within a
block; looping clips wrap without restarting their voice identity.

`Render`, `GetStatistics` and `IsActive` belong to the consumer owner. Read
statistics only on that owner or after it settles. `QueueRefusals` is safe
to observe across threads. Construction and invalid output-shape errors are
caller setup failures. Valid render paths use preallocated storage and no
blocking locks, file I/O, waits, allocation, or calls into simulation.

This module provides offline mixing only. Windows device lifecycle, negotiated
buffer timing, disconnect/reopen, real callback qualification and exact-package
WYU integration remain separate acceptance work under Groundwork #217 and
WYU #113. No existing package pin or terrain/publication contract changes.

Run the targeted Release suite with `dotnet test tests/Groundwork.Audio.Tests
-c Release -p:RestoreLockedMode=true`. It includes 10,000-block bit-exact replay,
raw zero warmed allocations, saturation, invalid input, spatial assignment,
mute timeline, stale IDs and concurrent SPSC publication.
