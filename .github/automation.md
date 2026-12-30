# Repository automation

| Workflow | Role | Check |
| --- | --- | --- |
| [windows-ci.yml](workflows/windows-ci.yml) | PR validation, master package artifacts, manual package/milestone modes | **Build, package and integrity checks** (required) |
| [nightly-full-validation.yml](workflows/nightly-full-validation.yml) | Nightly milestone-only steps on master: every test project from a fresh cache, no packages; skips a revision that already passed | **Full solution validation** (not required) |
| [shared-gpu-contract.yml](workflows/shared-gpu-contract.yml) | Independent Ubuntu/Python design vectors | **Offline design conformance** |

PRs target `master`. Keep existing triggers, check names, read-only permissions,
filters, deadlines, native admission and failed-evidence retention. The closed
GPU experiment's correctness checks remain existing regression gates; this
cleanup grants no experimental execution or production activation.

## Shared scripts

- [ValidationScope.psm1](scripts/ValidationScope.psm1) retains prior predicates
  as minimum coverage, adds reverse project/linked-source consumers and selects
  every project/gate for shared, unknown or missing-project inputs. The existing
  README/AGENTS-only and isolated E0 exceptions remain explicit.
- [CiBuild.psm1](scripts/CiBuild.psm1) builds selected ordinary Release targets
  in one graph and reuses only successful same-job, same-source/configuration/
  environment receipts with an unchanged output. Only named workflow control variables
  are excluded from the environment identity; cache/property changes invalidate it.
  Miss diagnostics report reasons and changed variable names, never values.
  Subsequent test/run commands
  still execute. Native `run` application separators are quoted as `'--'` when
  passed through the PowerShell helper.
- `Invoke-CiDotnetShards` runs one test command in parallel processes on the same
  runner. Every shard keeps the full filter, later shards exclude the names of earlier
  ones and the last shard takes everything else, so a new test always runs once.
  A failed shard, a shard without tests or a test in two shards fails the step.
  Add a name to a shard only to balance the times it prints.
- `Build-D3D12Shaders.ps1` reuses its own output when a receipt beside it matches the hash
  of every script, shader source, setting and output file. Every other case compiles,
  validates and checks determinism again. Packing uses the same files as the tests.
- Diagnostic output, milestone fresh caches/bootstrap, shipping package builds,
  manifest checks and isolated package-consumer probes stay outside ordinary
  build reuse. No receipts are uploaded or reused between jobs.

Run the orchestration checks from the repository root with PowerShell 7/Python:

```powershell
./.github/tests/Test-ValidationScope.ps1
./.github/tests/Test-CiBuild.ps1
python -B .github/tests/Test-WorkflowContracts.py
```

The build-helper tests use a fake CLI and cover failure propagation, cache/output
invalidation and argument fidelity. They do not replace required Windows CI.
No runtime, performance or qualification threshold is relaxed by build reuse.

## Retired archive workflows

The exact six-package archives already exist; both one-shot workflow definitions
refuse those existing tags. Their retirement removes obsolete executable entry
points, not retained package bytes or manual protections. See the
[historical archive handover](../docs/history/immutable-archive-handover.md).
