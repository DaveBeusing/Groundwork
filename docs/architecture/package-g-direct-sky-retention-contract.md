# Package G: Direct sky session retention

## Scope and evidence

This contract describes the existing opt-in Twilight **Direct** path with Lookup and Solar/Atlas preparation disabled. It does not activate a rendering mode, change resource budgets, approve an installed R09 comparison, or alter WYU's acceptance guard. Groundwork #211 and DaveBeusing/wyu#42 stay open until their installed qualification is accepted. Installer lifecycle qualification is a separate passed delivery check; it does not establish renderer handoff settlement.

The installed `4e13395` / `327c3d9` comparison reported two classified Preview objects at the first Far Horizon handoff, then three at the next, plus one retained session queue. WYU's original one-variant Direct guard admits at most two Preview objects. This work preserves that guard and records the actual engine cache contract rather than treating an increased scalar allowance as proof.

## Logical ownership and native identities

The session admits one renderer owner at a time. Both Direct shader variants are immutable, lazy pipeline pairs:

| Variant | Session storage | Logical roles |
| --- | --- | --- |
| Ordinary Direct | `_skyRoot`, `_skyPipeline` | `DirectRoot`, `DirectDraw` |
| Fully sunlit Direct | `AtlasPipelineSet.DirectSunlit` | root at slot 0, graphics PSO at slot 1 |

`GpuSky.EnsureSkyPipeline` creates/acquires ordinary Direct; `TryPrepareSunlitSkyPipeline` creates/acquires the specialized pair. The existing specialization was introduced in `5c6f552` and documented in [the Package G handover](../handovers/package-g-handover.md#direct-fully-sunlit-visibility). Both use the same `CreateFrameRoot(SkyConstantCount)` description. A native device can return the same root identity for both roles. Such aliasing must be measured from native identities, never assumed from a role count.

The retained inventory is the **set union of actual native root/PSO identities**, not a number of cache slots:

| Prepared variants | Retained native identity set |
| --- | --- |
| None | Empty |
| Ordinary only | Ordinary root + ordinary graphics PSO (two) |
| Sunlit only | Sunlit root + sunlit graphics PSO (two) |
| Both, shared root | One root + two distinct graphics PSOs (three) |
| Both, distinct roots | Two roots + two distinct graphics PSOs (four) |

Only those prepared variant roles are admissible. There are no Direct lookup fields, descriptor heaps, compute PSOs, textures or per-frame entries in this inventory. A reused session queue, when requested, is a separate exact named object. At a settled handoff, every reported live child must be accounted for by the exact unique inventory plus that optional queue; an unknown object, wrong kind, duplicate claim, discarded report or native error is not covered by a numerical maximum. A mode-dependent count alone is insufficient to adopt this contract in a consumer.

Each stored role owns its own COM reference. Retain/acquire performs `AddRef` for each role even if two root pointers alias. Owner teardown releases its references; session disposal releases every retained slot. **Never deduplicate `Release` calls by pointer identity.** Deduplication applies only to diagnostic identities and names. The attached owner keeps independent references and must remain usable if the session is disposed; after that owner drains and releases its resources, the final debug report must have zero child objects, zero retained Preview objects and no retained queue.

Recoverable OOM/unsupported specialization failure must release the partial pair and keep ordinary Direct fallback. It must not publish half a cache entry or retry preparation every frame. Unexpected preparation failure still releases partial resources before propagation. Fence completion, exclusive attachment and normal owner teardown remain unchanged.

## Why the third object appears

Preparing the second Direct variant adds a **distinct graphics PSO**. On a device that aliases the identical roots, the native identity count changes from two to three, not four. The extra identity is a pipeline state, not another queue or a texture.

The normal frozen R09 route starts at environment tick 9000 with high sun and an inside-atmosphere near camera, which selects Sunlit. The far camera leaves the atmosphere and requires ordinary Direct; therefore the normally added identity is the **ordinary Direct PSO**. In the reverse order, it is the Sunlit PSO. The regression exercises both orders and records actual handles, root aliasing and the newly added variant. It does not infer a third object's identity solely from an aggregate count.

The historical installed logs do not contain native handles or a variant witness. Their exact historical third object's identity cannot be recovered retrospectively: a recoverable initial specialization failure could reverse the preparation order across owners. The normal-route explanation is source-supported; the new native reproduction supplies the missing causal identity evidence for controlled inputs. Old failed attempts remain failed, not retroactively qualified.

## Diagnostic alias correction

Previously, `CaptureRetainedDebugObjects` named the ordinary root first and then named the Sunlit root slot. With an aliased root, the second `SetName` overwrote the first name, while the returned manifest still listed both role names for one native object. Cached ordinary names could consequently refer to a name no longer present on the object. This was an identity/inventory defect, not evidence that COM cache references leaked.

Capture now deduplicates native pointers **before** naming ordinary and atlas-cache objects. The first encountered identity supplies one stable canonical name and kind for that capture; another role that aliases it does not rename it or create another manifest entry. Adding a newly prepared role can change a root's canonical label; repeated capture after the same set of variants is prepared must remain stable. This debug-report-only correction does not change rendering, ownership, pipeline cache admission, shader selection, queue/fence behavior or COM reference counts.

## Deterministic regression

`WarpMixedDirectSkyRetentionMatchesNativeObjectIdentityAcrossOwnerHandoffs` uses offscreen WARP, the native debug layer and DRED, without desktop windows, installers, timing sleeps or performance thresholds. Its four WARP data rows reverse the first prepared variant and toggle session-queue reuse. Two hardware companion rows repeat both orders with queue reuse:

1. First owner prepares one pair; retained inventory contains exactly its two native objects.
2. A successor prepares the other variant. The test captures both actual root/PSO tuples, proves distinct PSOs and derives the unique identity count from the pointers, including root aliasing. Manifest count/kinds/names and raw live-object count must agree exactly.
3. Repeated owners reuse the exact pairs and pixel results; warm frames cannot grow the cache. Repeated capture must preserve the same bounded names.
4. Session disposal while the final owner is attached clears session ownership; rendering both variants with the owner-held references still produces identical pixels. Owner disposal must then report final zero settlement.

The original inventory implementation fails the mixed-identity assertion when the root aliases: four manifest entries describe three native objects. The correction must make that test pass without changing the expected unique inventory or any consumer threshold. Existing specialization failure/fallback tests and lookup/session-lifetime regressions remain applicable.

Installed consumer alignment must use the executable role/identity validation below. It requires a reviewed coherent package/installer pair and renewed applicable R09 qualification. This engine investigation and deterministic test do not themselves approve such alignment or close #211/#42.

## Executable role and identity validation

`D3D12DebugMessages.DirectRetention` is an optional immutable evidence snapshot. It records the known session identity, whether that session is still active, the prepared Direct variants, expected ownership bindings and independently observed native bindings. Object IDs are opaque and session-local, not native pointers. The cache's actual retained slots define expectations before debug naming; successful native LIVE-kind and complete object-name matches define observations. Root aliases combine their root roles in one identity. Variant PSOs and the optional queue require distinct identities. Unknown raw children remain included in the live count.

Use `D3D12DirectRetentionValidation.IsValid(report, phase, expectedSessionIdentity)` with the session ID saved independently from the session instance. It requires exact typed role coverage, unique identities, equality of expected and observed identity/role/kind sets, agreement with the complete native live count and legacy counters, and no native errors, corruption or discarded messages. The five-entry storage bound follows the four semantic Direct roles plus queue; fitting within that bound never makes an unidentified object admissible. Missing, truncated, incomplete, foreign-session or legacy evidence fails closed. Lookup/Atlas inventories are outside this Direct validator.

Lifecycle phases are explicit:

- `ActiveSessionHandoff` requires a session that has not been disposed. A detached session between renderer owners is still active and may retain its complete prepared variant inventory and optional queue.
- `SessionEnded` requires that the same known session was disposed and the final renderer drained/released its references. Expected and observed inventories, prepared variants, Preview and queue counters and the raw native child count must all be empty/zero. An absent report, an unrelated empty session or a stale active-session report is not terminal proof.

```csharp
// Save this from the actual session, not by echoing an arbitrary received report.
var sessionId = session.RetentionIdentity;
// After the handoff owner's normal Stop/drain:
var handoffValid = D3D12DirectRetentionValidation.IsValid(handoff.DebugMessages,
    D3D12RetentionPhase.ActiveSessionHandoff, sessionId);
// Dispose the session, then Stop/drain its final owner before checking:
var endedValid = D3D12DirectRetentionValidation.IsValid(final.DebugMessages,
    D3D12RetentionPhase.SessionEnded, sessionId);
```

The capture is a detached snapshot, not a lifetime capability or synchronization primitive. Concurrent disposal between capture and native reporting can yield a mismatch that must fail closed; a mismatch alone does not establish a leak. Hosts must control their qualification lifecycle. COM references, attachment and fences continue to use their existing ownership protocol.

## Recorded validation

See [the focused validation record](../validation/direct-sky-retention.md) for the initial failing reproduction, final WARP/NVIDIA identity witnesses, affected lifetime regressions and retained raw evidence. The NVIDIA runs reproduce one shared root and two distinct PSOs; in the near-Sunlit to far-Base order, the added identity is explicitly the Base Direct PSO. This establishes the controlled reproduction, not an unavailable identity from the historical installed logs.
