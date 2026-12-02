# Package G Windows integration handover

The workstation replay covers both Far Horizon seeds from surface twilight through ascent, orbit, descent and Continue. The [Package G contract](architecture/package-g-atmosphere-contract.md) defines the renderer and acceptance limits. Package G consumes the shared clock, canonical camera and local terrain fog from the [Package E handover](package-e-handover.md).

| Input | Tested identity |
| --- | --- |
| Groundwork master | `ec27ba372768085371e14f2cc37d6ffcec322a28`. [Windows CI](https://github.com/DaveBeusing/Groundwork/actions/runs/43469775303) |
| WYU master | `e80e97e7dd9a570a251b1ea6392ab1d0d059c4af`. [Windows CI](https://github.com/DaveBeusing/wyu/actions/runs/43477524089) |
| Groundwork package set | `0.1.0-dev.43469775303.1`. [Immutable archive](https://github.com/DaveBeusing/Groundwork/releases/tag/archive-groundwork-0.1.0-dev.43469775303.1-immutable) |
| Manifest SHA-256 | `287C42229DFA78B146A076890ED8D879C6F5195C047F9C42DB1A834829466CA3` |
| Integrations | [Groundwork #132](https://github.com/DaveBeusing/Groundwork/pull/132) · [WYU #55](https://github.com/DaveBeusing/wyu/pull/55) |

Both repositories were clean at the fetched master commits. Groundwork rebuilt its D3D12 tests from source. WYU used a fresh locked restore from the ten verified packages whose producer commit matches the tested Groundwork master. The verified consumer also ran the nine gameplay tests and the headless and controlled-fault lifecycle tests.

## Windows results

| Seed | Surface clock | First far presentation (flight tick) | Orbit (flight tick) | First near presentation on return (flight tick) | Continued environment tick |
| --- | ---: | ---: | ---: | ---: | ---: |
| 42 | 35500 | 659 | 2640 | 19797 | 56164 |
| 20261111 | 35500 | 543 | 2640 | 19917 | 56164 |

- Both seeds passed on WARP and NVIDIA RTX PRO 5000 Blackwell Generation Laptop GPU with Debug Layer and DRED. The flight route checked twilight, ascent and the far renderer handoff, orbit above the shell, the near renderer on descent, return of local fog, and touchdown. Continue matched the saved sky inputs. Handoff retained the session queue by design. Final settlement reported zero live child objects.
- The integrated desktop run compared 24 matched views on the presented 944 × 501 client surface across the two seeds, two adapters and two renderer handoff directions. Controlled horizon, solar disk and star views used the same eye, tick and projection across each pair. No compared RGB channel differed by more than one code value and the solar centroid stayed within one pixel.
- Eleven focused Groundwork D3D12 tests passed, covering clear fallback, Package E fog, scattering, twilight, seeded stars, limb, terrain occlusion, shell continuity and distant thin-shell hit/tangent/miss. The solar disk centroid stayed at (959.5, 539.5) across the 1920 × 1080 rebase on both adapters. All four DXIL shaders passed deterministic validation.
- With G disabled, the Package E flight regression passed on WARP and NVIDIA, including the edited landing pad, Continue, aborted-flight recovery and pre-install NTFS interruption.

## Reproduction and remaining qualification

### Standalone Atlas pipeline selection

`GpuDevice.DrawSky` previously prepared the Direct root signature and pipeline before selecting the ready Atlas path. Atlas then bound its own pipeline, leaving the Direct objects unused for that draw. The selected implementation prepares the Direct pipeline only when drawing the Direct fallback. Lookup prepares its required objects before its compute dispatch. Existing session caches and resource retirement continue to own the resulting objects.

The design follows dependency-based pipeline selection. Unreal's PSO documentation describes collecting variants needed by a component and retaining cached pipelines; Godot documents the cost of first-use compilation and the importance of deliberate precompilation. Here, removing an unused fallback acquisition reduces work on ready Atlas owners. A first actual Direct fallback still prepares the required pipeline, so this change makes no guaranteed latency claim for that first fallback. [Unreal PSO precaching](https://dev.epicgames.com/documentation/en-us/unreal-engine/pso-precaching-for-unreal-engine) · [Godot pipeline compilation](https://docs.godotengine.org/en/stable/tutorials/performance/pipeline_compilations.html)

The acceptance checks bind the optimization to actual native objects and output: a ready Atlas draw avoids Direct setup, an unsupported optical profile prepares the fallback, and accepted output and teardown remain correct. This implementation addresses redundant owner preparation under #112; the issue's complete shader-time and installed memory qualification remains open.

### Optical decode cache dependencies

The interior prefilter stores decoded scattering rows separately from its screen-space chart. `SkyAtlasPrefilterCS` derives those rows from the eye and solar coordinates produced by `SkyScatteringAtlasVS`. The optional lower fallback slab builds rays from the radial and solar basis. Neither computation reads the camera projection, viewport height or star seed. Previously the decode key retained those unrelated fields, causing repeated decoding after zoom, aspect, viewport or star changes.

`SamePrefilterDecodeInputs` now removes the entire forward/projection and right/aspect vectors, camera-up XYZ, star seed and viewport height from its comparison. It preserves the solar angular radius in camera-up W, eye, sun, optical parameters and fallback flags. The full chart and VRS comparisons retain every input. An accepted projection-only update therefore rebuilds the screen-dependent work while reusing resident optical rows. Rejected recordings cannot publish a new key, and returning from an exterior chart still rebuilds the interior rows that exterior rendering may have cleared.

Unreal's atmosphere reference separates transmittance and Sky-View LUT parameterizations by height and ray/light angles. Godot separately tracks changes which require updating its cached sky radiance. These support dependency-based caching; the exact excluded fields here follow the Groundwork shader dependency audit. [Unreal atmosphere reference](https://raw.githubusercontent.com/sebh/UnrealEngineSkyAtmosphere/master/Resources/RenderSkyCommon.hlsl) · [Godot sky cache updates](https://docs.godotengine.org/en/stable/tutorials/shaders/shader_reference/sky_shader.html) · [Bruneton optical parameterization](https://ebruneton.github.io/precomputed_atmospheric_scattering/atmosphere/functions.glsl.html)

Qualification checks require actual decode-reuse and full-dispatch counters, projection/viewport/star changes, rejected submissions, optical invalidation and exact rendered color/depth against rebuilt rows. This saves lower-row decoding when only excluded inputs change. Moving-eye and moving-sun performance and the complete installed #112 budgets require their existing separate qualification.

Targeted validation passed with 57 shader validations and zero Release build warnings/errors. Five strict-debug serial-prefilter checks and two strict-debug air-only checks passed with no skips. The four screen/seed perturbations matched rebuilt RGBA and depth bit-for-bit. Fused fallback-slab dependencies were audited in source; these standalone fixtures do not execute that slab.

Run WYU's `eng/Test-VerifiedGroundworkConsumer.ps1` against the exact archive, commit and manifest above. On an unobstructed Windows desktop run `eng/Test-ReferenceSky.ps1` for hardware and again with `-Adapter warp`. Set `WYU_PACKAGE_G=off` for `eng/Test-ProceduralFlight.ps1`. For Groundwork, run the D3D12 test project in Release with `GROUNDWORK_SKY_REQUIRE_DEBUG=1`, `ContinuousIntegrationBuild=true` and the filter `FullyQualifiedName~SkyReadback|FullyQualifiedName~InvalidSky|FullyQualifiedName~DistanceFog|FullyQualifiedName~ClearWritesTheExpectedRgbaAndDepth|FullyQualifiedName~AsymmetricWorldViewAndProjection|FullyQualifiedName~DepthReadbackPreservesTheNearCube`.

The workstation replay qualifies integration and pixel continuity. The contract's 1080p reference-class sky-pass and total-frame timestamps, matched-camera A/B, handoff, CPU and GPU memory budgets and WP11 pressure and production qualification remain open. [Groundwork #112](https://github.com/DaveBeusing/Groundwork/issues/112) · [WYU #42](https://github.com/DaveBeusing/wyu/issues/42) · [Groundwork #88](https://github.com/DaveBeusing/Groundwork/issues/88) · [Groundwork #89](https://github.com/DaveBeusing/Groundwork/issues/89)
