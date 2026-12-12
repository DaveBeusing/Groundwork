# Core publication values and bounded barrier storage

Status: implementation scope authorized by the owner on 8 December 2026; this declaration/implementation contract remains subject to independent review. This is additive to the WP01 publication contract. It does not qualify WP18, change any performance/allocation limit, or admit native GPU work.

## Outcome and boundaries

A Fleet-only tick can publish its authenticated proposal identity through the existing `WorldPublicationAuthority` without creating an `ActorRoot`, `VolumeWorldRoot`, `RootChangePermit`, candidate object, draft object or prepared-publication object. `Prepare = 0 B` alone is not acceptance: retain raw counters over request, read/prepare, commit, adoption, observer publication and next `BeginTick`.

There remains one world control gate, one current root/stamp, one sealed barrier, one prepared transition, one safety/cancellation authority and one terminal receipt ledger. A value publication is another representation of the same transaction, not another publisher. Existing roots and reachable backing remain immutable for every retained reader. Do not recycle legacy candidate, permit, prepared-publication or root objects.

Non-goals: a root arena or general root reclamation API; a second Fleet, solver, wake index or commit authority; making arbitrary feature objects allocation-free; changing rendering, GPU Scene, R09 or WP16; package/default activation; weakening zero-allocation, 8 MiB or timing gates. WYU's existing per-request TCS/Request allocations are a later consumer correction, not excused by this API.

## Reservation and initialization

Add `PublicationQuota Publication { get; init; }` to `ResourceQuota`, preserving its positional constructor. An all-zero new profile explicitly means **legacy-only, disabled**. The original 17 dimensions retain their current strict-positive validation. A partially specified new profile is invalid.

```csharp
public readonly record struct PublicationQuota(
    int Participants, int MaximumPayloadBytes, int CandidateBatches, long BackingBytes);
```

Enabled aggregate profiles require positive values and `MaximumPayloadBytes <= 256`. Actual world backing additionally requires `CandidateBatches >= worldQuota.Jobs.ReceiptRecords`, covering every batch reserved by that world, including deferred batches. Process/runtime profiles are aggregate reservation caps: they allocate no combined publication arrays and may include receipt capacity reserved for legacy-only worlds. `BackingBytes` must cover the implementation's checked `PublicationStorageLayout.RequiredBackingBytes(quota, jobQuota)` result before world admission. It is an aggregate reservation, not permission to allocate up to an unaccounted cap.

Extend the existing process/runtime/world `ResourceQuotaUsage` charging/release arithmetic with participant count, candidate count and backing bytes. Payload bytes are a shape bound checked against the parent. A child cannot enable storage absent from its parent reservation. Never spend the same `JobQuota.SnapshotBytes` or result/descriptor credit a second time. Charge all arrays, object headers, authenticated registration handles, selected-batch references, candidate projections, dispositions, participant current/staged copies, sort scratch, transaction bookkeeping and asynchronous drain storage actually allocated. Include the old/current/candidate overlap and terminal custody. Publish exact required-byte arithmetic and actual `Unsafe.SizeOf`/array-header evidence with implementation. Expose a pure `PublicationStorageLayout.RequiredBackingBytes(in PublicationQuota, in JobQuota)` helper for composition; it ignores the declared `BackingBytes` while calculating required bytes from shape/layout and performs no allocation. Runtime initialization checks the declared reservation against that result before acquiring backing.

Allocate enabled backing and cached port facades during world construction, before opening admission. Participant registration is allowed only before the first admitted `BeginTick`; freeze registration thereafter. No slot is removed/reused during a world lifetime. Each registration binds this exact authority, its world, a nonzero slot generation, a declared schema identifier, exact payload length and allowed barrier-kind mask. The producer receives one opaque Core-created registration capability; numeric IDs or a caller-created port are not substitutes.

A registration contains no callback or serializer. Composition gives it only to the intended producer. The producer/Voxels binding retains the capability privately and binds it once to its Fleet instance and coordinator. Core authenticates the capability and byte identity; it does not attest physical correctness.

## Frozen backing inventory and sizing

The enabled storage layout below is fixed for this implementation package. Internal layout structs use `StructLayout(LayoutKind.Sequential)`, the listed field order and the actual existing Core value types. Do not substitute reference objects for rows or add backing without revising this contract and the reservation helper. The implementation uses one `PublicationValueStorage` object containing one `PublicationControlFields` field. `WorldPublicationAuthority` adds one detachable storage reference. The six new port facades each contain exactly one owner reference. A participant capability contains exactly one `ParticipantHandleFields` field; all P capabilities are constructed during world initialization, before registration/admission.

| Layout | Fields in declaration order |
| --- | --- |
| `Payload256` | `[InlineArray(256)]` byte buffer, exactly 256 bytes. Never copy struct padding as participant data. |
| `ParticipantHandleFields` | authority owner reference; `int Slot`; `ulong Generation`. |
| `ParticipantSlotLayout` | capability reference; `Guid Schema`; `int PayloadBytes`; `PublicationBarrierKinds Barriers`; `byte Flags`; `ulong Generation`; `ulong LastAcceptedSequence`; `ulong CurrentSequence`; `BarrierStamp CurrentSource`; `BarrierStamp PublishedAt`; `Payload256 Current`; `ulong StagedSequence`; `BarrierStamp StagedSource`; `Payload256 Staged`. Flags encode registered/current-present/staged/revoked; there is no separate touched array. |
| `DispositionMapEntry` | full `BatchId Key`; `ulong Cycle`; `int SelectedIndex`. Cycle occupancy makes old entries invalid without retaining old candidate objects. |
| `CoreOperationTicket` | ownership-scope reference; `ulong Generation`; `byte Kind` (inline or transient reservation). Non-public issuance only. |
| `OwnershipPublicationFields` | synchronous retained-owner reference; `ulong InlineGeneration`; `ulong AdmissionGeneration`; `uint Flags` (inline-active/admission-reserved). No public mutable lease is reused. |
| `SynchronousDrainFields` | `BarrierRequest Request`; `RuntimeDeadline Deadline`; `CoreOperationTicket Operation`; `ulong Cycle`; `BorrowDrainStatus Result`; `uint Flags` (closed/drained/settled). This slot never owns an asynchronous producer. |
| `PublicationControlFields` | owner reference; `PublicationQuota Quota`; six array references in the order below; six cached port references (registry/candidates/root-change/preparation/finalization/committed-reader); `ulong Cycle`; `ulong StageGeneration`; `ulong RootGrantGeneration`; `uint Flags`; `int Registered`; `int Selected`; `int Staged`; `BarrierRequest Request`; `ulong ExpectedSafetyGeneration`; next-root reference; `SynchronousDrainFields Drain`. |

The six arrays are: `ParticipantSlotLayout[P]`, selected existing `BatchRecord` references `[C]`, copied `CandidateBatchValue[C]`, ordered `BatchDisposition[C]`, sort indices `int[C]`, and `DispositionMapEntry[H]`. Sorting and disposition lookup reuse those arrays; no temporary list/dictionary, cancellation array or separate participant payload copy is allocated. Cancellation generations reside in `CandidateBatchValue`. P current and P staged payloads coexist in the participant rows. Caller-owned candidate/disposition/copy-out buffers are additional feature data and are counted in the full peak evidence; they are not silently charged to Core twice.

For the reviewed .NET 10 64-bit layout, use an explicitly conservative 32-byte object/array header bound, eight-byte allocation alignment and eight-byte references. This follows the existing collision-array census convention and is a bound, not a claim that every CLR header is 32 bytes. `S(T) = Unsafe.SizeOf<T>()` for the frozen typed layouts, `R = IntPtr.Size`, `A(x) = checked((x + 7) & ~7L)`, `Array(n,T) = A(checked(32L + checked((long)n * S(T))))`, and `Object(T) = A(checked(32L + S(T)))`. Reference-array elements use R instead of S. H is the smallest positive power of two at least `checked(2L * C)`.

```text
FixedBacking =
    R                                      // detachable authority storage reference
  + A(S(OwnershipPublicationFields))        // inline/reservation ownership metadata
  + Object(PublicationControlFields)        // one storage owner
  + 6 * Object(OwnerReferenceFields)        // exactly one owner reference per cached port
  + P * Object(ParticipantHandleFields)     // all authenticated handles, including unused slots
  + Array(P, ParticipantSlotLayout)
  + A(32 + C * R)                           // selected existing batch references
  + Array(C, CandidateBatchValue)
  + Array(C, BatchDisposition)
  + Array(C, int)
  + Array(H, DispositionMapEntry)
```

`OwnerReferenceFields` contains exactly one authority reference. Every multiplication, addition, alignment and power-of-two step is checked in widened arithmetic. Enabled sizing is supported only on the reviewed 64-bit layout; a different pointer/alignment/header model is rejected before optional backing acquisition until separately reviewed. The helper must reject counts above `Array.MaxLength`, H not representable as a positive int, any single bounded array above `int.MaxValue` bytes, invalid P/C/payload shape, C smaller than positive `Jobs.ReceiptRecords`, or unrepresentable totals. Do not saturate arithmetic or catch overflow and return a smaller size. Disabled `default(PublicationQuota)` returns exactly zero: no optional storage/handles/ports are acquired. Shared fixed Core control changes remain part of the ordinary Core initialization census; the enabled formula conservatively includes their new ownership/storage-reference fields too.

`RequiredBackingBytes` validates the sizing shape and is pure/allocation-free. For a sizing call only, `BackingBytes = 0` is permitted with the other three enabled shape fields supplied; it is ignored in the calculation. A negative declared byte field is invalid. This does not admit a partial profile: aggregate quota validation still requires `BackingBytes > 0`; actual world-backing validation additionally requires at least the calculated total before allocation. Passing a sufficient byte count does not bypass count or parent-shape limits. The helper does not replace validation of the original 17 quota dimensions. Apply world coverage, helper representability and backing-minimum checks in `RuntimeSafetyAuthority.OpenWorld` after quota/world/initial-root syntax checks but before `_worldUsage.TryCharge` or `WorldControl` construction. Do not apply a hypothetical combined-world backing minimum to process/runtime caps: the power-of-two map rounding is nonlinear. Tests must include enabled plus legacy-only sibling reservations and C=32+1 child shapes whose summed storage differs from H(33). Shared ledger/control layout growth must remain visible in actual initialization and full incremental feature-data peak evidence; it is not erased by the optional backing formula.

The inventory covers the allocation-free value path and its configured candidate/disposition work. Real asynchronous legacy drain fallback is a distinct, allocating operation and is not disguised as fixed value backing: its per-drain record, tracked lease, TCS/Task and deadline/continuation resources remain retained under the same operation ledger until quiescent. No unmeasured BCL Task byte constant is invented. A run that takes that fallback cannot claim zero full-path allocations or a complete additional-peak bound from `FixedBacking`; its actual concurrent retained fallback memory must be separately reserved/accounted and measured before full #116 acceptance. If that memory admission cannot be established, the qualified bounded profile must refuse the fallback before phase closure rather than claim this formula covers it. This limitation is explicit in results, never a hidden allocating fallback.

For explicit route evidence, the existing cached `BorrowBarrierPort` also implements an additive `IBorrowDrainEvidenceSource`; `WorldPublicationPorts.BorrowEvidence` projects that same object, so it adds no seventh facade. `TryRead(in BarrierRequest, out BorrowDrainEvidence)` copies the active request/cycle, `SynchronousValue` versus `AllocatingLegacyAsync` route and operation-credit-held state under the same gate; no active matching request returns false. This observation is not a grant. Record it before settlement clears the active operation. Append `CapacityExceeded = 5` and `AllocatingFallbackRequired = 6` to the existing `BorrowDrainStatus`, preserving its four existing numeric values. A value profile without a proven asynchronous byte admission returns `AllocatingFallbackRequired` before closure; it does not allocate and later describe the result as bounded. Legacy-only operation remains capable of the original real asynchronous drain with its separate exact tracked lifetime. Adding an admitted asynchronous bound is further staged implementation/qualification work, not permission to stop at the empty path or waive protected-work/full-path heap/peak gates.
The fixed storage reference, port state and typed arrays are detached only after authorized quiescence. Root backing and other already-owned job/observer data remain charged under their existing owners; references in this inventory do not transfer or erase that responsibility. Stack locals and caller-owned copies are reported separately in the full feature-data peak and are not represented as heap backing by this helper.

## Outstanding-operation admission and drain lifetime

WP01 safety requires drains to consume `OutstandingOperations`. Correct the existing untracked legacy drain as part of this package. The existing world `OwnershipScope` and runtime operation ledger remain the sole counters; add no independent publication allowance and do not bypass saturation to obtain zero allocation.

The internal ownership extension (`TryReserveCoreOperation`, then commit-inline, transfer-to-lease or rollback) admits a cycle-authenticated Core operation without constructing a public `WorkLease`. Its transient reservation never escapes construction under the gate; its count is part of `OwnershipScope.Count`, not extra capacity. Under the same runtime/world gate, it checks terminal state and both current world and runtime limits, then increments the same runtime outstanding count and includes the admitted inline/reserved credit in `OwnershipScope.Count`. Public `TryTrack` must see inline and temporary reserved credits in its world-limit check. One synchronous publication slot is sufficient because one combined barrier may be closed at a time; it never owns a lingering asynchronous producer.

Admission happens before phase/drain state changes. Validate the original clock/deadline and request first, then acquire the credit atomically, and only then close borrowing/install the drain. Saturation returns the additive `BorrowDrainStatus.CapacityExceeded`, leaves the root/stamp/phase/borrow-admission/drain/candidate state unchanged and acquires no retained drain resources. A same-request retry joins the already-admitted operation/result and never charges twice; another request fails as an invalid/busy barrier. The original absolute deadline is preserved. Canceling a caller's wait neither cancels the shared producer nor releases its credit.

For real asynchronous fallback, reserve a transient operation credit under that same gate before constructing or exposing the per-drain record. The transient reservation is included in world/runtime counts, has one nonwrapping authenticated generation, never escapes the internal construction call and is rolled back on failure. Construct a distinct record with immutable request/deadline/cycle identity and its own lifecycle flags/TCS. Convert the reserved credit to its ordinary tracked `WorkLease` without a second debit; rollback exactly once if record/lease acquisition fails. Do not track the mutable `WorldPublicationAuthority` as an undifferentiated per-drain owner. The record and lease always describe the same cycle and are never reset to represent a later drain.

Release rules are exact:

| Event | Ownership outcome |
| --- | --- |
| Invalid request/deadline or capacity refusal before admission | No credit or drain state acquired; no release to simulate. |
| Synchronous `Drained` result before sealing | Keep its one inline credit while the closed barrier remains unsettled. |
| Successful finalization or explicit abort | After the shared final write/receipt/cleanup work no longer accesses the operation's backing, mark settled and release the synchronous credit once. No backing dereference follows a release that can trigger world settlement. |
| Asynchronous drain becomes `Drained` | Latch that cycle's borrow quiescence and complete its shared result; do not infer quiescence from a later cycle's global borrower count. Keep the record's credit until its barrier is settled and its deadline/async producer has quiesced. |
| Timeout/terminal close with live borrowers or producer | Fence/complete through existing timeout/terminal policy; retain the exact record, credit and backing in custody. Stop or completion alone is not release. |
| Last relevant borrower and producer quiesce after terminal settlement | Release that operation once through the same ledger. A terminal record must remain reachable by settlement until this happens, even if ordinary active-barrier fields were cleared. |
| Duplicate completion/release, stale generation or caller wait cancellation | No extra credit returned and no later cycle affected. |

An asynchronous record may briefly remain charged after its barrier has settled; a later synchronous cycle can reuse the distinct fast slot only if the shared world/runtime caps permit it. There are never unbounded old producers: outstanding records count against those same limits until their exact quiescence. A stale producer may complete only its own result/release; it cannot time out, close or publish a newer cycle. On release, clear retained owner references and invalidate the operation generation before returning budget. Keep all required evidence and reservations through deadline custody.

Required mixed tests fill the world cap with ordinary leases, fill the runtime cap through another legacy/value world, attempt both drain representations, join same-request retries, cancel only a caller wait, finalize/abort, retain a delayed old asynchronous producer, and exercise timeout/terminal last-borrow release. Assert counts never exceed caps, refusal changes no phase state, credits do not return early or twice, a stale producer cannot affect the new cycle, custody stays charged and complete settlement returns exactly the original credits.

## Proposed additive declarations

These are declaration sketches; opaque constructors/fields are non-public in product code. `IsValid` describes a nondefault shape, never current authorization. Every operation authenticates the owner and live transaction again.

```csharp
public sealed class PublicationParticipant { /* Core-created, initialization only */ }
public readonly struct ValueCandidateSet { /* owner, cycle, stage identity */ }
public readonly struct ValueRootChangePermit { /* owner, cycle, grant identity */ }
public readonly struct ValuePreparedPublication { /* owner, cycle, preparation identity */ }

[Flags]
public enum PublicationBarrierKinds : byte { BeginTick = 1, CommitResults = 2 }
public enum ParticipantRegistrationStatus : byte
{ Registered = 1, Disabled, InvalidDescriptor, CapacityExceeded, RegistrationClosed, Stopped }
public enum ValueCandidateSealStatus : byte
{ Sealed = 1, Disabled, BusyBarrier, InvalidBarrier, CapacityExceeded, Stopped }
public enum CandidateCopyStatus : byte
{ Copied = 1, DestinationTooSmall, InvalidCandidate, Stopped }
public enum ValueRootChangeStatus : byte
{ Reserved = 1, InvalidCandidate, InvalidRoot, AlreadyReserved, Stopped }
public enum ParticipantStageStatus : byte
{ Staged = 1, InvalidParticipant, InvalidCandidate, WrongBarrier, InvalidPayload,
  StaleSequence, SequenceExhausted, AlreadyStaged, CapacityExceeded, Stopped }
public enum ValuePreparationStatus : byte
{ Prepared = 1, InvalidCandidate, CapacityExceeded, Stopped }
public enum ParticipantReadStatus : byte
{ Read = 1, Unpublished, DestinationTooSmall, InvalidParticipant, Stopped }

public readonly record struct CandidateBatchValue(
    JobDispatchPermit Permit, BatchId Batch, ulong CancellationGeneration,
    bool Deferred, ImmutableArray<JobCommand> Commands);
public readonly record struct CommittedParticipantCut(
    CommittedWorldView World, Guid Schema, ulong Sequence,
    BarrierStamp Source, BarrierStamp PublishedAt);
public readonly record struct ParticipantRegistration(
    Guid Schema, int PayloadBytes, PublicationBarrierKinds Barriers);

public interface IPublicationParticipantRegistry
{
    ParticipantRegistrationStatus TryRegister(
        in ParticipantRegistration descriptor, out PublicationParticipant? participant);
}

public interface IValueJobPublicationSource
{
    ValueCandidateSealStatus SealCandidates(in BarrierRequest request, out ValueCandidateSet candidates);
    CandidateCopyStatus CopyCandidates(ValueCandidateSet candidates,
        Span<CandidateBatchValue> destination, out int required);
}

public interface IValueRootChangeAuthority
{
    ValueRootChangeStatus TryReserve(ValueCandidateSet candidates,
        IWorldStateRoot nextRoot, out ValueRootChangePermit permit);
    void Revoke(ValueRootChangePermit permit);
}

public interface IValueBarrierPreparationSource
{
    ParticipantStageStatus TryStage(ValueCandidateSet candidates,
        PublicationParticipant participant, ulong sequence,
        BarrierStamp source, ReadOnlySpan<byte> payload);
    bool Revoke(ValueCandidateSet candidates, PublicationParticipant participant);
    ValuePreparationStatus TryPrepare(ValueCandidateSet candidates,
        IWorldStateRoot nextRoot, ulong expectedSafetyGeneration,
        ReadOnlySpan<BatchDisposition> dispositions, ValueRootChangePermit rootChange,
        out ValuePreparedPublication publication);
}

public interface IValueBarrierPublicationAuthority
{
    BarrierOutcome TryFinalize(ValuePreparedPublication publication);
    BarrierAbortStatus TryAbort(ValueCandidateSet candidates, BarrierAbortReason reason);
}

public interface ICommittedParticipantSource
{
    ParticipantReadStatus TryRead(PublicationParticipant participant,
        Span<byte> destination, out int required, out CommittedParticipantCut cut);
}
```

`CommittedParticipantCut` is a copied value containing the same-gate `CommittedWorldView`, the participant schema/sequence, the source barrier and the participant's actual `PublishedAt` stamp. It exposes no backing span. A short destination reports required length and writes nothing. This copied projection is not itself a publication grant; Voxels performs the authoritative read directly within its serialized validation interval, rather than accepting a caller-supplied cut as proof. Unpublished, foreign, terminal or stale registrations fail explicitly. A current world stamp can be newer than the participant's `PublishedAt`; an unrelated or `BeginTick` transition must not relabel old participant evidence as a new publication.

Add cached role-separated ports to `WorldPublicationPorts`: registry for composition; value candidates/root-change/preparation and committed participant reads for the existing ECS writer; value finalization for the coordinator. Keep the existing observer/borrow ports. No per-property facade construction. `CandidateBatchValue` is a copy of the existing candidate projection, retaining existing immutable job command/permit references under the original job reservations; it is not a new job grant. Core never accepts caller field equality in place of its sealed batch records.

Schema must be nonempty; payload length is positive and within the enabled shape; the barrier mask is nonzero and contains only the two declared bits. Status names in the sketch are normative categories; equivalent existing status types may be reused without merging a failure into success.

The 256-byte maximum is a payload limit, not a marshaled struct layout. Internally use fixed inline byte/value storage; externally copy explicit encodings. Do not hash, truncate, serialize object references, copy runtime padding, or treat `unmanaged` alone as sufficient registration.

## Barrier and identity state machine

1. Close borrowed admission through the existing borrow port. A zero-borrow synchronous result first admits the same-ledger operation credit defined above, then records request/deadline and drained status in preallocated authority state and returns a completed `ValueTask` without a drain/TCS allocation. A real outstanding borrow uses the original absolute deadline, timeout quarantine and custody behavior. Do not claim that asynchronous fallback is allocation-free until independently demonstrated.
2. All entry checks use one combined barrier state. `TryOpen`, `TryAcquire`, job admission/dispatch, observer publication, legacy/value sealing, root-change reservation and committed-cut reservation recognize either representation. A value transaction mutually excludes a legacy candidate/prepared/root-change transaction and vice versa. A new representation must not leave `_drain is not null` checks blind to a closed value drain.
3. Sealing validates the same `IsNextBarrier`, exact entry stamp, phase closure, zero live borrows, deadline completion and epoch exhaustion checks. Advance one nonwrapping transaction cycle and reserve the complete configured scratch before marking any selected batch. An opaque value ticket contains the exact owner and cycle/stage identity; default, foreign, consumed or stale copies fail before accessing backing.
4. Select the same due set: deferred batches at `BeginTick`, eligible completions at `CommitResults`. Traverse admitted jobs/batches and order by the existing complete source key and batch sequence using preallocated bounded sort scratch. Preserve whole-set selection and existing cancellation snapshots. No LINQ, temporary list, immutable-array builder or new candidate projection objects are required.
5. Each participant can stage one write per sealed transaction. Require its allowed kind, exact source equal to the transaction's entry stamp, exact registered payload length and a sequence greater than its previously accepted sequence. Copy the entire payload before reporting success. Duplicate staging is rejected; failed admission writes no partial data. Accepted sequences are consumed even if the barrier later rejects, so a canceled transaction cannot be revived by reusing its identity. Producer sequence exhaustion fails closed without wrap; authority cycle/epoch/revision exhaustion follows existing terminal policy.
6. Preparation validates the same next-root world, exact selected set, complete unique dispositions, structural/deferred rules and reserved receipt capacity. Canonicalize dispositions in preallocated selected order. A changed root without committed batches still requires an authentic value root-change grant issued through the existing root-change role; it does not gain authority from participant data. Preparation seals participant writes and all replacement backing before handing ownership to Core.
7. Finalization uses the existing single world-gate transition. Recheck terminal/safety generation, entry revision, exact active transaction, cancellation generations and root-change revocation. A revoked participant write after preparation must feed the equivalent global rejection-only/terminal policy; participant data never commits independently of a rejected old-style root transaction. There is no module callback, codec or renderer call after authorization.
8. Compute `changesWorld = rootChanged || participantIdentityChanged`, after global rejection-only handling. A newly committed Fleet sequence counts as changed even when all bodies hold; this preserves old new-ticket-root behavior. Increment revision at most once and epoch exactly once. Atomically install the root if changed, participant values and their `PublishedAt` stamp, queue changes, receipts and the single new stamp. Call the same `BindCut(stamp)` for every finalized matching `CommitResults`, including value-only and unchanged barriers. A legitimately reserved old `CommittedCut` still proves actual root/stamp for movement/FirstEdit; do not reject it merely because sealing uses the value representation, and do not treat it as participant evidence. Prevent new cut reservations once either representation has sealed candidates. A rejection-only outcome preserves root, participant values and revision, advances epoch and rejects the same selected batches. Stop/safety failure preserves the old committed cut and follows terminal settlement.
9. Clear the transaction, reopen borrowing only through the same eligible-phase rules, and refresh job ownership exactly as the legacy path. Duplicated finalization/adoption has no effect. Any unmatched sealed exit aborts through the existing owner and retains/quiesces staging correctly.

Refactor shared validation and the final commit/receipt transition so both representations call the same implementation. Do not implement a second lightly checked `TryFinalize` body. Keep legacy retainable objects immutable and non-recycled; only private scratch slots are reusable and only with authenticated nonwrapping cycle identities.

## Coherent feature adoption and retained reads

The host continues serializing terrain/view/edit/stop and Core publication from terrain-read admission through finalization and Fleet adoption. Neither a participant capability nor a value ticket is a concurrency permit for physics.

Voxels uses an explicit participant-bound mode once configured. After Core finalization it obtains one same-gate root/stamp/participant cut, then validates the complete existing pending `LooseBodyFleetProposal`, exact Fleet owner and sequence, outcome/source epoch/tick, current `VolumeWorldRoot` owner/generation, collision-generation nonce, full terrain and view identity, movement-open and safety state. Only the existing `Fleet.TryAdopt` promotes arrays, cache, index and wake debt. Failed reads/preparation/finalization/adoption retain last valid state.

Use a documented exact feature encoding. Current Fleet binding fits 256 bytes without reducing authority: preserve source stamp/sequence, collision GUID, terrain generation/revision, renderer epoch/view, frame origin IEEE components/revision, selection minimum/width and full plan identity. A canonical 64-character ASCII plan identity can be copied exactly; unsupported lengths/encodings reject before admission. Do not replace any of these with an unchecked hash. The existing proposal's private owner binding comes from the initialization capability and the complete pending-proposal comparison, not a serialized pointer or `GetHashCode`.

In participant mode, `root.State.FleetProposal` is never fallback evidence. A retained old root may still expose its old immutable ticket but cannot authorize a newer participant-based commit. Legacy worlds continue their old explicit root-ticket path; mode changes cannot silently reinterpret old evidence.

Copied participant values remain unchanged in caller-owned buffers indefinitely. Current Core backing can be overwritten only after its value has been copied; no public read exposes it. Existing observer leases continue retaining their immutable states unchanged. This API does not silently add mutable participant backing to an old observer lease. A host that presents participant state must bind its copied value and snapshot to the accepted observer source stamp using its existing bounded frame ownership; full live/playback/renderer acceptance remains required.

`BatchReceipt`, `BarrierOutcome`, `BarrierRequest`, `CommittedWorldView` and `ObserverFrame` are existing value types; their constructors are not per-object heap allocations. Retain their count/ownership rules without inventing a receipt-object pool.

On terminal release, invalidate registrations/cycles before dereferencing backing and detach/clear the new large buffers from the authority after authorized quiescence. Stale value tickets can retain the authority object, so readonly backing fields left reachable after budget release would be a leak of charged ownership. The committed-cut release correction is required: `OnReleased` clears `cut.Publication` and detaches `_committedCut` under the same gate; subsequent reads through released/stale cuts return null. Preserve legitimate pre-release cut binding and retain root/cut backing in custody until authorized quiescence. Independent security review confirmed this source lifetime gap; no external exploit is claimed. If quiescence is incomplete, backing stays in custody and remains charged. Do not release capacity merely because the owner stopped accepting work.

## Acceptance criteria and required tests

- Default/foreign/made-up ports, same-field foreign worlds, duplicate staging, stale cycles and stage tokens, consumed tickets, revoked preparation, maximum identities and mixed legacy/value reentry fail closed. No identities wrap.
- Root, stamp and participant copy-outs are one coherent cut; short buffers write nothing. Old copied values and retained roots/observer states never mutate. Released capabilities fail before detached backing is touched.
- Real and empty barriers preserve all existing borrow, phase, safety, candidate, cancellation, deferred-batch, receipt, observer and terminal regressions. Cancellation/revocation between preparation/finalization produces the same global outcome across roots, participants and receipts.
- New participant sequence produces one `Committed` revision increment even for a held/no-motion Fleet step. Empty `BeginTick`, unrelated commits, rejected preparation and rejection-only transitions do not relabel stale participant values. Old root Fleet tickets cannot authorize participant-mode adoption.
- Exact on/off Fleet states, stable IDs, query budgets, wake debt, terrain/view/generation identity, pause, rebase, edits, slot reuse and canceled proposals remain unchanged.
- Reserve all new backing through the same process/runtime/world ledger; cover partial initialization, invalid/overflowing shapes, parent saturation, terminal custody and final release. Measure actual headers/sizes and transient overlap against the unchanged 8 MiB feature-data gate.
- A warmed normal-GC full writer path, including next `BeginTick` and observer publication, must show raw zero feature allocations with retained positive controls. No counter subtraction, filtered positives, production NoGC mode or deliberately expensive baseline. Real outstanding-borrow/job fallback is reported separately and must not silently acquire a zero-allocation label.
- Run independent final architecture/code/security review, appropriate local Core/Voxels tests and required CI against the actual target. Renew WP18 five-by-10000 timing/sequence, eligible wakes, terrain requests, protected Movement/FirstEdit and live/playback gates before merge/preview; no package/default release follows this contract alone.

## File ownership and implementation order

| Package | Owner scope | Dependency and verification |
| --- | --- | --- |
| Contract and quota declarations | This contract, new Core publication value contracts, `ResourceBudgets.cs`, world initialization | Freeze exact declarations and required-byte formula; admission/overflow/legacy compatibility tests. |
| Bounded barrier representation | New Core partial files plus shared hooks in `BarrierPublication.cs`, `WorldPublicationAuthority.cs`, `JobLedger.cs`, `JobPorts.cs`, `RootChangePermit.cs`, `CommittedCut.cs` | Reuse audited gates/transition; exhaustive legacy/value race, identity, receipt and terminal tests before feature adoption. |
| Voxels binding | `LooseBodyFleetCommit.cs`, Fleet initialization binding, coordinator read/adoption helpers and targeted tests | No new Fleet/commit authority; complete generation/view/pending proof and mixed-mode stale-root tests. |
| Host and allocation evidence | Existing isolated benchmark/diagnostics and later package-backed WYU owner | Raw full-phase positive controls, unchanged workload, no source override; independent review and actual package gates. |

Concurrent authors must own disjoint files or integrate through one owner for shared partials. Do not concurrently change the common finalization body. No runtime code is implemented by this specification.

## Material risks and implementation decisions

The principal risks are a new representation bypassing one of the existing drain/admission fences, stale value tickets aliasing a recycled cycle, partial participant/receipt publication, uncharged retained buffers, weakened feature identity encoding and labeling legacy allocating fallbacks as qualified. Each has explicit tests above.

Recommended first vertical slice: registered participant values plus allocation-free empty/no-borrow `BeginTick`/`CommitResults`, using the full bounded candidate storage from initialization. Then enable existing configured job selection/disposition work through that same scratch and transition. An initial empty-path implementation is not acceptance for populated queues or protected work. The backing inventory, typed field layout, sizing formula, status categories, identities and outcomes above are frozen for this package. A material layout/API change requires a focused contract revision and re-review before product implementation; it is not an implicit implementation refinement.
