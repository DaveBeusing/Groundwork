# Development governance

## Deliver usable functionality

Each work package has a concrete objective and acceptance criteria tied to a usable outcome. Prioritize playable mechanics, visible improvements, engine capabilities, stability and performance. Build what the outcome needs. Refactor where technically necessary and accept controlled debt. Backward compatibility is optional. Preserve explicit data-safety, architecture, package-provenance and versioning requirements.

Worlds Yet Unseen (WYU) is Groundwork's primary practical reference. Groundwork remains independently buildable and reusable and owns shared engine capabilities. WYU owns game rules, content, controls and UI and consumes exact verified engine packages. Independent engine work needs demonstrable value. Coordinate coupled work across repositories and reuse validation.

## Ordinary work

- Work autonomously within scope until the next functional milestone. Escalate fundamental architectural decisions and actual blockers. Reuse existing findings, change approach after repeated failure, and use additional agents only when they add demonstrable value.
- Build affected projects and run the necessary targeted tests. Reuse applicable results and avoid equivalent local and CI runs or reruns without relevant changes. Reserve complete suites and routine comprehensive integration, regression and performance validation for milestones.
- Self-review the diff and record the outcome and minimum validation briefly in the PR. Update relevant existing docs. Use compact plans, ADRs for fundamental decisions and contracts for essential interfaces. Formal progress and acceptance reports belong at milestones.
- Resolve P0 immediately and relevant blocking P1 before completion. Backlog P2 unless directly required. Address P3 when it provides concrete value.
- Target `master` through a PR, honor configured checks and repository permissions, and remove the temporary branch after integration. Keep PRs concise and preserve existing versioning. Omit AI and agent attribution from commits and PRs.

A work package is done when its functionality is usable, affected builds and targeted tests pass, P0 and relevant blocking P1 issues are resolved, relevant docs are current, and the PR is merged. Visible or playable changes include a directly executable application or playable build.

## Functional milestones

A milestone demonstrates a usable capability or playable experience. At milestone acceptance, run complete relevant builds and applicable suites, integration and regression checks, pertinent performance measurements, and practical visual or gameplay validation. Obtain independent review and keep a compact acceptance report. Reserve comprehensive cross-project validation for milestones. Product-specific release and default-activation criteria continue to govern qualification.

This policy supersedes earlier procedural work-package gates. Retain functional and technical criteria, completed work and valid evidence. Stop redundant checks where safe. As a rough guide, allocate 80% to implementation, 10% to validation, 5% to architecture and planning, and 5% to documentation and administration.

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
