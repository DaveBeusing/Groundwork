# Interface atlas cooker

Turns font files and SVG paths into one file for `InterfaceArt.Read`: an atlas of multi-channel distance fields with
metrics and kerning. It runs on every system and has no packages beyond the .NET SDK.

```powershell
dotnet run --project eng/InterfaceAtlasCooker -c Release -- recipe.json new-output-directory
```

The directory gets `interface.gwui` and `manifest.json`. The manifest records the version of the tool, the hashes of recipe,
fonts and output, and the source and license of every input. The tool never writes over an existing directory, and a
failure leaves none behind. The same input gives the same bytes on every system, because the geometry uses only operations
that IEEE 754 defines exactly.

## Recipe

[The recipe of the tests](../../tests/Groundwork.Rendering.Tests/UserInterface/Fixtures/interface-recipe.json) is a
complete example. Unknown fields are refused.

| Field | Meaning |
| --- | --- |
| `texelsPerEm` | Size of a letter and of the box of an icon in the atlas. 48 was checked for text of 18 to 64 pixels. |
| `distanceRange` | Distance in texels between the field values zero and one. 6 fits 48 texels. |
| `width` | Width of the atlas. Its height follows from the content and may not exceed 2,048. |
| `fonts` | Name, file, source, license, `characters` as hexadecimal code points and ranges, and optional `symbols` |
| `icons` | Name, `path` data, `box` as the size of the view box, optional `stroke` width, source and license |

A symbol is a shape for a character that the font does not have, such as the Shift arrow. Its name is the code point. Its
box stands on the baseline and is as high as a capital letter.

## Supported input

- **Fonts:** TrueType outlines with a Unicode character map and kerning from `GPOS`. Convert other formats first. Hinting,
  ligatures and variable axes are ignored. Each character in the recipe must exist. The ellipsis and the replacement box
  for missing characters are added automatically.
- **Paths:** all commands of SVG path data except rotated ellipses, filled by the nonzero rule or drawn with a round pen.
  Transforms, styles and whole SVG files are not read. Apply them before you copy the path.
- **Contours** may not overlap, and a hole runs against its outline. The tool refuses an overlap that it finds, but it
  checks each contour only once, so look at new icons.

Font files are trusted input. A damaged one ends with an error and not with an atlas.

The corners follow the method of V. Chlumsky, *Shape Decomposition for Multi-channel Distance Fields* (2015). The code is
written for this repository.
