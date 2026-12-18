# Groundwork build and verification

The solution contains the Groundwork runtime, terrain and rendering modules
and their test suites. See the [roadmap](roadmap.md) for milestone evidence.

## Windows prerequisites and verification

For ordinary work, build the affected project with a locked restore and run only
the relevant test filters. PR CI builds changed projects. Engine changes merged
to master produce verified versioned packages. Dispatch Windows CI in
`package` mode for an on-demand artifact or `milestone` mode for comprehensive
automated checks. Use the following command when a milestone needs local runs.

Install a supported stable .NET 10 SDK, Git and PowerShell 7. `global.json`
requires .NET 10.0.100 or a later 10.0 feature band. Run from the repository root.

```powershell
$testResults = Join-Path $env:TEMP ('groundwork-tests-' + [guid]::NewGuid().ToString('N'))
./scripts/Verify-Bootstrap.ps1 -TestResultsDirectory $testResults
```

The script checks the production and test project boundaries, restores the tracked
NuGet locks, builds Release and verifies that each selected test project executed
passing tests. Windows CI uses a fresh package cache and publishes the TRX results.
Build products go to the checkout's ignored `artifacts/` directory.

## Versions, packages and feed boundaries

Source version is 0.1.0 in Directory.Build.props and must not change per commit.
The twelve shipping identities are `Groundwork.Core`, `Groundwork.Platform.Windows`,
`Groundwork.Simulation`, `Groundwork.Ecs`, `Groundwork.Jobs`, `Groundwork.Diagnostics`,
`Groundwork.Rendering`, `Groundwork.Rendering.D3D12`, `Groundwork.Voxels`,
`Groundwork.Persistence`, `Groundwork.Physics.Bepu` and `Groundwork.Audio`.
The solution and `scripts/Verify-Bootstrap.ps1` enforce the current dependency
graph. Audio and Core have no project dependencies; Windows also references
Audio, Persistence references Voxels, and the optional solver references Core
and Voxels. Nothing references WYU.

Use a unique build-time version override for each development package:
dotnet pack src/Groundwork.Core/Groundwork.Core.csproj -c Release
-p:PackageVersion=0.1.0-dev.123456.1 -o artifacts/packages
Here 123456.1 is illustrative, not an assigned real build ID. Never overwrite
different bytes at the same package ID/version. These nupkg outputs are untrusted
local build artifacts, not authorized feed releases.

`eng/New-PackageManifest.ps1` creates and verifies the build manifest
including exact package ID, version, filename, finished nupkg SHA-256,
source commit, build ID, timestamp and configuration before staging into
an explicitly configured feed outside all repository worktrees.
WYU must never consume an unverified nupkg or link Groundwork sources.
No feed endpoint or package publication is assumed.

NuGet lock generation is enabled. When dependencies exist, commit real
SDK-generated packages.lock.json files; CI must use locked restore.
Do not hand-author or invent dependency hashes.

Development artifacts: 90-day retention, except still-pinned versions must
be preserved before cleanup. Release archives and manifests: durable retention
until explicit removal. L4/release automation owns enforcement.

Groundwork is licensed under Apache License, Version 2.0 (SPDX: Apache-2.0).
The root LICENSE contains the complete license text; Directory.Build.props
sets PackageLicenseExpression=Apache-2.0 for newly built NuGet packages.
This license decision does not retroactively modify already-built packages.
Review third-party dependencies for security, license obligations and required
NOTICE attribution before any redistribution.
## Historical WP01 ownership handover

The original WP01 lanes assigned B00 shared root settings, solution and project files.
L1 owns Platform.Windows, L2 Simulation, L3A Ecs, L3B Jobs, L5 Diagnostics.
L4 owns CI and verified package staging; WYU L6 owns exact consumer pins and
the generated lock files. Public Core API decisions require contract review.

## Optional bounded physics solver

The approved module `Groundwork.Physics.Bepu` is optional: existing Core/Voxels consumers retain their previous dependencies. The solver pins BepuPhysics and BepuUtilities exactly to 2.4.0 with generated locks and packaged Apache license/provenance. `eng/Confirm-BepuDependencies.ps1` verifies signed archive SHA-256, NuGet signatures and expanded runtime assemblies. Normalized NuGet lock hashes are distinct from raw signed archive hashes.

The producer emits twelve Groundwork packages and validates the optional solver graph. Verified staging still accepts authenticated historical six-through-eleven package sets, rejecting unknown/extra packages. The isolated consumer maps only known third-party IDs to NuGet.org and Groundwork packages exclusively to the verified feed. A preview package remains unqualified for production under ADR-0011. See [ADR-0013](adr/ADR-0013-bounded-local-physics-solver.md) and the [solver contract](architecture/bounded-solver-adapter-contract.md).

## Development validation and qualification

For ordinary work use the [risk-based development policy](../AGENTS.md): build only affected projects in the intended configuration and run targeted tests. Reuse successful CI evidence for the same scope and inputs rather than repeating local runs; where the same test project has already been built, use `dotnet test -c Release --no-build --no-restore` with the appropriate filter. Use the complete bootstrap and required qualification instructions for milestones and release/default activation. Existing package provenance and technical gates remain mandatory.
