# Benchmarks and measurement tools

Run from the repository root in Release with locked dependencies. Programs and
launchers remain separate from shipping modules and are not added to the engine
solution. Select a bounded workload before running; native measurements require
their existing admission and hardware protocol. A diagnostic result does not
establish reference, installed or production qualification.

| Project | Purpose |
| --- | --- |
| [Groundwork.Diagnostics.Benchmarks](Groundwork.Diagnostics.Benchmarks/README.md) | Diagnostics throughput and allocation comparisons |
| `Groundwork.Simulation.Benchmarks` | Fixed-step simulation timing |
| [Groundwork.DensityIntervals.Benchmarks](Groundwork.DensityIntervals.Benchmarks/README.md) | Portable density hierarchy and ray/mesh investigations |
| [Groundwork.LandformPrototype](Groundwork.LandformPrototype/README.md) | Landform profiles and fixed transects |
| [Groundwork.LooseBodyPrototype](Groundwork.LooseBodyPrototype/README.md) | Bounded fleet, batch, collision and allocation proofs |
| [Groundwork.AggregatePrototype](Groundwork.AggregatePrototype/README.md) | Analytic aggregate physics and deterministic replay |
| [Groundwork.SolverPrototype](Groundwork.SolverPrototype/README.md) | Optional bounded local solver verification |

| Launcher | Methodology |
| --- | --- |
| `Measure-Int01Materials.ps1` | [INT-01 materials](guides/Int01Materials.md) |
| `Measure-Tex03MipResidency.ps1`, `Measure-Tex03MixedLatency.ps1` | [TEX-03 residency and mixed latency](guides/Tex03MipResidency.md) |
| `Measure-Wp11R09Reference.ps1` | [WP11 R09 reference](guides/Wp11R09Reference.md) |
| `Measure-Wp11TerrainCapacity.ps1` | [Workstation capacity contract](../docs/architecture/wp11-q01-workstation-capacity.md) |
| `Measure-Wp15Shadows.ps1` | [WP15 shadows](guides/Wp15Shadows.md) |
| `Measure-SkyQualification.ps1` | [Atmosphere qualification contract](../docs/architecture/package-g-atmosphere-contract.md) |
| `Measure-OpticalEffects.ps1` | [GPU time per optical effect](guides/OpticalEffects.md) |
| `Measure-ReferenceBatch.ps1` | [Reference workstation batch for #116, #211, #114 and #212](guides/ReferenceBatch.md) |

Guides retain their original limits and measured failures. Keep generated output
under ignored `artifacts/` or the explicit external destination required by the
launcher. Reviewed evidence remains under [docs/validation](../docs/validation/)
and the linked handovers; do not delete results because a newer method exists.
Committed fixture CSVs, helper sources and each project's NuGet lock are inputs
or retained reproducibility evidence, even where their bytes are identical.
