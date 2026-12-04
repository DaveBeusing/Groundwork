# Direct sky retention investigation

**PASSED — native identity diagnosis, diagnostic alias correction and deterministic regression.** Installed rendering qualification remains blocked; Groundwork #211 and WYU #42 remain open. The separately verified installer lifecycle remains PASSED and was not repeated for this debug-inventory change.

Base/default/target: Groundwork `master`, `9111f06c440debbe7faee89854a4aaa824a0129a`. The existing Sunlit specialization and cache were already present in both installed comparison engines `4e13395` and `327c3d9`. The new work changes only debug inventory naming, adds tests and documents [the Direct retention contract](../architecture/package-g-direct-sky-retention-contract.md). No shader, COM ownership/refcount, queue/fence, package pin, installer, volume density, collision, edit or save behavior is changed. WYU's existing guard is not raised.

## Identity and root cause

The existing cache retains separate ordinary and fully sunlit root/PSO pairs. On both tested adapters their roots have the same native identity; their graphics PSOs have different identities. Thus the mixed session has three native Preview objects, plus its optional separate queue. The test records the actual handles and exactly reconciles manifest kinds/names, unique identities and native live-object totals.

The controlled high-sun inside-atmosphere near owner uses Sunlit first. The outside-atmosphere far successor logs `addedVariant=BaseDirect`, a distinct Base PSO, `rootAliased=True` and `uniqueNativeObjects=3`. The reverse order logs `addedVariant=DirectSunlit`. The normal frozen R09 source selects the former order. The old installed logs have no native role/handle witness and cannot retrospectively rule out recoverable initial specialization failure; the exact historical role remains a source-supported inference. No leak is claimed from those aggregate counts.

A separate reproducible defect was found in the debug inventory: ordinary and Sunlit root roles could rename the same object and return four entries for only three identities. The correction deduplicates identity before naming. It does not remove a COM reference or a retained shader variant. Two logical references to an aliased root must still be released independently.

## Actual checks

| Check | Result and scope |
| --- | --- |
| Initial regression on original inventory | **FAILED as expected:** both WARP variant orders; expected three unique manifest identities, observed four entries. No production correction applied for this RED run. |
| Initial same two-row regression after correction | **PASSED:** two WARP cases, zero skipped. |
| Final affected native tests | **PASSED:** 33 cases, zero skipped; includes four mixed WARP queue/order cases, two mixed NVIDIA queue-reuse cases, Direct failure/fallback/retry, lookup cache/storage lifetime and fused/Atlas pipeline lifetime. |
| Existing native window handoff | **PASSED:** WARP and NVIDIA, two cases, zero skipped. Retains the original one-variant two-object expectation and final zero-object proof. |
| Final Release builds | **PASSED:** zero warnings/errors; 59 shaders validated. |
| Self-review | **PASSED:** focused diff and whitespace checks; no changes to unknown-object rejection or consumer acceptance limits. |
| UI/UX and installed/performance acceptance | **NOT APPLICABLE** to this diagnostic change; no visual/display or production performance approval is claimed. Installer repetition was not needed. |

The final six mixed cases exercise four sequential owners each, variant-only admission, both variants in both orders, exact warmed pair reuse, repeated named inventory, zero lookup allocations/dispatches, byte-identical per-variant pixels across owners, session disposal while an owner is attached, continued rendering through its independently held references and final zero live children/retained Preview/queue. Queue reuse is tested both off and on under WARP and on under NVIDIA. The current final snapshot has 35 successful affected test cases (33 plus two window cases); the earlier two-row GREEN is not counted again.

Native configuration: Windows 11 `10.0.26300`; WARP Microsoft Basic Render Driver `10.0.26100.9711`; NVIDIA RTX PRO 5000 Blackwell Generation Laptop GPU `32.0.15.9653`; debug layer and DRED enabled. Final commands used .NET SDK `10.0.404` and the installed .NET 10 runtime. These are native correctness observations, not accepted i9/RTX5070 replacement qualification.

Commands from the repository root:

```powershell
# Final mixed/native/lifetime checks; Release build and locked dependencies already prepared.
dotnet test tests/Groundwork.Rendering.D3D12.Tests/Groundwork.Rendering.D3D12.Tests.csproj -c Release --no-restore --filter 'FullyQualifiedName~MixedDirectSkyRetentionMatchesNativeObjectIdentityAcrossOwnerHandoffs|FullyQualifiedName~WarpDirectSunlit|FullyQualifiedName~SkyLookup|FullyQualifiedName~SkyAtlasPipeline|FullyQualifiedName~NativeDescriptionCopy' --logger 'trx;LogFileName=targeted.trx' --results-directory artifacts/direct-retention/targeted

dotnet test tests/Groundwork.Rendering.D3D12.Tests/Groundwork.Rendering.D3D12.Tests.csproj -c Release --no-build --no-restore --filter FullyQualifiedName~PreviewSkyWindowHandoffReportsOnlyNamedSessionObjectsBeforeFinalStop --logger 'trx;LogFileName=window-handoff.trx' --results-directory artifacts/direct-retention/window-handoff
```

The initial RED used the original `9111f06` implementation plus the first two-row version of the new regression. The final regression subsequently added queue and NVIDIA coverage. The retained RED/initial-GREEN and final results are distinct evidence, not a claim that six cases were run in the initial RED.

Raw TRX files, current diagnostic/test sources, the diagnostic patch and the source/file hash manifest are retained locally in `artifacts/direct-retention-evidence.zip`, SHA-256 `4FFB999832FA6F18773CB90755614745F0E60F9D11CE924178438841A9336737`. Per-file hashes and run/configuration notes are in `artifacts/direct-retention/evidence-manifest.json`. CI and independent review results belong to the actual PR head/base; local native results do not replace required CI.

## Remaining integration work

The engine now supplies the executable typed validation described below. Adopting it in WYU still requires a new coherent verified package/installer pair. The old one-variant WYU guard and frozen installed pair are unchanged, and the historical failed attempts remain failed. Installed R09, applicable graphics/physical-display gates and the 10% cold-brick hypothesis remain unqualified. No issue is closed by this change.

## Role-based validation follow-up

The owner explicitly required role/identity validation rather than a scalar object-limit increase. `D3D12DirectRetentionValidation.IsValid` now checks a complete `DirectRetention` report against the independently saved `session.RetentionIdentity` and an explicit lifecycle phase. Expected roles come from the actual retained slots; native observations require the exact LIVE kind and complete Name field. Root aliases share an opaque ID and combine their roles. IDs are stable for that session's cached objects across owners; native addresses are not exported by the new report.

Active handoff and ended-session evidence are deliberately different. Detachment does not end a session. Active handoff admits only its complete typed inventory with exact native accounting. Ended-session validation requires the same disposed session, no prepared variants, no expected/observed objects, no queue or Preview retention and zero native children. Both phases reject missing/legacy metadata, foreign identities and incomplete native reports. Native COM ownership and fence behavior remain unchanged.

**PASSED: 97 current affected cases, zero skipped.** The first 70 cover the pure managed validator/name-negatives, native mixed WARP/NVIDIA roles and both phases, plus bounded native-description copying. Another 27 cover existing Direct failure/fallback, lookup/storage, fused/Atlas cache lifetimes and real WARP/NVIDIA window handoffs. This current snapshot supersedes the earlier 35-case local verification for the expanded implementation; those earlier results remain historical evidence, not extra samples in the new total. Builds validated all 59 shaders with zero warnings/errors.

Adversarial cases include duplicate/zero/mismatched IDs, duplicate/missing/unknown roles, wrong native kinds, aliased PSOs, unprepared variants, extra or missing observations, malformed/oversized lists, counter/HRESULT/error/discard failures, wrong session IDs, stale active reports after session end and retention in a terminal report. Name tests reject prefixes, suffixes, other fields and truncated native names. All six mixed native cases and both window handoffs exercise the actual report producer and validator, with their known session ID; terminal reports prove zero resources after the final owner release.

The typed raw TRX and current source hashes are retained separately in `artifacts/direct-retention-typed/`; its evidence bundle/hash are recorded in the PR. Neither installer lifecycle testing nor a complete installed R09/graphics campaign was repeated. WYU's integration base advanced to `a16bdf6` through the separately passed installer-lifecycle documentation PR #135; this does not change the pinned binaries measured earlier.

Initial typed-candidate evidence bundle (head `770b2dc`): `artifacts/direct-retention-typed-evidence.zip`, SHA-256 `A6928F910C8EA97847BB0B2209EE8522914E1E9124D8D2081E4409186B8C20A7`. Per-file hashes cover the two TRX reports and eight implementation/test sources from that candidate in `artifacts/direct-retention-typed/evidence-manifest.json`. Earlier identity-only evidence remains unchanged in its separate archive.

Final completeness refinement: unreadable or truncated native descriptions explicitly mark the published observations incomplete while preserving the full raw child count. The same 97 affected cases passed together again, zero skipped; this is a final-state verification, not 97 additional unique cases. Final TRX and all eight final source snapshots are in `artifacts/direct-retention-typed-final-evidence.zip`, SHA-256 `62BF569BAC6B8A28304EFFD0ECBE6F7BD383BECDF4F19EAED1F3A0B9066759CA`; its per-file manifest is `artifacts/direct-retention-typed-final/evidence-manifest.json`. Earlier archives remain unchanged.
