# Engineering tools

Run commands from the repository root with the pinned SDK and PowerShell 7.
Use [scripts/](../scripts/) for repository maintenance and
[benchmarks/](../benchmarks/) for measurement launchers. The
[build guide](../docs/build-bootstrap.md) documents verification and provenance.

| Area | Tools and inputs |
| --- | --- |
| Build dependencies | `Confirm-D3D12Binding.ps1`, `Confirm-BepuDependencies.ps1`, `Build-D3D12Shaders.ps1` |
| Package production | `New-PackageManifest.ps1` validates the twelve shipping packages, exact identities and hashes |
| Verified consumption | `Stage-VerifiedPackages.ps1`, `Test-PackageIntegrity.ps1`, `Test-IsolatedNuGetConsumer.ps1`, `Test-SolverPackageManifest.ps1` |
| Material/profile checks | `Test-PropPositionCompiledProfile.ps1`, `prop-position-reviewed-profile.json` |
| Static assets | [StaticGlbCooker](StaticGlbCooker/README.md), `Test-StaticGlbCooker.py`, `Test-StaticGlbFixtures.py`, [fixtures](fixtures/static-glb/README.md) |
| Sky assets | [night-sky](night-sky/NOTICE.md), `pack_hybrid_scattering_atlas.py` |
| Native visual preview | [AuroraPreview](AuroraPreview/README.md) |
| Offline design vectors | `python -B eng/tests/test_shared_gpu_contract.py` |
| Scoped collision instrumentation | `Wp18.CollisionWork.props` is imported by source, tests and the prototype; its path participates in diagnostic identity |

For staging, obtain the expected source SHA and manifest digest from an
independently trusted producer/archive record. A digest distributed beside an
untrusted package does not authenticate it. Use a separate feed and fresh cache;
never overwrite a package coordinate with different bytes. Older supported
archive shapes are handled by the staging/consumer scripts, not by changing
current package-production requirements.

Windows CI and archive workflows live in [.github/workflows](../.github/workflows/).
Archive operations remain manual and retain their exact producer, environment,
confirmation and immutability requirements. This index neither dispatches nor
authorizes publication. The old six-package migration preparation is retained
as [history](../docs/history/immutable-archive-handover.md); it is not the current
WYU package pin or a claim that a release is now immutable.
