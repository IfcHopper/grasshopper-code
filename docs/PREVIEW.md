# Explicit colour preview

IfcHopper uses Grasshopper's standard preview and selection colours by default. IFC surface styles and assigned/inherited materials remain model data; they do not automatically tint the viewport. Object mesh casts, Deconstruct Object Geometry and Deconstruct Element Type Geometry have no vertex colours, so a supplied preview shader controls their appearance.

Use Grasshopper's native **Custom Preview** component:

- Connect an IFC object directly to Geometry, or use the Geometry output of Deconstruct Object/Deconstruct Element Type.
- Connect a colour, a native Grasshopper material, or an IFC Material to Material. An IFC material supplies its display colour and transparency; a material set uses its first styled part, matching Deconstruct Material's Colour output. An unstyled IFC material cannot supply a shader: choose a colour/material explicitly.
- To display an object's stored IFC style, connect Deconstruct Object's Geometry and Colour outputs to Custom Preview. Colour uses each mesh's surface style first, then the assigned/inherited material colour. These outputs retain their matching order and null colour entries; filter or supply explicit fallback colours for unstyled meshes.
- Hide the upstream object and deconstruct component previews when inspecting the custom result, so their standard shading does not overlap it.

Custom Preview's supplied material wins, including its transparency. This is why IFC colours are not baked into preview mesh vertices. IFC material/shader conversion creates a separate native Grasshopper material; it does not replace the material assigned to the source model.

Baking an IFC element still preserves its stored IFC colours, including mesh parts and type/block styling. IFC export is unchanged. Baking Custom Preview itself uses that component's native behavior and is distinct from baking the IFC element.

Sample **08 Materials** includes a colour-free slab Geometry plus IFC concrete Material wired to native Custom Preview. The source/deconstruct previews are hidden for that branch. No additional IfcHopper preview component is needed for this workflow. For explicit class-based display colours, use [Class Colours](CLASS_COLOURS.md), demonstrated in sample **17 Class colours**. Attribute palettes and wireframe styling remain future extensions.

## Preview cost

An element's preview is its body with its openings subtracted. Computing it loads the element's geometry from the IFC file (for models that were read) and runs Rhino mesh booleans for its openings, which can take seconds on large models. This is done once per element and document unit system, and shared by every component and parameter that shows, bakes or deconstructs that element. The results are released with the element.

- Components and Element parameters compute it at the end of their solve when their preview is on, so the viewport only draws finished meshes. A component or parameter with preview off (or disabled) computes nothing.
- Turning a preview on after the solve (component menu, or Enable/Disable Preview on a selection) computes the missing meshes at that moment, and so does changing the Rhino document units. The viewport waits then, not while it draws.
- Undoing a preview change, or showing elements in a parameter that is not IfcHopper's (e.g. a generic Data parameter), computes the missing meshes on the next redraw instead. The viewport then waits once, as it did for every first redraw before.
- **Deconstruct Object** reuses the result: solving it again on the same element does no booleans. Its Geometry output holds copies.
- There is no limit on the number of elements previewed: the cost grows with the elements and openings shown. To keep large models responsive, turn off the preview of components that output many elements (e.g. **Find Objects** on a whole model) and preview a filtered selection.

Measured with `--check-cut-bodies` (one wall with one opening, Windows x64): the solve computed the wall and its opening once each (about 0.2 s in Rhino 8 and 0.4 s in Rhino 9, including first-use costs). The bounds for the first redraw of four previews sharing them took 3–6 ms and computed nothing. A representative large model has not been profiled.

## Compatibility and checks

Beta.3 deliberately changes the earlier beta behavior: automatic IFC-coloured previews and vertex colours on implicit/deconstructed meshes are removed. Existing component GUIDs, IO positions and types, IFC style data and bake colours are preserved. Definitions that relied on automatically coloured meshes should add explicit Custom Preview wiring.

```powershell
dotnet build IfcHopper/IfcHopper.csproj
dotnet run --project tools/SampleBuilder -f net8.0-windows -- --check-custom-preview
dotnet run --project tools/SampleBuilder -f net8.0-windows -- 6 7 8 11
```

The headless Rhino check instantiates native Custom Preview components and inspects their public display items: colour-free geometry, the requested shader colour/transparency, direct IFC material conversion and deconstructed Colour workflows. It covers unstyled objects, assigned/type-inherited materials, explicit surface colours, repeated solves, unchanged source styles and baked IFC mesh colours. It validates native preview inputs rather than captured viewport pixels. Interactive display modes, minimum Rhino 8.20 and macOS remain unverified.

Validated on 2026-11-15 with Windows x64, Rhino 8.37.26307.15001 and .NET 8.0.21. The solution build and all 220 Core tests passed without skips; samples 06, 07, 08 and 11 regenerated and solved, including the native Custom Preview and opening-volume regressions. NuGet vulnerability auditing still reported network warnings.
