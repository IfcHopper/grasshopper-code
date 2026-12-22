# Icons

Style reference: [aidannewsome/grasshopper-icons](https://github.com/aidannewsome/grasshopper-icons) (David Rutten's original Grasshopper icons and style guide, see its `SKILL.md`).

## Files and embedding

- Each icon has two files with the same name, in `IfcHopper/Resources/Icons/`:
  - `<Name>.svg` – vector master.
  - `<Name>.png` – 24×24 export of the SVG.
- Only the PNG is linked in `IfcHopper/Properties/Resources.resx`. The build generates the `Properties.Resources` accessors.
- Components return the PNG from `Icon`, for example `protected override Bitmap Icon => Properties.Resources.ReadIfc;`.
- Name icons after the component or type they belong to. Use `<Name>` as the PNG resource name.
- Component icons are 24×24. The plugin icon `IfcHopper/Resources/IfcHopper.svg` has a 64×64 vector canvas; its corresponding PNG is exported at 64×64 without a drop shadow.
- The Grasshopper tab icon `IfcHopper/Resources/IfcHopperTab.png` is the same SVG rendered at 16×16 without a drop shadow, registered for the IfcHopper tab at load time (`IfcHopperPriority`).
- Parameter icons (`<Name>Param`) follow Grasshopper parameters (see grasshopper-icons `parameters/`): a dark hexagon filling the 24×24 canvas (radial #454545 → black, black outline, white bevel highlights) with the matching component icon inside at 55% scale, recoloured to light grey `#b4b4b4` fills and white strokes. Rendered with `--no-shadow`.
- Deconstruct icons (`Deconstruct<Name>`) show the subject icon at 60% scale above three parts in the subject's colour, linked by pixel dashes.

## Rendering PNGs

PNGs are always generated from the SVGs with `tools/IconRenderer`, which also applies the drop shadow:

```sh
dotnet run --project tools/IconRenderer -- IfcHopper/Resources/Icons
dotnet run --project tools/IconRenderer -- --no-shadow --size 64 IfcHopper/Resources/IfcHopper.svg
dotnet run --project tools/IconRenderer -- --no-shadow --size 16 --output IfcHopper/Resources/IfcHopperTab.png IfcHopper/Resources/IfcHopper.svg
```

`--preview` prints a text map of each rendered icon so it can be checked without opening image files.

To add an icon: draw `<Name>.svg`, render it, and add the PNG to `Properties/Resources.resx`.

## Style summary

- 24×24 canvas with about 2px empty border, so the artwork fills about 20×20.
- Vertices on pixel centres. Lines 1–2px, only true horizontals, verticals and 45° diagonals.
- No black outlines: use a darker shade of the fill colour, outline the silhouette only.
- Light always from the upper left, with subtle gradients on large areas (never flat).
- One IFC colour family per icon (see below) plus neutral greys; two families at most. Use warm blacks such as `#191919`, not pure RGB primaries.
- Drop shadow: offset +1px right and +1px down, 2px blur, black at 25–33% opacity.
- Reuse the standard glyphs: arrows (in the icon's IFC colour) with white end dots, white dots for control points, planes as perspective quads with an origin dot.
- Construct icons show parts converging downwards; deconstruct icons mirror this (whole above, parts below).
- Avoid text, photorealism, transparency and downscaled large images.
- Judge icons at their real 24px size, not zoomed in.

IfcHopper palette: the four IFC colours, one per family of icons. Each colour has a ramp (highlight, gradient light → base, darker shades, outline):

| Colour | Ramp | Used for |
| --- | --- | --- |
| Blue `#0E519C` | `#8DB8EA`, `#3D7FD0` → `#0E519C`, `#0B4483`, outline `#072D57` | Project, Model, Read/Write IFC, Apply Edits, Pset |
| Red `#DE2633` | `#F7A3A8`, `#F2626B` → `#DE2633`, `#C01E2A`, outline `#6E0A12` | Element/Object, Opening, Context, Georeference, Geometry (profiles; the shapes of objects) |
| Purple `#9A3B89` | `#E3A6D6`, `#C468B3` → `#9A3B89`, `#833274`, outline `#4D1C44` | Qto, Units, Classification |
| Teal `#2A9DAE` | `#A6E0E8`, `#5CC4D2` → `#2A9DAE`, `#238595`, outline `#124A52` | Site, Material, facilities, facility parts, Storey, Space |

Alignment icons (panel 7 and their parameters) are the one exception to two colour families: they draw an alignment as a thin curve coloured by segment type, as the alignment views do: blue straights and constant gradients, purple transitions, red circular and vertical curves. White dots mark segment joins in layouts; the plain curve with an arrow is the Alignment; ticks, posts and a datum line mark the views. They use symbols, not panels or physical tracks. The existing ground (Ground Profile, and the ground in Alignment Profile View) is brown, `#B07D4C` outlined `#4A3320`; a black square marks a vertex where straights or gradients meet.

Geometry icons (panel 6) draw profiles end on: red shapes with the red ramp. The Profile itself, standing for a profile in general, is a hollow I-section drawn as a 2px red line with a white origin dot in its web, so it is not mistaken for the filled red I-beam of Element; its parameter and Deconstruct Profile reuse that glyph. A grey shape stands for the input of an operation (the profile a Derived or Mirrored Profile starts from), a dashed `#454545` line for a mirror axis. Extrusions are red prisms receding at 45°: light top, dark side, the front face the profile; tapered ones narrow to a smaller back face. Revolutions are seen along their axis (a white dot): a red ring three quarters round, of constant width or, tapered, thickening from start to end. The Solid parameter holds the Extrusion prism, and Deconstruct Solid shows it as a deconstruct icon.

Neutrals: greys `#E8E8E8`–`#454545`, white, `#191919` ink, `#F0D8A8` pencil wood. The Read/Write IFC body lines use all four colours. Parameter icons stay grey (see above). Grasshopper's own amber/green palette is no longer used.
