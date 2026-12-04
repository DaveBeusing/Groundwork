# Aggregate rigid-body prototype

Portable, collision-free prototype for [Groundwork #187](https://github.com/DaveBeusing/Groundwork/issues/187).
This defines the implemented prototype domain; it does not approve production activation or new gameplay/performance budgets.

## Boundary and ownership

Groundwork owns explicit connectivity, validated metric cuboids, mass properties and force/torque integration. The API lives beside the existing portable planet physics in `Groundwork.Voxels`, depends only on the existing Core/BCL graph, and adds no shipping package or third-party dependency. WYU supplies block masses, dimensions, attachment rules and actuators. Its 25 cm grid, inventory costs and common construction anchor do not imply physical mass or connectivity. A caller supplies links explicitly; touching geometry alone does not connect bodies.

The supported domain is free rigid bodies with optional caller-supplied uniform gravity, constant over each tick. No contacts, collision shapes/coverage, sleep, detachable sections, articulated mechanisms, material transfer, fuel accounting or runtime terrain integration are included. Unavailable collision coverage is therefore not applicable. Sphere acceptance and budgets in [#116](https://github.com/DaveBeusing/Groundwork/issues/116) remain independent. [#216](https://github.com/DaveBeusing/Groundwork/issues/216) owns any subsequent solver adapter; [WYU #112](https://github.com/DaveBeusing/wyu/issues/112) owns flight assistance. The construction baseline is [WYU #71](https://github.com/DaveBeusing/wyu/issues/71) and [#76](https://github.com/DaveBeusing/wyu/issues/76).

This boundary makes analytic inertia and Newtonian integration independently testable before solver or game integration. No Rendering, Asset Cooker or R09 lifecycle implementation changes are required.

## Construction and mass

`AggregateConstruction.TryBuild` snapshots input spans, sorts unique nonzero element IDs and normalized unique links, and discovers connected components in minimum-ID order. Self-links, missing endpoints and duplicate links are rejected. Each initial body uses its minimum element ID and revision 1. Definitions own their arrays and expose read-only spans. Input mutation cannot alter an existing definition.

Each element is a solid cuboid: kg mass, metre dimensions, local centre and a unit quaternion rotating its own axes into construction axes. Summation uses canonical order and compensated sums. For element centres c_i and masses m_i:

- M = sum(m_i), c = sum(m_i c_i) / M.
- J_i = (m_i / 12) diag(s_y²+s_z², s_x²+s_z², s_x²+s_y²).
- I = sum(R_i J_i R_iᵀ + m_i [(r_i·r_i) Id - r_i r_iᵀ]), r_i = c_i - c.

The six-component symmetric tensor includes all off-diagonal terms. Scaled Cholesky inversion rejects nonfinite, nonpositive or ill-conditioned tensors (normalized pivot floor 1e-12) before publication. This deliberately rejects some extreme valid geometry rather than attempting an unbounded or unstable solve.

## Fixed step and state

`AggregateDynamics` is a pure proposal kernel. The caller advances it once per accepted 60 Hz base step and atomically publishes the returned state with its own tick results, following the [runtime contracts](runtime-contracts.md). No render delta or catch-up displacement enters this API. Pause leaves state and its accepted-step counter unchanged. A rejected proposal retains the complete prior state; the caller must not accrue missed time. The body counter is not the scheduler's global tick ID. Scheduling fleets and preserving cross-body atomicity remain caller responsibilities.

State contains the canonical double construction anchor, unit orientation mapping construction axes to planet axes, world linear momentum P and intrinsic world angular momentum L about the current COM. COM = anchor + R c, v = P/M, omega = R I^-1 Rᵀ L. Render-local floats never feed back into simulation. `PlanetLocalFrame` rebases only presentation coordinates; no body-state transformation is needed.

A wrench is world force in N and world torque about the COM in N m. `AtLocalPoint` computes (R(point-c)) cross force. Sum bounded actuator wrenches at a tick boundary; symmetric equal thrust cancels torque. Gravity is a separate acceleration input, not a propulsion resource. Zero propulsion wrench costs no resource in this kernel because it owns no resource ledger; gravity may still accelerate the body.

Translation uses the exact constant-force position formula and P_next = P + (F + M g) dt. L_next = L + torque dt. Orientation uses four quaternion exponential midpoint substeps with at most sixteen fixed-point iterations each and a rotation residual target 1e-12 rad. Failure to converge holds the entire step. World L, rather than angular velocity, is authoritative, so torque-free asymmetric rotation preserves momentum; rotational energy is monitored for numerical drift, not claimed exactly conserved.

## Edits and publication

`Rebuild` recomputes only the supplied affected body. It requires the exact next revision, a valid old state, and one connected nonempty replacement component. Disconnection, invalid input, stale revision, numerical failure or a resulting speed/coordinate overflow returns the old definition and state unchanged. Dynamic split/merge semantics are deferred.

A successful **closed parameter edit** retains body identity, construction-anchor pose, tick and world P. It sets L_new = L_old + R(c_old - c_new) cross P. Consequently total angular momentum H = L + (COM - O) cross P is conserved about any fixed world point O, including the construction anchor at the edit instant. Keeping intrinsic COM spin unchanged would violate this invariant when the COM moves. Velocity and rotational energy may change; adding/removing physical material with external momentum, detachment and actuator/resource transfers require a future explicit transaction contract.

## Hard safety domain

These are finite implementation bounds, not owner-approved gameplay or performance budgets. Failure is explicit and atomic; null definition arguments throw standard argument exceptions. Raw tensor arithmetic is a numeric utility; construction/state publication entry points validate its results.

| Input/work | Bound |
| --- | --- |
| Initial build | 64 bodies, 64 elements/body, 4096 elements total, 8192 links total |
| Element | mass 1e-3..1e9 kg; each size 0.01..100 m; each local centre component within ±1024 m; finite values, unit orientation |
| Derived mass | at most 64e9 kg/body; finite SPD inertia with normalized pivots above 1e-12 |
| Canonical anchor and COM | each component within ±1e9 m |
| COM / angular speed | at most 1000 m/s / 20 rad/s |
| Applied force / torque | vector magnitude at most 1e12 N / 1e12 N m |
| Uniform gravity | magnitude at most 100 m/s² |
| Force application point | each local component within ±2048 m |
| Step | 1/60 s; 4 angular substeps; at most 16 iterations/substep; no allocation in accepted/held step |

Counts are checked before input copies; graph work and snapshots are bounded. Build/rebuild intentionally allocate bounded immutable snapshots and temporary topology data. No input-sized storage or loop is used by a dynamics step. Caller-owned fleets must enforce the declared total admission caps; individual `Step` calls do not provide a global registry.

## Verification and future integration

The issue's relative 1e-6 analytic tolerance remains a **proposed prototype regression target**, not an approved product limit. Before testing, absolute floors were fixed at 1e-9 kg for mass, 1e-9 m for COM and 1e-12 kg m² for inertia. Analytic 1/2/64-element references include rotated and parallel-axis terms. Momentum tests use explicit unit-scaled numerical tolerances. An additional torque-free energy-drift regression target of 1e-4 is an engineering check only.

Two 10,000-tick replays compare SHA-256 over every accepted/paused authoritative state, including identity, revision and tick. Quantization uses ties-to-even signed little-endian int64: 1e-6 m anchor, 1e-10 quaternion components and 1e-9 in the respective linear/angular momentum units. Reversed equivalent input order and repeated presentation rebases must match. This promises same-build/runtime/architecture repeatability, not cross-platform bit identity.

The [executable fixture](../../benchmarks/Groundwork.AggregatePrototype/README.md) runs seven declared scenarios, five warmed 10,000-tick measurements each, and 1/2/64-element rebuild measurements. Report latency, allocation and memory scope explicitly; measured values do not become acceptance budgets. A future adapter consumes validated definitions/states and returns bounded proposals; future assistance requests actuator-limited wrenches and owns saturation/resource feedback. Neither interface introduces a solver, controller, flight computer or speculative resource model here.
