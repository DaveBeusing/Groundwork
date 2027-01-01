# Volume Aurora: canonical raster coverage

Status: implementation contract under review. This document grants no runtime,
performance, capture, or reference qualification.

The first playable profile composes Aurora only into authenticated canonical
raster samples with no opaque hit. Opaque samples and unproven sky tiles retain
the original RGBA8 output, including fog, alpha and encoding. The existing
standalone scene-linear HDR profile remains separate.

## Coverage and custody

An immutable source envelope bounds negative lattice vertices of the exact V1
density source and final edit overlay. A separately derived meshing halo bounds
the resulting triangles. Unknown generators and overflow fail closed. This
envelope alone grants no publication, visibility or optical authority.

The opaque terrain radius is the smaller of that source bound and the outermost
vertex of the plan's authenticated region meshes plus four cells. The renderer
draws exactly these meshes. The source bound also counts the highest possible
mountain of the planet, which can lie above the installed fine box and then
denies every sky tile and ground-fog column, although no such terrain is drawn.
Mesh workers compute the vertex radius once; it is retained with the mesh. A
non-finite vertex denies coverage. Meshes without triangles keep the source bound.

The final prepared mesh plan supplies a complete stride-one rectangle, inset
from transition seams. The renderer must bind it to its actually installed
registration, exact source/overlay, publication, renderer epoch and camera frame.
New terrain arrives together with its first frame, so its coverage is prepared
with that submission. The installed terrain keeps its own coverage until the new
one replaces it. Existing current-frame authorization remains mandatory immediately before
Execute. Restore, edit, rebase, replacement, cancellation and disposal invalidate
the corresponding proof. No new reader, commit, retirement or fence authority is
introduced.

Near-clip clearance requires positive canonical density throughout incident
cells of the near-frustum domain, and exclusion of every resident prop or
construction-instance bound. Pending, missing or unsupported actor coverage
denies the profile; the foreground composite is the exception described below.
All opaque actor bounds contribute to the enclosing opaque envelope, including
offscreen and distance-culled residents.

A dormant transparent asset descriptor is not a transparent draw. The native
owner freezes a bounded internal opacity mask from the same copied asset/model
registry used for rendering. Bits address validated array indices, never semantic
model or material keys. Unclassified public construction remains fail-closed.
The mask costs eight explicitly accounted bytes and grants no independent
publication or visibility authority.

Every outstanding request, worker or staged result still denies admission; a
future instance model is unknown until it is installed. Every installed
transparent or unclassified instance also denies admission, regardless of
frustum or range. Only authoritative empty receipts and classified opaque
residents may establish the existing publication/version-bound snapshot. That
snapshot is checked before recording and again under the existing stream gate
through Execute/Signal. An actual transparent group encountered during optical
recording makes the unsubmitted list incomplete and selects Legacy. Ordinary
transparent rendering outside this profile is unchanged. Current construction
ghosts use these same versioned cells; an additional or unversioned future draw
source requires a separate complete binding and otherwise remains unsupported.

The foreground composite reads the depth of each pixel, so it needs less from
props. A cell without a result draws nothing. A prop that the near plane cuts
shows the same sky that the canonical raster shows there. Neither denies the
profile. The outer radius and the vertex bound come from all instances that the
frame can draw: the resident ones and the staged ones that it may install.
Unclassified and invalid instances still deny it. Transparent instances, such as
the preview of a building, write no depth. They stay out of the bounds and of both
opaque passes and blend over the composed frame afterwards, with the sunlight and
the fog of the plain route. So clouds and their shade remain while one stands.
The route for the sky alone still denies them. While no prop can
be drawn yet, because the cells belong to another terrain cut or because the
pipeline or the meshes are not loaded, the frame omits props and keeps its sky.
Its prop pass continues the upload. Missing prop materials matter only if there
is an instance. The frame then also omits props, for at most 60 frames of one
renderer. After that, missing materials deny the profile and the props draw in
the original route. The snapshot keeps its version check through Execute. If props change
while the frame is recorded, the renderer takes the new cut once and then falls
back. Near clearance to terrain is unchanged.

The bounded read-only admission reason is diagnostic feedback, not an admission
receipt, caller override or fence authority.

## Tile admission

There are at most 32 by 18 screen tiles. Outward-rounded interval arithmetic
uses the actual latched perspective projection and affine view, including its
translation and inverse. It encloses every canonical raster ray in a tile.
The inverse is derived from the exact rounded combined matrix supplied to the
opaque vertex shader, not from an ideal product of separately inverted inputs.
The clip error ledger bounds all actual terrain and actor vertex operands,
including the authenticated mesh halo, rather than only the admitted ray prefix.
The shader's actual rounded combined matrix must match the certified uniform.
The final enlarged vertex bound is followed by fresh near-clearance and actor
version/publication checks before recording can proceed.
An integer support plane enclosing the opaque sphere bounds the entire
eye-to-final-envelope-exit prefix. The complete prefix must fit strictly within
the authenticated installed fine domain and canonical raster far extent.
Uncertain, stale, singular, unsupported or nonfinite inputs clear the tile bit.
Depth never grants coverage.

The composite uses the same draw-derived ray representation and integer pixel
centres. It point-loads depth and fallback color. Only a certified tile with
depth exactly equal to the canonical no-hit clear value can receive Aurora.
This establishes complete canonical raster coverage; it does not assert
continuous geometric emptiness of nearby rays or a filtered footprint.

For this first profile both the eye and all opaque bounds must lie strictly
inside the Aurora inner shell. Convexity then excludes Aurora from every
eye-to-opaque-hit segment. Exterior cameras and overlapping shells fall back
until a separately reviewed foreground composition profile exists. Nominal
planet-sphere occlusion is never substituted for current terrain coverage.

The finite profile supports 0.25--4 metre cells, coordinates within 32768 metres
and at most a 65536 metre outer source shell. An inward reserve of at least eight
cells covers the conservative `256 * 2^-24 * outerRadius` shell arithmetic ledger.
This uses the [Direct3D floating-point rules](https://learn.microsoft.com/en-us/windows/win32/direct3d11/floating-point-rules):
basic operations have 0.5 ULP tolerance and sqrt/reciprocal have 1 ULP tolerance.
Shader authority expressions use `precise`; CPU intervals include permitted
input/output denormal flushing and the actual reciprocal-radius eye conversion.

## Native route and fallback

Original opaque and sky shaders draw once into a bounded RGBA8 fallback target
using unchanged canonical depth, material/cutout, fog, clear and draw order.
A final composite returns fallback pixels unchanged, or adds transported Aurora
emission to the existing linear Legacy sky for admitted no-hit samples and
applies one terminal exposure/tone map. Solar scattering is not integrated a
second time. No opaque shader variants or MRT are needed.
Transparent/blended, fused, retained, partial-damage, jittered, MSAA and VRS
routes are outside this profile. Unsupported paths choose Legacy before record.
[Temporal anti-aliasing](temporal-antialiasing.md) moves the samples only if the caller declares
`ClearDepthIsSky`. Frames that rely on this proof keep the centres of the pixels.
The separate direct-sunlit sky approximation also selects Legacy until a matching
linear variant is qualified. Dormant emission takes the ordinary Legacy route
without an extra composition pass. The original atmosphere extent is preserved.

Allocation checks use actual aligned backing and existing owner accounting,
including overlapping old/new and retiring resources. Capability, resource,
descriptor or PSO failure selects Legacy without waiting for readiness.
Capture records retain their actual geometry, matrix, submission and Present
identities; actual optical composition remains unsupported/incomplete for the
existing orbital oracle. No prior revision or pixel qualification transfers.

## Required validation

Verify source/overlay extremes, prepared fine coverage and seams, stale and
foreign registrations, pre-near blockers, pending and outlying actors, all-false
tiles, matrix/FOV/aspect/rebase boundaries, exact fallback pixel/depth parity,
cutout holes, allocation failure and lifetime/retirement. Demonstrate the
playable reference Volume world, camera movement, save/reload and safe fallback.
Independent code, security and visual/interaction review and required CI must
cover the final delivered engine and consumer snapshots.
