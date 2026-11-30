# WP01 ownership, review and release handover

**Status:** Proposed implementation coordination plan for [Groundwork WP01-C00](https://github.com/DaveBeusing/Groundwork/issues/1). **No owner sign-offs or enforcement are claimed by this document.**

The original WP01 lanes below describe historical ownership. For current work, apply [development governance](../../AGENTS.md).

## Work lanes and exclusive write scopes

| Lane / issue | Owned scope | Interfaces and handover requirements |
| --- | --- | --- |
| C00 / [#1](https://github.com/DaveBeusing/Groundwork/issues/1) | `docs/architecture/**`, `docs/adr/**` | Approve contracts and record reviewed revision before coding |
| B00 / [#2](https://github.com/DaveBeusing/Groundwork/issues/2) | Root `Directory.Build.props`, `global.json`, solutions, project files, `.editorconfig`, package map | Freeze assembly IDs, build settings, SDK and 0.1.0 baseline in both repos via separate PRs |
| L1 / [#3](https://github.com/DaveBeusing/Groundwork/issues/3) | Windows host/input implementation and tests | Match Core lifecycle and input contract |
| L2 / [#4](https://github.com/DaveBeusing/Groundwork/issues/4) | Clock/scheduler code and tests | Match fixed step, overload, ordering and supervisor pause/stop |
| L3A / [#5](https://github.com/DaveBeusing/Groundwork/issues/5) | ECS storage, identities, queries and tests | Guarantee generation retirement, borrowed views and atomic commits |
| L3B / [#6](https://github.com/DaveBeusing/Groundwork/issues/6) | Bounded job scheduler, dependency graph and tests | Implement explicit access declarations, snapshots, fault propagation |
| L4 / [#7](https://github.com/DaveBeusing/Groundwork/issues/7) | CI/workflows, packaging/staging tools and integrity tests | Implement SHA-256 manifest trust, local feed, retention and locked-consumer validation |
| L5 / [#8](https://github.com/DaveBeusing/Groundwork/issues/8) | Diagnostics, counters, benchmark harness | Expose structured failures and measured performance |
| G00 / [#9](https://github.com/DaveBeusing/Groundwork/issues/9) | Integration evidence and release/handover | Validate clean build, cross-repo package consumption, report failures |
| WYU L6 / [wyu#1](https://github.com/DaveBeusing/wyu/issues/1) | WYU game host, package pin, lock file and consumer tests | Consume immutable Groundwork NuGet artifacts only |

Coordinate scoped changes to shared interfaces, and preserve package provenance, the supported SDK pin and source versioning. The original lane schedule is retained in Git history.

## Decision register and remaining API-level review

| Decision | Policy | Remaining reviewer work |
| --- | --- | --- |
| Generational `EntityId` | **User-approved** world + slot + generation, never wrap, retire exhausted slots | L3A: numeric widths, world allocator, ID API, tests |
| ECS reads | **User-approved** borrowed view ends at next commit barrier; async owned snapshot with version check | L3A/L3B: lease enforcement and version-token representation |
| Job access | **User-approved** explicit immutable pre-dispatch read/output/target declarations, fine-grained scopes | L3B: descriptor schema, DAG validation and benchmark granularity |
| Mutation conflicts | **User-approved** reject conflicting batch atomically, no priority | L3A/L3B: conflict domain, batch boundaries, ordered commit and preflight |
| Recovery | **User-approved** isolate faults and supervisor-controlled resume/pause/stop | L2/L3A/L3B/L5: fault classifications, exact supervisor API and finite shutdown |
| Timing | **User-approved** 60/20 Hz, 5 catch-up steps, 250-ms debt cap, slowdown fallback | L2: metrics, input/commit phase boundaries, synthetic-clock tests |
| Packaging | **User-approved** local NuGet + SHA-256 trusted manifest, exact pins/lockfile, 90-day dev retention, durable releases | B00/L4/WYU L6: configs, scripts, CI, source mapping, reproducibility |
