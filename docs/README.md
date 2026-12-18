# Documentation

Start with the [roadmap](roadmap.md) for current delivery status and the
[build guide](build-bootstrap.md) for supported commands and package boundaries.

| Location | Purpose |
| --- | --- |
| [architecture/](architecture/) | Engine contracts, ownership and technical requirements |
| [adr/](adr/) | Accepted decisions and their original context |
| [handovers/](handovers/) | Dated WP/package integration and acceptance records |
| [validation/](validation/) | Scoped measurements, raw evidence and documented negative results |
| [wp01-evidence/](wp01-evidence/) | Retained foundation package and diagnostics evidence |
| [history/](history/) | Historical preparation records, not current operating instructions |
| [assets/](assets/) | Documentation artwork |
| [../benchmarks/](../benchmarks/) | Measurement programs, launchers and methodology guides |
| [../eng/](../eng/) | Build, packaging, asset tools and offline contract checks |
| [../scripts/](../scripts/) | Repository verification and maintenance entry points |

Module usage lives beside source under `src/Groundwork.<Module>/`.
Architecture vectors run from `eng/tests/`; they are verification tools, not
architecture documents.

Handovers describe their recorded source/package and environment. Their age does
not revoke an accepted requirement or qualify a newer binary. Keep failed runs,
raw evidence, provenance, licences and referenced contracts. Delete superseded
dispatch instructions only after checking incoming references; use Git history
for removed drafts. The obsolete HTML roadmap pointer and unexecuted WP11 C00
review-dispatch instructions were removed during consolidation.
