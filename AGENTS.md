# Development governance

## Deliver usable functionality

Each work package has a concrete objective and acceptance criteria tied to a usable outcome. Prioritize playable mechanics, visible improvements, engine capabilities, stability and performance. Build what the outcome needs. Refactor where technically necessary and accept controlled debt. Backward compatibility is optional. Preserve explicit data-safety, architecture, package-provenance and versioning requirements.

Worlds Yet Unseen (WYU) is Groundwork's primary practical reference. Groundwork remains independently buildable and reusable and owns shared engine capabilities. WYU owns game rules, content, controls and UI and consumes exact verified engine packages. Independent engine work needs demonstrable value. Coordinate coupled work across repositories and reuse validation.

## Risk-based lean development

Use the smallest sufficient validation for the change. Integration, an explicitly unqualified opt-in preview, and production/default activation are separate decisions. Select the level from the affected behavior and transitive dependencies; V1 is the default. Increase scope when impact is uncertain, an invariant changes, a regression is suspected, or an applicable contract requires it.

| Level | Scope | Minimum evidence |
| --- | --- | --- |
| V0 — minimal | Editorial-only changes, without changes to executable inputs or technical requirements | Self-review and applicable lightweight checks; no runtime build/test. |
| V1 — standard | Ordinary features, fixes and refactors | Affected build, relevant targeted tests or smoke, self-review and required PR checks. |
| V2 — critical | Collision/math, persistence/data safety, concurrency, resource lifetime, native GPU, public contracts, provenance or other material risk | Affected and dependent tests, relevant negative/regression cases and targeted hardware checks where needed. Independent specialist review only for changed guarantees or applicable explicit gates; combine review perspectives when practical. |
| V3 — qualification | Functional milestone, release or production/default activation | Applicable full suites, integration, regression, visual/gameplay and performance/installed checks, independent review and compact acceptance record. |

- Keep all existing tests; select execution by impact, not work-package size. For an ordinary change, run the smallest local check needed for iteration; accept equivalent successful required CI instead of rerunning locally. Expand tests for shared dependencies, uncertain scope, and failures. Do not waive configured checks or change numeric limits, test assertions, safety invariants, package identity or activation criteria to obtain a pass.
- Build/restore once per configuration where inputs are unchanged. Reuse built binaries and scoped evidence only when relevant source, transitive dependencies, fixtures, protocol and environment are compatible. Record tested SHA/package and scope; reuse does not transfer exact-candidate qualification to another binary. Never repeat a successful check without a relevant input change or a stated decision need.
- One author self-review is sufficient for ordinary work. For V2, commission only the specialist review needed for the changed guarantee; re-review the changed portion, not the entire unchanged history. Preserve explicitly required mathematical, security, independent and execution-admission reviews until the owning contract is explicitly amended. V3 retains independent review.
- Read only the current issue, affected files, relevant contracts and applicable evidence. Do not reload entire histories, full successful logs or unrelated documents. Summarize successful checks as command/scope/result; keep detailed diagnostics in artifacts and inspect only failures or required evidence. Do not create per-iteration acceptance reports or duplicate evidence documents.
- Work autonomously until a usable outcome; batch coherent changes and compatible engine handoffs. Do not start duplicate work or extra reviewers for routine tasks. After a repeat failure, change the diagnostic approach; after two unsuccessful attempts without new evidence, record the blocker and next hypothesis instead of repeating the same work.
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
