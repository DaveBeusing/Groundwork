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

A complete typed consumer alignment and a new coherent package/installer pair remain separate from this investigation. The old one-variant WYU guard still rejects the legitimate mixed count, and the historical failed attempts remain failed. Do not copy a higher maximum into that guard without complete role/identity evidence, bounded lifecycle and final-zero proof. Installed R09, applicable graphics/physical-display gates and the 10% cold-brick hypothesis remain unqualified. No issue is closed by this change.
