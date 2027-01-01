# Groundwork and Worlds Yet Unseen roadmap

## Owner-approved active delivery plan · 27 December 2026

Audited pre-documentation master baselines: [Groundwork e272bf7](https://github.com/DaveBeusing/Groundwork/commit/e272bf7741886edfb5004c595359033151cc2855), [WYU 2c50f5d](https://github.com/DaveBeusing/wyu/commit/2c50f5d090049fa912536db20cd7e8a688fc1159). 36 open issues (20 engine, 16 game); 28 active (including the two governance/coordination issues), six deferred, two conditional. All remain open. The approved replan supersedes the older **delivery order and estimates**, not technical acceptance, safety, exact-package provenance, failed evidence or native/default/release admission. See [RBLD 2.0](../AGENTS.md), ADR-0011, ADR-0012 and [#210](https://github.com/DaveBeusing/Groundwork/issues/210). Earlier checkpoints are historical.

### Checkpoint · 31 December 2026

Baselines: [Groundwork 993185d](https://github.com/DaveBeusing/Groundwork/commit/993185d4a9bdbd940baca5e194e963307450b0aa), [WYU c8f085e](https://github.com/DaveBeusing/wyu/commit/c8f085e61f07f189f67df34e0df5c4e3595d8950). WYU pins engine package `0.1.0-dev.52860800757.1`, which does not contain [#519](https://github.com/DaveBeusing/Groundwork/pull/519) and [#529](https://github.com/DaveBeusing/Groundwork/pull/529) to [#538](https://github.com/DaveBeusing/Groundwork/pull/538) yet. 46 open issues: 22 engine, 24 game. Closed since the replan: [#110](https://github.com/DaveBeusing/Groundwork/issues/110), [#113](https://github.com/DaveBeusing/Groundwork/issues/113), [#214](https://github.com/DaveBeusing/Groundwork/issues/214) (not planned), [#335](https://github.com/DaveBeusing/Groundwork/issues/335), [#508](https://github.com/DaveBeusing/Groundwork/issues/508), [#534](https://github.com/DaveBeusing/Groundwork/issues/534), [WYU #40](https://github.com/DaveBeusing/wyu/issues/40), [WYU #43](https://github.com/DaveBeusing/wyu/issues/43), [WYU #352](https://github.com/DaveBeusing/wyu/issues/352), [WYU #354](https://github.com/DaveBeusing/wyu/issues/354), [WYU #368](https://github.com/DaveBeusing/wyu/issues/368) (stone) and [WYU #378](https://github.com/DaveBeusing/wyu/issues/378) (keys and full screen). New since the replan and open: [#476](https://github.com/DaveBeusing/Groundwork/issues/476) (distant terrain), [#503](https://github.com/DaveBeusing/Groundwork/issues/503) with [WYU #366](https://github.com/DaveBeusing/wyu/issues/366) (rain) and [#526](https://github.com/DaveBeusing/Groundwork/issues/526), [#527](https://github.com/DaveBeusing/Groundwork/issues/527), [WYU #412](https://github.com/DaveBeusing/wyu/issues/412), [WYU #414](https://github.com/DaveBeusing/wyu/issues/414) (sea and snow), all M05; [#525](https://github.com/DaveBeusing/Groundwork/issues/525) and [#528](https://github.com/DaveBeusing/Groundwork/issues/528) (continents, rivers and lakes) with [WYU #410](https://github.com/DaveBeusing/wyu/issues/410) and [WYU #411](https://github.com/DaveBeusing/wyu/issues/411) (climate and the new world), M06; [WYU #363](https://github.com/DaveBeusing/wyu/issues/363), [WYU #400](https://github.com/DaveBeusing/wyu/issues/400), [WYU #405](https://github.com/DaveBeusing/wyu/issues/405), [WYU #413](https://github.com/DaveBeusing/wyu/issues/413) and [WYU #430](https://github.com/DaveBeusing/wyu/issues/430) (power, workbench, survival, swimming, cave mouths), M07. The other 30 keep the scope below. Where this checkpoint and the evidence of 27 December differ, this checkpoint is current. It closes no further issue, changes no limit and does not re-estimate the remaining hours.

| Package | On master since 27 December | Still open |
| --- | --- | --- |
| R1 Orbit and walking | The fixed-group matrix ran completely: 20 of 20 scenarios, 100 of 100 pairs. **FAILED**: 3 of 20 rows pass all four timing screens ([measured](https://github.com/DaveBeusing/wyu/issues/114#issuecomment-8160555485)). Pressure and preparation **PASSED**: 30 observations, at most 7.33 ms of 50 ms ([measured](https://github.com/DaveBeusing/wyu/issues/42#issuecomment-8160556686)). The exact step answers exhausted cave steps, 3 of 3 runs on the reference laptop ([measured](https://github.com/DaveBeusing/Groundwork/issues/329#issuecomment-8190931457)). Exact steps keep moving along walls ([#512](https://github.com/DaveBeusing/Groundwork/pull/512)), new worlds start at a safe place ([WYU #358](https://github.com/DaveBeusing/wyu/pull/358)). The first flight after a fresh build held the image for 1600 ms on the reference laptop, a repeat for at most 67 ms. With shared cloud pipelines ([#513](https://github.com/DaveBeusing/Groundwork/pull/513), [#517](https://github.com/DaveBeusing/Groundwork/pull/517)) the largest gap of four flights is 85 to 97 ms, the first one included. Falling into a cave gives 4 to 7 instead of 12 to 16 gaps above 40 ms ([WYU #423](https://github.com/DaveBeusing/wyu/pull/423)). Work for the next window can start from published ground ([#531](https://github.com/DaveBeusing/Groundwork/pull/531)), and players can be moved anywhere on a planet ([#523](https://github.com/DaveBeusing/Groundwork/pull/523), [#530](https://github.com/DaveBeusing/Groundwork/pull/530)). Two hours of simulated play in each of two worlds lose no material and no save ([WYU #419](https://github.com/DaveBeusing/wyu/pull/419)). The shorter walking pause was **not adopted**: 44.8 against 44.9 ms in one of two walks ([WYU #391](https://github.com/DaveBeusing/wyu/pull/391)). Precompiled client code was **not adopted** either: 17.6 of the required 20 ms ([WYU #397](https://github.com/DaveBeusing/wyu/pull/397)). | Cause of the Orbit timing failures, which needs a capture with administrator rights. Walking in the installed game. Stop of the ground renderer on a first flight, 48 to 65 ms; [#521](https://github.com/DaveBeusing/Groundwork/pull/521) brings it from 52.9 to 25.6 ms and is in review. One pause of 0.7 to 0.8 s while falling into a cave; [#542](https://github.com/DaveBeusing/Groundwork/pull/542) is in review. Physical display **NOT RUN**, no equipment. |
| R2 Biomes, weather, fog | Biome costs on the reference laptop: a first run with five flights per mode **FAILED** two of the +10 % limits, the predeclared repeat with 30 flights **PASSED** all four. 0 biome queries in 2,198 camera-only frames ([results](https://github.com/DaveBeusing/wyu/blob/master/docs/wp13-biomes.md)). Two-seed weather Continue ([WYU #298](https://github.com/DaveBeusing/wyu/pull/298)). The owner accepted laptop and one seed for the biomes. Engine rain pass ([#504](https://github.com/DaveBeusing/Groundwork/pull/504)) and opt-in rain to hear and see ([WYU #370](https://github.com/DaveBeusing/wyu/pull/370), [WYU #409](https://github.com/DaveBeusing/wyu/pull/409)). Whole frames take 4.77 to 4.80 ms with and 4.75 to 4.77 ms without a shower, reference laptop. | GPU time of the rain pass alone against its limits of 0.3 and 0.5 ms, **NOT RUN** ([#503](https://github.com/DaveBeusing/Groundwork/issues/503)). Fog GPU frame limits for [#111](https://github.com/DaveBeusing/Groundwork/issues/111). |
| R3 Materials | Mip retirement and mixed admission ([#440](https://github.com/DaveBeusing/Groundwork/pull/440), [#442](https://github.com/DaveBeusing/Groundwork/pull/442)), 1080p color and depth archives ([WYU #295](https://github.com/DaveBeusing/wyu/pull/295), [WYU #300](https://github.com/DaveBeusing/wyu/pull/300)), textured rocks and scree ([WYU #342](https://github.com/DaveBeusing/wyu/pull/342)), opt-in gravel ground ([WYU #348](https://github.com/DaveBeusing/wyu/pull/348)). Opt-in grain for untextured terrain ([#536](https://github.com/DaveBeusing/Groundwork/pull/536)): whole frames cost about 0.06 ms more on the ground and 0.2 ms more in front of a cave wall. | Paired PBR off/on comparison, common pressure fixture, image review of the new textures. Grain against its limit of 0.15 ms for each terrain pass, **NOT RUN**. |
| R4 Shadows | All absolute limits **PASSED** on the accepted replacement reference computer. Terrain shadows are the default ([WYU #325](https://github.com/DaveBeusing/wyu/pull/325), [results](https://github.com/DaveBeusing/wyu/blob/master/docs/wp15-sunlight.md)). The November cost of 1.9 to 2.2 ms did not recur, cause unknown. The owner removed the relative GPU limits on 29 December ([#463](https://github.com/DaveBeusing/Groundwork/pull/463)). Props can cast shadows on the terrain, off by default ([#519](https://github.com/DaveBeusing/Groundwork/pull/519)). | An image check of the fix for shadow ribs on steep shapes ([#480](https://github.com/DaveBeusing/Groundwork/pull/480)) and its GPU cost. GPU and CPU time of prop shadows: the first hardware comparison stopped on a fault of the test, now fixed ([#538](https://github.com/DaveBeusing/Groundwork/pull/538)), and has not been repeated. |
| R5 Sky and volumetrics | Cloud layers from ground to orbit ([WYU #306](https://github.com/DaveBeusing/wyu/pull/306)), noise textures cut the cloud pass by 44 % by day and 28 % at night ([measured](https://github.com/DaveBeusing/Groundwork/issues/191#issuecomment-8221411121)), nebulae in the opt-in catalogue night sky ([WYU #336](https://github.com/DaveBeusing/wyu/pull/336)), dawn mist ([WYU #301](https://github.com/DaveBeusing/wyu/pull/301)), distant hills ([WYU #330](https://github.com/DaveBeusing/wyu/pull/330)), effects in the settings menu ([WYU #343](https://github.com/DaveBeusing/wyu/pull/343)). Night sky, clouds, aurora, ground fog and hills stay opt-in. Trees on distant hills ([WYU #349](https://github.com/DaveBeusing/wyu/pull/349)), full display resolution ([WYU #377](https://github.com/DaveBeusing/wyu/pull/377)), globe held until the ground is ready: five landings on the reference laptop without a frame lacking ground, **PASSED** ([WYU #369](https://github.com/DaveBeusing/wyu/pull/369)). Single clouds at a quarter of the resolution save 81 % of the frame time as measured, the goal was 60 %, **PASSED** ([measured](https://github.com/DaveBeusing/Groundwork/issues/191#issuecomment-8239964506), [WYU #402](https://github.com/DaveBeusing/wyu/pull/402)). Clouds and aurora stay in flight ([WYU #382](https://github.com/DaveBeusing/wyu/pull/382)), the weather of the landing pad holds during an orbit ([WYU #398](https://github.com/DaveBeusing/wyu/pull/398)) and the globe shows the hills of the ground ([WYU #403](https://github.com/DaveBeusing/wyu/pull/403)). | Proposed 0.75 ms cloud target: the pass takes 3.93 ms by day at a reduced GPU clock. Fog and hills GPU time, visual approval, combined matrix. Cloud layers over the globe ([#524](https://github.com/DaveBeusing/Groundwork/pull/524)): the first version **FAILED** its limits, whole pass 11 to 16 % slower on the ground and below the clouds ([measured](https://github.com/DaveBeusing/Groundwork/issues/191#issuecomment-8243797972)); a correction is in review and not measured. Drawing a maximized window of 5120x2054 in full resolution costs 16.8 to 16.9 ms on the ground and 36.8 ms in flight (GPU median, reference laptop), against 6.3 and 11.8 to 11.9 ms today, so the limit of 1920x1080 scene pixels stays. Drawing only the world sharper **FAILED** its limit of 2 ms on the ground (12.5 against 6.3 ms). |
| R6 Props | Packed selection **PASSED** the 500 µs CPU gate with a p99 of 78 to 107 µs in 15 of 15 runs ([measured](https://github.com/DaveBeusing/Groundwork/issues/114#issuecomment-8188048239)) and is the default ([#470](https://github.com/DaveBeusing/Groundwork/pull/470)). Edit, Continue and LOD tests ([WYU #304](https://github.com/DaveBeusing/wyu/pull/304)). By default, trees and rocks are solid ([WYU #393](https://github.com/DaveBeusing/wyu/pull/393), owner decision) and plants and stones fade in and out ([WYU #388](https://github.com/DaveBeusing/wyu/pull/388)); both **PASSED** in the game check, and a landing over dense forest needs at most 86 draws. Natural grass, trees and stones ([WYU #422](https://github.com/DaveBeusing/wyu/pull/422)) take 12.50 to 12.76 against 12.43 to 12.55 ms for a frame in the open valley. | Single frames of 1.2 to 2.9 ms with unknown cause. Native edit evidence, streaming phases, GPU time of the new textures. Smooth cones in the tree crowns, replacement in review ([WYU #429](https://github.com/DaveBeusing/wyu/pull/429)). |
| R7 Connected relief | V3 bricks generate about three times as fast in the container ([#468](https://github.com/DaveBeusing/Groundwork/pull/468)). Serial limits **PASSED**, accepted by the owner ([measured](https://github.com/DaveBeusing/Groundwork/issues/115#issuecomment-8188963751)). Installed route with three seeds and Continue **PASSED** ([measured](https://github.com/DaveBeusing/Groundwork/issues/115#issuecomment-8172002588)). Players climb out from any depth ([WYU #338](https://github.com/DaveBeusing/wyu/pull/338)). Cave worlds have a sun and a head lamp ([WYU #421](https://github.com/DaveBeusing/wyu/pull/421)) for about 0.01 ms GPU time. | Walked sealed-chamber route, visual transects, frame and memory limits in the game. Owner review of the cave light. Closed cave mouths in 4.7 % of 1,000 tested seeds ([WYU #430](https://github.com/DaveBeusing/wyu/issues/430)). |
| R8 Audio | Recovery after a changed default device ([#441](https://github.com/DaveBeusing/Groundwork/pull/441)). Sounds for edits, building, relief caves and cave steps ([WYU #345](https://github.com/DaveBeusing/wyu/pull/345)) and for steps ([WYU #371](https://github.com/DaveBeusing/wyu/pull/371)). Sound output runs in the cave without a device error or refused sound, **PASSED** on the reference laptop. | Physical unplug, installed listening, mute and game load. |
| R9 Feedback | Rejected edits tell the player to step back ([WYU #389](https://github.com/DaveBeusing/wyu/pull/389)), window size across display scales ([#510](https://github.com/DaveBeusing/Groundwork/pull/510)). At 150 % the game draws every pixel of its window, **PASSED** ([WYU #377](https://github.com/DaveBeusing/wyu/pull/377)). F10 saves and leaves without the window menu ([#515](https://github.com/DaveBeusing/Groundwork/pull/515)), **PASSED** with 14 of 14 desktop tests. | Running client at 100, 125 and 200 % DPI. Closing the window during a world step is fixed ([WYU #418](https://github.com/DaveBeusing/wyu/pull/418)), its repeat in the game **NOT RUN**. |
| Process | Test runs without background collections ([#474](https://github.com/DaveBeusing/Groundwork/pull/474)), three frame-gate scenarios at a time ([WYU #344](https://github.com/DaveBeusing/wyu/pull/344)). With parallel CI and reused shaders ([#511](https://github.com/DaveBeusing/Groundwork/pull/511)), runs are 32 % faster on master (8 runs) and 23 % on pull requests (5 runs); the target was 25 % ([measured](https://github.com/DaveBeusing/Groundwork/issues/335#issuecomment-8237642302)). | More pull request runs for a firm figure. |
| Game systems | Autosave ([WYU #353](https://github.com/DaveBeusing/wyu/pull/353)), scanner, home beacon and waypoints ([WYU #356](https://github.com/DaveBeusing/wyu/pull/356), [WYU #357](https://github.com/DaveBeusing/wyu/pull/357), [WYU #362](https://github.com/DaveBeusing/wyu/pull/362)), power supply with coal in new worlds ([WYU #364](https://github.com/DaveBeusing/wyu/pull/364), [WYU #373](https://github.com/DaveBeusing/wyu/pull/373), [WYU #392](https://github.com/DaveBeusing/wyu/pull/392)), stone as building material ([WYU #387](https://github.com/DaveBeusing/wyu/pull/387)), key choice ([WYU #379](https://github.com/DaveBeusing/wyu/pull/379)), borderless full screen ([WYU #384](https://github.com/DaveBeusing/wyu/pull/384)). Copy, delete and restore worlds ([WYU #395](https://github.com/DaveBeusing/wyu/pull/395), [WYU #399](https://github.com/DaveBeusing/wyu/pull/399)). Workbench with chests, a scanner module and a dig module ([WYU #401](https://github.com/DaveBeusing/wyu/pull/401), [WYU #404](https://github.com/DaveBeusing/wyu/pull/404), [WYU #415](https://github.com/DaveBeusing/wyu/pull/415)). Rules without use in the game yet: health and warmth ([WYU #406](https://github.com/DaveBeusing/wyu/pull/406)), swimming ([WYU #424](https://github.com/DaveBeusing/wyu/pull/424)). In the game check on the reference laptop **PASSED**: waypoints, smelter on coal, stone with Continue, key choice, full screen and back. | Coal seams: the check **FAILED** at the teleport into the cave, fixed in [#530](https://github.com/DaveBeusing/Groundwork/pull/530), needs the next package. Workbench and modules in the game **NOT RUN** ([WYU #400](https://github.com/DaveBeusing/wyu/issues/400)). Return after death ([WYU #425](https://github.com/DaveBeusing/wyu/pull/425), in review). |
| Landscape | Generator with continents, sea basins and mountains ([#529](https://github.com/DaveBeusing/Groundwork/pull/529)) and rivers that run to the sea ([#537](https://github.com/DaveBeusing/Groundwork/pull/537)), sea surface ([#532](https://github.com/DaveBeusing/Groundwork/pull/532)), snowfall ([#533](https://github.com/DaveBeusing/Groundwork/pull/533)), movement in water ([#535](https://github.com/DaveBeusing/Groundwork/pull/535)), climate zones ([WYU #417](https://github.com/DaveBeusing/wyu/pull/417)). No world uses them yet. | An engine package with these parts, then the new world ([WYU #411](https://github.com/DaveBeusing/wyu/issues/411)). Mountain lakes ([#539](https://github.com/DaveBeusing/Groundwork/pull/539), in review). GPU time of sea and snow and every check in the game, **NOT RUN**. |

The shared game check was repeated on the reference laptop with WYU `357f884` and package `0.1.0-dev.52841082302.1`: 42 of 44 checks **PASSED**, 2 **FAILED**. Coal failed at a teleport ([#530](https://github.com/DaveBeusing/Groundwork/pull/530)), one run failed when its window closed ([WYU #418](https://github.com/DaveBeusing/wyu/pull/418)). Both fixes are on master, their repeat is **NOT RUN**. These runs are diagnostic, not a qualification.

Next: the measurements for [#524](https://github.com/DaveBeusing/Groundwork/pull/524), [#540](https://github.com/DaveBeusing/Groundwork/pull/540) and the prop shadows, then an engine package with the landscape parts, then coal, closing and the cave fall again, and the owner's review in the game.

### Current milestone scope

| ID | Outcome | Active issues | Deferred (kept open) | Conditional (kept open) |
| --- | --- | --- | --- | --- |
| M01 | Stabilization & Qualification | GW [#329](https://github.com/DaveBeusing/Groundwork/issues/329), [#190](https://github.com/DaveBeusing/Groundwork/issues/190); WYU [#114](https://github.com/DaveBeusing/wyu/issues/114), [#42](https://github.com/DaveBeusing/wyu/issues/42), [#80](https://github.com/DaveBeusing/wyu/issues/80) | GW —; WYU — | GW —; WYU — |
| M02 | Runtime Performance & Instancing | GW [#114](https://github.com/DaveBeusing/Groundwork/issues/114); WYU [#44](https://github.com/DaveBeusing/wyu/issues/44) | GW —; WYU [#121](https://github.com/DaveBeusing/wyu/issues/121) | GW —; WYU — |
| M03 | Planetary Geometry & Scalability | GW —; WYU — | GW [#218](https://github.com/DaveBeusing/Groundwork/issues/218), [#227](https://github.com/DaveBeusing/Groundwork/issues/227), [#341](https://github.com/DaveBeusing/Groundwork/issues/341); WYU [#115](https://github.com/DaveBeusing/wyu/issues/115) | GW [#340](https://github.com/DaveBeusing/Groundwork/issues/340); WYU — |
| M04 | Advanced Materials & Lighting | GW [#111](https://github.com/DaveBeusing/Groundwork/issues/111), [#161](https://github.com/DaveBeusing/Groundwork/issues/161), [#162](https://github.com/DaveBeusing/Groundwork/issues/162), [#189](https://github.com/DaveBeusing/Groundwork/issues/189); WYU [#41](https://github.com/DaveBeusing/wyu/issues/41), [#79](https://github.com/DaveBeusing/wyu/issues/79) | GW —; WYU — | GW [#215](https://github.com/DaveBeusing/Groundwork/issues/215); WYU — |
| M05 | Unified Volumetric Rendering | GW [#191](https://github.com/DaveBeusing/Groundwork/issues/191); WYU [#67](https://github.com/DaveBeusing/wyu/issues/67), [#81](https://github.com/DaveBeusing/wyu/issues/81), [#82](https://github.com/DaveBeusing/wyu/issues/82) | GW —; WYU — | GW —; WYU — |
| M06 | Simulation & Physics | GW [#115](https://github.com/DaveBeusing/Groundwork/issues/115); WYU [#45](https://github.com/DaveBeusing/wyu/issues/45) | GW —; WYU — | GW —; WYU — |
| M07 | Gameplay Infrastructure | GW [#217](https://github.com/DaveBeusing/Groundwork/issues/217); WYU [#113](https://github.com/DaveBeusing/wyu/issues/113), [#74](https://github.com/DaveBeusing/wyu/issues/74) | GW —; WYU — | GW —; WYU — |
| M08 | Integrated Engine & Game Release | GW [#210](https://github.com/DaveBeusing/Groundwork/issues/210); WYU — | GW —; WYU — | GW —; WYU — |
| Cross-cutting | RBLD process effectiveness | GW [#335](https://github.com/DaveBeusing/Groundwork/issues/335) | — | — |

The M02 and M03 GitHub milestones retain their existing IDs/assignments; their intended names are shown above. The synchronization table in the historical planning section uses the renamed titles to avoid creating duplicate milestones. Rename the existing milestones in place; do not close, reassign or create replacement milestones. The historical assignment list includes closed issues for traceability. Deferred/conditional issues are excluded from the active critical path and effort, not silently closed or declared accepted. For formal milestone closure, retain the applicable GitHub and technical acceptance requirements; explicit disposition is not a pass.

### Delivery sequence and dependencies

1. **Core stabilization (M01):** complete fixed-group Orbit, Walking and the outstanding R09/sky acceptance. Share optical/aurora evidence with M05. 
2. **Materials and biomes (M04):** finish PBR/mip residency and biome/weather reference scope; prerequisites of qualified IBL are unchanged.
3. **Lighting (M04):** diagnose the measured terrain-shadow cost (not assumed cascade cost) and qualify the original limits.
4. **Atmosphere and composition (M04/M05):** complete sky/aurora/cloud/mist and final art direction; preserve optical opt-in/default decisions.
5. **Measured scalability (M02/M03):** improve WP16 against demonstrated bottlenecks; use the fastest qualified path. E0–E3 GPU-driven route remains NO-GO ([#226](https://github.com/DaveBeusing/Groundwork/issues/226)); no mandatory GPU-driven implementation, no restart without new evidence and a materially different bounded hypothesis. Fixed-group qualification and original adaptive/meshlet/instancing start gates remain prerequisites if those experiments are ever admitted. [#340](https://github.com/DaveBeusing/Groundwork/issues/340) portable oracle may be assessed from retained evidence; native ray needs explicit exact-profile admission. [#215](https://github.com/DaveBeusing/Groundwork/issues/215) awaits qualified PBR/mip/sky/cooker and proposed target confirmation. [#341](https://github.com/DaveBeusing/Groundwork/issues/341) awaits a concrete workload/budget.
6. **Simulation/gameplay (M06/M07):** parallel independent authorized Landforms, Audio and UI work; coordinate shared files, one package-pin owner and exclusive reference-machine windows. WYU [#74](https://github.com/DaveBeusing/wyu/issues/74) is the first potential closure after actual 100/125/200% Windows running-client DPI acceptance; 150% and 96 native GDI cases already passed. No immediate closures.
7. **Integrated qualification (M08):** all agreed active outcomes plus applicable V3 release/production gates, exact installed candidate and independent review. No blanket qualification from preview merges or deferred research.

### Reference evidence checkpoint (scope, not blanket qualification)

- R09: [WYU #42](https://github.com/DaveBeusing/wyu/issues/42) 21 Dec installed package `0.1.0-dev.50838161282.1`, WYU `85618af`, 215 payload hashes: 72/72 gate rows <50 ms, max 6.08 ms. Historical failures retained; pressure/composition, preparation/full-frame GPU and physical display remain separate. GW #211 closed for its scoped cold-generation proof.
- Fixed Orbit: [WYU #114](https://github.com/DaveBeusing/wyu/issues/114) C-Horizon Orbit phase triangles −83.2%; CPU p95/p99 ratio .999/1.013, GPU .892/.837; [WYU #250](https://github.com/DaveBeusing/wyu/pull/250) retained replay 19,245 Known, 0 Unknown/mismatches across five captures (360 Unknown resolved). No new native timing from replay; arm B, full phases, quality, bytes, upload, handoff and display still open. No automatic SceneColor certification.
- Walking: GW #383/#388 ExactSlide; [WYU #264](https://github.com/DaveBeusing/wyu/pull/264) 3,574 unanswered steps → 0 across 57 eligible seeds, three excluded by previous clearance check. Complete native terrain/contact/edit/rebase/coverage.
- WP16: [GW #114](https://github.com/DaveBeusing/Groundwork/issues/114) CPU 1.7865 ms vs 0.5 ms; #413 compact attempt p99 1.288→.928 ms, below experiment's required 60% decrease; remain opt-in. No repetition without a different hypothesis.
- Shadows: [GW #113](https://github.com/DaveBeusing/Groundwork/issues/113) 26 Dec measured added terrain GPU p95 2.242/1.936/1.941 ms vs 1.5 ms, p99 up to 3.834 vs 2.0 ms; cascade p95 ≤.17 ms each. Diagnose clock/lookup cost before further implementation.
- [WYU #270](https://github.com/DaveBeusing/wyu/pull/270) approved scene-color default on 27 Dec, exact candidate 7b926d9/package 0.1.0-dev.52009197782.1; output pass p50 +.05–.07 ms and six WP18 gate runs passed. Clouds, aurora and ground fog stay opt-in. Combined p50 diagnostics are not individual budget or Orbit proof.
- Native audio: [GW #217](https://github.com/DaveBeusing/Groundwork/issues/217) device smoke zero empty wakes in six runs, max fill p99 0.8% of period; #432/#437 offline recovery controls. Physical disconnect/suspend/reopen and game load remain.
- Detailed remaining acceptance and evidence references are in the dated 27 December checkpoints of each of the 36 issues. Original criteria remain binding.

### Shared reference packages and remaining effort

One owner records each shared proof in its existing issue/PR with links from paired issues. These R1–R10 identifiers are coordination labels, not replacement tests or acceptance criteria. Reuse scoped proof only if source/transitive dependencies, exact package where required, fixture, protocol and environment permit; otherwise run affected scope. No repeat of compatible R09, installer lifecycle, WP18, Oracle replay, portable tests, or GDI proof without relevant changed inputs or decision need. Native physical display is distinct from Present. V0–V3 and existing review/check requirements remain binding. No extra production code, package-pin change or native admission follows from this planning approval.

| Package | Evidence lead / consumers | Remaining work | Development/analysis h | Validation h |
| --- | --- | --- | ---: | ---: |
| R1 | WYU #114/#42; GW #329 | Fixed group, native walking, R09 residual; coordinate R5 sky | 5–10 | 6–12 |
| R2 | WYU #40/#41; GW #110/#111 | Biome/weather/fog reference and resource limits | 2–4 | 4–7 |
| R3 | GW #161/#162; WYU consumer | PBR/mips mixed pressure, bindings, image and native timing | 4–8 | 5–9 |
| R4 | GW #113; WYU #43 | Shadow terrain cost, full matched native gate | 4–10 | 3–6 |
| R5 | WYU #67/#79/#80/#81/#82/#42; GW #189/#190/#191 | Sky, aurora, clouds, mist and combined visual/performance | 10–22 | 8–15 |
| R6 | GW #114; WYU #44 | WP16 CPU bottleneck, assets and stress budget | 8–18 | 5–9 |
| R7 | WYU #45; GW #115 | Connected Relief route, fixtures and budgets | 2–5 | 3–6 |
| R8 | GW #217; WYU #113 | Physical audio lifecycle, game load and positioning | 2–4 | 2–4 |
| R9 | WYU #74 | Running-client DPI, not GPU performance | 0–2 | 1–2 |
| R10 | GW #210; WYU integration | Applicable final integrated V3 qualification | 2–4 | 4–8 |
| Governance | GW #335/#210 | Portable evidence disposition, process comparison and issue tracking | 3–5 | included above |
| **Active total** | | | **42–92** | **41–78** |

**83–170 h remaining active work**, midpoint about 127 h; three coordinated streams may yield approximately 35–75 active elapsed hours contingent on hardware access and performance results. These are planning estimates, not measured durations, and do not estimate the completed commercial game or token savings. Conditional IBL adds 12–24 h and native ray experiment 8–16 h only if separately admitted; other deferred research is not estimated. Older historical 606 h baseline is not comparable scope. No new gates or quotas.

## Historical master checkpoint · 17 December 2026

Source baseline: [`9802cec`](https://github.com/DaveBeusing/Groundwork/commit/9802cecf2521d2472bbb9851c2c8a55a0a1cb7b0), verified through the repository API. `master` exists and is both the default and integration target for `origin` (`DaveBeusing/Groundwork`). This checkpoint updates implementation status; the eight-milestone plan, original estimates, dependencies and historical evidence below remain attached to their dated scope. It grants no new activation or qualification.

| Track | Integrated on master | Next decision or remaining acceptance |
| --- | --- | --- |
| M01 — Reference recovery and walking | Charged walking recovery and the query-end contact fix ([#373](https://github.com/DaveBeusing/Groundwork/pull/373)) | [#211](https://github.com/DaveBeusing/Groundwork/issues/211), [#212](https://github.com/DaveBeusing/Groundwork/issues/212) and [#329](https://github.com/DaveBeusing/Groundwork/issues/329) remain open. Preview integration does not satisfy full installed walking, R09 or fixed-reference gates. |
| M02 — GPU-driven experiments | Isolated E0–E3 implementation and bounded native evidence | [E2](validation/e2-bin-local-2026-12-15/Report.md) and [E3](validation/e3-chunk-staging-2026-12-15/Report.md) retain production **NO-GO**. E3 improves over E2 but is GPU-slower than direct/output-reuse controls in all eight paired blocks. Preserve the CPU reference/fallback and [#226](https://github.com/DaveBeusing/Groundwork/issues/226) qualification gates. **Disposition · 18 December 2026:** the E0–E3 GPU-driven route is closed as measured **NO-GO**; the CPU path remains the qualified route. [#214](https://github.com/DaveBeusing/Groundwork/issues/214), [#227](https://github.com/DaveBeusing/Groundwork/issues/227), [#218](https://github.com/DaveBeusing/Groundwork/issues/218), [WYU #121](https://github.com/DaveBeusing/wyu/issues/121) and [WYU #115](https://github.com/DaveBeusing/wyu/issues/115) are deferred; a restart needs new evidence and a materially different hypothesis. |
| M03 — Editable terrain scalability | Opt-in [committed-base reuse](../src/Groundwork.Voxels/VolumeEdits.md), portable density/ray work and [one rendered edit observation](architecture/volume-rendered-edit-observation.md) | [#339](https://github.com/DaveBeusing/Groundwork/issues/339) is closed, but the portable CPU screen and one WARP observation do not establish its combined CPU/upload target: uploads remain whole-window. [#338](https://github.com/DaveBeusing/Groundwork/issues/338) and [#340](https://github.com/DaveBeusing/Groundwork/issues/340) remain open; the portable oracle grants no native-ray permission. [#341](https://github.com/DaveBeusing/Groundwork/issues/341) stays conditional. |
| M05 — Foreground optical composition | Authenticated foreground transport, prepared terrain-relative fog ([#372](https://github.com/DaveBeusing/Groundwork/pull/372)) and grazing-coverage safeguards ([#374](https://github.com/DaveBeusing/Groundwork/pull/374)) | [#191](https://github.com/DaveBeusing/Groundwork/issues/191) remains open. [#192](https://github.com/DaveBeusing/Groundwork/issues/192) is closed; source integration alone does not establish combined playable, reference or default acceptance. |
| M07 — Audio | Twelfth module `Groundwork.Audio`, bounded spatial mixer, Windows WASAPI output lifecycle and persistent output-silence gate | [#217](https://github.com/DaveBeusing/Groundwork/issues/217) remains open. Actual device behavior, callback latency and exact-package playable acceptance remain separate from offline/fake-device checks. |
| Governance | RBLD 2.0 in [AGENTS.md](../AGENTS.md) via [PR #368](https://github.com/DaveBeusing/Groundwork/pull/368) (merged 18 December 2026) | [#335](https://github.com/DaveBeusing/Groundwork/issues/335) retains measurement obligations. |

On 17 December the engine API returned one open PR (#368, merged since) and 25 open issues (first page, limit 100; no truncation). This is an engine inventory, not a refreshed WYU acceptance audit. Closed issue state alone supplies no missing qualification: [#90](https://github.com/DaveBeusing/Groundwork/issues/90) still records reconciliation between its closed state and the published G00 handover. Retain the accepted Q01/Q02 scopes and the limits of their evidence.

Immediate priorities remain M01 reference/playable acceptance, the recorded GPU GO/NO-GO dispositions, and scoped consumer/feature qualification. Meshlets and adaptive LOD keep their predecessor and measured-need gates. No new performance target, delivery date or estimate follows from this checkpoint.

WP01 through WP10 established the Windows single-player alpha. WYU's
long-term goal is first-person survival and exploration on procedural,
destructible planets, with modular construction and travel from the
surface to orbit. See the [WYU product vision](https://github.com/DaveBeusing/wyu/blob/master/docs/World_Vision_Consolidated.md).


The [current gameplay rules](https://github.com/DaveBeusing/wyu/blob/master/docs/World_Vision_Consolidated.md#current-decisions-and-precedence) and [approved decisions](https://github.com/DaveBeusing/wyu/blob/master/docs/World_Vision_Consolidated.md#approved-decisions) guide the game-facing backlog. [WYU #71](https://github.com/DaveBeusing/wyu/issues/71) reconciles these rules with the energy and physics foundations before [inventory #75](https://github.com/DaveBeusing/wyu/issues/75) and [construction #76](https://github.com/DaveBeusing/wyu/issues/76). These are design inputs. Implementation and acceptance remain attached to their work packages.

Groundwork owns reusable simulation, world and mesh data, rendering and
resource management. WYU owns rules, content, controls and the user interface.
WYU integrates through exact versions of independently packaged Groundwork
modules. See [repository boundaries](adr/ADR-0001-repository-boundaries.md)
and [package provenance](adr/ADR-0006-packaging-release.md).

## Historical cross-repository delivery planning baseline (11 December 2026)

The 27 December active plan above supersedes this historical sequence and estimate. The two renamed milestone titles in the synchronization table retain their IDs; the remaining entries are historical.

This owner-approved planning baseline coordinates the 43 open issues (23 Groundwork, 20 WYU) in eight functional milestones. It supersedes earlier delivery-wave **planning order**, not historical acceptance evidence, technical dependencies, runtime start permissions, release gates or scope. The previous WP milestone and historical triage sections remain below for traceability. The single coordination tracker is [Groundwork #210](https://github.com/DaveBeusing/Groundwork/issues/210). Use the [performance-first contract](architecture/performance-first-consolidation.md) and [development governance](../AGENTS.md). Repository ownership remains unchanged; do not encode roadmap milestone IDs in runtime code.

### Milestones and primary issue assignment

| Milestone | Priority | Groundwork issues | WYU issues | Estimated hours | Illustrative days |
| --- | --- | --- | --- | ---: | --- |
| M01 · Stabilization & Qualification | P0 | [#211](https://github.com/DaveBeusing/Groundwork/issues/211), [#212](https://github.com/DaveBeusing/Groundwork/issues/212), [#190](https://github.com/DaveBeusing/Groundwork/issues/190) | [#42](https://github.com/DaveBeusing/wyu/issues/42), [#114](https://github.com/DaveBeusing/wyu/issues/114), [#80](https://github.com/DaveBeusing/wyu/issues/80) | 64 | 1–5 |
| M02 · Runtime Performance & Instancing | P0 | [#226](https://github.com/DaveBeusing/Groundwork/issues/226), [#114](https://github.com/DaveBeusing/Groundwork/issues/114), [#214](https://github.com/DaveBeusing/Groundwork/issues/214) | [#121](https://github.com/DaveBeusing/wyu/issues/121), [#44](https://github.com/DaveBeusing/wyu/issues/44) | 86 | 2–10 |
| M03 · Planetary Geometry & Scalability | P1 | [#227](https://github.com/DaveBeusing/Groundwork/issues/227), [#218](https://github.com/DaveBeusing/Groundwork/issues/218), [#338](https://github.com/DaveBeusing/Groundwork/issues/338), [#339](https://github.com/DaveBeusing/Groundwork/issues/339), [#340](https://github.com/DaveBeusing/Groundwork/issues/340), [#341](https://github.com/DaveBeusing/Groundwork/issues/341) | [#115](https://github.com/DaveBeusing/wyu/issues/115) | 80 | 9–16 |
| M04 · Advanced Materials & Lighting | P1 | [#110](https://github.com/DaveBeusing/Groundwork/issues/110), [#111](https://github.com/DaveBeusing/Groundwork/issues/111), [#113](https://github.com/DaveBeusing/Groundwork/issues/113), [#161](https://github.com/DaveBeusing/Groundwork/issues/161), [#162](https://github.com/DaveBeusing/Groundwork/issues/162), [#215](https://github.com/DaveBeusing/Groundwork/issues/215), [#189](https://github.com/DaveBeusing/Groundwork/issues/189) | [#40](https://github.com/DaveBeusing/wyu/issues/40), [#41](https://github.com/DaveBeusing/wyu/issues/41), [#43](https://github.com/DaveBeusing/wyu/issues/43), [#79](https://github.com/DaveBeusing/wyu/issues/79) | 84 | 2–14 |
| M05 · Unified Volumetric Rendering | P1 | [#191](https://github.com/DaveBeusing/Groundwork/issues/191), [#192](https://github.com/DaveBeusing/Groundwork/issues/192) | [#81](https://github.com/DaveBeusing/wyu/issues/81), [#82](https://github.com/DaveBeusing/wyu/issues/82), [#67](https://github.com/DaveBeusing/wyu/issues/67) | 104 | 4–16 |
| M06 · Simulation & Physics | P1 | [#115](https://github.com/DaveBeusing/Groundwork/issues/115), [#116](https://github.com/DaveBeusing/Groundwork/issues/116), [#187](https://github.com/DaveBeusing/Groundwork/issues/187), [#216](https://github.com/DaveBeusing/Groundwork/issues/216) | [#45](https://github.com/DaveBeusing/wyu/issues/45), [#46](https://github.com/DaveBeusing/wyu/issues/46) | 56 | 1–7 |
| M07 · Gameplay Infrastructure | P2 | [#217](https://github.com/DaveBeusing/Groundwork/issues/217) | [#113](https://github.com/DaveBeusing/wyu/issues/113), [#111](https://github.com/DaveBeusing/wyu/issues/111), [#72](https://github.com/DaveBeusing/wyu/issues/72), [#74](https://github.com/DaveBeusing/wyu/issues/74), [#77](https://github.com/DaveBeusing/wyu/issues/77) | 71 | 6–16 |
| M08 · Integrated Engine & Game Release | P0 | [#210](https://github.com/DaveBeusing/Groundwork/issues/210) | — | 61 | 16–19 |
| **Original planning baseline** | | **23** | **20** | **606** | **19** |

Four additional scoped research issues (#338–#341) are assigned to M03 as of 14 December 2026. The issue columns include these extensions; the original effort estimates and totals remain historical and exclude this unestimated work. Each original open issue has exactly one primary milestone; linked work can contribute to others. WYU #121 is assigned to M02 and its meshlet scope also contributes to M03. M08 is coordinated through Groundwork #210; no duplicate WYU tracking issue is needed. Native GitHub milestones are repository-local; the identical titles in both repositories represent the same cross-repository milestone. Use [the milestone synchronization script](../scripts/Sync-RoadmapMilestones.ps1) to create and assign them (dry run unless `-Apply`); the table is authoritative even when the native metadata has not yet been synchronized.

### Outcomes and acceptance

#### M01 · Stabilization & Qualification

**Scope:** Resolve R09 and fixed-orbit reference gates; deliver playable Aurora. Native experimental start requires explicit ADR-0012 admission.

**Completion:** R09 and fixed-orbit applicable gates pass; visible playable Aurora with actual interaction and current-world coverage; remaining failures explicitly retained.

#### M02 · GPU-Driven Runtime

**Scope:** Shared GPU Scene, compute visibility, indexed indirect submission, prop optimization and qualified path choice. WYU #121 also supports M03.

**Completion:** Separate compute-only and indirect comparisons; existing CPU fallback and custody; existing WP16 limits; documented measured GO/NO-GO. No activation without applicable gates.

#### M03 · Planetary Geometry Scalability

**Scope:** Meshlet evaluation and adaptive cube-sphere LOD, error/coverage/seams/residency.

**Completion:** Predecessor decisions recorded; measured benefit and existing geometry/coverage/quality limits, or documented no-go retaining fastest qualified predecessor.

#### M03 extension · Editable volumetric scalability (14 December 2026)

The owner requested implementation of the roadmap extensions following the investigation of [direct voxel rendering](https://www.youtube.com/watch?v=UZ0Gs95shx0). The demonstration motivates hypotheses, not Groundwork performance or qualification evidence. The source baseline for the investigation was `84c712bbb768c8610ec434e53d5663743c3f6ab8`. Use the existing [ADR-0012](adr/ADR-0012-gpu-driven-planetary-terrain.md), [RBLD policy](../AGENTS.md) and [edit publication contract](../src/Groundwork.Voxels/VolumeEdits.md).

| Work | Priority | Execution and decision |
| --- | --- | --- |
| [#338](https://github.com/DaveBeusing/Groundwork/issues/338) · Hierarchical density bounds | P1 | Portable comparison against #211 baseline; conservative bounds, exact fallback and revision-aware invalidation; no duplicate canonical storage. |
| [#339](https://github.com/DaveBeusing/Groundwork/issues/339) · Local edit reuse | P1 | Profile and prototype affected-region reuse independently; retain full-window fallback and coherent terrain/collision publication. |
| [#340](https://github.com/DaveBeusing/Groundwork/issues/340) · Direct voxel traversal | P2 | Portable oracle and isolated design can proceed; use #338 metadata contract when available. Native execution requires a separately approved exact profile. Existing #226 E0 admission does not transfer. |
| [#341](https://github.com/DaveBeusing/Groundwork/issues/341) · Local microvoxels | P2 | Conditional on a concrete WYU workload, resource budget and predecessor dispositions. Do not globally increase planet resolution. |

The first three work items can be prepared in parallel with separate file/worktree ownership; #340 must not duplicate #338 or #226 native infrastructure. Do not divert capacity from critical reference recovery or protected work. Begin with scoped benchmarks against the existing CPU mesh path; select the fastest qualified path rather than mandating ray traversal. The authoritative density field, collision and persistence remain unchanged by a rendering experiment. A derived GPU cache must use shared scene identity, revision and residency contracts, conservative missing-data handling and existing render-owner custody.

Reuse existing tracks rather than creating duplicate work: #211 retains cold-brick classification/reference obligations; #226 owns GPU scene and indirect infrastructure; #214 owns profiled vegetation/prop work (height-based acceleration is only a conservative candidate, never a substitute for cave/overhang geometry); #116 owns bounded loose-body and aggregate physics (never assume one rigid body per voxel). #227 and #218 retain their existing start gates. Any later microvoxel or aggregate feature needs concrete game requirements.

Screening goals are hypotheses, not new release gates: #338 >=20% fewer relevant visits with net time benefit; #339 >=30% lower edit CPU cost and upload bytes on appropriate local fixtures; #340 >=20% lower end-to-end cost on at least one matched workload. Record p95/p99, memory, image/geometry parity and negative results as applicable. A documented no-go or justified deferral is a valid research disposition. Full qualification remains tied to actual runtime adoption and milestone/release gates; no existing threshold or failed evidence is waived. No new estimate or delivery commitment is assumed before profiling.

#### M04 · Advanced Materials & Lighting

**Scope:** Biome and distance-fog/sky integration, PBR and texture residency, shadows, IBL and catalogue sky.

**Completion:** Feature-specific visual, timing and residency gates; IBL retains existing start conditions; exact verified consumer evidence.

#### M05 · Unified Volumetric Rendering

**Scope:** Shared foreground optical runtime, bounded clouds/fog, vegetation and combined art direction.

**Completion:** Playable cloud/fog and combined composition; bounded resources, actual visuals, no extra terrain requests from visual effects, existing feature gates.

#### M06 · Simulation & Physics

**Scope:** Landforms, serial fleet, aggregate/BEPU qualification; retain successful source integration.

**Completion:** WP18 128 active/1024 sleeping, 1/2 ms p95/p99, <=8 MiB peak, zero warmed allocations/extra terrain requests, protected work and exact consumer evidence; other feature gates unchanged.

#### M07 · Gameplay Infrastructure

**Scope:** Spatial audio, world inspector, catalogue, actionable feedback, bounded settings.

**Completion:** Usable audio/tools/UI, bounded failure behavior, applicable functional tests and actual interactions.

#### M08 · Integrated Engine & Game Release

**Scope:** Combined qualification, exact packages/installer, issue disposition and release candidate.

**Completion:** Integrated playable build; relevant regression, performance, pressure, lifecycle and provenance gates; documented dispositions and no unqualified activation.

### Dependencies and parallel delivery

**Delivery policy update · 15 December 2026:** Apply [Risk-Based Lean Development 2.0 — Outcome & Evidence Driven](../AGENTS.md) across all eight milestones. Favor usable runtime outcomes and actual reference recovery over repeated synthetic experiments. Use existing issue-based GO/NO-GO decisions and explicit bounded experiment budgets; retain the fastest qualified predecessor when no benefit is demonstrated. Coordinate compatible package handoffs through one consumer pin owner and combine related source, tests and minimal evidence in one PR where admission/custody permits. #338–#341 retain their approved research scope and conditions, including documented no-go or justified deferral; no committed outcomes, numerical gates, failed evidence or native admissions are changed. Track CI selection and actual process savings in [Groundwork #335](https://github.com/DaveBeusing/Groundwork/issues/335) and [WYU #178](https://github.com/DaveBeusing/wyu/issues/178), rather than introducing a separate report.

- Critical path: M01 reference qualification → M02 qualified runtime → M03 measured predecessor decisions → M08 integrated acceptance. Since 18 December 2026 M02 holds a recorded GPU-driven NO-GO; the CPU path is the qualified runtime for M03 and M08. Isolated native experiments may precede the fixed reference only after explicit adoption of the proposed #303 amendment and an approved exact experiment profile; merging a proposal is not permission. #214 retains its own measured start gate. Meshlets and adaptive LOD retain separate measured-need and GO/NO-GO decisions.
- M04–M07 independent, already-authorized work may start early. M05 foreground optical changes coordinate shared depth, resource and native owner contracts with M02; no duplicate pipelines. IBL retains its PBR/cooker prerequisites. M08 evidence can be accumulated incrementally.
- Three parallel workstreams: GPU/reference recovery and geometry; simulation, audio/tools/UI and integration; materials, optical effects and visual delivery. Reassign independent work to idle capacity. Coordinate exclusive native benchmarks, shared renderer files and a single consumer package-pin owner. Four-way operation may split GPU implementation from reference recovery; it is not assumed to remove serial dependencies.
- Estimates are planning assumptions, not measured durations or delivery commitments: 606 cumulative work hours, 20% reserve (727.2 hours), three concurrent workers, 16 operating hours/day and 80% effective utilization yield 18.94 operating days; four workers at the same assumptions yield 14.20 days. Actual critical-path and hardware/approval waits may extend this. Day ranges overlap and are illustrative, not resource-leveled deadlines. No fixed milestone due dates.
- Retain ADR-0011, ADR-0012, exact immutable package provenance, all approved numeric limits and known failed evidence. At functional milestones obtain required independent review, relevant full tests and practical playable evidence. Do not close an issue solely because a preview merged; record remaining gates or approved disposition. No speculative new work or mandated optional technology.

### Historical starting checkpoint · 11 December 2026

Groundwork #302 and WYU #161 delivered the serial fleet and 32-body preview; full WP18 performance remains open. Groundwork #303 remains proposed. Groundwork #300/#285 remain open; WYU #158 delivered the separate installed reference identity and WYU #160 adds the scoped additive-edit capture. Groundwork #310 and WYU #159 address the still-blocked playable Aurora. These are starting observations, not live status or acceptance; refresh current heads before work.


### GPU scalability checkpoint — 15 December 2026

The integrated E0 capability is retained with [no observed sampled total
break-even through 96 slots](architecture/native-gpu-e0-profile.md#e0-disposition--15-december-2026).
The [E1 profile](architecture/native-gpu-e1-profile.md) defines matched 96/1,536/24,576-slot
experiments, finite resources/work/time and existing owner/fence custody. The Owner
explicitly approved isolated implementation on 15 December 2026 after proposal
review/CI; native execution retains separate gates and no live-path or WP16/#214
admission follows. [Remaining #285 parts are disposed separately](validation/wp16-group-count-reuse.md#remaining-285-disposition--15-december-2026);
#300/#304 are already integrated, and historical allocation/performance gaps remain.
M01/full fixed-reference qualification is still open; M03 retains its qualified
predecessor/measured-need gates. A documented meshlet NO-GO alone need not block
adaptive LOD when the remaining prerequisites pass.

## Historical WP milestones

Plan new milestones around a usable engine or playable WYU outcome. The [development governance](../AGENTS.md) defines ordinary work and milestone acceptance.

| Milestone | Groundwork delivers | WYU delivers | Acceptance |
| --- | --- | --- | --- |
| WP01 · Runtime foundation (complete) | Windows lifecycle, fixed-step simulation, ECS, jobs, supervision and verified packages | Minimal independently packaged Windows host | [Clean integration handover](handovers/wp01-handover.md) |
| WP02 · D3D12 rendering (complete) | Portable renderer boundary, Windows target lease, D3D12 provider and diagnostics | Opt-in D3D12 cube | [WARP, NVIDIA and native shutdown evidence](handovers/wp02-handover.md) |
| WP03 · Static two-chunk terrain (complete) | Immutable voxel data, seam-aware meshing and a fixed D3D12 mesh pair | Visible terrain composed from two adjacent chunks | [Clean source and package integration on Windows](handovers/wp03-handover.md) |
| WP04 · Editable terrain (complete) | Revision-based rebuild of both neighboring meshes, atomic replacement and safe GPU retirement | Repeatable voxel edit at the existing chunk boundary | [Clean Windows integration handover](handovers/wp04-handover.md) |
| WP05 · Walkable region (complete) | Bounded chunk loading, meshing, unloading and collision queries for active terrain | First-person movement in a small seeded region | [Clean Windows integration handover](handovers/wp05-handover.md) |
| WP06 · Durable world changes (complete) | Versioned storage for seed, generator version and terrain edits, with interrupted-write recovery | Save and resume position, inventory and edited terrain | [Windows handover](handovers/wp06-handover.md) and [format and recovery contract](architecture/wp06-save-recovery-contract.md) |
| WP07 · Playable prototype (complete) | Stable interfaces and diagnostics for the features the game exercises | Explore the landing region, mine stone and assemble a rescue beacon | [Windows handover and playtest outcomes](handovers/wp07-handover.md) and [prototype contract](architecture/wp07-playable-prototype-contract.md) |
| WP08 · Spherical planet (complete) | Planet coordinates, local precision, consistent gravity and terrain detail transitions | Traversable route on a small spherical world | [Clean Windows handover](handovers/wp08-handover.md) and [spherical planet contract](architecture/wp08-spherical-planet-contract.md) |
| WP09 · Surface to orbit (complete) | Local and planetary reference-frame transitions, graded rendering and controlled streaming | Takeoff, orbit and return to a visibly marked, edited landing site | [Windows flight and landing pad handover](handovers/wp09-handover.md) and [surface-to-orbit contract](architecture/wp09-surface-to-orbit-contract.md) |
| WP10 · Windows alpha (accepted) | Stability, diagnostics, package compatibility and reproducible builds | Per-user installer, onboarding, persistent settings, rescue-to-orbit mission, ESC sidebar and F1 performance panel | [Owner acceptance and evidence](handovers/wp10-handover.md), [Windows alpha contract](architecture/wp10-windows-alpha-contract.md) and [UI playtest](https://github.com/DaveBeusing/wyu/pull/26) |

## WP11 – Procedural volumetric planet generation (workstation integration verified)

WP11 deliberately replaces the radial-only fixture with a seed-dependent, sparse three-dimensional planet terrain system. **No compatibility obligation** applies to old planet APIs, alpha save schemas, smoke modes, or fixtures: these can be replaced when it improves the architecture. Old save data must nevertheless be detected as incompatible and preserved rather than silently overwritten. Existing tests can be rewritten, but new deterministic, GPU ownership, crash recovery, precision, and flight/landing tests must prove the replacement.

- **WP11-A:** planet identity, canonical 64-bit addresses, deterministic volumetric density, and sparse brick representation.
- **WP11-B:** seed-dependent landforms, cavity/overhang synthetic fixtures, watertight multi-LOD meshing and chart seams.
- **WP11-C:** bounded generation/meshing jobs, streaming, collision, coherent D3D12 presentation, instrumentation and budgets.
- **WP11-D:** deterministic terrain editing, new save/recovery schema, WYU playable/flight integration for a usable Windows build.

The [WP11 contract](architecture/wp11-procedural-planet-contract.md) was accepted in PR #77. Groundwork generation, streaming, collision, D3D12 and NTFS checkpoints are merged, along with WYU W01–W05. The [workstation handover](handovers/wp11-handover.md) records the clean Windows integration, installer and package provenance. Q01 and Q02 have scoped acceptance. The exact-candidate G00 owner handover remains to be reconciled. The [issue map](wp11-issues.md) records the dependencies and final gates.

## WP12 – Underground geology and caves (installed route verified)

The [WP12 contract](architecture/wp12-underground-geology-contract.md) covers seeded geology, cave streaming, collision and checkpoint recovery. A01, B01 and C01 are merged in Groundwork, and W01 is merged in WYU. The [G00 handover](handovers/wp12-handover.md) records the installed NVIDIA route through descent, ore mining, underground restart and the return to supported surface. WP12 production qualification remains open. The [WP11 Q02 baseline](https://github.com/DaveBeusing/Groundwork/issues/89) records its accepted scope.

## WP13 – Biomes (workstation integration verified)

The [WP13 contract](architecture/wp13-biome-rendering-contract.md) defines canonical near and orbital terrain colors. Groundwork's optional evaluator and WYU's shared biome palette are merged. The [Windows handover](handovers/wp13-handover.md) records both seeds, verified package provenance, flight and regression results, and the remaining qualification evidence. Package E and WP16 consume this integration.

## Package E – Day/night and regional fog (workstation integration verified)

The [Windows handover](handovers/package-e-handover.md) records clean master replays, verified packages, workstation timing evidence and the open reference-system and production qualification.

## Package G – Dynamic sky and atmosphere (workstation integration verified)

The [Windows handover](handovers/package-g-handover.md) records clean master replays for both Far Horizon seeds, handoff pixel checks and the remaining reference-class and production qualification.

## WP15 – Sunlight and terrain shadows (opt-in integration verified)

The [Windows handover](handovers/wp15-opt-in-handover.md) records clean master tests for the opt-in path. Default enablement remains open pending the relative GPU budgets.

## Approved rendering and simulation packages

The issues below are open and track approved scope. Each pair records its acceptance and performance limits. Start the Groundwork work against its listed prerequisites. WYU pins the exact verified Groundwork archive for the integration.

| Package | Groundwork delivers | WYU delivers | Dependencies | Issues |
| --- | --- | --- | --- | --- |
| [Package E · Day/night and regional fog](architecture/package-e-distance-fog-contract.md) | Optional distance fog in the D3D12 terrain pass | Fixed-step day/night cycle, regional fog and Save/Continue | Groundwork fog + B → WYU. | [Groundwork #111](https://github.com/DaveBeusing/Groundwork/issues/111) · [WYU #41](https://github.com/DaveBeusing/wyu/issues/41) |
| [Package G · Dynamic sky and atmosphere](architecture/package-g-atmosphere-contract.md) | Shared D3D12 sky pass with sunlight scattering, stars and orbital limb | Continuous sky from surface to orbit and back | Groundwork atmosphere pass + E → WYU. | [Groundwork #112](https://github.com/DaveBeusing/Groundwork/issues/112) · [WYU #42](https://github.com/DaveBeusing/wyu/issues/42) |
| [WP15 · Sunlight and terrain shadows](architecture/wp15-sunlight-shadow-contract.md) | Directional terrain lighting and two near-field shadow cascades | Reference-planet lighting and shadow tests across edits and rebases | Groundwork lighting + E → WYU. Verify alignment with G when available. | [Groundwork #113](https://github.com/DaveBeusing/Groundwork/issues/113) · [WYU #43](https://github.com/DaveBeusing/wyu/issues/43) |
| [WP16 · Instanced props and vegetation](architecture/wp16-instancing-streaming-contract.md) | Bounded GPU instancing, cell visibility and instance-buffer streaming | Biome-dependent rocks, scree, grass and trees with distance LOD | Groundwork instancing + B → WYU. | [Groundwork #114](https://github.com/DaveBeusing/Groundwork/issues/114) · [WYU #44](https://github.com/DaveBeusing/wyu/issues/44) |
| [WP17 · Connected ridges and valleys](architecture/wp17-landform-contract.md) | Versioned landform profile shared by volumetric terrain, WP12 depth and orbital relief | Reference seeds and a ridge/valley route from the ground to orbit | Groundwork landform + WP12-A01 interfaces and B01/C01 acceptance → WYU. | [Groundwork #115](https://github.com/DaveBeusing/Groundwork/issues/115) · [WYU #45](https://github.com/DaveBeusing/wyu/issues/45) |
| [WP18 · Loose-object physics](architecture/wp18-loose-object-physics-contract.md) | Bounded 60 Hz simulation for spherical bodies against published voxel terrain | Repeatable loose-rock scene with terrain edits, sleeping and rebases | Groundwork physics on WP11 → WYU. WP16 instancing is optional. | [Groundwork #116](https://github.com/DaveBeusing/Groundwork/issues/116) · [WYU #46](https://github.com/DaveBeusing/wyu/issues/46) |

The [WP16 Windows handover](handovers/wp16-handover.md) records the merged integration and NVIDIA streaming and LOD results for both seeds. Stress and reference-class qualification remain open. The [WP17 Windows handover](handovers/wp17-handover.md) records the V3 cave and orbit route and the near/orbit mesh comparison. Fixed control transects, landing Save/Continue and reference-class performance remain open. WP18 can begin on its existing foundation.

## Open qualification work

The fresh Windows 11 offline run remains a follow-up to the accepted WP10 milestone. The [handover](handovers/wp10-handover.md) records its scope and existing evidence.

The WP11 baseline has scoped [reference measurements](https://github.com/DaveBeusing/Groundwork/issues/88) and [pressure qualification](https://github.com/DaveBeusing/Groundwork/issues/89). The [owner handover record](https://github.com/DaveBeusing/Groundwork/issues/90) tracks reconciliation and the remaining package-specific evidence. [ADR-0011](adr/ADR-0011-reference-measurement-policy.md) governs merge, unqualified preview, and release qualification. Package-specific performance claims require the benchmark evidence specified in the linked issues.

## Planning and verification

- Keep essential ownership, failure behavior and budgets with the affected feature.
- The WP06 address probe distinguishes flat save addresses from the
  planetary address domain used in WP08.
- Agree on reference hardware and budgets before accepting a performance
  claim. For streaming, record memory, queue bounds and frame times on a
  repeatable route. For deterministic state, record the seed, generator
  version and input sequence.
- Demonstrate integrated milestones in WYU with exact Groundwork pins. Include WARP and hardware evidence with the active Debug Layer when the milestone qualifies native rendering.
- Treat WP07 as a product decision point. Playtests determine whether to
  prioritize more gameplay depth or a larger world. Consider multiplayer,
  additional platforms and additional rendering backends separately after
  the Windows single-player alpha.

Milestones express dependencies and acceptance conditions. Calendar dates
and performance targets are set when their prerequisites are understood.


## Performance-first consolidation · 5 December 2026

The owner-directed [consolidated architecture and delivery plan](architecture/performance-first-consolidation.md) coordinates G01–G07 and supersedes the older sequential planning order for independent design and authorized development. Existing issue-specific runtime start, integration, and production/default-activation gates remain binding. #210 tracks cross-repository coordination; historical triage and evidence below remain unchanged.

## GPU-driven planetary terrain rendering

### Repository triage · original snapshot, 3 December 2026

The original inspection refreshed Groundwork `master` at `98e3b5d604b97a48ba973a87b7d19e515e42f4e9`;
`master` exists and is both default and PR target. Its required Windows check
passed in [run 47192272468](https://github.com/DaveBeusing/Groundwork/actions/runs/47192272468).
The earlier WYU inspection was `9c30012`, consuming immutable Groundwork package
`0.1.0-dev.46955831721.1`; this engine-only update does not requalify that consumer.

| Order | Open work | Disposition |
| --- | --- | --- |
| 1 | #112, installed reference and sky handoff costs | #239 integrated lazy Solar preparation after #236's lazy Direct preparation. [Design and checks](handovers/package-g-handover.md#prepare-solar-pipelines-only-for-table-only-draws). Full reference qualification remains open. |
| 2 | #112, optical decode reuse | Integrated in #237. Optical decode identity excludes projection, viewport height and star seed. Complete screen-chart and VRS keys retain those inputs. |
| 2a | #112, repeated fused sky camera coordinates | Move invariant optical coordinates to the three sky vertices. Native surface Air-only diagnostics reduce fused draw p95 by 6.72–8.10% and frame p95 by 3.80–5.22%; original-chart Color has a 0.768 µs draw tradeoff. [Evidence and remaining qualification](handovers/package-g-handover.md#fused-sky-camera-coordinates). |
| 2b | #112, zero-contribution Direct shadow work | A conservative full-umbra certificate skips unused integration in deep night. Moving-eye/camera/sun diagnostics reduce night draw p95 by 43.28% and GPU-frame p95 by 39.59%; twilight frame p95 increases 0.95%. [Evidence and scope](handovers/package-g-handover.md#direct-full-shadow-integration). |
| 2c | #112, unused full-rate Prefilter pipelines | Integrated in #241. Adaptive/fused owners avoid acquiring two unused full-rate PSOs. [Design and checks](handovers/package-g-handover.md#prepare-full-rate-prefilter-graphics-only-when-selected). |
| 2d | #112, unused adaptive graphics on Fused owners | Integrated in #242. Fused owners avoid two adaptive PSOs while preserving classifier/image custody. [Design and checks](handovers/package-g-handover.md#separate-vrs-classification-from-standalone-graphics). |
| 2e | #112, empty Direct star coverage | Reject empty hash tags and pixels outside maximum star support before distance/AA work. Moving Direct diagnostics reduce draw p95 by 1.79–4.15% and GPU-frame p95 by 1.65–2.90%. [Evidence, precision and scope](handovers/package-g-handover.md#direct-star-coverage-rejection). |
| 2f | #112, unused standalone graphics root | Integrated in #244. Pure Fused owners avoid acquiring the standalone root. [Design and checks](handovers/package-g-handover.md#prepare-the-standalone-graphics-root-only-on-demand). |
| 2g | #112, redundant fused density bounds | Specialize inactive density caps to the exact admitted profile and fold the solar-height clamp. Surface Shadow diagnostics reduce draw p95 by 2.80–3.89% and GPU-frame p95 by 2.78–3.05%, with exact fused pixel/depth parity. [Proof, measurements and scope](handovers/package-g-handover.md#bounded-fused-atmosphere-densities). |
| 2h | #112, duplicate fused visibility preparation | Share full/damage clip planes and the optional horizon across admission and draw within one recording; keep conservative tests and per-recording freshness. [Design and checks](handovers/package-g-handover.md#share-visibility-preparation-within-a-fused-recording). |
| 2i | #112, Direct solar disk filter outside its support | Conservatively reject zero-coverage pixels before disk arithmetic, preserving derivative antialiasing. Eight native processes reduce pooled draw p95 by 0.36–3.17%; 82 old/new readback pairs match exactly. [Proof, raw evidence and tail limitations](handovers/package-g-handover.md#direct-solar-disk-coverage-bound). |
| 2j | #112/#212, repeated immutable mesh bounds preparation | Prepare frustum error magnitude and orbital bounds once per uploaded geometry; retain current-view tests and exact extrema. [Design, memory tradeoff and checks](handovers/package-g-handover.md#prepare-immutable-mesh-visibility-bounds-during-upload). |
| 2k | #112, repeated Direct sphere impact | Reuse the radius-independent ray impact for ground and atmosphere while preserving stable roots. Ground-view draw/frame p95 improve 0.40%/0.51%; 54 image/depth pairs match exactly. [Implementation and tail limitations](handovers/package-g-handover.md#share-direct-ray-impact-between-concentric-spheres). |
| 2l | #112, runtime optical constants in interior chart compute | Specialize the already admitted profile. Reverse confirmation reduces Surface Air-only chart p95 by 2.98% Color / 4.30% Shadow; no repeated total-frame gain is claimed. [Bounds, measurements and limitations](handovers/package-g-handover.md#specialize-interior-chart-optical-constants). |
| 2m | #112, zero-contribution Direct background composition | Reuse existing disk/star coverage to omit unused transmission/fade. Native night draw/frame p95 improve 12.51%/10.99%; 54 image/depth pairs are exact. [Design, comparison and tail limitations](handovers/package-g-handover.md#skip-empty-direct-background-composition). |
| 2n | #112/#212, unused CPU frustum rounding work | Delay error calculation until a finite negative plane distance. Paired production-predicate CPU timings improve 38.73–51.75% inside, 34.75–35.63% outside and 41.50–42.10% at margins; no whole-frame claim. [Proof, measurements and scope](handovers/package-g-handover.md#defer-frustum-error-work-until-a-negative-distance). |
| 2o | #112, repeated fully lit Direct visibility | A selectively cached shader certifies whole eight-sample intervals, retaining the normal Direct program elsewhere. Day/Ground draw p95 improve 3.54%/3.66% and frame p95 3.58%/3.34%; 56 exact image/depth pairs. [Design, variants, controls and tails](handovers/package-g-handover.md#direct-fully-sunlit-visibility). |
| 2p | #112, empty parallel exterior groups | Certify outward group footprints before shared reductions. Space chart p95 improves 28.47%, with aggregate GPU-frame p95 −2.90%; limb overhead and unchanged controls are recorded. [Proof, measurements and scope](handovers/package-g-handover.md#skip-certified-empty-exterior-groups). |
| 2q | #112/#113, rescanning cached shadow depth | Reuse the submitted depth pair for identical immutable geometry, light and cascade fits. Fixed-affinity preparation timings drop about 35%/65%/95.5% for 2/9/97-mesh cache hits; miss overhead and retained spikes are explicit. [Design, controls and scope](handovers/package-g-handover.md#reuse-published-shadow-depth-bounds). |
| 2r | #112, repeated terrain draw-constant preparation | Share one lazy primary-scene value across damage, fusion, draw and recording retries; keep FollowOn separate. Four-consumer CPU component time falls 19.34–22.93%; no whole-frame claim. [Design, controls and scope](handovers/package-g-handover.md#share-primary-frame-terrain-constants). |
| 2s | #112/#113, zero-contribution shadowed PBR work | Skip the direct BRDF and its unused material maps at exactly zero final visibility. Numeric full-shadow terrain/frame p95 improves 27.25%/24.82%; lit control costs 0.69%/0.50%. [Engine comparison, measurements and scope](handovers/package-g-handover.md#skip-fully-shadowed-pbr-direct-work). |
| 2t | #112/#113, unused shadow-axis projections | Reject X before projecting Y and omit unused Z. Reverse CPU predicate medians improve 13.00–53.16%; original noisy results retained, no whole-frame claim. [Design, controls and scope](handovers/package-g-handover.md#defer-unused-shadow-axis-projections). |
| 2u | #112, repeated sky-constant preparation | Share a frame-local value across damage admission, fused/standalone fallback and recording retries. Two-consumer CPU time improves 9.49–12.78%; ordinary single-consumer overhead is 1.4–1.9 ns, no whole-frame claim. [Design, controls and scope](handovers/package-g-handover.md#share-frame-sky-preparation). |
| 2v | #112, unnecessary Lookup neighbor roots | Reuse the class-only interior predicate for the four-neighbor fallback halo. Offscreen Lookup compute p95 improves 6.85–9.34%; 204 exact image/depth pairs. Diagnostic path only; exterior tails and limits recorded. [Design, controls and scope](handovers/package-g-handover.md#avoid-lookup-neighbor-intersection-roots). |
| 2w | #112/#113, repeated projections in the depth union | Share near/far projections only within cache-miss depth scanning. Nine-mesh reverse medians improve 35–72% for valid-cascade layouts; single-mesh controls include +3.63%. [Design, controls and scope](handovers/package-g-handover.md#share-projections-within-the-shadow-depth-union). |
| 2x | #112, inactive triplanar projections | Certify exact axis triangles at upload and use one additional standalone pixel program. Warm packed-map terrain/frame p95 improves 3.19%/2.88%; separate-layout overhead and rejected dynamic results are explicit. [Design, controls and scope](handovers/package-g-handover.md#specialize-certified-single-axis-terrain-sampling). |
| 2y | #112/#113, repeated camera/FOV/origin work in cascade fitting | Share stack-local pair preparation before the cache lookup; inline its arithmetic. Controlled CPU pair medians improve 48.86–49.19%, single-band controls 27–34%; no frame claim. [Design, controls and scope](handovers/package-g-handover.md#share-cascade-fit-preparation-before-the-cache-lookup). |
| 2z | #112/#212, repeated orbital radius square roots | Reduce maxima in squared space before one root. Scene preparation improves 7.75–8.71% in the fixed reverse CPU series; shell/region attribution is limited by control drift. [Exactness, both series and scope](handovers/package-g-handover.md#reduce-orbital-radius-square-roots). |
| 2aa | #112, redundant sky-only color clear | Let the proven fullscreen Direct sky initialize color while retaining depth clear and native barriers. Warm WARP night recording medians improve 2.25%/3.16%; day/control variation and unconfirmed native GPU gain stay explicit. [Coverage proof, both orders and scope](handovers/package-g-handover.md#let-standalone-direct-sky-initialize-frame-color). |
| 2ab | #112/#212, repeated hidden-bound corner tests | Certify entire AABBs after the first original corner. Mixed 96-tile CPU predicate throughput improves 21.07%; deep-hidden cases about 70%. Visible/tangent costs and unchanged decisions are explicit. [Proof, variants and scope](handovers/package-g-handover.md#certify-wholly-hidden-orbital-bounds). |
| 2ac | #112/#113, repeated shadow-draw bounds preparation | Hoist cascade-invariant bounds work behind an inline rejection guard. Nine-mesh CPU recording improves 8.80–13.04% inside / 10.55–20.62% mixed; single-mesh costs and batch tails remain explicit. [Design, controls and scope](handovers/package-g-handover.md#prepare-shadow-draw-bounds-once-per-cascade). |
| 2ad | #112/#212, scalar support-coordinate branches | Use ordered SIMD masks for the existing frustum support point. Fixed CPU outside/damage predicates improve 13.21%/25.90%; rotated-view results remain mixed. [Semantics, both orders and scope](handovers/package-g-handover.md#vectorize-frustum-support-selection). |
| 2ae | #112, zero-source Direct solar work | Omit solar integration/disk work and Sunlit preparation at exactly zero radiance; retain the eight-sample star extinction. Zero-source draw p95 improves 33–35% at night and about 85% with high sun; lit-control costs remain explicit. [Design, comparison and limits](handovers/package-g-handover.md#omit-zero-source-direct-solar-work). |
| 2af | #112, redundant packed index bindings | Bind one geometry-wide index view per format run and emit main draws directly. Fixed WARP recording medians improve 25.60–28.98% at 97 indexed draws; expanded-control gains and culled tail spikes limit attribution. [Address proof, both orders and scope](handovers/package-g-handover.md#share-packed-terrain-index-bindings). |
| 2ag | #112, repeated atlas-damage mesh copies | Borrow immutable bounds instead of copying whole records. Final nine-mesh edit calculation improves 54.70–57.80% in both fixed CPU orders; all outputs and five NVIDIA image cases match. [Design, both layouts and scope](handovers/package-g-handover.md#borrow-immutable-mesh-bounds-during-atlas-damage-calculation). |
| 2ah | #112, repeated portable-plan cache search | Validate the last matching slot before the bounded readonly scan. Fixed CPU stable lookups improve 20.96–79.18%; same-size final-field alternation costs 3.39 ns. [Design, controls and scope](handovers/package-g-handover.md#reuse-the-last-matching-portable-pass-plan). |
| 2ai | #112, general-power Direct aerosol phase | Evaluate the unchanged bounded phase with one inverse square root before the integration loop. Scoped lit draw p95 improves 0.20–0.37%; 19 RGB channels differ by one level across 260 image pairs. [Compiler analysis, rejected variant and limits](handovers/package-g-handover.md#evaluate-the-direct-aerosol-phase-before-integration). |
| 3 | #211, #212, #213 | Implementation is integrated through #219, #220 and #221. Remaining acceptance and consumer-specific qualification stays with the linked issues. |
| 4 | #161, #162 and feature qualification | Reuse the selected installed baseline and retain the recorded material, residency and protected-work limits. |
| 5 | #226, #227, #218 | Compute/indirect, optional meshlets and adaptive LOD retain their documented reference and measured-need prerequisites. |

The only open engine PR at inspection was the conflicting measurement draft #201; #208 already integrated its native-marker lineage. Its stale CI does not qualify current master. Remote topic branches for completed work remain historical integration evidence; this triage does not authorize deleting them. #210 still contains dated references to merged #209 and WYU #107–#110, so use current PR states alongside its dependency order.

All 25 open engine issues were inspected. #110/#111 and #113–#116 largely retain
feature-specific qualification; #113 also records measured shadow budget failures.
#161/#162 retain material/residency qualification. #189–#192 are additional sky
and volume features; #187/#214–#218 and #226/#227 retain their own prerequisites.
The latest bounded implementation slice is Direct aerosol phase evaluation under
#112, recorded in row 2ai. The owner closed #112 as completed during this work;
that state change supplied no new qualification measurements. The aerosol slice
does not establish the full installed or reference gates.
The earlier lazy Solar preparation is already integrated in #239. The bounded
optimization does not close #112 or its reference/installed acceptance. No issue
is closed solely because its implementation PR merged.

The owner-approved Option B in [ADR-0012](adr/ADR-0012-gpu-driven-planetary-terrain.md) defines the incremental shared GPU Scene (initial consumer: orbital terrain; additional consumers only on demonstrated need) and staged delivery: grouped CPU reference (#212), compute and indexed indirect (#226), optional meshlets (#227), adaptive LOD (#218). Coordinate instancing (#214) and installed WYU qualification (#114, #121, #115) in the [delivery tracker](https://github.com/DaveBeusing/Groundwork/issues/210). Activation remains evidence-driven; the existing R09 and reference measurement limits apply.

## Aggregate rigid-body prototype

[Groundwork #187](https://github.com/DaveBeusing/Groundwork/issues/187) has a bounded, headless portable [prototype contract](architecture/aggregate-rigid-body-prototype.md) and [analytic/replay measurement evidence](validation/aggregate-rigid-body-prototype.md). The domain is free connected cuboid aggregates with optional uniform gravity and closed parameter edits. Production collision integration, solver adaptation (#216) and WYU flight assistance remain separate. Proposed numeric tolerances and observed performance do not approve new gameplay or production budgets.

## Bounded local solver prototype

Groundwork #187 is integrated through #282. [ADR-0013](adr/ADR-0013-bounded-local-physics-solver.md) records the owner-approved optional BEPU prototype for #216, with [supported domain](architecture/bounded-solver-adapter-contract.md) and [validation/raw measurements](validation/bounded-solver-adapter.md). Groundwork retains canonical state, terrain and publication authority. A verified preview package prepares WYU #112; consumer gameplay, resource debit, installed qualification and production activation remain separate. Existing #116 and #88 acceptance scopes are unchanged.
