# Development governance

## Deliver usable functionality

Each work package has a concrete objective and acceptance criteria tied to a usable outcome. Prioritize playable mechanics, visible improvements, engine capabilities, stability and performance. Build what the outcome needs. Refactor where technically necessary and accept controlled debt. Backward compatibility is optional. Preserve explicit data-safety, architecture, package-provenance and versioning requirements.

Worlds Yet Unseen (WYU) is Groundwork's primary practical reference. Groundwork remains independently buildable and reusable and owns shared engine capabilities. WYU owns game rules, content, controls and UI and consumes exact verified engine packages. Independent engine work needs demonstrable value. Coordinate coupled work across repositories and reuse validation.

## Risk-Based Lean Development 2.0 — Outcome & Evidence Driven

Owner-approved Option B (15 December 2026). Deliver the smallest complete, usable outcome; reduce repeated process work rather than lowering quality. The following rules apply to both repositories.

Use the smallest sufficient validation for the change. Integration, an explicitly unqualified opt-in preview, and production/default activation are separate decisions. Select the level from the affected behavior and transitive dependencies; V1 is the default. Increase scope when impact is uncertain, an invariant changes, a regression is suspected, or an applicable contract requires it.

| Level | Scope | Minimum evidence |
| --- | --- | --- |
| V0 — minimal | Editorial-only changes, without changes to executable inputs or technical requirements | Self-review and applicable lightweight checks; no runtime build/test. |
| V1 — standard | Ordinary features, fixes and refactors | Affected build, relevant targeted tests or smoke, self-review and required PR checks. |
| V2 — critical | Collision/math, persistence/data safety, concurrency, resource lifetime, native GPU, public contracts, provenance or other material risk | Affected and dependent tests, relevant negative/regression cases and targeted hardware checks where needed. Independent specialist review only for changed guarantees or applicable explicit gates; combine review perspectives when practical. |
| V3 — qualification | Functional milestone, release or production/default activation | Applicable full suites, integration, regression, visual/gameplay and performance/installed checks, independent review and compact acceptance record. |

- Keep all existing tests; select execution by impact, not work-package size. For an ordinary change, run the smallest local check needed for iteration; accept equivalent successful required CI instead of rerunning locally. Expand tests for shared dependencies, uncertain scope, and failures. Do not waive configured checks or change numeric limits, test assertions, safety invariants, package identity or activation criteria to obtain a pass.
- Build/restore once per configuration where inputs are unchanged. Reuse built binaries and scoped evidence only when relevant source, transitive dependencies, fixtures, protocol and environment are compatible. Record the evidence reference, tested SHA/package, scope and why it applies; rerun only the affected scope when inputs change. Reuse does not transfer exact-candidate qualification to another binary. Never repeat a successful check without a relevant input change or a stated decision need.
- One author self-review is sufficient for ordinary work. For V2, commission only the specialist review needed for the changed guarantee; re-review the changed portion, not the entire unchanged history. Preserve explicitly required mathematical, security, independent and execution-admission reviews until the owning contract is explicitly amended. V3 retains independent review.
- Load AGENTS.md at session start or when it changes; refresh the current issue, relevant roadmap section and contracts only when scope, dependency or revision changes. Read affected files and relevant evidence, not whole histories or successful logs. Use a single rolling worktree/session checkpoint (objective, baseline SHA, completed work, remaining work, evidence, blocker, next action); update on task change or pause, not every iteration. Keep it local or in the existing issue/PR, not a new tracked report. Summarize checks as command/scope/result; retain required raw and failed evidence in approved artifacts. Do not publish sensitive raw data or duplicate reports.
- Work autonomously until a usable outcome; if externally blocked, move to the next independent authorized task. Coordinate ownership of shared files and exclusive hardware windows before starting; use one evidence owner per shared check. Do not start duplicate work or extra reviewers for routine tasks. After a repeat failure, change the diagnostic approach; after two unsuccessful attempts without new evidence, record the blocker and next hypothesis instead of repeating the same work.
- Before an optional experiment, record in the existing issue or PR the concrete WYU workload/hotspot, hypothesis, qualified comparator (or explicitly unqualified diagnostic baseline), quality/parity criteria, bounded time/work/resource budget, decision metric and stop condition. Reuse prior evidence and existing infrastructure. After the budget or stop condition is reached, record GO/NO-GO/defer; pursue a new attempt only with new evidence and a materially different hypothesis. Prefer integrating a demonstrated improvement within its admission scope; retain the fastest qualified predecessor on no-go. Do not silently drop committed outcomes or change a binding gate; escalate scope or contract changes to the owner.
- Batch contract, code, tests, compact documentation and reviewed evidence in a coherent PR when they share one risk/acceptance boundary. Split only for independent delivery, risk isolation, mandatory admission or evidence-custody requirements. Avoid separate report-only PRs unless required. Coordinate a single WYU package-pin owner, accumulate compatible engine changes and consume one exact verified regular archive per handoff; do not delay critical fixes or reuse historical qualification on changed binaries. Preserve independent admission, exact package provenance and security boundaries.
- CI: keep configured required check names, triggers, test assertions, transitive dependency coverage, fresh verified package controls and milestone/full-dispatch paths. Narrow selection only after proving impacted coverage, with broad fail-safe selection for unknown/shared changes; reuse same-configuration builds only within a verified identity and environment. Measure CI duration, repeated checks, lead time, regressions and token usage where available in the existing governance issue; no new recurring report or assumed savings.
- Resolve P0 and relevant blocking P1 before merge; backlog unrelated P2/P3. Target `master` through a PR, honor configured checks and repository permissions, and remove temporary branches after integration. Preserve versioning and omit AI and agent attribution from commits and PRs.

Ordinary work is done when the outcome is usable, affected validation and required checks pass, relevant blocking defects are resolved, docs are current and the PR is merged. Visible/playable changes include a directly executable application or playable build. Record the validation level, affected scope, evidence (PASSED/FAILED/NOT RUN), and any residual risk briefly in the PR. Unqualified previews remain opt-in wherever required.

## Functional milestones and qualification

Run full relevant builds, suites, integration/regression, visual/gameplay and reference performance or installed verification at functional milestones and applicable release/default-activation gates. Reuse still-applicable evidence; retain exact-candidate binding, technical thresholds, failed history and product-specific requirements. A failed or missing release gate remains blocked. Never represent a diagnostic result or skipped test as qualification.

This policy supersedes earlier routine procedural work-package gates, not technical contracts or explicit safety, native execution, production or release prerequisites. Historical evidence and decisions remain attached to their original scope; do not repeat or rewrite them just to adopt this policy. Escalate actual conflicts with a binding technical gate instead of bypassing it. Use 85% implementation, 10% validation/review, 3% architecture/planning and 2% documentation/administration as rough ordinary-work planning targets, not quality quotas. Measure lead time, repeat checks, CI duration, regressions and token use where available; do not assert savings without measurements.

## Repository conventions

- Name work-package branches `work/wp<number>-<slug>`.
  Example: `work/wp15-terrain-shadows`.
- For tasks linked to an issue without a work package, name branches
  `tasks/issue-<number>-<slug>`.
  Example: `tasks/issue-113-shadow-readback`.
- Use lowercase letters, digits, and hyphens in slugs. Use the same slug
  for the branch and its worktree.
- Name work-package issues `WP<number> · <concrete outcome>`.
  Example: `WP15 · Add terrain shadow cascades`.
- Format PR titles and commit subjects as `<type>: <scope> <English imperative>`.
  Allowed types: `feat`, `fix`, `refactor`, `test`, `docs`, `build`, `ci`.
  Example: `feat: rendering add WP15 terrain shadow cascades`.
- Link the associated issue in the PR description. Use `Closes #113` when
  the PR fully resolves the issue, or `Refs #113` when it contributes to it.
  For references between Groundwork and WYU, use `owner/repo#number`.
- Before committing or opening a PR, verify the Git root, remote, current
  branch, and diff. Resolve working paths relative to the current Git root.
- Place engine code in `src/Groundwork.<Module>/`, tests in
  `tests/Groundwork.<Module>.Tests/`, and architecture contracts in
  `docs/architecture/`. Use PascalCase for new C# filenames. Follow the
  existing WP prefixes and use kebab-case for new architecture contract
  filenames.
