# Night-sky native preview evidence

The production code is `b7cb899` against `482c3bc`; the following commit adds only the optional 1080p test selector and this evidence. Source hashes, exact adapter/driver/runtime, raw-image hashes, frame sequences and GPU timestamp endpoints are in [evidence.json](evidence.json). Raw BMPs, reports and TRX remain in the chat's local `night-sky-20261207` artifact directory. Earlier fixture-only managed failures are retained and uncredited.

**PASSED:** four new/legacy WARP/NVIDIA catalogue checks at 321x181, plus one NVIDIA catalogue check at 1920x1080, zero skipped. Both legacy and twilight-preview branches are exercised. Checks cover north-up Orion chirality, Sirius/Betelgeuse/Rigel projected landmarks before/after rotation, independent star/background gains, darker night, exact legacy return, planet/opaque aperture masking, zero incremental tracked resource backing and clean Debug Layer/DRED cleanup. The corrected portable signed-projection tests pass; the full Rendering suite and shader build results are recorded in the PR.

Independent code/architecture and security reviews passed the corrected production head. Independent visual review inspected the actual 1080p images: recognizable Orion, visible galactic band, day/night contrast and clean cave occlusion passed for this engine preview. WYU gameplay/interaction follows on its exact verified package; these native images do not establish that consumer milestone alone.

| Capture | Sky GPU timestamp duration (microseconds) | Total offscreen GPU frame (microseconds) |
| --- | ---: | ---: |
| Galactic centre | 52.192 | 56.544 |
| Orion | 38.336 | 42.816 |
| Daylight | 172.672 | 177.184 |
| Midnight | 87.712 | 92.384 |
| Opaque aperture | 5.216 | 17.856 |

These are single diagnostic capture samples on RTX PRO 5000 Blackwell / driver 32.0.15.9653 / host .NET 10.0.15, not a paired benchmark or p95/p99 qualification. They include the existing atmosphere. No Present, physical display, installed or protected-work claim follows. Logical catalogue data is 57,812 bytes; compiled sky pixel shaders are approximately 114-115 KB each. Tracked draw-resource delta is zero; driver-internal shader storage is not measured as aligned resident VRAM.

![North-up Orion](orion.png)
![Galactic centre](galactic-centre.png)
![Day](daylight.png)
![Night](midnight.png)
![Opaque aperture](cave-aperture.png)

The PNGs preserve native RGB bytes losslessly; no gamma/exposure correction was applied. Catalogue-derived image content adapts HYG v4.1 by David Nash / Astronexus and contributors under CC BY-SA 4.0; see [attribution](../../../scripts/night-sky/NOTICE.md) and [full licence](../../../scripts/night-sky/LICENSE-CC-BY-SA-4.0.txt). The unresolved galactic model is separately authored.
