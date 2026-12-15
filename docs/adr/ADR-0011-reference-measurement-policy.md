# ADR-0011 — Reference performance qualification

**Effective date:** 2026-11-27 upon adoption

## Decision

Groundwork and WYU use the applicable feature contract to decide what a candidate may deliver and what its evidence supports.

| Delivery | Required evidence |
| --- | --- |
| Ordinary integration | Follow [development governance](../../AGENTS.md) for self-review, targeted validation and required checks. Reserve comprehensive reference measurement for functional milestones. |
| Preview, demo or diagnostic package | Meet the applicable integration and package-provenance requirements. Label the package and its evidence as unqualified for release or production use. Keep the affected feature opt-in where its activation gate requires it. A full reference campaign and use of a dedicated reference machine are optional. |
| Release, production or activation as the default | Pass all applicable feature gates, including approved quantitative limits, installed-route and visual verification, pressure and memory limits, provenance, required CI and reviews. Use the specified protocol, endpoints and sample counts. Use the prescribed hardware, or a documented suitable replacement where the feature contract allows it or the owner separately accepts it for the affected gates. |

This decision supersedes earlier wording that required a full reference performance campaign as a prerequisite for merge or preview. Select hardware correctness tests where affected behavior needs them, including native rendering and resource retirement. A known blocking performance finding still requires resolution before merge or preview. Publication of immutable CI or preview packages is subject to [ADR-0006](ADR-0006-packaging-release.md) for package identity and provenance. These packages may be used to collect evidence for production qualification.

## Evidence

Record each applicable result as **PASSED**, **FAILED** or **NOT RUN**, with the scope of the result. Record missing or failed gates when claiming milestone or production qualification. For a run, record source and base SHAs, package and installer identities where relevant, hardware, driver, settings, fixtures, raw samples and all failed or interrupted attempts. Treat diagnostic and workstation observations according to their measured scope. Use actual display measurements for display endpoints and Present evidence for Present endpoints.

Keep historical qualification records and any scoped exceptions attached to their original candidates. For a permitted release-qualification hardware substitution, record the replacement configuration, its suitability for the workload and endpoints, and the applicable contract provision or owner decision. A missing or failed release gate leaves release or production activation blocked.

## Risk-based execution

Apply [RBLD](../../AGENTS.md) to ordinary work (V0–V2) and reserve V3 for functional milestones and applicable release/default activation. Reuse applicable evidence for unchanged scope; a changed protocol, endpoint, package or material input requires the relevant new evidence, not an automatic replay of unrelated campaigns. For an exploratory decision, collect only the bounded measurements needed to decide the hypothesis. Do not infer formal qualification or transfer exact-binary evidence. Required candidate binding, limits, controls and admission gates remain unchanged.

## Outcome and evidence driven execution · 15 December 2026

For ordinary work, attach the decision, changed scope and smallest sufficient evidence to the existing PR or issue. Reuse a result only when its source, transitive dependencies, fixture, protocol, environment and relevant guarantees remain applicable; identify the tested candidate and any changed inputs. Keep exact-candidate qualification separate. Do not repeat full reference runs for unrelated changes, duplicate raw artifacts, or split evidence into extra PRs unless custody, admission or an independent delivery requires it. Coordinate one measurement owner and exclusive hardware windows. Before exploratory runs specify the comparator, endpoint, parity, bounded budget and decision threshold; retain negative/interrupted attempts and stop on no-go absent materially new evidence. All feature-specific limits, required reviews, native admission and release/default gates remain binding.
