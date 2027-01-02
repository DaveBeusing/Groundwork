<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/assets/groundwork-logo-transparent.png">
    <source media="(prefers-color-scheme: light)" srcset="docs/assets/groundwork-logo-transparent-light.png">
    <img src="docs/assets/groundwork-logo-transparent-light.png" alt="Groundwork Engine" width="100%">
  </picture>
</p>

# Groundwork Engine

**A modular C# 3D game engine for procedural, editable planetary worlds.**

Developed by **undefined behavior Studios**.

![C# 14](https://img.shields.io/badge/C%23-14-512BD4)
![.NET 10](https://img.shields.io/badge/.NET-10-512BD4)
![Windows](https://img.shields.io/badge/Windows-11%20x64-0078D4)
![Graphics](https://img.shields.io/badge/Graphics-Direct3D%2012-0078D4)
[![Windows CI](https://github.com/DaveBeusing/Groundwork/actions/workflows/windows-ci.yml/badge.svg?branch=master)](https://github.com/DaveBeusing/Groundwork/actions/workflows/windows-ci.yml)
[![License](https://img.shields.io/badge/License-Apache%202.0-blue)](LICENSE)

[Capabilities](#capabilities) · [Architecture](#architecture) · [Getting started](#getting-started) · [Documentation](#documentation) · [Development status](#development-status) · [Reference game](#reference-game)

Groundwork combines a fixed-step simulation runtime, entity-component storage, bounded background jobs, a native Direct3D 12 renderer and sparse volumetric terrain. It is developed against concrete game workloads while keeping engine modules independent of game rules, content and UI.

> [!NOTE]
> Groundwork is in active development. Integrated features and workstation-verified previews are not automatically production-qualified. See the [qualification policy](docs/adr/ADR-0011-reference-measurement-policy.md).

## Capabilities

| Domain | Integrated scope |
| --- | --- |
| Runtime | Lifecycle and ownership, fixed-step simulation, ECS, bounded jobs, state publication and diagnostics |
| Planetary worlds | Seeded sparse volumetric density, spherical coordinates, local reference frames, geology, caves and connected relief |
| Terrain | Multi-LOD meshing, seam handling, bounded streaming, editable density, collision queries and revision-aware publication |
| Rendering | Direct3D 12 mesh and terrain rendering, surface-to-orbit representations, biome colors, fog, sky and atmosphere |
| Lighting and detail | Directional sunlight, opt-in terrain shadows, bounded prop instancing, PBR material inputs and texture residency |
| Assets | Cooked material and vertex inputs, shared texture ownership and opaque prop UV material bindings |
| Physics | Planetary gravity and movement, terrain collision, loose-sphere and aggregate physics foundations, optional bounded Bepu solver |
| Persistence | Versioned world checkpoints, terrain edit persistence and interrupted-save recovery |
| Audio | Bounded offline spatial mixing and a Windows WASAPI output lifecycle; native and playable acceptance remain separate |

Some paths are opt-in or have outstanding qualification requirements. This table describes integrated scope, not release readiness or measured performance.

## Architecture

The [solution](Groundwork.slnx) contains twelve engine modules and twelve corresponding test projects. All module names use the `Groundwork.` prefix.

| Module | Responsibility |
| --- | --- |
| Core | Runtime lifecycle, common ownership and safety contracts |
| Simulation | Fixed-step scheduling and simulation phases |
| Ecs | Entity and component storage and publication |
| Jobs | Bounded background work and result handling |
| Diagnostics | Fault reporting and runtime observations |
| Platform.Windows | Win32 window lifecycle, input and presentation target |
| Rendering | Portable render contracts, materials, assets and pass validation |
| Rendering.D3D12 | Native rendering, GPU resource ownership, uploads and presentation |
| Voxels | Planet generation, meshing, streaming, edits and terrain physics |
| Persistence | Versioned checkpoints and recovery |
| Physics.Bepu | Optional bounded local rigid-body solver adapter |
| Audio | Bounded PCM clips, spatial voices, buses and deterministic offline mixing; Windows output lives in Platform.Windows |

Simulation and terrain workers produce results that cross explicit publication boundaries. Rendering and collision consume published data; the renderer owns native GPU resource lifetimes and fence-safe retirement.

See [module boundaries](docs/architecture/module-boundaries.md), [ownership](docs/architecture/ownership.md) and [repository boundaries](docs/adr/ADR-0001-repository-boundaries.md).

## Getting started

### Prerequisites

- Windows 11 x64
- .NET 10 SDK (10.0.100 or a later 10.0 feature band)
- Git and PowerShell 7
- Compatible Direct3D 12 hardware for hardware rendering; WARP is available for scoped software verification

### Clone and verify

```powershell
git clone https://github.com/DaveBeusing/Groundwork.git
cd Groundwork
$testResults = Join-Path $env:TEMP ('groundwork-tests-' + [guid]::NewGuid().ToString('N'))
./scripts/Verify-Bootstrap.ps1 -TestResultsDirectory $testResults
```

The verification script performs locked restore, Release build and test verification. Build outputs are written to the ignored `artifacts/` directory. For ordinary changes, build affected projects and run targeted tests rather than repeating milestone-wide validation.

Groundwork is a library-based engine, not a standalone game executable. Use the reference game for an integrated playable application.

See the [build and verification guide](docs/build-bootstrap.md), [D3D12 backend guide](src/Groundwork.Rendering.D3D12/README.md) and [package provenance decision](docs/adr/ADR-0006-packaging-release.md).

## Documentation

| Topic | Resources |
| --- | --- |
| Runtime and architecture | [Architecture](docs/architecture) · [Verified runtime foundation](docs/handovers/wp01-handover.md) · [Architecture decisions](docs/adr) |
| Volumetric worlds | [Planet contract](docs/architecture/wp11-procedural-planet-contract.md) · [Streaming](src/Groundwork.Voxels/VolumeStreaming.md) · [Collision](src/Groundwork.Voxels/VolumeCollision.md) · [Edits](src/Groundwork.Voxels/VolumeEdits.md) |
| World detail | [Geology](docs/architecture/wp12-underground-geology-contract.md) · [Biomes](docs/architecture/wp13-biome-rendering-contract.md) · [Landforms](docs/architecture/wp17-landform-contract.md) · [Second deposit](docs/architecture/wp17-seam-generator-v4.md) · [Continents and mountains](docs/architecture/landscape-generator-v5.md) · [Ore and coal in landscapes](docs/architecture/landscape-deposits-v6.md) · [Craters, arches and tunnels](docs/architecture/terrain-shapes-v7.md) |
| Rendering | [D3D12 contract](docs/architecture/wp02-d3d12-renderer-contract.md) · [Atmosphere](docs/architecture/package-g-atmosphere-contract.md) · [Sunlight and shadows](docs/architecture/wp15-sunlight-shadow-contract.md) · [Instancing](docs/architecture/wp16-instancing-streaming-contract.md) |
| Materials and resources | [PBR decision](docs/adr/ADR-0009-pbr-material-model.md) · [Texture residency](src/Groundwork.Rendering.D3D12/TextureResidency.md) · [Shared resource and material boundary](docs/architecture/shared-resource-material-contract.md) |
| Physics and storage | [Bounded solver contract](docs/architecture/bounded-solver-adapter-contract.md) · [Volume checkpoints](docs/architecture/wp11-volume-checkpoints.md) |
| GPU architecture | [GPU-driven terrain decision](docs/adr/ADR-0012-gpu-driven-planetary-terrain.md) · [Shared GPU scene contract](docs/architecture/shared-gpu-scene-contract.md) · [Readiness audit](docs/architecture/gpu-driven-terrain-readiness.md) |
| Validation | [Qualification policy](docs/adr/ADR-0011-reference-measurement-policy.md) · [Validation records](docs/validation) |
| Audio | [Mixer contract and offline checks](src/Groundwork.Audio/README.md) · [Windows output lifecycle](src/Groundwork.Platform.Windows/README.md#windows-audio-output) |

Contracts describe intended boundaries and acceptance requirements; consult implementation and handover records for delivered behavior.

## Development status

Reviewed against `master` at [`9802cec`](https://github.com/DaveBeusing/Groundwork/commit/9802cecf2521d2472bbb9851c2c8a55a0a1cb7b0) on 17 December 2026. Recorded acceptance applies to its original candidate and scope, not automatically to this head.

| Scope | Recorded status |
| --- | --- |
| Runtime through Windows alpha | Accepted milestone ([WP10](docs/handovers/wp10-handover.md)) |
| Volumetric planetary terrain | Workstation integration verified ([WP11](docs/handovers/wp11-handover.md)) |
| Underground geology | Installed cave route verified ([WP12](docs/handovers/wp12-handover.md)) |
| Biomes, fog and atmosphere | Workstation integration verified ([WP13](docs/handovers/wp13-handover.md), [fog](docs/handovers/package-e-handover.md), [atmosphere](docs/handovers/package-g-handover.md)) |
| Sunlight and shadows | Opt-in integration verified; default activation remains gated ([WP15](docs/handovers/wp15-opt-in-handover.md)) |
| Props and vegetation | Bounded instancing integrated; stress and reference qualification open ([WP16](docs/handovers/wp16-handover.md)) |
| Connected relief | Workstation route verified; additional qualification open ([WP17](docs/handovers/wp17-handover.md)) |
| Clouds and ground fog | Bounded foreground transport, prepared terrain fog and grazing-coverage safeguards integrated; combined playable/reference qualification remains separate ([optical runtime](docs/architecture/finite-optical-runtime.md)) |
| Local terrain edits | Opt-in committed-base reuse with full-rebuild fallback; whole-window uploads remain and combined savings are unproved ([edit contract](src/Groundwork.Voxels/VolumeEdits.md), [rendered observation](docs/architecture/volume-rendered-edit-observation.md)) |
| Spatial audio | Offline mixer and Windows output integrated; actual-device, latency and playable acceptance remain separate ([#217](https://github.com/DaveBeusing/Groundwork/issues/217)) |

### GPU-driven rendering direction

The current renderer includes a fixed grouped orbital preview, conservative visibility and current-world opacity proof foundations, as well as portable compute, indirect and UAV hazard validation. Isolated native E0–E3 tests exercise compute/indirect submission and resource custody; they do not establish a qualified production GPU-driven terrain path.

The [E2 bin-local comparison](docs/validation/e2-bin-local-2026-12-15/Report.md) and [E3 chunk-staging comparison](docs/validation/e3-chunk-staging-2026-12-15/Report.md) retain production **NO-GO** decisions. E3 improves over its E2 control but remains GPU-slower than the direct and output-reuse controls in all eight paired blocks. These synthetic offscreen results do not qualify installed rendering, R09 recovery or default activation.

The approved direction consolidates shared scene identity, visibility, geometry, material and residency contracts before further runtime expansion. Compute visibility, indexed indirect submission, optional meshlets and adaptive LOD remain subject to staged implementation and measured qualification. The CPU/indexed path remains the reference and fallback.

See the [performance-first consolidation plan](docs/architecture/performance-first-consolidation.md), [roadmap](docs/roadmap.md) and [open issues](https://github.com/DaveBeusing/Groundwork/issues).

## Reference game

[**Worlds Yet Unseen (WYU)**](https://github.com/DaveBeusing/wyu) is Groundwork's primary practical reference: a first-person survival and exploration game targeting procedural, destructible planetary worlds and surface-to-orbit travel.

Groundwork owns reusable engine capabilities. WYU owns gameplay rules, content, controls and UI, and integrates exact versions of verified Groundwork NuGet packages. The repositories remain independently buildable.

## Contributing

Target `master` through focused pull requests. Preserve module boundaries, data safety and package provenance; update relevant documentation and verify affected builds and tests. See [development governance](AGENTS.md).

## License

Groundwork is licensed under the [Apache License 2.0](LICENSE).

<p align="center">
  <img src="docs/assets/groundwork-g-transparent.png" alt="Groundwork Engine emblem" width="120">
</p>
