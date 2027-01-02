# User interface

A host draws panels, text and icons over the finished image with one immutable `InterfaceList`. Groundwork knows
rectangles, shapes from an atlas and lines of text. Layout of a page, widgets, input and the meaning of a symbol belong to
the host. Without a list a frame has no extra pass and no extra resource, and its pixels do not change.

## Input

- **List:** `InterfaceList.TryCreate` checks and packs up to 4,096 quads, from back to front. It returns false for a list
  with one invalid quad, so a broken interface never reaches a frame. Quads that cover no pixel are left out.
- **Coordinates:** pixels of the window with the origin in the upper left corner. The host applies the scale of the
  display and of the player. After a change of the window size the old list stays until the host sets a new one.
- **Colors:** display values with premultiplied alpha, as in an sRGB image file. Exposure, tone curve and edge filter of
  the [scene color output](scene-color-output.md) do not touch them. Red, green and blue above alpha add light.
- **Atlas:** `InterfaceAtlas` holds glyphs and icons, at most 2,048 x 2,048 texels with four bytes each. The host keeps
  one instance. A renderer uploads it once.

| Quad | Shape | Use |
| --- | --- | --- |
| Rectangle | filled or as an outline, with an optional corner radius | panels, bars, lines |
| Glyph | median of the red, green and blue distance field, sharp at every size | text and icons |
| Mask | coverage in alpha, sharp only at the size it was made for | shapes that a distance field cannot hold |

Every quad can have a gradient along one axis and a clip rectangle.

## Drawing

The `UserInterface` pass runs after `SceneOutput` and before the copy of a readback and the present. It always has the size
of the window, also below a limited [scene extent](scene-color-output.md#scene-extent). It also runs on the default route,
on a volume mask and on a frame without a scene. One draw call covers the whole list.

- **Edges:** a straight edge covers the exact part of each pixel. A line thinner than a pixel gets fainter and does not vanish.
- **Clipping:** a clip rectangle keeps the pixels whose centers it contains. `InterfaceList` resolves it to whole pixels,
  so hidden parts cost nothing and two neighbouring clips never draw a pixel twice.
- **Glyphs:** the filter stays inside the region of the glyph, so neighbours in the atlas need no gap. An outline is
  never sharper than one pixel. The atlas has no smaller levels. A glyph far below the size of its texels loses thin stems.
- **Blending:** on the 8-bit values of the window, in the order of the list. The alpha of the window does not change.

`InterfaceRasterizer` draws the same list into an image in memory. It is the reference for the shader and lets a host test
its layouts without a GPU. WARP tests compare both on all routes. They may differ by three of 255 steps, because the
hardware filter has only eight bits between two texels.

## Fonts, icons and text

[InterfaceAtlasCooker](../../eng/InterfaceAtlasCooker/README.md) turns font files and SVG paths into one file.
`InterfaceArt.Read` checks it and returns the atlas, the fonts and the icons. Fonts belong to the host. Groundwork ships none.

`InterfaceText` measures, breaks and places one text. The host keeps an instance for each label. `Set` returns false without
any work when text, style and width are the same, and reuses its memory otherwise. `Draw` writes the quads.

- **Lines** end at a line feed, or at a space or a hyphen after a letter. A word wider than the box breaks anywhere.
  There is no hyphenation. `MaximumLines` shortens the rest to an ellipsis, and `IsShortened` tells the host.
- **Width:** advances and kerning, without spaces at the end of a line. A box of exactly this width fits the text.
- **Baselines** lie on whole pixels. Horizontal positions stay exact.
- **Digits:** `EqualDigits` gives each digit the width of the widest one, so a counter does not move.
- **Missing characters** show a box. `MissingCharacters` and `FirstMissingCharacter` report them. Text must be composed: "ä"
  is one character. Writing from right to left, ligatures and combining marks are not supported.

One distance field serves all sizes. At 18, 22.5, 27 and 36 pixels the coverage of Barlow Medium differs from a much finer
image by less than 0.045 (root mean square over all touched pixels), and its total by less than one percent.
`InterfaceTextTests` keeps these bounds. Glyphs rasterized for each size are therefore not needed.

## Lifetime

`D3D12Renderer.SetUserInterface` can be called from any thread at any time. The latest list wins. It belongs to no frame
sequence. A marker that follows something in the world can be one frame apart from it. Set the list right before the scene
it belongs to, and that scene shows it.

- The first frame with a list creates the pipeline, the atlas and one buffer of 448 KiB for both frames in flight, in the
  `UserInterface` ledger. Renderers of one device session share the pipeline.
- Each frame in flight keeps its list. An unchanged list is neither copied nor allocated again.
- A new atlas replaces the old one. The old one is released after the last frame that uses it. The copy for the upload
  goes as soon as its frame has finished.
- Removing the list keeps the buffer and the atlas, at most 16 MiB, until the renderer ends, so showing it again is cheap.
- A resize keeps everything. A new renderer, also after a lost device, starts without a list and uploads the atlas again.
- If the device cannot create these resources, the scene goes on without an interface and the renderer does not try again.
  `UserInterfaceUnavailable` tells the host, which should then offer another way to read and leave the game.
- `ConfigureMaterialPresentReadback` can leave the interface out of captured frames. Such a frame also appears without it
  in the window.

## Without a new scene

While a terrain change holds the image, a mask stays or the host sends nothing, a changed list gets a frame of its own. It
needs the [scene color output](scene-color-output.md): its linear target still holds the last scene or mask. The renderer
encodes that image again and draws the new list over it. No pass of the scene runs.

- **Delay:** the list first waits 16 ms for a scene that brings it along. Further changes do not start that time again.
  Together with one refresh of a 60 Hz display, a change is meant to appear within 50 ms.
- **Unchanged lists:** a list with the same quads and the same atlas draws no frame, also when it is a new instance.
- **Source:** only an image that the window shows: one that this renderer has presented, or a held image of the
  orbital renderer before it (see below). A scene that was drawn but not presented is no source, so
  nothing can show terrain that the publication withdrew before.
- **Meaning:** such a frame has no sequence. Publication, mask and hold confirmation, `LastPresentedSequence` and prop
  reports see nothing of it, and it spends no attempt of a first terrain frame that the renderer tries again. The
  diagnostic snapshot keeps the sequence of the scene, with the passes and fences of the new frame.
- **Cost:** at most one frame is queued for the display. A scene that arrives right behind such a frame waits for it, at
  most one refresh.

There is no such frame without an earlier image, and the list appears with the next scene, mask or redraw: on the default
route, before the first frame of a new renderer without a held orbital image, and after a change of the scene extent until the next scene.

A hold of an orbital image crosses two renderers. The orbital renderer leaves its linear image to the device session when it
stops cleanly, and the next renderer takes it over instead of creating its own target. After `TryHoldOrbitalImage` the
interface moves over that image as well. Without the hold, or with another scene extent or output, the image is not used and
the interface waits for the first terrain or a mask. Until the host calls
`SetUserInterface` on the new renderer, the window keeps the old interface. That call can also remove it with null.

## Limits

- The proposed GPU limits for the pass are 0.10 ms at 1920 x 1080 and 0.30 ms at 5120 x 2160 on the reference laptop. They
  are not measured yet. The test `InterfaceGpuTimings` writes a table for a heads-up display and a full menu to the file in
  `GROUNDWORK_INTERFACE_TIMING_OUTPUT`.
- The pipeline is created on the render thread in the first frame with a list. `PipelineTrace` records how long that takes.
- A frame with an interface does not reuse the sky or terrain of a preserved back buffer, because the interface covers it.
  This affects the default route with the precomputed sky. An orbital capture of such a frame is marked as unsupported.
- The proposed limit for the layout of 200 short labels is 0.2 ms at p99. It is not measured on the reference laptop yet.
- Colors are not dithered, so a faint gradient over a large panel can show steps.
- The diagnostic snapshot grows by 56 bytes for the new pass and resource owner, also without a list.
