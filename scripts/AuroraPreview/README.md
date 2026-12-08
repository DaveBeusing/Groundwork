# Groundwork Aurora source preview

This standalone Windows x64 diagnostic uses the Groundwork projects in this checkout. It is **not a WYU build**, a package overlay, an installer or production qualification. It leaves WYU worlds, package pins and gameplay untouched.

From the repository root with .NET 10 SDK:

```powershell
dotnet run --project scripts/AuroraPreview -c Release -- --seed 7 --time 0 --activity 1 --quality 128
```

After building, the directly executable apphost is `artifacts/bin/AuroraPreview/release/Groundwork.AuroraPreview.exe` (confirm the path in the build output). The executable accepts the same arguments. `--seconds 30` requests an automatic bounded exit; `--paused` starts with simulation time held, and `--warp` selects the software correctness route. `--help` prints arguments without opening a native window.

Controls:

- Space pauses/resumes the explicit fixed-step simulation time. Camera controls remain live.
- F1 frames the seeded surface curtain; F2 selects an orbital view.
- Arrow keys turn. PageUp/PageDown continuously change altitude for ascent/descent.
- `[` / `]` adjust explicit activity. R resets time. Escape or native close performs ordered shutdown.

The console reports actual submitted optical status and frame/fence identity from the existing diagnostics snapshot, including fallback. The output also states requested/actual debug settings and shutdown diagnostics. Console status is sampled once per second; it is not render-owner control or display timing evidence.

The planet and opaque reference column are uploaded once. Animation/camera controls change frame inputs, not geometry or terrain publication. The camera, sky and depth projection use the same direct-scene origin. Animation advances in bounded 60 Hz preview simulation steps; excess wall-time catch-up is reported and discarded rather than creating unbounded work. No temporal history is used.

This diagnostic has authored fixed dark vertex colours, not WYU's terrain/material scene. Surface/orbit framing, visible animation and pause/resume still require actual interaction and image review before a visual-pilot claim. Cloud/fog integration, installed lifecycle, reference performance and default activation remain separate gates.
