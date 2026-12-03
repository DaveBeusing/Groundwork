# Fixed-resolution orbital rendering preview

Refs [Groundwork #212](https://github.com/DaveBeusing/Groundwork/issues/212),
[roadmap #210](https://github.com/DaveBeusing/Groundwork/issues/210) and
[WYU #114](https://github.com/DaveBeusing/wyu/issues/114).

## Integration baseline

The source baseline is Groundwork `aeb7fc449357c718e4803bc4973703e50c8ffc6a`.
Remote `origin/master` exists and is both the default and PR target. Its required
Windows [build/package check](https://github.com/DaveBeusing/Groundwork/actions/runs/47202688946)
passed. This freezes a source comparison, not a new qualified installed package.

- [#220](https://github.com/DaveBeusing/Groundwork/pull/220) already merged the
  96 fixed-resolution groups, separate marker and opt-in CPU horizon path.
  Later immutable bounds, radius reduction, whole-bounds rejection, shared
  visibility preparation and index binding optimizations remain in place.
- [#271](https://github.com/DaveBeusing/Groundwork/pull/271) merged as `831be72`;
  #272/#273 are also included. Keep the existing pass-plan cache and its complete
  key/live-binding validation. Their component measurements in the
  [Package G handover](../package-g-handover.md) are not additive frame gains.
- [#201](https://github.com/DaveBeusing/Groundwork/pull/201) remains a draft;
  its opt-in native Present markers already arrived through merged #208.
  Do not cherry-pick or reimplement that patch. No unresolved GitHub review
  threads were returned for #201/#220/#271 at this check.
- [WYU #117](https://github.com/DaveBeusing/wyu/pull/117) is merged and pins
  `0.1.0-dev.46541171743.1`. Existing preview evidence belongs to that payload;
  it does not qualify today's source or a replacement consumer package.

## Geometric admission

`CreateFixedOrbital(..., enableHorizonCulling: true)` now also requires an
exact geometric closure certificate before retaining the existing shell radii.
The certificate examines only the copied immutable tile meshes at creation.
It checks strict outward radial triangle orientation and exactly two opposite
uses of every position edge. Sorting fixed-size scratch avoids unbounded hash
collision behavior. There is no tolerance welding: an uncertain seam fails open.

A closed oriented triangle cycle with positive radial orientation has positive
integer winding about the centre. The existing inner-radius bound is disjoint
from every triangle; the ball therefore remains inside the enclosing shell.
Unmatched edges, duplicate faces, nonmanifold edges, reversed or degenerate
triangles and unsafe orientation cannot certify a shell. They retain all groups
with horizon rejection disabled. The marker is excluded from certification and
remains horizon-exempt. The caller must still establish opacity and that these
are the complete drawn geometry for the current planet revision.

Scratch is bounded by the fixed 49,152 triangles: 147,456 edge records, used only
for explicit horizon admission. No per-frame sorting, new native allocation,
fence, shader, mutable revision cache or change to terrain/collision authority is
introduced. Mutable replacement still rejects fixed orbital regions. A rebuilt
or destructively edited snapshot must independently pass admission; an older
region cannot supply its certificate to it. A changed material/opacity contract
must disable the caller opt-in. Creation must remain outside protected tick work.

## Qualification and delivery boundary

Targeted portable and native results for the delivered snapshot are recorded in
its PR. These establish their tested scope only. No new frame-time, installed
display, GPU-memory or production performance result is claimed here.

Before a new preview consumer pin, require successful targeted correctness,
independent code/security review, required CI and branch reconciliation. Publish
an immutable verified master archive under ADR-0006, then pin that exact archive
and regenerate the affected WYU lockfiles. The existing default stays unchanged;
label the affected feature opt-in and unqualified under ADR-0011.

Production/default activation still needs the applicable installed equal-quality
baseline/grouped-only/grouped+horizon comparison, fixed seeds and views, raw
five paired 2,000-frame runs per applicable phase, triangle/draw counts,
CPU/GPU p95/p99, uploads, resident/retained/overlap memory, R09 protected work,
extreme relief, edits, rebase, cuts, ascent and landing. Keep native Present and
physical display endpoints separate. Preserve historical failed runs and scoped
owner exceptions; do not extend them to this candidate. Preview integration
alone does not release the #226 implementation dependency.
