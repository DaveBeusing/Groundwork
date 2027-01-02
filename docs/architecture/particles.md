# Particles

`VolumeCamera.Particles` and `RenderScene.Particles` draw dust, sparks and chips in
the [scene color output](scene-color-output.md). Without a part there is no pass
and no other pixel. The feature is an opt-in preview. On the reference laptop at
1920x1080, 20,000 visible parts take 0.21 ms. The limit is 0.3 ms.

## Use

The host keeps one `RenderParticlePool`. `Emit` starts a burst: a kind, a number of
parts, a place, a direction and how they move. `Advance` moves time on, and not
calling it is a pause. `Capture` gives the immutable value for one frame.

- **Places** count in a fixed frame that the host chooses, such as from the centre of
  the planet, in double precision. The host names the camera in the same frame, so a
  new render origin needs no call. Each renderer needs a pool of its own.
- **Dust** takes the light of sun, shadow and sky and fades where it touches the
  scene. **Sparks** are streaks that shine and cool down. **Chips** tumble in the light.
- **Long effects**, such as dust below an engine, set `EmissionSeconds`, or start a new
  burst before the last one ends.

## Pool

The pool has 65,536 parts in 1,024 blocks. A burst takes whole blocks of 64, and at most
256 bursts live at once. `Emit` returns how many parts found room. A full pool
drops the last parts of the new burst and never an older part.

Start and life of a part are whole steps of 1/60 s from a hash of its number, so
the host knows without an answer from the graphics card which parts live. Each
burst has a number that no other burst of the process has. The card writes it into
a part at its first step and ignores parts with another number. So a part never
appears in the wrong place after a lost device, a long pause in drawing or the reuse
of its block. It is missing instead.

## Motion

Parts move in fixed steps. Count and life are exact, and the flight is the same at every
frame rate. A contact depends on the image, so bounces can differ. `Advance` moves time by at
most 8 steps between two captured frames, so a burst never misses its start: after a
long wait the parts go on where the last image showed them. Between two steps the image
shows them further along their way.

Forces are gravity, drag against the wind, and two layers of eddies. The flow of the
eddies has no sources, so parts neither gather nor thin out.

Parts bounce off the depth of the scene. The plane of the surface comes from the
flatter neighbours of the pixel, and only a layer of 0.25 m plus the way of two steps behind it
counts. Outside of the image there is no surface, so parts fall through it there. Slow
sparks and chips on the ground rest. They do not notice when the ground below them is
removed. Sparks and chips end in open water: the sea, or a lake within 64 m of the
camera. They rest on ice.

## Passes

One `Particles` pass follows clouds, fog and water and comes before rain:

1. Move the parts of all live blocks and count those in the image by 16 groups of
   depth, two for each doubling of the distance.
2. Sum the counts.
3. Light each visible part once and write it to its place, the farthest group first.
   Within a group the order is that of the pool, so overlapping parts do not flicker.
4. Draw one quad for each part. Dust and chips cover, sparks only add light.

The buffer takes 6.3 MiB, and it exists from the first frame with a part. That frame clears
the parts once, because new memory can hold anything. The positions
count from an anchor in whole metres that follows the camera after 64 m.

`ParticleMotion` is the CPU reference for the motion and the order.

## Limits

- Parts of one group are not sorted among each other.
- The shade of clouds and bounced light do not reach parts yet.
- Parts do not appear in the water and cast no shadow.
- Large puffs over the whole image cost the most. The host keeps their number small.
- Parts take the fog of the scene, but not the air or ground fog of the sky in front of them.
