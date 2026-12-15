# Groundwork Aurora source preview

This standalone Windows x64 diagnostic uses the Groundwork projects in this checkout. It is **not a WYU build**, a package overlay, an installer or production qualification. It leaves WYU worlds, package pins and gameplay untouched.

From the repository root with .NET 10 SDK:

```powershell
dotnet run --project scripts/AuroraPreview -c Release -- --seed 7 --time 0 --activity 1 --quality 128
```

After building, the directly executable apphost is `artifacts/bin/AuroraPreview/release/Groundwork.AuroraPreview.exe` (confirm the path in the build output). The executable accepts the same arguments. `--seconds 30` requests an automatic bounded exit; `--paused` starts with simulation time held, and `--warp` selects the software correctness route. `--help` prints arguments without opening a native window.

Add `--clouds cumulus`, `stratus`, `cirrus` or `cumulonimbus` for the existing reference optical path. Clouds default to `off`, so the original Aurora launch is unchanged. For example:

```powershell
# Clouds alone; the same camera and opaque reference column remain active.
dotnet run --project scripts/AuroraPreview -c Release -- --clouds cumulus --activity 0 --quality 128
# Combined cloud extinction/source and Aurora emission.
dotnet run --project scripts/AuroraPreview -c Release -- --clouds stratus --activity 1 --quality 128
```

`--lighting day|twilight|night` selects explicit canonical sun/sky inputs with bounded single scattering and four finite cloud-light samples by default; `--lighting authored` retains the earlier authored-source-only comparison. Night is the default. For example, `--clouds cumulonimbus --lighting day --activity 0` shows the vertically developed profile, and `--clouds cirrus --lighting twilight` selects the higher wispy layer. Dense profiles use the existing two noise octaves, not new textures. Light distance is capped at 800m and the outer cloud shell; this is approximate self-shadowing, without projected terrain cloud shadows or multiple scattering. `--light-samples 1..8` fixes the light-march cap. `--light-density full` preserves the reference field; `--light-density shape` evaluates the seeded shape octave and replaces light-ray detail noise by its mean. View density, depth clipping and shared composition keep full detail. This is a light-transmission approximation, not an empty-space proof. No current-world foreground coverage is established.

A bounded 256x144 source fixture measured four alternating Full/Shape pairs per profile on an NVIDIA RTX PRO 5000 Blackwell laptop GPU (driver 32.0.15.9653): mean optical-pass time decreased 12.57-14.90%; mean display-byte difference was 0.397-1.423 and maximum 2-6. WARP and hardware correctness checks passed. These compare modes within one candidate and do not establish an old-binary baseline, frame-time percentiles, a 1080p budget or release/default qualification. Full remains the default. The raw bounded observations are retained in [the fixture data](../../docs/validation/cloud-light-density-20261215.json).

Controls:

- Space pauses/resumes the shared Aurora/cloud fixed-step simulation time. Camera controls remain live.
- C cycles clouds through off, cumulus, stratus, cirrus and cumulonimbus. Activity zero keeps clouds visible while disabling Aurora emission.
- F1 frames the seeded surface curtain; F2 selects an orbital view.
- Arrow keys turn. PageUp/PageDown continuously change altitude for ascent/descent.
- `[` / `]` adjust explicit activity. R resets time. Escape or native close performs ordered shutdown.

The window caption identifies the initial cloud selection and C control. The console reports the current cloud selection, simulation time, and actual submitted optical status and frame/fence identity from the existing diagnostics snapshot, including fallback. The output also states requested/actual debug settings and shutdown diagnostics. Console status is sampled once per second; it is not render-owner control or display timing evidence.

The planet and opaque reference column are uploaded once. Animation/camera controls change frame inputs, not geometry or terrain publication. The camera, sky and depth projection use the same direct-scene origin. Animation advances in bounded 60 Hz preview simulation steps; excess wall-time catch-up is reported and discarded rather than creating unbounded work. No temporal history is used.

This diagnostic has authored fixed dark vertex colours, not WYU's terrain/material scene. Surface/orbit framing, visible animation and pause/resume still require actual interaction and image review before a visual-pilot claim. General current-world cloud/fog integration, lighting quality, installed lifecycle, reference performance and default activation remain separate gates.
