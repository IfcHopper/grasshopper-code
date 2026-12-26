# Release notes

## 1.2.0

Parametric geometry: IfcHopper writes and reads the solid geometry of IFC, not only meshes. That covers:

- extruded, revolved and swept solids of every IFC profile type;
- swept disks and solids along alignments;
- CSG primitives, booleans and half-space clippings;
- Rhino Breps, written as advanced Breps.

A file written by IfcHopper reads back as it was written. Objects also get Axis, FootPrint and Box representations. Requirements are unchanged from 1.1.0. See the [design notes](PARAMETRIC_GEOMETRY.md) for the details and the checks of each kind.

### Upgrading from 1.1

**Saved definitions** from 1.1 and 1.0 open with their wires and values.

**New component versions.** Geometry now means meshes, Breps and solids. Seven components therefore have new versions with new GUIDs: Object, Modify Object, Element Type, Modify Element Type, Opening, Deconstruct Object and Deconstruct Element Type. Saved definitions keep the old versions, which are hidden from the toolbar. These still facet Breps and solids into meshes and give meshes, as in 1.1. Grasshopper's **Upgrade Components...** command replaces them with the new versions, keeping values, wires and shown inputs. Upgraded components keep Rhino Breps as Breps and IfcHopper solids as solids, so the file they write changes.

**New inputs and outputs** were added at the end of components, as described in [Compatibility after 1.0](DEVELOPMENT.md#compatibility-after-10):

- Axis and Footprint on the new **Object** and **Modify Object**, and as outputs of the new **Deconstruct Object**;
- Meshes Only on **Write IFC**;
- Length In and Length Out on **Vertical Layout from Vertices**.

**Toolbar:** the new components are in a new panel, **6 - Geometry**. Alignment is now panel 7, Utilities 8 and Params 9. **Read IFC Header** moved from File to Utilities.

**Changed: Box representation.** Every element with a Body is now written with a Box representation (an `IfcBoundingBox` in a `Box` subcontext), also by the old component versions. Files written from a 1.1 definition therefore differ from those written by 1.1 by these entities.

**Changed: half-space clippings.** The reader kept the wrong side of every half-space clipping (`IfcBooleanClippingResult`), so walls and members clipped by roof planes were cut on the wrong side. They now keep the side IFC 4.3 defines by the AgreementFlag, which is also how IfcOpenShell draws them.

**Changed: sections along alignments.** Sectioned solids (`IfcSectionedSolidHorizontal`) and derived reference sweeps read from files were faceted with vertical sections. Their sections now lie square to the alignment in 3D, as IFC 4.3 and IfcOpenShell place them. The difference grows with the gradient: at 2 % a section leans 1.1°.

**Changed: profiles read from files.** Profiles keep their fillet and edge radii and flange slopes. Rounded rectangles, trapeziums, asymmetric I, Z, centre line, mirrored and crane rail profiles are now drawn. Before, radii and slopes were ignored and those types were skipped.

**Changed: bake.** Elements bake their solids and Breps as Rhino Breps, cut by their openings, and their meshes as one mesh; the objects of an element are grouped. Block definitions of types hold Breps. **Bake as meshes** in the Element parameter menu bakes one mesh per element, as 1.1 did. This applies to the old component versions too, since they give the same Element values.

**Changed for scripts:** `ProductDefinition.Geometry` is obsolete: use `Body`, the list of body items (meshes, solids and Breps). `Geometry` still gives the Body faceted, and setting it replaces the Body with those meshes.

### Profiles and solids

- **Profile** makes any parameterised IFC profile. You choose the type from the component menu: rectangle, rounded and hollow rectangles, circle and hollow circle, ellipse, trapezium, I and asymmetric I, L, T, U, C, Z and the IFC2X3 crane rails. Its inputs are that type's dimensions, in document units.
- **Curve Profile** makes a profile from planar Rhino curves:
  - an outer curve, with optional holes, gives an arbitrary profile;
  - an open curve gives an open profile;
  - a curve with a thickness gives a centre-line profile.

  Lines, arcs and ellipses stay exact; other curves are kept as NURBS.
- **Composite Profile**, **Derived Profile** and **Mirrored Profile** are the IFC profile operators. **Deconstruct Profile** gives a profile's type, dimensions and exact curves.
- **Extrusion**, **Tapered Extrusion**, **Revolution** and **Tapered Revolution** make IFC swept area solids. Their Cap input, true by default, can be set to false to leave the ends open. An uncapped plain extrusion or whole revolution is written as an IFC surface (`IfcSurfaceOfLinearExtrusion`, `IfcSurfaceOfRevolution`).
- **Sweep** sweeps a profile along a curve: with a fixed reference direction (`IfcFixedReferenceSweptAreaSolid`), or on a plane, cylinder, sphere or torus (`IfcSurfaceCurveSweptAreaSolid`). **Swept Disk** makes pipes and bars (`IfcSweptDiskSolid`); along a polyline, with an optional fillet radius, it makes an `IfcSweptDiskSolidPolygonal`.
- **Sectioned Solid** (`IfcSectionedSolidHorizontal`) and **Alignment Sweep** (`IfcDirectrixDerivedReferenceSweptAreaSolid`) follow an alignment:
  - optionally they follow its cant;
  - a sectioned solid can also have vertical sections, for walls that stay plumb.

  They are written as such in IFC4X3, and faceted with a warning in IFC4 and IFC2X3.
- **Block**, **Pyramid**, **Cone**, **Cylinder** and **Sphere** are the IFC CSG primitives. Each has defaults of about a metre in the document units, so it shows a solid as soon as it is placed. Block takes X, Y and Z intervals, and Pyramid X and Y intervals and a Height. By default both are centred on the origin and stand on the XY plane.
- **Solid Boolean** gives the union, difference or intersection of two solids, closed Breps or closed meshes.
- **Half Space** makes a half space: plain, boxed, or bounded by a polygon. **Clip** cuts solids with half spaces (`IfcBooleanClippingResult`).
- **Deconstruct Solid** gives the kind of any solid and its values: profile, position, depth, axis, directrix, radii, alignment and cross sections, primitive dimensions, boolean operands and half spaces. For an element with openings, it gives the uncut body and the cutting solids.
- Each geometry component gives the IfcHopper **Solid** and its Rhino **Brep**. The Brep is built only when something is connected to it. Solids preview as Breps, cast to Breps and meshes, and can be internalised in the new **Solid** parameter. Solids along alignments, and booleans of meshes or Breps, cannot be internalised: keep them connected. **Profile** and **Half Space** parameters can be internalised too.

### Breps, bodies and representations

- **Rhino Breps** in the Geometry input of the new components are written as `IfcAdvancedBrep`s: B-spline and elementary surfaces, with their trimming edges and voids. Open Breps are written as surface models of advanced faces. Advanced Breps in files are read back as Rhino Breps. IFC2X3 has no advanced Breps, so they are faceted there, with a warning. SubDs are still faceted.
- **Mixed bodies:** a Body can hold meshes, solids and Breps together, in elements and in types. It is written with the most specific IFC representation type.
- **Openings:** the new Deconstruct Object gives a cut body for each item an opening reaches. It previews and casts as the body less the openings. Connected to another Geometry input, a cut body is written as an `IfcBooleanResult` difference.
- **Reading:** every kind above is read back as the solid it was written as, with its profile, position and values, in the file's units and angles. A file written by IfcHopper reads back unchanged. From other software, these are also read as solids: sweeps trimmed by StartParam and EndParam (the part between them), Brep faces on surfaces of linear extrusion and revolution (as B-splines), polygonal bounded half spaces with arcs in their boundary (exact), `IfcSectionedSurface` (an open Brep), sectioned solids whose positions have other axes (turned as IfcOpenShell turns them) and `IfcSectionedSpine` (a closed Brep, swept as xBIM builds it). Where IFC leaves the shape open, IfcHopper follows those tools. The new Deconstruct Object gives solids and Breps; the old one still gives meshes.
- **In place:** unchanged solids keep their entities when a file is written back. When a Body changes, its unchanged items are kept and only the changed ones are written anew. A replaced item, and every item of a deleted object, is deleted with what nothing else uses: its faces and edges, profiles, positions and boolean operands.
- **Axis and Footprint:** curves on the new Object and Modify Object are written as the Axis (`Curve2D` or `Curve3D`) and FootPrint (`Curve2D` or `GeometricCurveSet`) representations. Deconstruct Object reads them back. A footprint must lie in the XY plane of the object's placement.
- **Box:** a bounding box of the Body is written in object coordinates. It is written again when the Body changes in place.
- **Bake:** solids and Breps bake as Breps: those of an element with its openings subtracted, each object named after its element with its IFC class, GlobalId and colour, grouped per element. Types bake as blocks of Breps. Solid outputs, such as those of the geometry components and Deconstruct Solid, bake as their Breps.
- **Meshes Only** on Write IFC writes every body faceted, as 1.1 did, for viewers that read solids badly. Axis, FootPrint and Box are still written. It applies to that write only.
- **IFC2X3 composite curves** are now written with `SelfIntersect` `.F.` instead of `$`, which IFC2X3 refuses. This affected open profiles and directrices with arcs.
- **Reading fix:** non-uniformly scaled derived profiles and mapped items in IFC4X3 files are read with their correct second scale. xBIM 6.1.605 derives it as 1.

### Other changes

- **Vertical Layout from Vertices** can set out a parabola by its horizontal lengths in and out, through the new last inputs Length In and Length Out. Unequal lengths give an unsymmetrical curve: two parabolas meeting at the vertex station.
- Solid and Brep previews draw their edges 1 pixel wide.
- The **Half Space** Boundary input takes any closed planar curve, not only polylines; its arcs are written exact. An internalised half space saves its boundary as a polygon, with a warning.
- **Writing to one file twice at once**, for example from two Write IFC components given the same path, could fail with "Access to the path is denied" on Rhino 8 and Rhino 9. The writes now replace the file in turn, and a file another program holds for a moment, such as a virus scanner, is tried again a few times.
- **Rhino 8 in .NET Framework mode:** the `net48/` folder of the ZIP and Yak no longer carries its own copies of libraries Rhino 8 provides (System.Memory, System.Buffers, System.Runtime.CompilerServices.Unsafe, System.Numerics.Vectors, System.Threading.Tasks.Extensions and Microsoft.Bcl.AsyncInterfaces). The build left them out, but the packages since 1.0.0-beta.5 put them back. In this mode a second copy of such a library can break type identity, depending on which plugin loads first; see [.NET Framework mode](BUILDING.md#net-framework-mode-rhino-8-on-windows).
- New sample **20 Parametric geometry**: a pavilion built only from IFC solids, written once with solids and once with Meshes Only.

### Known issues

- IfcOpenShell 0.9.0.post1 validates the files IfcHopper writes. A few valid entities it draws differently, or not at all:
  - it does not draw `IfcRightCircularCone` and `IfcRightCircularCylinder`, so a difference with a cylinder is drawn uncut;
  - it does not draw an `IfcSweptDiskSolidPolygonal` with a fillet radius;
  - it does not draw a fixed reference sweep along a B-spline;
  - it turns the profile of a fixed reference sweep a quarter turn from IFC 4.3, which puts the profile's x-axis along the reference;
  - it applies the operator of derived and mirrored profiles twice, also at the end of tapered extrusions;
  - it ignores the end profile of tapered revolutions;
  - it ignores StartParam and EndParam of alignment sweeps;
  - it tilts every section of a sectioned solid by the Axis of the first position, so sections whose Axis turns with the line (tilted along a curve, or vertical with changing cant) end differently from IfcHopper, which tilts each by its own;
  - it does not draw `IfcSectionedSpine`;
  - it reports `IfcSurfaceWeightsPositive` for every rational B-spline surface, including one it builds itself.

  Sample 20 shows several of these. The Meshes Only file draws the same everywhere.
- **Not read** (reported as skipped or faceted):
  - sweeps trimmed inside a B-spline segment, by lengths inside an ellipse or B-spline, or by parameter values on an `IfcIndexedPolyCurve`, which IFC does not parameterise;
  - sectioned surfaces with guide curves;
  - half spaces on surfaces other than planes.
- `IfcFacetedBrep` is read as a closed mesh, as before.
- **Cut bodies and booleans** need Rhino to compute their meshes, and Rhino's mesh booleans can fail. Breps from other software whose faces are bounded only by seams have not been tried.
- The issues of 1.1.0 remain.

### Validation

- Release (2026-12-26), Windows x64, SDK 10.0.401: the Release build had no warnings; all 1228 Core tests passed on .NET 8, .NET 10 and .NET Framework 4.8, with no skips. All 20 samples were regenerated against the Release build in headless Rhino 8.38.26343.13001 (.NET 8) with only their expected messages; the IFC files changed only in their time stamps. All 20 SampleBuilder host checks (added-parameter, alignment, alignment-solid, alignment-view, axis-footprint, Brep, class-colour, colour-preview, CSG, custom-preview, cut-body, geometry, goo, input, large-coordinate, profile, runtime-message, saved-sample, solid and sweep) passed in headless Rhino 8.38.26343.13001 (.NET 8) and Rhino 9.2.26342.13001 (.NET 10), against the Release build and against the `net8.0/` (Rhino 8) and `net10.0/` (Rhino 9) folders of the extracted release ZIP. The cut-body check skips one step in both: headless Rhino raises no event when the document units change.
- Rhino 8.38.26343.13001 in .NET Framework mode (.NET Framework 4.8.10011), started with `/netfx` and loading the `net48/` folder of the extracted release ZIP: a script opened all 20 samples in Grasshopper, imported the Rhino file sample 07 needs, switched on their Write toggles and solved them. The libraries Rhino provides loaded only from Rhino's System folder. The runtime messages were the same as with the same script in Rhino 8 on .NET 10 and the `net10.0/` folder. All 20 written IFC files had the same values, apart from number formatting (.NET Framework writes 17 digits, and `0.` for negative zero) and last-digit differences below 1e-12; only the clothoids fitted by **Horizontal Layout from Curve** in sample 19 differed, by up to 7.8e-7 relative (0.2 mm on its 230 m radii). The SampleBuilder host checks cannot run in this mode.
- The maintainer tested alpha builds of 1.2 by hand in the Rhino 8 window.
- Not verified: macOS, Rhino 8.20, use by hand in the Rhino 9 window, clean installation, update and uninstall from the Package Manager, and Tekla Live Link.

## 1.1.0

Alignments and linear referencing for IFC 4.3: read, create and edit `IfcAlignment` with its layouts and referents, place objects along an alignment with `IfcLinearPlacement`, and draw alignments in plan, profile and 3D. Requirements are unchanged from 1.0.0.

### Upgrading from 1.0.2

Definitions saved with 1.0.2, 1.0.1 or 1.0.0 open with their wires and values. No component, input or output was removed, renamed or reordered, and component GUIDs are unchanged. New inputs and outputs were added at the end of components, as described in [Compatibility after 1.0](DEVELOPMENT.md#compatibility-after-10): Perpendicular on **Linear Placement** and **Deconstruct Linear Placement**, Offset Distances, Lateral Offsets, Vertical Offsets and Offsets Perpendicular on **Deconstruct Alignment**, Side, Width, Superelevation and Transition on **Deconstruct Referent**, Alignments on **Project**, **Modify Project** and **Deconstruct Project**, on the facility and facility part components and on **Modify Facility**, **Modify Facility Part**, **Deconstruct Facility** and **Deconstruct Facility Part**, and Linear Placement on **Deconstruct Object**, **Site**, **Facility**, **Facility Part** and **Space**. The Utilities panel is now panel 7 and Params panel 8.

**Changed:** objects and sectioned solids placed on a curve with cant are now tilted by the cant and raised with the track centre, and objects along Bloss, cosine and sine transitions now have a placement. Read IFC gives other positions for them than 1.0.0 did.

**Changed:** a vertical offset of **Linear Placement** is now perpendicular to the alignment, as IFC 4.3 measures it, instead of straight up: on a gradient the object lies the offset times the gradient further back along the line, and slightly lower (3.5 mm back for 10 cm on a 3.5 % grade). Set the new last input Perpendicular to false to keep the position of 1.0. Read IFC places the vertical offsets of linear placements in files perpendicular too, and a longitudinal offset along the sloping tangent, as IFC 4.3 says.

### Alignments

- Alignments in IFC4X3 files can be read. **Deconstruct Project** has a new last output, Alignments. **Deconstruct Alignment** gives the curve, length, layouts, referents and child alignments; **Deconstruct Layout** lists the segments of a horizontal, vertical or cant layout; **Deconstruct Referent** gives the distance along and the station. The curve is a polycurve: straights are lines, level curves and vertical arcs on a straight are arcs, and transitions and curves with a gradient are NURBS curves within the document tolerance. With cant, its height is that of the track centre. Plan Curve is the horizontal curve only, in which all circular curves are arcs.
- All IFC transition curves are evaluated: clothoid, cubic, Helmert, Bloss, cosine, sine and Viennese bend. Objects and sectioned solids placed along such curves were skipped or had no placement before.
- **Changed:** objects and sectioned solids placed on a curve with cant (`IfcSegmentedReferenceCurve`) are now tilted by the cant and raised with the track centre. Before, cant was ignored.
- Alignments can be created and written to new and existing IFC4X3 files. **Horizontal Layout** and **Vertical Layout** take lists of segment types, lengths and radii or gradients, or a Rhino curve; **Cant Layout** takes lists. **Alignment** combines them, with an optional start station. Connect it to the new last input Alignments of **Project** or **Modify Project**. All segment types of IFC 4.3 can be created: clothoid, cubic, Helmert, Bloss, cosine, sine and Viennese bend in plan and cant, and clothoids in height. They come from the lists: a Rhino curve with spans other than lines and arcs (and parabolas in height) is an error. Horizontal Layout takes Gravity Heights for Viennese bends, and Vertical Layout takes End Radii for clothoids, whose end gradient follows from their radii.
- **Design from vertices**, in the order a designer works: **Horizontal Layout from Vertices** takes the points where the straights meet and, at each vertex, a radius and the lengths and type of the transitions in and out; **Vertical Layout from Vertices** takes the stations and heights where the gradients meet and a parabolic or circular vertical curve of a given radius at each. They give the usual layouts, with the tangent lengths and the stations where each curve starts and ends, and name the vertex whose curves do not fit. **Ground Profile** drapes an alignment over meshes, surfaces or Breps for the existing ground, and the new last input Ground of **Alignment Profile View** draws it under the line, or alone for an alignment without heights yet. The ground is not written to IFC.
- **Child alignments**: an **Alignment** without a horizontal layout gives other heights, and cant, to the horizontal layout of another alignment, such as a drainage channel along a track. Connect it to the Alignments input of **Alignment** or **Modify Alignment**. It is written with only its own layouts, on the horizontal curve of its parent.
- **Referent** makes named points at a distance along an alignment, such as stations and landmarks, with an optional station value. Connect it to the Referents input of **Alignment**.
- **Modify Alignment** edits an alignment of a file: name, description, type, layouts, start station, referents, child alignments, property sets and classifications. Connect the result to **Apply Edits**. Objects placed along the alignment move with it, with their geometry and parts, when the file is written. Alignments left out of the Alignments input of **Modify Project** are deleted; the objects along them keep their position, with a warning.
- **Linear Placement** places objects at a distance or a station along an alignment, with offsets, an orientation and the choice to follow the cant. Connect it to a Placement input: in IFC4X3 files the object stays linked to the alignment (`IfcLinearPlacement` with a Cartesian fallback, and `IfcRelPositions`). The alignment must be in the same project. In IFC4 and IFC2X3 files the object is written at a fixed position, with a warning.
- **Deconstruct Object**, **Site**, **Facility**, **Facility Part** and **Space** have a new last output, Linear Placement, shown with the advanced parameters. **Deconstruct Linear Placement** gives its alignment, distance, offsets and station.
- Objects with a linear placement can be moved with **Modify Object**. Before, writing the file failed.
- Linear placements always state their orientation (`Axis` and `RefDirection`, as directions in the coordinate system of the alignment), so IfcOpenShell and Bonsai show objects as IfcHopper does, upright on a gradient unless they follow the cant. IFC 4.3 is not clear on which coordinate system these directions are in: software that takes them relative to the tangent of the line turns the objects by the direction of the alignment. Files of the 1.1 previews, which gave them relative to the tangent, are still read correctly.
- **Offset alignments**: the new **Offset Alignment** gives a line at offsets from another alignment, such as the edge of a road, a kerb or a cable trough: lateral and vertical offsets at distances along it, which change linearly between them. Connect it to the Alignments input of **Alignment** or **Modify Alignment**. It is written as an alignment whose line is an `IfcOffsetCurveByDistances` on the line of its parent. Objects placed along it are written along its parent, with the offsets added, since few programs read offset curves. **Deconstruct Alignment** has three new last outputs: Offset Distances, Lateral Offsets and Vertical Offsets. Sample 18 has a cable trough along the track.
- **Vertical offsets perpendicular or straight up**: vertical offsets of **Linear Placement** and **Offset Alignment** are perpendicular to the line of the alignment by default, tilted back by its gradient, which is how IFC 4.3 measures `OffsetVertical` and how IfcOpenShell places them. Their new last input Perpendicular, set to false, puts them straight up instead, such as a footpath 15 cm above a road; they are written with an `OffsetLongitudinal` that makes up the difference, and read back as straight up. Road edges from **Road Edges** are straight up. **Deconstruct Linear Placement** has a new last output Perpendicular, and **Deconstruct Alignment** Offsets Perpendicular.
- **Horizontal Layout from Curve** fits lines, circular arcs and transitions (clothoid, Bloss, cosine, sine or Helmert) to a freeform curve, such as a sketched line, within a tolerance, and gives the largest deviation. Designed lines come back with their own segments; for sketches, the transitions follow the curvature in parts. Horizontal Layout still refuses spans other than lines and arcs. Sample 19 fits a sketched path.
- **Width and superelevation events**: **Width Event** and **Superelevation Event** make referents of type WIDTHEVENT and SUPERELEVATIONEVENT with `Pset_Width` and `Pset_Superelevation`: the width of a road and its cross slope at a distance along its alignment, on one side or both. **Road Edges** turns them into the left and right edges as offset alignments, with heights from the width and the cross slope. IFC does not define CONST widths nor the sign of a cross slope: IfcHopper keeps the previous width up to a CONST event, and takes a positive cross slope as rising away from the line. **Deconstruct Referent** has four new last outputs: Side, Width, Superelevation and Transition. The plan view draws widths across the line, and the views label the events with their values. Sample 19 has widths, cross slopes and edges for its road.
- **Facilities reference their alignments**: the facility components (Railway, Road, Bridge and the others), the facility part components, **Modify Facility** and **Modify Facility Part** have a new last input Alignments, and **Deconstruct Facility** and **Deconstruct Facility Part** a new last output, shown with the advanced parameters. A railway can reference the alignments of its tracks (`IfcRelReferencedInSpatialStructure`); the alignments stay in the project, so connect them to Project too. Sample 18 references the track from the railway.
- **Move Model** moves models with alignments: objects placed along an alignment stay linked to it. Before, files with objects placed along an alignment were refused.
- Alignments that a file stores in a site or facility instead of directly under the project are read too, with a warning.
- IFC4 and IFC2X3 files have no alignments, so they are left out with a warning. The same goes for alignments without a horizontal layout, such as a child alignment connected to Project instead of to its parent.
- **Alignment Plan View**, **Alignment Profile View** and **Alignment 3D View** draw an alignment in the viewport: the line coloured by segment type, stations from its referents (including jumps), segment types and radii, gradients and vertical curves with their PVI on a long section on any plane, the profile as a surface along the line in 3D, and the referents. Heights can be exaggerated. Bake adds the drawing with its text. The Distances output gives the labelled stations for **Linear Placement**. See [viewing alignments](ALIGNMENT.md#viewing-alignments-step-8).
- New sample **18 Alignment**: a railway alignment with stations, sleepers along it by distance and signals by station, a drainage channel as its child alignment, its plan, profile and 3D views, and a road alignment from Rhino curves.
- The new components are in their own panel, **6 - Alignment**. Utilities is now panel 7 and Params panel 8.
- Definitions saved with an earlier version open without "Archive is corrupt" errors when a component has gained parameters.

### Other changes

- **Move Model** no longer refuses files with objects that IfcHopper does not support, such as annotations, surface features and grids. They are not in the preview, but **Write IFC** moves them with the rest of the file, and Move Model tells how many there are.

### Known issues

- Objects placed on a grid (`IfcGridPlacement`) have no placement in the model. **Read IFC** warns about them, and a file with them cannot be moved or converted to another IFC version.
- The net8.0 build ships System.Drawing.Common and System.Resources.Extensions 10.x; their effect on Rhino 8 for Mac is unverified. [#51](https://github.com/IfcHopper/grasshopper-code/issues/51)
- Previews are not prepared again after undoing a preview change, and in hosts that raise no unit-change event; they are then computed on the first redraw.
- Faces of tessellated meshes (`IfcTriangulatedFaceSet`, `IfcPolygonalFaceSet`) are still loaded with the file, so very large tessellated models still need several GB after **Read IFC**.

### Validation

- Release (2026-12-21), Windows x64, SDK 10.0.401: the Release build had no warnings; all 791 Core tests passed on .NET 8, .NET 10 and .NET Framework 4.8, with no skips. All 19 samples were regenerated against the Release build in headless Rhino 8.38.26343.13001 (.NET 8) with only their expected messages; the IFC files changed only in their time stamps. The added-parameter, alignment, alignment-view, class-colour, colour-preview, custom-preview, cut-body, goo, input, large-coordinate, runtime-message and saved-sample checks passed in headless Rhino 8.38.26343.13001 (.NET 8) and Rhino 9.2.26342.13001 (.NET 10). The saved-sample, input, runtime-message, added-parameter, alignment and alignment-view checks also passed with the `net8.0/` (Rhino 8) and `net10.0/` (Rhino 9) folders of the extracted release ZIP.
- The maintainer tested a build of the same code (1.1.0-alpha.14) by hand in the Rhino 9.2.26342.13001 window (.NET 10) before the release.
- Not verified: macOS, Rhino 8.20, Rhino 8 in .NET Framework mode (`net48/`) for this release, use by hand in the Rhino 8 window, clean installation, update and uninstall from the Package Manager, and Tekla Live Link.

## 1.0.2

Adds **Colour Preview**, to see IFC objects in their colours without deconstructing them. Requires Grasshopper 1 in Rhino 8.20+ (.NET 8 or .NET 10) or Rhino 9 (.NET 10), and on Windows also Rhino 8 in .NET Framework mode. The ZIP and Yak carry `net8.0/`, `net10.0/` and `net48/`; keep them together when installing from the ZIP. The maintainers test on Windows with the current Rhino 8 and Rhino 9; earlier Rhino 8 releases and macOS are supported but not tested by them. Report issues with the Rhino service release, operating system, runtime and a minimal shareable example.

### Upgrading from 1.0.1

One component was added; no existing component, input or output was added, removed, renamed or reordered, and component GUIDs are unchanged. Definitions saved with 1.0.1 or 1.0.0 open with their wires and values. A definition that uses **Colour Preview** needs 1.0.2 or later.

### New

- **Colour Preview** (Utilities) shows IFC objects in their colours from the file, without deconstructing them: each mesh in its surface style, else in its element's material colour, with transparency; a **Fallback** colour for meshes with neither. Connect elements, spatial objects or the project, e.g. Find Objects' Elements. It draws the meshes of the standard previews, which are computed once per element and shared, so showing colours copies no geometry. Baking it bakes the elements with their colours. Sample 06 uses it. See [Explicit colour preview](PREVIEW.md#colour-preview).

### Known issues

The known issues of 1.0.1 still apply.

### Validation

- Release (2026-12-19), Windows x64, SDK 10.0.401: the Release build had no warnings; all 367 Core tests passed on .NET 8, .NET 10 and .NET Framework 4.8, with no skips. All 17 samples were regenerated against the Release build in headless Rhino 8.38.26343.13001 (.NET 8) with only their expected messages; the IFC files changed only in their time stamps. The runtime-message, custom-preview, cut-body, input, goo, saved-sample, large-coordinate, class-colour and new colour-preview checks passed in headless Rhino 8.38.26343.13001 (.NET 8) and Rhino 9.2.26342.13001 (.NET 10). The colour-preview check covers style, material and Fallback colours, parts, elements below spatial objects, duplicates, warnings, baking and doing no work while hidden. The saved-sample, input, runtime-message and colour-preview checks also passed with the `net8.0/` (Rhino 8) and `net10.0/` (Rhino 9) folders of the extracted release ZIP.
- In the Rhino 9.2 window (.NET 10), a development build of the same code showed the 1.6 GB city model through **Colour Preview** connected to the project: all 252,464 elements in 5,072 colours, without messages; the whole solve took 361 s.
- Not verified: macOS, Rhino 8.20, Rhino 8 in .NET Framework mode (`net48/`) for this release, use by hand in the Rhino window, clean installation, update and uninstall from the Package Manager, and Tekla Live Link.

## 1.0.1

Faster loading and much less memory for large tessellated models. Requires Grasshopper 1 in Rhino 8.20+ (.NET 8 or .NET 10) or Rhino 9 (.NET 10), and on Windows also Rhino 8 in .NET Framework mode. The ZIP and Yak carry `net8.0/`, `net10.0/` and `net48/`; keep them together when installing from the ZIP. The maintainers test on Windows with the current Rhino 8 and Rhino 9; earlier Rhino 8 releases and macOS are supported but not tested by them. Report issues with the Rhino service release, operating system, runtime and a minimal shareable example.

### Upgrading from 1.0.0

No component, input or output was added, removed, renamed or reordered, and component GUIDs are unchanged. Definitions saved with 1.0.0 open with their wires and values. **Read IFC** now reads mesh coordinates from the file when they are first needed, so keep the file unchanged after reading it (see below).

### Fixes and changes

- Geometry of models with very many styled meshes loads in seconds. Before, finding each mesh's colour searched every style in the file, so the time grew with the square of the number of meshes: a 1.6 GB city model with 252,000 meshes, each with its own style, needed about an hour before any element had geometry, and its previews seemed not to load. It now loads all of them in about 35 s outside Rhino.
- **Read IFC** needs much less memory for tessellated models, and reads them faster. The point coordinates of meshes (`IfcCartesianPointList3D`), most of the data of such files, are no longer loaded with the file: each element's coordinates are read from the file when its geometry is first needed. The geometry is the same as before. Measured outside Rhino on the 1.6 GB city model: **Read IFC** takes 56 s instead of 79 s and keeps 5.9 GB instead of 12.5 GB; with every element's geometry loaded, the process peaks at 12.2 GB instead of 18.7 GB. **Keep the file unchanged after Read IFC**: if it is changed, moved or deleted, previews of elements not shown yet warn that the file must be read again, and anything else that needs their geometry (deconstructing it, writing the model to a new file) fails with the same message; recompute **Read IFC** to fix it. Writing back in place already required an unchanged file.

### Known issues

- Objects placed along a curve with transitions other than clothoids and polynomial curves (e.g. Bloss, cosine or sine), or on a grid, have no placement in the model. **Read IFC** warns about them, and a file with them cannot be moved or converted to another IFC version. Cant is ignored.
- The net8.0 build ships System.Drawing.Common and System.Resources.Extensions 10.x; their effect on Rhino 8 for Mac is unverified. [#51](https://github.com/IfcHopper/grasshopper-code/issues/51)
- Previews are not prepared again after undoing a preview change, and in hosts that raise no unit-change event; they are then computed on the first redraw.
- Faces of tessellated meshes (`IfcTriangulatedFaceSet`, `IfcPolygonalFaceSet`) are still loaded with the file, so very large tessellated models still need several GB after **Read IFC**.

### Validation

- Release (2026-12-19), Windows x64, SDK 10.0.401: the Release build had no warnings; all 367 Core tests passed on .NET 8, .NET 10 and .NET Framework 4.8, with no skips. The new tests compare the geometry, faces and colours read with deferred coordinates against a full read of IFC2X3, IFC4 and IFC4X3 files, including the public buildingSMART fixtures, and cover malformed, changed and deleted files. All 17 samples were regenerated against the Release build in headless Rhino 8.38.26343.13001 (.NET 8) with only their expected messages; the IFC files changed only in their time stamps. The runtime-message, custom-preview, cut-body, input, goo, saved-sample, large-coordinate and class-colour checks passed in headless Rhino 8.38.26343.13001 (.NET 8) and Rhino 9.2.26342.13001 (.NET 10). The saved-sample, input and runtime-message checks also passed with the `net8.0/` (Rhino 8) and `net10.0/` (Rhino 9) folders of the extracted release ZIP.
- On the 1.6 GB city model, every element's geometry, face and colour was identical to 1.0.0 (checksum over every vertex). In the Rhino 9.2 window (.NET 10), a development build of the same code read the model and showed all 253,688 objects found by **Find Objects** without messages.
- Not verified: macOS, Rhino 8.20, Rhino 8 in .NET Framework mode (`net48/`) for this release, use by hand in the Rhino window, clean installation, update and uninstall from the Package Manager, and Tekla Live Link.

## 1.0.0

The first stable release of IfcHopper: create, read, edit and delete objects in IFC2X3, IFC4 and IFC4X3 files in Grasshopper. Definitions saved with 1.0 keep working in later versions, see [Compatibility after 1.0](DEVELOPMENT.md#compatibility-after-10). Alignments are planned for 1.1, see the [release plan](DEVELOPMENT.md#release-plan).

Requires Grasshopper 1 in Rhino 8.20+ (.NET 8 or .NET 10) or Rhino 9 (.NET 10), and on Windows also Rhino 8 in .NET Framework mode. The ZIP and Yak carry `net8.0/`, `net10.0/` and `net48/`; keep them together when installing from the ZIP. The maintainers test on Windows with the current Rhino 8 and Rhino 9; earlier Rhino 8 releases and macOS are supported but not tested by them. Report issues with the Rhino service release, operating system, runtime and a minimal shareable example.

### Upgrading from rc.1

No component, input or output was added, removed, renamed or reordered, and component GUIDs are unchanged. Definitions saved with rc.1 open with their wires and values. When upgrading from a beta, read the upgrade notes of the versions in between as well.

### Fixes and changes

- Files with objects placed on a grid (`IfcGridPlacement`) can be read, with a warning that these objects have no placement. Before, **Read IFC** failed.
- Edits of property sets, classifications, attributes and child lists are no longer lost when another Modify component edits the same object after it without touching them. Before, the file was written without the first edit and without a message.
- The IfcHopper tab in Grasshopper's toolbar shows the plugin icon when tab icons are enabled in Grasshopper's display settings. Before, the tab had no icon. [#142](https://github.com/IfcHopper/grasshopper-code/issues/142)
- The samples ZIP stores its folder paths with forward slashes. Up to 1.0.0-rc.1 it used backslashes, which some macOS and Linux tools extract as flat file names such as `IfcHopper samples\01 First building.gh`; the files themselves are unchanged.
- The release packages can be reproduced: building them again from the release tag gives the same SHA-256 hashes, see [Check the hashes by rebuilding](RELEASING.md#check-the-hashes-by-rebuilding). The plugin's assemblies no longer contain the path of the folder they were built in. [#141](https://github.com/IfcHopper/grasshopper-code/issues/141)

### Known issues

- Objects placed along a curve with transitions other than clothoids and polynomial curves (e.g. Bloss, cosine or sine), or on a grid, have no placement in the model. **Read IFC** warns about them, and a file with them cannot be moved or converted to another IFC version. Cant is ignored.
- The net8.0 build ships System.Drawing.Common and System.Resources.Extensions 10.x; their effect on Rhino 8 for Mac is unverified. [#51](https://github.com/IfcHopper/grasshopper-code/issues/51)
- Previews are not prepared again after undoing a preview change, and in hosts that raise no unit-change event; they are then computed on the first redraw.

### Validation

- Release (2026-12-17), Windows x64, SDK 10.0.401: the Release build had no warnings; all 330 Core tests passed on .NET 8, .NET 10 and .NET Framework 4.8, with no skips. All 17 samples were regenerated against the Release build in headless Rhino 8.38.26343.13001 (.NET 8) with only their expected messages; the IFC files changed only in their time stamps. The runtime-message, custom-preview, cut-body, input, goo, saved-sample, large-coordinate and class-colour checks passed in headless Rhino 8.38.26343.13001 (.NET 8) and Rhino 9.0.26300.09401 (.NET 10). The saved-sample, input and runtime-message checks also passed with the `net8.0/` (Rhino 8) and `net10.0/` (Rhino 9) folders of the extracted release ZIP.
- The same day, the packaged build was also tried in the Rhino 8.38.26343.13001 window (.NET 10), driven by a script: all 17 samples opened and solved without errors, and preview, bake, undo of a deleted component, save and reopen, and two chained edits written to a file worked.
- Not verified: macOS, Rhino 8.20, Rhino 8 in .NET Framework mode (`net48/`) for this release, use by hand in the Rhino window, clean installation, update and uninstall from the Package Manager, and Tekla Live Link.

## 1.0.0-rc.1

Requires Grasshopper 1 in Rhino 8.20+ (.NET 8 or .NET 10) or Rhino 9 (.NET 10), and on Windows also Rhino 8 in .NET Framework mode. The ZIP and Yak carry `net8.0/`, `net10.0/` and `net48/`; keep them together when installing from the ZIP. The maintainers test on Windows with the current Rhino 8 and Rhino 9; earlier Rhino 8 releases and macOS are supported but not tested by them. Report issues with the Rhino service release, operating system, runtime and a minimal shareable example.

### Upgrading from beta.5

No component, input or output was added, removed, renamed or reordered, and component GUIDs are unchanged. Definitions saved with beta.5 open with their wires and values. Only the layout of some components and three nicknames on newly placed components change.

### Fixes and changes

- Compact parameters no longer collapse a side (inputs or outputs) that has four parameters or fewer, or where collapsing would hide only one or two rows. **Deconstruct Model** showed only its Project output and now shows Author, Organization and Source too; the **Georeference** component hid its only output and now shows it. **Material**, **Modify Material**, **Deconstruct Context**, **Deconstruct Classification**, **Deconstruct Pset** and **Deconstruct Material** also show every row and no longer have the expand arrow. Components that hide three or more rows collapse as before. See [compact parameters](ADVANCED_INPUTS.md). [PR #144](https://github.com/IfcHopper/grasshopper-code/pull/144)
- **Modify Site**, **Modify Space** and **Modify Facility Part** gave the edited object the same nickname as a child list (Si for Site and Sites, Sp for Space and Spaces, FP for Part and Parts), so the two inputs could not be told apart with nicknames shown. The edited object's input and output now have the nicknames Site, Space and Part. Names, order and types are unchanged; components already in a definition keep the nicknames saved with it.
- Requirements wording: Rhino 8.20 is the minimum because the plugin builds against the Rhino 8.20 SDK. The maintainers test on Windows with the current Rhino 8 and Rhino 9; earlier Rhino 8 releases and macOS are supported but not tested by them.

### Known issues

- The net8.0 and net10.0 builds ship System.Drawing.Common and System.Resources.Extensions 10.x; their effect on Rhino 8 for Mac is unverified. [#51](https://github.com/IfcHopper/grasshopper-code/issues/51)
- Previews are not prepared again after undoing a preview change, and in hosts that raise no unit-change event; they are then computed on the first redraw.

### Validation

- Release candidate (2026-12-16), Windows x64, SDK 10.0.401: the Release build had no warnings; all 326 Core tests passed on .NET 8, .NET 10 and .NET Framework 4.8, with no skips. All 17 samples were regenerated against the Release build in headless Rhino 8.38.26343.13001 (.NET 8) with only their expected messages; the IFC files changed only in their time stamps. The runtime-message, custom-preview, cut-body, input, goo, saved-sample, large-coordinate and class-colour checks passed in headless Rhino 8.38.26343.13001 (.NET 8) and Rhino 9.0.26300.09401 (.NET 10). The saved-sample, input and runtime-message checks also passed with the `net8.0/` (Rhino 8) and `net10.0/` (Rhino 9) folders of the extracted release ZIP. The compact-parameter change was also tried by the maintainer in interactive Rhino on Windows.
- Not verified: macOS, Rhino 8.20, Rhino 8 in .NET Framework mode (`net48/`) for this release, clean installation, update and uninstall from the Package Manager, and Tekla Live Link.

## 1.0.0-beta.5

Requires Grasshopper 1 in Rhino 8.20+ (.NET 8 or .NET 10) or Rhino 9 (.NET 10), and on Windows also Rhino 8 in .NET Framework mode. The ZIP and Yak carry `net8.0/`, `net10.0/` and `net48/`; keep them together when installing from the ZIP. Report issues with the Rhino service release, operating system, runtime and a minimal shareable example.

### Upgrading from beta.4

No component, input or output was added, removed, renamed or reordered, and component GUIDs are unchanged. Definitions saved with beta.4 open with their wires and internalised Context, Units, Georeference and Placement values. Some behaviour is stricter, and existing definitions may now show errors where beta.4 was silent:

- On Modify components, a connected but empty Description, Type or Georeference now clears the value instead of keeping it, and a connected but empty Name is an error ([#62](https://github.com/IfcHopper/grasshopper-code/issues/62)).
- Openings connected to an Elements or Parts input stop **Write IFC** ([#58](https://github.com/IfcHopper/grasshopper-code/issues/58)).
- Objects whose placement cannot be resolved stop new-file writes and **Move Model** ([#61](https://github.com/IfcHopper/grasshopper-code/issues/61)).
- Decimal commas, fractional integers and non-finite numbers are errors ([#43](https://github.com/IfcHopper/grasshopper-code/issues/43), [#60](https://github.com/IfcHopper/grasshopper-code/issues/60), [#100](https://github.com/IfcHopper/grasshopper-code/issues/100)).
- With Write on, writing onto the source file and then writing again asks you to read the file again ([#48](https://github.com/IfcHopper/grasshopper-code/issues/48)).

### Fixes and changes

- Fix a decimal comma in a real value being read as a thousands separator: text such as "1,5" for a property (**Pset**, **Modify** property sets) or a class attribute (Attribute Values) was accepted as 15 and written to the IFC without any message. Such text is now an error that asks for a point as the decimal separator. [#43](https://github.com/IfcHopper/grasshopper-code/issues/43)
- Fix modify components silently skipping empty or invalid items in a connected child list (Sites, Facilities, Storeys, Parts, Spaces, Elements, Contexts, Openings). The skipped children were then left out of the replaced list and deleted from the file, with everything under them, when the model was written back in place. An empty or invalid item is now an error naming the input and the items, and the component outputs nothing for that object, so nothing is deleted. [#44](https://github.com/IfcHopper/grasshopper-code/issues/44)
- Fix **Units** with a list input: an unknown unit in one item (e.g. Length = mm, xx, m) made every later item output nothing. Each item is now checked on its own; only the unknown one is reported and left empty. [#45](https://github.com/IfcHopper/grasshopper-code/issues/45)
- **Write IFC** now refuses to edit a model in place when its source file changed after it was read, with an error asking to read the file again; nothing is written. Before, the edits were applied to the new file content by internal entity numbers, so materials and classifications could silently attach to the wrong objects. This includes writing onto the source file itself and then writing again (e.g. with Write left on): read the file again before the next write. [#48](https://github.com/IfcHopper/grasshopper-code/issues/48)
- Fix editing the type of an object or element type in place in an IFC2X3 or IFC4 file. A type that exists only in IFC4X3 (e.g. RETAININGWALL) made the whole write fail with "Requested value … was not found", and changing the type of an IFC2X3 wall cleared it. Edits now write the type as a new file does: a type the file schema lacks is written as USERDEFINED with the value as object type or element type, with a warning. [#49](https://github.com/IfcHopper/grasshopper-code/issues/49)
- Fix internalised values being ignored on modify inputs and on the property set, classification and material inputs: for example internalised Geometry on **Modify Object** or internalised Contexts on **Modify Project** left the object unchanged with no message. Internalised data now counts as connected, like a wire. [#50](https://github.com/IfcHopper/grasshopper-code/issues/50)
- **Read IFC** and **Read IFC Header** now reject a truncated IFC file (one that does not end with `END-ISO-10303-21;`, e.g. after an interrupted export or copy) with an error. Before, it was read without any message as the part before the cut, often an empty project. Files that are not IFC give an error naming the file. A failed **Write IFC** no longer leaves a `.tmp` file next to the destination. [#54](https://github.com/IfcHopper/grasshopper-code/issues/54)
- Element previews no longer stall the first viewport redraw: an element's cut body (its geometry with the openings subtracted) is computed at the end of the solve, once per element, and shared by every component and parameter that shows, bakes or deconstructs it. Before, each wrapper of the same element computed it again on its first redraw, and **Deconstruct Object** repeated the mesh booleans on every solve. Components with preview off compute nothing. See [preview cost](PREVIEW.md#preview-cost). [#55](https://github.com/IfcHopper/grasshopper-code/issues/55)
- Fix elements that their openings remove entirely, such as wall pieces modelled in window holes, being shown, baked and output by **Deconstruct Object** uncut, with a false "Some openings could not be subtracted" warning. Such meshes are now left out.
- Deleting objects in place (children left out of a connected child list) now also deletes what only they used: shape representations with their meshes and styles, nested objects such as ports, and property and quantity sets no other object or type uses. Relationships a deletion leaves invalid are deleted (e.g. wall connections missing an end, groups with no members left), as are the space boundaries of deleted elements; other relationships lose the deleted objects. Before, these were left in the file, and a wall connection could point at nothing. Relationships the deletion did not touch are no longer cleaned up. Elements that filled a deleted opening are kept, with a warning. **Write IFC** remarks what was deleted.
- Editing in place no longer leaves unused colours and positions in the file: the colour (surface style) of replaced or deleted geometry and the old position of a moved or deleted object are deleted when nothing else uses them.
- Fix components with an element parameter whose preview is hidden being left out of the saved definition, for example **Deconstruct Object** with its Openings preview turned off, or a standalone Element parameter with preview off. Grasshopper reported no error; on reopening it showed "Missing object chunk in archive", and the component and its wires were gone. Definitions saved before this fix cannot recover the lost component; add it again and save. Sample 11 is regenerated; SampleBuilder now fails when a saved definition lacks an object. [#40](https://github.com/IfcHopper/grasshopper-code/issues/40)
- Add a Windows `net48` build for Rhino 8 in .NET Framework mode, which some Tekla Live Link setups require. The ZIP and Yak now carry `net48/` beside `net8.0/` and `net10.0/`; Rhino picks the folder for its runtime. The net48 build does not ship the shared libraries Rhino 8 provides in that mode, and binds every requested version of them to Rhino's copy, so a second copy cannot break xBIM depending on load order. See [.NET Framework mode](BUILDING.md#net-framework-mode-rhino-8-on-windows). [#37](https://github.com/IfcHopper/grasshopper-code/issues/37)

- Fix **Write IFC** editing a model in place when the source file breaks the GlobalId rules: with two objects sharing a GlobalId the edit went to whichever came first, or the write failed with "An item with the same key has already been added". The write now stops before writing anything and names the id and both entities, or the entity with no GlobalId, and asks to repair the source IFC. [#57](https://github.com/IfcHopper/grasshopper-code/issues/57)
- Fix an opening (from **Opening**) connected to an Elements or Parts input being written as an object contained in the storey, or as a part of the element, with nothing voided. **Write IFC** now stops with "Attach opening '<name>' to the element it voids using the host's Openings input." [#58](https://github.com/IfcHopper/grasshopper-code/issues/58)
- Fix fractional numbers being rounded without a message for integer values (IfcInteger, IfcCountMeasure and similar) in **Pset**, **Modify** property sets and Attribute Values: 2.7 became 3 and 2.5 became 2. This is now an error; whole numbers such as 3.0 are still accepted. [#60](https://github.com/IfcHopper/grasshopper-code/issues/60)
- Fix placements that cannot be evaluated (a linear placement with no relative placement, a placement cycle, non-finite coordinates) being read as the parent's origin without a message. **Read IFC** now warns "Cannot resolve placement for <class> '<name>' (#<id>): <reason>"; writing such an object into a new file (another schema, or read objects added to a new project) and **Move Model** fail with the same message instead of relocating it. Editing in place is unaffected. [#61](https://github.com/IfcHopper/grasshopper-code/issues/61)
- Element previews no longer fail silently. When the geometry cannot be read, the component or Element parameter warns "Preview unavailable for <class> '<name>': <reason>"; when openings cannot be subtracted, it warns that the uncut body is displayed. Before, the element had no preview, cast or bake output, or was shown uncut, without a message. [#65](https://github.com/IfcHopper/grasshopper-code/issues/65), [#110](https://github.com/IfcHopper/grasshopper-code/issues/110)
- Fix **Apply Edits** ignoring edited openings, which were reported as "not found in the model". An opening read from the model is now put back into its host's Openings list by GlobalId. [#73](https://github.com/IfcHopper/grasshopper-code/issues/73)
- Lengths now use the units of the Rhino document the definition belongs to, not whichever document is active; without one, the active document, or metres when there is none. Baking uses the units of the document baked into. When those units change, unit-dependent results such as **Storey** elevations, **Project** default units and **Qto** values are recomputed; before, they kept their old values until something else recomputed them. Previews are also prepared again when the absolute tolerance changes. [#75](https://github.com/IfcHopper/grasshopper-code/issues/75)
- **Model Info** reports the schema of the model it is given, taken when the file was read. Before, it read the header again from the source path on every solve and could report the schema of a file overwritten since. **Read IFC Header** reads only the header and project name instead of parsing the whole model. [#77](https://github.com/IfcHopper/grasshopper-code/issues/77)
- Baking an empty or invalid element bakes nothing instead of throwing. [#97](https://github.com/IfcHopper/grasshopper-code/issues/97)
- **Write IFC** saves through a uniquely named temporary file next to the destination. Before, it was always `<name>.ifc.tmp`, so two Write IFC components on the same path could collide and a user file of that name was overwritten. [#99](https://github.com/IfcHopper/grasshopper-code/issues/99)
- NaN and infinite values are rejected instead of written: Storey elevation, Context precision, Georeference scale, Layer Set thicknesses and Constituent Set fractions. An empty item in the Materials input of **Layer Set** or **Constituent Set** now says "Materials item N is empty." [#100](https://github.com/IfcHopper/grasshopper-code/issues/100)
- Alignment segments with a zero radius, a zero clothoid constant or no polynomial coefficients no longer produce NaN points without a message: sectioned solids list the item under "Geometry not converted", and **Read IFC** reports the unresolved linear placement. [#102](https://github.com/IfcHopper/grasshopper-code/issues/102)
- Modify components treat a connected but empty input the same way everywhere, and each tooltip says what happens (see [empty values on Modify components](ADVANCED_INPUTS.md#empty-values-on-modify-components)). An empty or blank Description (also Category on **Modify Material**) removes it; an empty Type clears the predefined type on **Modify Object**, **Modify Element Type**, **Modify Facility**, **Modify Facility Part** and **Modify Space**; an empty Georeference on **Modify Project** removes the georeferencing; an empty Name on **Modify Material** clears a material set's name. Before, these left the value unchanged. A connected but empty Name elsewhere is now the error "Name cannot be empty." Empty Placement, Units, Elevation, Usage and Colour still keep their values, and a blank Usage on **Modify Facility Part** is no longer an "Unknown usage" error. [#62](https://github.com/IfcHopper/grasshopper-code/issues/62)
- **Write IFC**: the Write tooltip says it writes on every solve while true (use a Button for one-shot writes), and "No valid model to write." with Write on is now an error instead of a warning. [#63](https://github.com/IfcHopper/grasshopper-code/issues/63)
- IfcHopper values other than Context, Units, Georeference and Placement cannot be internalised. Saving one, for example an Element in a generic Data parameter, now warns that it cannot be saved and should stay connected; reopening warns that it has no saved value. The parameter and the rest of the definition are kept. Before, the value was saved empty and reopened as null without a message. [#64](https://github.com/IfcHopper/grasshopper-code/issues/64)
- The Context, Units and Georeference parameters no longer show "Set one / Set multiple" menu items that did nothing. [#106](https://github.com/IfcHopper/grasshopper-code/issues/106)
- An Element or Placement converts to a mesh or a plane only when a mesh, plane or geometry is asked for. Before, converting to a generic type, for example in a script component, replaced the element with a joined mesh. [#107](https://github.com/IfcHopper/grasshopper-code/issues/107)
- The saved format of internalised Context, Units and Georeference values has a version number; missing fields get their defaults. Saved Units with an unknown unit symbol are dropped with a warning instead of silently becoming the default unit. [#108](https://github.com/IfcHopper/grasshopper-code/issues/108)
- Corrected tooltips: an empty GlobalId is derived from the component and the solve iteration index, not the data branch and item, so reordering upstream items changes the derived ids of later items; the Elements output of **Find Objects** no longer claims to preview objects in their colours. [#124](https://github.com/IfcHopper/grasshopper-code/issues/124)
- "Geometry not converted" warnings on **Deconstruct Object** and **Deconstruct Element Type** name the IFC entity and the kind of error, for example "IfcExtrudedAreaSolid #123 (InvalidCastException)", instead of "(invalid)". A type with a broken mapping origin keeps its other geometry instead of losing all of it. [#126](https://github.com/IfcHopper/grasshopper-code/issues/126)
- Every create component writes a blank Description as no description; spatial, object, Pset and Qto components used to write an empty string or the spaces. **Deconstruct Facility** outputs the object type as Type for facilities without a predefined type (buildings, generic facilities), as **Deconstruct Object** does. [#127](https://github.com/IfcHopper/grasshopper-code/issues/127)
- The plugin is smaller: unused SVG copies of the icons are no longer embedded, and the plugin and Yak icon is 64×64 instead of 1000×1000. The ZIP and Yak are packed from a clean build of each runtime, so leftover files from earlier builds cannot ship. [#113](https://github.com/IfcHopper/grasshopper-code/issues/113), [#56](https://github.com/IfcHopper/grasshopper-code/issues/56)

### Performance

- **Read IFC** computes its warnings once per cached file instead of scanning the whole file on every solve. [#68](https://github.com/IfcHopper/grasshopper-code/issues/68)
- Read files are kept in memory for the eight most recently used paths, instead of every file read in the session, and parsing one file no longer blocks reading another. A file that changes while it is read gives "The IFC file changed while it was being read. Read the file again." [#81](https://github.com/IfcHopper/grasshopper-code/issues/81)
- Type geometry used by many instances (windows, fixtures, sleepers) is faceted once per read model and moved to each instance. [#78](https://github.com/IfcHopper/grasshopper-code/issues/78)
- Alignments with vertical polynomial segments evaluate incrementally, speeding up sectioned solids and linear placements along them. [#79](https://github.com/IfcHopper/grasshopper-code/issues/79)
- Editing large files in place is faster: deleted children are removed in one pass per write, existing materials, classifications, relationships and representation maps are found through an index, and value writing caches its type lookups. [#80](https://github.com/IfcHopper/grasshopper-code/issues/80), [#109](https://github.com/IfcHopper/grasshopper-code/issues/109), [#111](https://github.com/IfcHopper/grasshopper-code/issues/111)
- Redraws no longer recompute every element preview's bounding box each frame, and the compact-parameter overlays share one handler per canvas, check only visible components and refresh their layout only when a parameter changes. [#66](https://github.com/IfcHopper/grasshopper-code/issues/66), [#76](https://github.com/IfcHopper/grasshopper-code/issues/76)

No timings were measured for these items except element previews (see [preview cost](PREVIEW.md#preview-cost)).

### Known issues

- The net8.0 and net10.0 builds ship System.Drawing.Common and System.Resources.Extensions 10.x; their effect on Rhino 8 for Mac is unverified. [#51](https://github.com/IfcHopper/grasshopper-code/issues/51)
- Previews are not prepared again after undoing a preview change, and in hosts that raise no unit-change event; they are then computed on the first redraw. [#55](https://github.com/IfcHopper/grasshopper-code/issues/55)

### Validation

- Release candidate (2026-12-07), Windows x64, SDK 10.0.401: the Release build from clean outputs had no warnings; the five public fixtures matched their pinned checksums; all 326 Core tests passed on .NET 8, .NET 10 and .NET Framework 4.8, with no skips. In headless Rhino 8.37.26307.15001 (.NET 8), all 17 samples were regenerated against the Release build with only their expected messages; the definitions changed only in the embedded version and the GlobalId tooltip, the IFC files only in their time stamps. The runtime-message, custom-preview, cut-body, input, goo, saved-sample and large-coordinate checks passed in Rhino 8, and the same plus class colours in headless Rhino 9.0.26300.09401 (.NET 10). The goo check now saves and reopens a whole definition holding an internalised element. Skipped: preparing previews on the unit-change event, which headless Rhino does not raise; it was confirmed in interactive Rhino 8 during [PR #137](https://github.com/IfcHopper/grasshopper-code/pull/137). Checks of the packaged ZIP and the artifact hashes are listed with the GitHub release.
- Not verified: macOS, Rhino 8.20, clean installation, update and uninstall from the Package Manager, interactive (non-headless) use beyond the unit event, and Tekla Live Link.
- Validation for #37 (2026-12-07): the solution built with SDK 10.0.401 without warnings; all 270 Core tests passed on .NET 8, .NET 10 and .NET Framework 4.8, with no skips. In Rhino 8.37.26307.15001 on Windows x64, started with `/netfx` (.NET Framework 4.8.10008.0), both the net48 build output and the `net48/` folder of the extracted Debug Yak loaded all 77 components and their icons. Copies of samples 01–17 solved with their Write toggles on: no errors, and only the warnings each sample expects. Sample 11's warnings came from an incomplete committed definition ([#40](https://github.com/IfcHopper/grasshopper-code/issues/40), since fixed by [PR #42](https://github.com/IfcHopper/grasshopper-code/pull/42)), independent of the runtime. Exactly one copy of each shared library was loaded. Two problems showed up along the way. First, an earlier build that shipped those libraries failed every IFC read and write in one of three runs, depending on load order. Second, installed packages that ship only .NET 8 assemblies at their root stopped Grasshopper itself from starting in Framework mode, with or without IfcHopper; removing them restored it. Not verified: Tekla Live Link in the same session, Rhino 8.20, and clean installation, update and uninstall from the Package Manager.

## 1.0.0-beta.4

- Fix overlapping component borders in Grasshopper when using compact parameter controls. [PR #34](https://github.com/IfcHopper/grasshopper-code/pull/34)
- Warn in **Read IFC** when IFC products are omitted during import. [PR #36](https://github.com/IfcHopper/grasshopper-code/pull/36)
- Make the default export path test work when the test process has no user profile. Export behavior is unchanged.

Requires Grasshopper 1 in Rhino 8.20+ or Rhino 9 in modern .NET mode. Keep both runtime folders together when installing from the ZIP. Report issues with the Rhino service release, operating system, runtime and a minimal shareable example.

### Validation

- Built with SDK 10.0.401 from local `main` at `18cbd5c` plus the candidate version and test changes. All 250 tests passed on .NET 8 and again on .NET 10, with zero skips. The five public IFC fixtures matched their pinned checksums. NuGet could not retrieve vulnerability data in this environment.
- Verified both embedded plugin versions and matched all 46 ZIP files to the Yak payload. Both Yak distributions contain identical bytes. Host SDK assemblies and PDBs are excluded.
- The extracted payload passed compact-parameter and overlap rendering checks and IFC import runtime-message checks in headless Rhino 8.37.26307.15001 / .NET 8 and Rhino 9.0.26300.09401 / .NET 10 on Windows x64.
- The Docusaurus production build passed with the installed dependencies. All 36 entries in the existing sample ZIP match the source samples.
- The maintainer confirmed that the beta.4 Yak packages worked in local testing.
- Fresh-cache build, sample regeneration, clean installation, update and uninstall, minimum Rhino 8.20, and macOS validation remain pending.

| Candidate artifact | SHA-256 |
| --- | --- |
| IfcHopper-1.0.0-beta.4.zip | `483670EE3921BBF82893A78BD74E229CD268336E238862513CE47D54BD5C5F9A` |
| ifchopper-1.0.0-beta.4-rh8_20-any.yak | `53A2B9E940D70C0F3254258E01D7BC05BA9F3E92054EB21A9C04DE3ADF1C0038` |
| ifchopper-1.0.0-beta.4-rh9_0-any.yak | `53A2B9E940D70C0F3254258E01D7BC05BA9F3E92054EB21A9C04DE3ADF1C0038` |

## 1.0.0-beta.3

Refreshed and published to Rhino Package Manager on 2026-11-15 after the compact-parameter fixes. Beta.3 is available as a prerelease for Rhino 8 and Rhino 9 GH1. The GitHub release files include the manual ZIP, both Yak distributions, samples and checksums. GUI clean-install validation remains pending.

### Beta.3 candidate validation (2026-11-15)

- Rebuilt Release ZIP and Yak with SDK 10.0.401 from the merged fix at `1e43c56f19b805c8df4eaf652a1cad7d6d2bc5e6` plus runtime-installation metadata and component-help wording updates included in the beta.3 release source. Both runtime targets built with zero warnings/errors. NuGet vulnerability auditing was disabled for the offline build; this is not a dependency audit.
- All 239 Release Core tests passed on .NET 8 and again on .NET 10 (478 executions, no skips).
- Inspected both archives: all 46 ZIP files match their Yak counterparts; both plugin payloads match the Release output. Host SDK assemblies and PDBs are excluded. Yak produced `rh8_20-any`.
- Compact input/output, state-tag position, plus-opened collapse, reset/undo/redo, persistence, parameter-identity and hover-lifetime regressions passed against the extracted Release ZIP in headless Rhino 8.37.26307.15001 / .NET 8 and Rhino 9.0.26300.09401 / .NET 10 on Windows x64. Rendering checks used the installed Sunglasses overlay at 100%, 400%, 600%, 1000% and 2000% zoom.
- Regenerated all 62 component documentation pages from the extracted Release ZIP's net8.0 payload. The documentation production build passed with existing dependencies; stale browser/baseline metadata warnings remain. The earlier documentation dependency audit finding is unresolved; no new audit or dependency upgrade was performed.
- Rechecked all 36 files in the documentation sample ZIP against the 17 committed examples; the archive remains current. Historical feature checks below describe earlier builds; they do not establish clean installation of this candidate.
- Automatic discovery from the development build's parent framework directory was verified in Rhino 8.37 / .NET 10 and Rhino 9 / .NET 10 before packaging. The maintainer confirmed the interaction fixes. CLI installation of the exact Yak passed into the Rhino 8 and Rhino 9 package directories; runtime-message regressions passed from those installed payloads under both hosts. GUI installation/restart and package framework selection, update/uninstall, minimum Rhino 8.20, macOS and interactive viewport checks remain unverified.
- Published both `rh8_20-any` and `rh9_0-any` distributions to the production Yak server. They contain identical validated bytes and are listed under `ifchopper 1.0.0-beta.3` with prereleases enabled. Downloaded both public distributions and verified their SHA-256 hashes against the tested archive. GitHub release assets use the same validated ZIP/Yak bytes. Documentation deployment remains separate. This published version must not be rebuilt with different bytes for another upload.

| Artifact | SHA-256 |
| --- | --- |
| IfcHopper-1.0.0-beta.3.zip | `AE4192D47D05E8F88CFFE36E528F0EE81DB76A92E27EC8B273AAC548C402C238` |
| ifchopper-1.0.0-beta.3-rh8_20-any.yak | `7D989C63B9570EA8A03686DB68417EAA7FFE4F218D11B1D79000FB456093CAE1` |
| ifchopper-1.0.0-beta.3-rh9_0-any.yak | `7D989C63B9570EA8A03686DB68417EAA7FFE4F218D11B1D79000FB456093CAE1` |

### Changes and recorded feature validation

#### Compact parameter controls and high-zoom rendering

- Fix [PR #32](https://github.com/IfcHopper/grasshopper-code/pull/32): move flatten/graft/simplify state tags and their tooltip regions with compact input/output rows, and suppress tags for hidden rows.
- Reset flatten/graft, reverse and simplify consistently when hiding unused inputs or outputs, including through individual minus controls. Connected parameters retain their settings; persistent input values remain visible. Undo/redo restores the rows and tree controls without replacing parameters or recomputing outputs.
- Align trailing plus buttons with the bottom expand arrow. The top arrow collapses unused rows revealed individually with plus, on both sides.
- Paint interactive controls and native capsule outlines after object decorations so Sunglasses high-zoom panels do not obscure buttons or borders.
- Let Visual Studio expose both framework folders to Rhino. Current Rhino 8 uses .NET 10, so restricting its launch directory to net8.0 could build successfully without discovering IfcHopper. Keep both runtime payloads when installing.

#### Rhino 9 / Grasshopper 1 support

- Add net10.0 alongside net8.0 for GH1 in Rhino 9 and Rhino 8.20+ respectively. Keep the pinned Grasshopper/RhinoCommon 8.20 API baseline and unchanged component identities/contracts. Core remains net8.0.
- Package both framework folders with their dependencies in the ZIP and Yak; preserve both when installing. Yak retains rh8_20-any because the shared SDK baseline is unchanged. Add the Rhino 9 debug profile and matching SampleBuilder target/host/output selection.
- Core tests execute on both .NET 8 and .NET 10. Building now requires the .NET 10 SDK.

Validation (2026-11-15): solution and SampleBuilder builds passed with SDK 10.0.401. All 239 Core tests passed on each runtime, no skips (478 executions). GH1 host checks passed on Windows x64, Rhino 9.0.26300.09401 / .NET 10: runtime diagnostics, compact inputs/outputs, individual controls, persistence/undo and native Custom Preview. Class Colours passed against the staged dual-runtime package's net10.0 payload; Rhino 9 compat reported no issues for the GHA. Rhino 8.37 runtime-diagnostic regression passed. Rhino 9 Yak 0.19.0 produced rh8_20-any with both framework folders and no host SDK assemblies. NuGet vulnerability auditing reported network warnings; sandbox profile/output restrictions required running the checks outside the sandbox.

The maintainer initially confirmed loading GH1 in Rhino 9 through Visual Studio after pinning each launch profile to its framework-specific output folder. PR #32 supersedes that configuration with the parent multi-target directory so current Rhino 8 also discovers its .NET 10 build.

Limits: Rhino 8.20, macOS, interactive viewport behavior and clean Package Manager/manual install, framework auto-selection, update/uninstall remain unverified. Host checks explicitly load the matching payload. Existing published beta.2 is unchanged; beta.3 carries these changes. No publication was performed.


- Fix [#20](https://github.com/IfcHopper/grasshopper-code/issues/20): components that produce valid output for some inputs report failed inputs as warnings, including Grasshopper typed-input conversion failures (for example, Project/Site mixed with elements on Deconstruct Object). Operations with no valid output retain errors. Write IFC counts a requested write as successful only after the writer completes; its Path output alone does not downgrade write failures. Diagnostic text and output data are preserved; each solve determines severity afresh.

Validation for #20 (2026-11-15): solution build and all 220 Core tests passed without skips. Dedicated headless Rhino checks cover valid, mixed, entirely invalid and recovered inputs for Deconstruct Object conversions and Material solve iterations, plus an IFC write blocked by a file at the destination directory, on Windows x64, Rhino 8.37 and .NET 8.0.21 (SDK 10.0.401 targeting .NET 8). The initial sandbox run failed one user-profile-dependent path test; the full suite passed outside the sandbox. NuGet vulnerability auditing reported network warnings. Minimum Rhino 8.20, macOS and interactive canvas display remain unverified.

#### Rhino 8.20 baseline and beta.3 features

- Align the build with the intended Rhino 8.20+ baseline: pin plugin and SampleBuilder to McNeel's `Grasshopper 8.20.25147.11001-rc` SDK (which pins RhinoCommon to the same version), retaining `net8.0`. This unlisted package is the last published 8.20 SDK; the `-rc` label is the SDK package version, not a new plugin prerelease requirement. No newer Rhino API dependencies were found by compilation. Release assemblies reference Grasshopper/GH_IO/RhinoCommon 8.20, and Yak assembly inspection generates `rh8_20-any` directly. Packaging rejects mismatches between the pinned SDK and generated tag. The already published beta.2 package remains unchanged; new local builds use the lower baseline.

8.20 target validation (2026-11-15): solution and SampleBuilder builds passed; all 239 Core tests passed without skips. Compact-parameter/input-output/individual-control regressions passed with the rebuilt Debug plugin on Windows x64 Rhino 8.37. The packaged Release payload passed native Custom Preview, class-colour and runtime-diagnostic checks in fresh Rhino 8.37 processes. Local ZIP/Yak archives were inspected for host assembly exclusion and 8.20 assembly references. Builds used SDK 10.0.401 targeting .NET 8, with runtime 8.0.21. NuGet vulnerability auditing reported network warnings. An actual Rhino 8.20 installation and macOS were unavailable: compilation and the correct package tag do not establish minimum-host loading, UI, installation or platform compatibility. No publication was performed.

- Address [#15](https://github.com/IfcHopper/grasshopper-code/issues/15): add individual plus/minus controls beside eligible metadata inputs and Deconstruct outputs, alongside the existing overall arrows. Plus reveals the next hidden row at a gap; minus hides an unused row. Placement, circular glyphs, zoom fading and proximity sizing follow the native dimension controls. Connected parameters and configured inputs remain visible. Individual choices are saved by parameter identity in a versioned GH_IO chunk, with legacy defaults; overall arrows reset choices and layout-only undo/redo restores the complete previous mix without computation or file writes. All 17 teaching samples regenerated. See [compact parameters](ADVANCED_INPUTS.md#individual-plusminus-controls).

Validation for #15 (2026-11-15): solution build and all 239 Core tests passed without skips. Headless Rhino checks cover individual clicks, native gap/row-edge placement, real canvas hover sizing from all directions, identity/label-anchor preservation, connected/configured protection, saved shown/hidden choices, legacy defaults and layout-only undo/redo including overall-arrow reset. All 17 samples regenerated and solved with overlap checks and existing preview/opening/search/class-colour regressions on Windows x64, Rhino 8.37 and .NET 8.0.21 (SDK 10.0.401 targeting .NET 8). NuGet vulnerability auditing reported network warnings. Interactive canvas appearance, minimum Rhino 8.20 and macOS remain unverified; headless native label/icon captures retain the existing cache limitation.

- Address [#22](https://github.com/IfcHopper/grasshopper-code/issues/22): add Class Colours in Utilities, supplying one stable pseudo-random colour per IFC class for native Custom Preview. Optional Classes/Colours pairs override exact classes case-insensitively; `*` sets the fallback for all other classes, with exact overrides taking precedence. Without an override or fallback, classes keep their automatic colours. Tree paths, empty branches and null/unsupported positions are preserved, with actionable input warnings/errors. IFC geometry, placements, materials, styles, export, baking and default preview remain unchanged. New sample 17 demonstrates automatic colours, a partial translucent override and a wildcard fallback. See [Class Colours](CLASS_COLOURS.md).

Validation for #22 (2026-11-15): solution build and all 239 Core tests passed without skips. Sample 17 generated and solved in headless Rhino 8.37 on Windows x64 with .NET 8.0.21 (SDK 10.0.401 targeting .NET 8); checks inspect native Custom Preview geometry/shader items and transparency. Dedicated host checks cover arbitrary tree paths, empty branches, null/unsupported positions, spatial objects/types, repeated solves, reordering, exact/wildcard override precedence, invalid overrides and upstream geometry/style/placement preservation. NuGet vulnerability auditing reported network warnings. Minimum Rhino 8.20, macOS and interactive viewport checks remain unverified.

- Address [#16](https://github.com/IfcHopper/grasshopper-code/issues/16): Deconstruct components can collapse secondary metadata outputs with the same arrow controls as creation/Modify inputs. Wired outputs remain visible even with empty data; primary outputs remain visible and hidden outputs still compute. Modify Material now uses the shared compact-input controls. Components without secondary metadata (such as Deconstruct Units) keep their standard layout. Registered IO, GUIDs, wires and values are unchanged. Old definitions lacking the saved option reopen expanded; new components start compact. All teaching samples regenerated with advanced parameters expanded. See [compact parameters](ADVANCED_INPUTS.md).

Validation for #16 (2026-11-15): solution build and all 235 Core tests passed without skips. Headless Rhino checks cover input/output layout, every affected component family, wired empty output visibility, hidden output data, parameter identities/access, layout-only undo/redo retaining computed data, GH_IO state/wire roundtrips, legacy defaults, repeated solves and hover subscription cleanup. All 16 samples regenerated and solved with canvas overlap checks and existing preview/material/opening/search regressions on Windows x64, Rhino 8.37 and .NET 8.0.21 (SDK 10.0.401 targeting .NET 8). NuGet vulnerability auditing reported network warnings. Interactive canvas rendering, minimum Rhino 8.20 and macOS remain unverified; headless label/icon captures have the existing native cache limitation.

- Address [#17](https://github.com/IfcHopper/grasshopper-code/issues/17): Find Objects Name now accepts case-insensitive, culture-independent .NET regular expressions, including alternation and exclusion through negative lookaheads. Classes accepts `!IfcWall` exclusions, respecting IFC inheritance and Exact Class; exclusion wins over inclusion, and exclusion-only lists start from all objects. GlobalIds remains exact-ID matching and Properties retains its comparison grammar. Empty/blank still means any name. Invalid syntax and matches exceeding 100 ms per object produce actionable errors without returning partial search results. **Beta behavior change:** wildcard inputs must be rewritten as regex (`*wall*` becomes `wall`, `South*` becomes `^South`, `?oor` becomes `^.oor$`); punctuation needs regex escaping. No automatic conversion is performed. Component GUIDs, IO positions/types and outputs are unchanged. Samples 13 and 15 regenerated; sample 15 demonstrates exclusion. See [Find Objects expressions](FIND_OBJECTS.md).

Validation for #17 (2026-11-15): solution build and all 235 Core tests passed without skips. Tests cover class inclusion/exclusion precedence, subclass/exact matching, invalid class exclusions, name regex inclusion/exclusion, other filters, blank/null names, escaping, significant whitespace, culture independence, invalid syntax, bounded backtracking and lazy-read source/parent preservation. Samples 13 and 15 regenerated and solved in headless Rhino 8.37 on Windows x64 with .NET 8.0.21 (SDK 10.0.401 targeting .NET 8); sample 15 checks class exclusions, aligned outputs, repeated solves, invalid-pattern errors with cleared results, and recovery. NuGet vulnerability auditing reported network warnings. Rhino 8.20, macOS and interactive canvas checks remain unverified.

- Fix [#18](https://github.com/IfcHopper/grasshopper-code/issues/18): default preview now uses standard Grasshopper shading. IFC surface/material colours remain data and are applied explicitly with native Custom Preview. Object mesh casts and deconstructed object/type geometry have no vertex colours, so the requested shader controls colour and transparency. IFC materials can feed Custom Preview directly; unstyled materials do not invent a shader. IFC export and element baking retain stored colours. **Beta behavior change:** definitions relying on automatic IFC-coloured meshes need explicit preview wiring. Sample 08 demonstrates it; see [explicit colour preview](PREVIEW.md).

Validation for #18 (2026-11-15): solution build and all 220 Core tests passed without skips. Samples 06, 07, 08 and 11 regenerated and solved on Windows x64 with Rhino 8.37.26307.15001 and .NET 8.0.21. Native Custom Preview display-item checks passed for object casts, deconstructed object/type geometry, direct IFC material colour/transparency, explicit Colour outputs and repeated solves; IFC mesh-bake styles and opening volume checks passed. Tests inspect native geometry/shader data rather than captured viewport pixels. Minimum Rhino 8.20, macOS and interactive display modes remain unverified. SDK 10.0.401 targeted .NET 8; NuGet vulnerability lookup reported NU1900 network warnings.

- Add Move Model in Utilities: translate the complete supported model in world X/Y (Rhino document units), including parts, openings, fills and instance transforms. Keep Map Location defaults to true and compensates an existing georeference for its rotation and scale. No CRS is inferred. Upstream values and source files remain unchanged; Write IFC is still explicit. Unsupported source products/placements/map conversions are rejected instead of partly moved. Sample 16 demonstrates the workflow. In-place export now correctly rewrites independent source placement references and replaces IFC2X3 georeference sets without ID collisions. See [placement and georeference behavior](LARGE_COORDINATES.md#move-model).

Move Model validation (2026-11-15): solution build and all 220 Core tests passed without skips, including both map-location modes across all three schemas, upstream/source preservation, type instances, openings/fills and independent placement chains. The twelve Rhino schema/unit cases also check translation and repeated solves; samples 03, 06, 08, 11 and 16 regenerated and solved on the Windows/Rhino host below. Minimum Rhino, macOS and interactive viewport/bake checks remain unverified.

- Address [#19](https://github.com/IfcHopper/grasshopper-code/issues/19): Read IFC warns about large stored geometry coordinates or local placements without eagerly converting the object tree or faceting bodies. Rhino mesh conversion preserves double precision in both directions; cleanup runs temporarily near the mesh origin so a 20 mm survey wall does not collapse. World coordinates, placements and georeferencing are retained. Viewport and boolean limitations remain; there is no automatic model rebasing. See [large coordinates](LARGE_COORDINATES.md) for screening limits, generated IFC/Grasshopper reproductions and validation.

Validation for #19 (2026-11-15): solution build and all 203 Core tests passed with no skips. Twelve synthetic host cases passed on Windows x64, Rhino 8.37.26307.15001 and .NET 8.0.21; samples 03, 06, 08 and 11 were regenerated and solved, including material-preview and opening-volume checks. Builds used SDK 10.0.401 targeting .NET 8. NuGet vulnerability lookup still reported NU1900 network warnings. Minimum Rhino 8.20, the .NET 8 SDK, macOS and interactive viewport/bake checks remain unverified.

## 1.0.0-beta.2

- Implement [#10](https://github.com/IfcHopper/grasshopper-code/issues/10): affected creation and Modify components have a bottom expand arrow and a top collapse arrow with the bottom control inset two canvas units and the top control at the content-box edge. New components start compact; connected or configured inputs remain visible. Expansion is saved per component, old definitions without the option open expanded, and layout-only undo/redo retains computed outputs. Inputs remain registered with unchanged identities, order, types, access and data. See [compact inputs](ADVANCED_INPUTS.md).
- Fix [#6](https://github.com/IfcHopper/grasshopper-code/issues/6): Object and Modify Object preview only their outputs, so uncut input bodies and opening cutters no longer cover the cut result. Output preview visibility, selection colours and mesh-edge settings remain in effect. Hide previews of upstream geometry and Opening components to inspect the cuts.
- Sample 11 hides construction volumes, Opening components and the deconstructed opening geometry. Its builder checks output-only preview drawing, visibility and clipping bounds, and compares the wall's cut volume through Deconstruct Object and the object mesh cast.
- Address [#5](https://github.com/IfcHopper/grasshopper-code/issues/5): the same output-only preview change removes the default-colour input drawn over material-coloured Object and Modify Object results. Sample 08 now checks assigned and inherited material colours, explicit surface-colour precedence, material replacement without upstream mutation, and colour updates across repeated solves. Upstream components still have independent previews; hide those to inspect the result alone.
- Fix [#4](https://github.com/IfcHopper/grasshopper-code/issues/4): flatten the Storey Elements input in sample 07 so its three columns and two chairs are collected into one storey and IFC file. This restructuring applies only to the example; the Storey component's data-tree contract is unchanged. A regression checks both element classes, their types, placements and geometry in the generated IFC.


Individual input plus/minus controls ([#15](https://github.com/IfcHopper/grasshopper-code/issues/15)) are a follow-up enhancement and are not included in beta.2; this release provides the overall expand/collapse arrows.

### Validation and testing limits (2026-11-13)

- Release solution build passed with SDK 10.0.401 targeting .NET 8. All 195 tests passed, with zero failures or skips, using hash-verified public fixtures at revision `50e6c5c63a3586badc5dc857f5f4736675135525`.
- All 15 samples regenerated and solved in headless Rhino 8.37.26307.15001 on Windows x64. Compact input, persistence, undo/redo, legacy definition and hover lifecycle checks passed. Component docs were regenerated from the same candidate source.
- Release ZIP and Yak archives were built and inspected. The extracted Release ZIP loaded in a fresh headless Rhino process; all 15 sample solves and compact-input regressions passed against its module identity, and docs were regenerated against that payload. Yak assembly inspection succeeded and produced `rh8_27-any`; the Yak package requires Rhino 8.27+, despite the project's intended Rhino 8.20+ target.
- **Unverified:** Rhino 8.20; builds with the .NET 8 SDK; macOS (both Apple Silicon and Intel) for this candidate; clean ZIP/Yak installation, update/uninstall, and interactive preview/bake/save/reopen on the final Release archive. Earlier maintainer feedback on Apple Silicon did not record exact Rhino/macOS versions and does not validate this archive. WindowsDesktop, System.Drawing and native dependencies remain platform-sensitive. An `any` package tag is not proof of macOS support.
- Docs production build passed; the refreshed beta.2 sample ZIP contains 15 definitions and every entry was hash-compared with the candidate samples. The build reported stale browser-support metadata.
- NuGet vulnerability lookup returned NU1900 network warnings; vulnerability auditing was not completed. Existing fresh-cache template validation is recorded in BETA2.md; templates were unchanged for this candidate.
These changes keep component GUIDs, input/output contracts and IFC storage unchanged. No definition migration is required. Beta releases may introduce deliberate breaking changes before 1.0.0 stable; any such changes will be listed here with migration instructions.

Validation for #10: the solution builds; all 195 Core tests pass with no skips; all 15 samples were regenerated, solved and checked for layout overlaps in headless Rhino. Dedicated host checks pass for arrow clicks, compact bounds, parameter identities/access, connected and persistent input visibility, repeated solves, GH_IO roundtrips, missing legacy options and layout-only undo/redo retaining computed data. The local Debug beta.2 Yak was rebuilt with successful assembly inspection. These checks used Windows x64, Rhino 8.37.26307.15001 and .NET 8 with SDK 10.0.401. The maintainer confirmed the final arrow placement and interaction in Rhino using the local Debug beta.2 package. Minimum Rhino 8.20, the .NET 8 SDK and macOS remain unverified; native offscreen label/icon rendering is incomplete even for unchanged Grasshopper components.

The #10 arrow's radius was also compared by executing the installed Rhino 8.37 annotation renderer at seven cursor distances: both implementations match from the 1.5-unit resting radius through linear growth between distances 9 and 3 to the 3-unit maximum radius. The annotation widget itself is private to IOComponents; IfcHopper implements the behavior independently and uses the public native GH label renderer in both layout states.

The chevron uses a sharp join and flat caps. Canvas-level hover tests pass for approaches from all cardinal directions and diagonals, including outside the bottom expand and top collapse edges. Native-position assertions, mouse-leave reset and handler cleanup on document switching, component removal and canvas disposal are also verified.

Validation for #6: solution build and all 194 Core tests passed (no skips); sample 11 was regenerated and its preview and cut-volume checks passed in headless Rhino 8.37.26307.15001 on Windows x64 with .NET 8. The maintainer also confirmed the fix manually in Rhino using the local beta.2 package. Builds used the installed .NET SDK 10.0.401 while targeting .NET 8; the .NET 8 SDK, minimum Rhino 8.20 and macOS were not available for verification. NuGet vulnerability checks reported network-access warnings.

Validation for #5: sample 08 was regenerated with all material and output-only preview checks passing on the same host. All 194 Core tests passed with no skips, and the maintainer confirmed the material preview in Rhino. No additional plugin rendering change was needed beyond #6; this follow-up adds regression coverage and makes the sample runner load the current plugin and its dependencies reliably. The minimum-host and platform limitations above still apply.

Validation for #4: the new regression failed against the original sample (two elements instead of five), then passed after sample 07 was regenerated through SampleBuilder. Its build and solve completed on the same Windows/Rhino host, with one Storey output collecting five elements. All 195 Core tests passed with no skips, and the maintainer confirmed the updated sample is fixed in Rhino. Save/reopen and minimum-host/macOS checks remain unverified for this sample update.
