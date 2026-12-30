# Exact time-of-impact walking policy (ExactSlide)

Refs #329, #116. Opt-in through `VolumeWalkingPolicy.ExactSlide` on the coordinator movement and static-obstacle overloads. `None`, `CertifiedHorizontalBlock`, climbing, the public/general `Sweep` and the exhaustive oracle keep their behavior. No default activation, package pin or gameplay qualification is included.

## Kernel

`VolumeCollision.CapsuleTriangleImpact` computes the earliest time in `[0,1]` at which a translating capsule axis (equal endpoints form a sphere) comes within a threshold of one triangle. For pure translation the axis/triangle distance `d(t)` is the distance from a linearly moving point to a fixed convex set (triangle ⊕ −axis), so `d` is convex and `{t : d(t) ≤ threshold}` is one interval. A golden-section search brackets the minimum; bisection brackets the first crossing. Both brackets remain valid for convex functions.

- `None`: the minimum is certified above the threshold by the evaluated value minus the Lipschitz bound `|v|·bracket` minus an explicit evaluation error (`1e-10` cells).
- `Hit`: every time in `[0,time]` was certified outside the threshold; `time` lies at or before the first crossing. A grazing case that stays unresolved after the fixed step count is reported as a hit against an inflated threshold, never as clear.
- `Uncertain`: any non-finite input or evaluation. Callers fall back to the unchanged conservative `Sweep` under the remaining allowance.

Distances use the existing `SegmentTriangle` primitive in the plan-local double frame. Work is bounded: at most 2 + 72 + 64 distance evaluations per candidate triangle.

## Ordinal pass

`VolumeCollision.SweepImpact` runs one ordered pass over every committed triangle and charges exactly as one conservative-advancement iteration: one logical unit per triangle ordinal, including ordinals skipped by the immutable hierarchy. The budget counter contract, `2,000,000` triangle tests and `64` iterations are unchanged. Exhaustion returns `BudgetExceeded` with the full allowance charged.

Per triangle, in order: whole-motion AABB rejection, the original same-side plane predicate (`r−skin`) evaluated at the four actual endpoint states (signed plane distance is bilinear in axis parameter and time, so this is exact for differing endpoint motions), initial overlap below `r−skin`, then the kernel. Differing endpoint motions use the mean translation and inflate the threshold by half the endpoint difference, which bounds every axis point at every time. A triangle already inside the contact band blocks only if the motion approaches it, and then at time zero; this approach test is used only while the endpoint deviation is at most a quarter skin, otherwise it blocks. The approach test certifies the mean motion, so a pass may also continue only while the start distance minus `1e-9` minus the endpoint deviation stays at or above `r−skin`; otherwise it blocks. The earliest hit wins; the transition flag follows the existing tie rule.

## Walker

With `ExactSlide`, initial support, horizontal motion, destination support and fall use exact passes; validation and final clearance keep the unchanged conservative query. Contact stops `1e-4` m outside radius plus skin so the unchanged clearance stays decisive. Horizontal motion uses up to four collide-and-slide passes: advance to the impact fraction, remove the remaining motion's component into the contact normal, repeat. On ground, a steep contact instead turns the remaining motion onto the line where the wall meets the ground plane. Removing only the normal component would keep the climb of the original direction, so the body would lift off rising ground or press into falling ground. A surface that the motion does not approach can still report contact, from the turning radial axis or from rounding in a static sweep; the pass then lifts the motion by `1e-4` of its length off that surface. A first-pass Clear step is bit-identical to the `None` step; contacts produce partial or sliding travel instead of zero lateral travel. Static obstacle callbacks are combined per pass with the existing `CombineStatic` rules.

Walls are rarely exactly radial, so a wall that the body touches can stop a radial query before it reaches the ground. Each support probe therefore follows up to two steep contacts and asks again. A fall does the same, but only along contacts within about three degrees of radial. A surface that leans more still stops a fall. A worst-case step costs sixteen ordinal passes.

A `None` step can fail in two ways that repeat on every later tick with the same input, because the state stays unchanged and no gravity applies: `BudgetExceeded`, and `Contact` from the final clearance. The coordinator returns no draft for the first and a held draft for the second. A caller that wants every step answered must plan both again with `ExactSlide`. A wall contact is different: that step completes and reports `Clear`. `WalkingGeologyRouteTests` covers both cases on fixed V2 and V3 routes at a cave entrance, in a chamber, on a ridge and in a valley.

## Evidence and residual risk

Validation level V2. Portable tests: analytic sphere/vertex/tangent cases, 1,500 randomized capsule and sphere pairs against an independently written test reference, classification and fraction parity with the exhaustive conservative oracle, ordinal charging and exhaustion, a bumpy 8,192-triangle terrain where the conservative path exhausts and `ExactSlide` moves every step with each pose revalidated, wall non-penetration and sliding, walking along a leaning static wall on rising and falling ground, falling beside a leaning static wall, static refusal, invalid input and zero warmed managed allocation.

The independent mathematical review of the kernel passed (#329, 19 December 2026); its one finding, the band drift under endpoint deviation, is fixed by the rule above. A body that repeatedly approaches a surface within the band can lose at most `1e-9` cells plus the endpoint deviation of clearance per pass, and never ends a pass below `r−skin`; the unchanged final clearance stays decisive for committed poses.

Open: retained-world R5 comparison and real-world performance on the Windows reference machine, package/pin and manual WYU walking.
