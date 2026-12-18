# Repository operator scripts

Run these entry points from the repository root with PowerShell 7.

- `Verify-Bootstrap.ps1` performs locked restore, Release build and test verification. See [the build guide](../docs/build-bootstrap.md).
- `Sync-RoadmapMilestones.ps1` previews GitHub milestone synchronization from [the roadmap](../docs/roadmap.md). `-Apply` explicitly changes repository metadata; use it only when that action is authorized.

Build, package, asset and preview tooling lives in [eng/](../eng/README.md); performance harnesses live in [benchmarks/](../benchmarks/).
