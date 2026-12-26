# Parametric geometry (1.2 design draft)

Status: **implemented** (steps 1 to 9; step 10, the release work, and step 11, bake and the remaining solids, in progress). It was written as the design before each step and then records what was built and checked. Scope comes from the [release plan](DEVELOPMENT.md#release-plan). Statements about IFC were checked on 2026-12-22 against the EXPRESS of the pinned IFC4X3_ADD2 snapshot (see [Reference](DEVELOPMENT.md#reference-ifc-43-add2-specification)), IFC4 ADD2 TC1 and IFC2X3 TC1; recheck them against the formal release and the entity pages before implementing each step. Scope decisions are listed [at the end](#decisions).

## Goal

1. Write the solid geometry of IFC, not only meshes: swept, sectioned, CSG and Brep bodies, with all profile types.
2. Read the same geometry back as parametric values, so a file written by IfcHopper reads back as it was written. This was planned for 1.3; it moves to 1.2.
3. Write the Axis, FootPrint and Box representations, and read Axis and FootPrint.

Out of scope: presentation (transparency, presentation layers, curve and fill styles) stays in 1.3; writing material profile sets stays in 1.7.

## What exists already

- **Model:** `ProductDefinition.Geometry` is a list of `MeshGeometry` in world coordinates (metres). Elements, types and openings share it.
- **Writing:** `XbimEntityBuilder.NewBodyRepresentation` writes each mesh as an `IfcPolygonalFaceSet`, or in IFC2X3 as an `IfcFacetedBrep` (closed) or `IfcFaceBasedSurfaceModel` (open). Type maps and mapped items use the same.
- **Reading:** `XbimGeometryReader` facets face sets, faceted Breps, surface models, extrusions with most profiles, half space clippings, mapped items and `IfcSectionedSolidHorizontal` into meshes. Profiles are internal polygons (`ProfileOutlines.Region`), not a public model.
- **In place:** `XbimInPlaceEditor.ApplyGeometry` compares meshes relative to the element placement and replaces the Body with face sets when they differ.
- **Components:** the Geometry inputs of Object, Modify Object, Element Type, Modify Element Type and Opening facet Breps, extrusions, surfaces and SubDs into meshes. The Geometry outputs of Deconstruct Object and Deconstruct Element Type give meshes.
- **Alignments:** curves and frames along alignments (`XbimAlignments`, `AlignmentCurve`) are evaluated, as needed by sectioned and directrix-based solids.

## IFC rules that shape the design

- **Meshes and solids in one Body are allowed.** `IfcShapeRepresentationTypes` accepts the type `SurfaceOrSolidModel` for any mix of tessellated items, shell or face based surface models and `IfcSolidModel` in IFC4 and IFC4X3. IFC2X3 has no such type, but `SolidModel` accepts any `IfcSolidModel`, which includes `IfcFacetedBrep`, as IFC2X3 already writes closed meshes. Open meshes and solids together cannot be one IFC2X3 Body.
- **Specific types where they fit:** `Tessellation` (face sets only), `SweptSolid` (extruded and revolved solids, not tapered), `AdvancedSweptSolid` (any swept area solid, swept disks, `IfcSectionedSolidHorizontal`), `CSG` (boolean results, CSG primitives, `IfcCsgSolid`), `Clipping` (`IfcBooleanClippingResult`, `IfcCsgSolid`), `Brep` (`IfcFacetedBrep`), `AdvancedBrep` (`IfcManifoldSolidBrep`).
- **Booleans are not solid models.** `IfcBooleanResult` is not an `IfcSolidModel`, so in a mixed Body it goes inside an `IfcCsgSolid`.
- **Box:** `BoundingBox` takes exactly one `IfcBoundingBox`.
- **Axis and FootPrint:** `Curve2D` and `Curve3D` take curves of that dimension; `GeometricCurveSet` takes points, curves and geometric sets without surfaces.
- **Sectioned solids** (IFC4X3 only): at least two cross sections of the same profile class and profile type, one `IfcAxis2PlacementLinear` per section without longitudinal offset, and a 3D directrix, so the alignment needs heights.

### What each schema has

| Geometry | IFC4X3 | IFC4 | IFC2X3 |
| --- | --- | --- | --- |
| Extruded and revolved area solids | Yes | Yes | Yes |
| Tapered extruded and revolved area solids | Yes | Yes | No |
| Fixed reference swept area solid | Yes | Yes | No |
| Surface curve swept area solid | Yes | Yes | Yes |
| Directrix derived reference swept area solid | Yes | No | No |
| Swept disk solid | Yes | Yes | Yes |
| Polygonal swept disk solid | Yes | Yes | No |
| `IfcSectionedSolidHorizontal` | Yes | No | No |
| CSG primitives (block, pyramid, cone, cylinder, sphere), booleans, `IfcCsgSolid` | Yes | Yes | Yes |
| Half spaces (plain, boxed, polygonal bounded) | Yes | Yes | Yes |
| Faceted Breps (with voids) | Yes | Yes | Yes |
| Advanced Breps (NURBS, with voids) | Yes | Yes | No |
| `IfcIndexedPolyCurve` | Yes | Yes | No |
| Profiles | 23 types, `IfcOpenCrossProfileDef` 4.3 only | 22 types | No `IfcMirroredProfileDef`; crane rail profiles 2X3 only |

What a schema lacks is downgraded with a warning, as for classes and attributes: to the nearest solid the schema has where one gives the same shape (a fixed reference sweep as a surface curve sweep when the reference is constant), else to a faceted Brep or mesh. Curves need no warning: IFC2X3 gets the same curves exactly as polylines and trimmed circles instead of indexed poly curves. The profile fallbacks are listed [below](#profiles-step-2).

## Core model

The body of an element, type or opening is a list of **body items**. An item is a mesh, a solid or a Brep. Core stays free of Rhino: it holds the IFC values and facets what it can compute directly (see [faceting](#faceting-and-preview)).

| Type | Content |
| --- | --- |
| `BodyItem` | Base of all items; colour; position in world coordinates (metres) |
| `MeshGeometry` | As now |
| `Profile` | One class per IFC profile type: parameterised (rectangle, I, L and the others, with their dimensions), arbitrary (outer curve and holes, closed or open), composite, derived (a profile and a 2D transform), mirrored |
| `Curve` | Lines, polylines, circular arcs, NURBS and composites of them, 2D and 3D; enough for profiles, directrices, axes and footprints |
| Swept area solids | Profile, position, and per class: direction and depth (extruded, tapered with an end profile), axis and angle (revolved, tapered), directrix and its start and end (fixed reference with a reference direction, surface curve with its surface, directrix derived on an alignment) |
| Swept disk solids | Directrix, radius, inner radius, start and end; polygonal ones with a fillet radius |
| `SectionedSolid` | Alignment, profiles, and per profile its distance along, lateral and vertical offsets and axes |
| CSG | Primitives with their position and dimensions; booleans (union, difference, intersection) of items; half spaces (plane, boxed, polygonal bounded) |
| `BrepGeometry` | Faces of NURBS or elementary surfaces with trimming loops of 3D edge curves; closed shells and voids, or an open shell |
| `CutBody` | A body and the solids that cut it (the bodies of its openings), in world coordinates; see [cut bodies](#cut-bodies) |

Rules:

- **Body items replace meshes.** `ProductDefinition.Body` is the list of items; meshes are items among them.
- **`Geometry` stays, obsolete.** The public `ProductDefinition.Geometry` (list of meshes) is kept for script components and marked `[Obsolete]`, pointing to `Body`. It gives the faceted Body; editing it replaces the Body with those meshes, as it does now.
- **Solids keep their source.** A solid read from a file keeps its entity, so unchanged solids keep their entities on write back.
- **Faceting moves to `Geometry/`.** The extrusion and sectioned solid code of `XbimGeometryReader` becomes Core faceting of the new items; the reader builds items instead of meshes.
- **Solids on an alignment** refer to the `Alignment` object, like linear placements. The alignment must be in the same model; on write, an alignment that is not written (IFC4, IFC2X3, left out) turns the solid into a faceted Brep with a warning, as linear placements become local ones.

## Components

### New versions of the geometry components

Geometry means meshes, Breps and solids. The Geometry inputs and outputs of these components change meaning, so they get new versions with new GUIDs; the old ones stay hidden (`GH_Exposure.hidden`) with an `IGH_UpgradeObject` that replaces them in open definitions, as [Compatibility after 1.0](DEVELOPMENT.md#compatibility-after-10) requires:

| Component | Change |
| --- | --- |
| Object, Modify Object | Geometry takes meshes, Breps, extrusions, surfaces, SubDs and solids. New inputs Axis and Footprint |
| Element Type, Modify Element Type | Geometry as Object, in type coordinates |
| Opening | Geometry as Object |
| Deconstruct Object | Geometry gives meshes, Breps and solids. New outputs Axis and Footprint |
| Deconstruct Element Type | Geometry as Deconstruct Object, in type coordinates |

- **Meshes stay meshes**, written as face sets.
- **Breps are advanced Breps.** Every Rhino Brep, extrusion or surface in a Geometry input is written as an `IfcAdvancedBrep` when closed (its voids subtracted, see [step 5](#advanced-breps-step-5)), and as an `IfcShellBasedSurfaceModel` of an `IfcOpenShell` of `IfcAdvancedFace`s when open (decision 12). IfcHopper does not guess whether a Brep is an extrusion or a revolution. In IFC2X3, which has no advanced Breps, they are faceted as before, with a warning.
- **SubDs are meshes**, faceted as now.
- **Parametric solids come from IfcHopper's own components**, below. Each gives the **Solid** for the IFC workflow and, as a second output, the **Brep**, the same shape as ordinary Rhino geometry for everything else.
- The upgrade keeps wires and values. The old components keep writing meshes, so an old definition writes the same file until it is upgraded.

### New geometry components

| Component | Gives |
| --- | --- |
| Profile | A parameterised profile by type (rectangle, rounded rectangle, rectangle hollow, circle, circle hollow, ellipse, I, asymmetric I, L, T, U, C, Z, trapezium; crane rails for IFC2X3) and dimensions |
| Curve Profile | An arbitrary profile from planar closed curves (outer and holes) or an open curve, with an optional thickness for centre line profiles |
| Composite Profile, Derived Profile, Mirrored Profile | The IFC profile operators |
| Deconstruct Profile | Type, dimensions, curves |
| Extrusion, Tapered Extrusion | Profile, position plane, direction, depth (and end profile) |
| Revolution, Tapered Revolution | Profile, position plane, axis, angle (and end profile) |
| Sweep | Profile along a directrix curve with a fixed reference direction, or on a surface |
| Alignment Sweep | Profile along an alignment, its frame derived from it (`IfcDirectrixDerivedReferenceSweptAreaSolid`) |
| Sectioned Solid | Alignment, profiles, distances, offsets (`IfcSectionedSolidHorizontal`) |
| Swept Disk | Directrix, radius, inner radius; polygonal with a fillet radius |
| Block, Pyramid, Cone, Cylinder, Sphere | CSG primitives |
| Solid Boolean | Union, difference or intersection of two solids |
| Half Space, Clip | Half spaces (plane, boxed, polygonal bounded) and clipping a solid with them |
| Deconstruct Solid | Kind, profile, position and the values of its kind |

Each takes its lengths in document units and gives Solid and Brep. A Solid previews itself; it casts to a Brep, so it can go to any Rhino component. Solid parameters can be internalised only when they hold no alignment, like Placement. Deconstruct Solid also takes a [cut body](#cut-bodies).

The components are in a new panel, **6 - Geometry**. Alignment becomes panel 7, Utilities 8 and Params 9, as panels moved in 1.1.

### Cut bodies

IFC stores an element's body uncut, and its openings as separate objects (`IfcRelVoidsElement`). In Grasshopper the user wants the cut shape, and sometimes the parts:

- **Deconstruct Object** gives, for an element with openings, a **cut body** in Geometry: one value that previews and bakes as the body with the openings subtracted, and casts to that cut Brep or mesh.
- **Deconstruct Solid** on a cut body gives the uncut body and the cutting solids (the bodies of the openings, in world coordinates).
- **Connected to a Geometry input**, a cut body is written as a boolean difference (`IfcBooleanResult` with DIFFERENCE, in an `IfcCsgSolid` in a mixed Body): the cuts become part of the body, not openings. To keep openings as objects, connect them to Openings instead. IFC4 and IFC4X3 accept solids, CSG primitives, half spaces and closed face sets as operands; IFC2X3 accepts solids (so closed meshes as faceted Breps), half spaces and CSG primitives. Open meshes cannot be operands: such a body is written uncut, with a warning.
- Elements without openings give their body as it is.

### Axis, FootPrint and Box

- **Axis:** curves along the object, written as `Axis`/`Curve2D` when they lie in the XY plane of the object placement (walls), else `Curve3D` (beams, members).
- **Footprint:** planar curves in the XY plane of the object placement, written as `FootPrint`/`Curve2D` (one curve) or `GeometricCurveSet`. Curves outside that plane are an error.
- **Box:** computed when writing: one `IfcBoundingBox` around the Body in object coordinates, in a `Box` subcontext. There is no input. On write back, the Box is written again when the Body changes, and kept when it does not.
- Deconstruct Object outputs Axis and Footprint in world coordinates.

## Faceting and preview

The fastest route for each kind of item, since previews and Geometry outputs of large models facet thousands of bodies (see [Preview cost](PREVIEW.md#preview-cost)):

- **Analytic items in Core:** swept, revolved and sectioned solids, swept disks, CSG primitives and half space clippings are faceted directly from their IFC values, as the reader does now for extrusions and sectioned solids. This avoids building a Rhino Brep and meshing it, which costs more for the same shape.
- **Advanced Breps and general booleans in the plugin:** Core cannot facet trimmed NURBS surfaces or compute solid booleans robustly. The plugin meshes Breps with Rhino and subtracts with Rhino mesh booleans, as it does for openings now. Core callers without the plugin get these items reported as skipped.
- **Cached:** each item is faceted once per tolerance and kept with it, so repeated solves and redraws reuse the mesh; editing an item makes a new one.
- **Brep outputs on demand:** the Brep output of the geometry components is built only when something is connected to it.
- **Measured** with `--profile-faceting 1000` (SampleBuilder; headless Rhino 8.27, .NET 8, Windows x64, Debug build, 2026-12-22): 1,000 solids of each kind, far from the origin, from new solids to display meshes. Core faceting includes the plugin's conversion to a Rhino mesh; the Rhino route builds an `Extrusion`, meshes its Brep and prepares the mesh the same way.

  | Solids | Core | Rhino, default meshing | Rhino, `FastRenderMesh` |
  | --- | ---: | ---: | ---: |
  | Walls (rectangle 4 × 0.2, 3 m) | 34 ms, 6 faces | 774 ms, 56 faces | 265 ms, 6 faces |
  | Columns (circle r 0.25, 3 m) | 120 ms, 68 faces | 15,289 ms, 7,247 faces | 1,013 ms, 92 faces |
  | Beams (I 0.2 × 0.4, 6 m) | 75 ms, 32 faces | 6,543 ms, 1,088 faces | 669 ms, 24 faces |

  Core is about 8 times faster than Rhino's coarsest meshing at a similar number of faces, and 30 to 130 times faster than the default meshing, which the plugin uses for Breps today. The default meshing also gives far more faces than a preview needs; step 5 should choose the meshing of advanced Breps with this in mind.

## Writing

- **Meshes only:** Write IFC gets a new last input, Meshes Only (default false). When true, every body item is faceted and written as meshes, as 1.1 wrote them: for quick exports and for software that reads solids badly. The Box is still written; Axis and Footprint are kept, since they are curves. Written in place, it applies to the Bodies that are written anew; unchanged Bodies keep their entities.
- **One Body per object**, with the most specific representation type of the table above; `SurfaceOrSolidModel` for a real mix (IFC4, IFC4X3), `SolidModel` with closed meshes as faceted Breps (IFC2X3). Open meshes with solids in IFC2X3: the whole Body becomes a `SurfaceModel` of faceted items, with a warning.
- **Positions:** solids are written relative to the element placement, like meshes. A solid with a position writes it as its `Position`; profiles are 2D in the solid's own position.
- **Profiles:** written once per value and shared by the solids that use them, like materials. Curves of lines and arcs are `IfcIndexedPolyCurve` with arc segments (IFC4, IFC4X3) or `IfcPolyline` and trimmed circles in an `IfcCompositeCurve` (IFC2X3); NURBS spans as `IfcBSplineCurveWithKnots` (IFC4 and later).
- **Colours:** each item keeps its colour as an `IfcStyledItem`, as meshes do now.
- **Types:** type maps take any body items; instances stay mapped items.
- **In place:** body items are compared item by item relative to the element placement. Unchanged items keep their entities; a changed Body is written anew. Solids along an alignment follow an edit of the alignment without a change, as read sectioned solids already do.

## Reading

- Every item that `XbimGeometryReader` reads becomes a body item; items of the table above are read as parametric values, others as meshes as now.
- `IfcIndexedPolyCurve` is read, for profiles and for alignments (listed as missing in [ALIGNMENT.md](ALIGNMENT.md#what-exists-already)).
- Profile fillet radii are read and kept.
- Axis and FootPrint representations are read on first access, like geometry.
- What still cannot be read (e.g. curve bounded surfaces outside Breps) is reported as skipped, as now.

## Steps

Each step can be merged separately.

1. (Done) Core body items, profiles and curves; faceting moved from the reader to `Geometry/`, cached, and measured against the Rhino route. No change visible to users. See [below](#core-body-items-step-1).
2. Profiles: all types, read and written; Profile, Curve Profile, the profile operators and Deconstruct Profile; `IfcIndexedPolyCurve` read. In parts: (a, done) every profile type in Core and read, see [below](#profiles-step-2); (b, done) writing them, with the schema downgrades; (c, done) the components and `IfcIndexedPolyCurve` for alignments.
3. Extruded and revolved solids, plain and tapered: components, write, read, in place. In parts: (a, done) Core, reading, writing and in place, see [below](#extruded-and-revolved-solids-step-3); (b, done) the components.
4. (Done) New versions of Object, Modify Object, Element Type, Modify Element Type, Opening and the two Deconstruct components, with upgrade objects; mixed Bodies; types and mapped items; cut bodies and Deconstruct Solid. See [below](#new-component-versions-and-cut-bodies-step-4).
5. (Done) Advanced Breps: Rhino Breps written as `IfcAdvancedBrep`, read back as Breps; IFC2X3 faceted. See [below](#advanced-breps-step-5).
6. (Done) Sweeps: fixed reference, surface curve, swept disks. See [below](#sweeps-step-6).
7. (Done) Along alignments: Sectioned Solid and Alignment Sweep. See [below](#solids-along-alignments-step-7).
8. (Done) CSG: primitives, booleans, half spaces and clippings, read as parametric values. See [below](#csg-step-8).
9. (Done) Axis, Footprint and Box; Meshes Only on Write IFC. See [below](#axis-footprint-box-and-meshes-only-step-9).
10. Sample 20 (parametric geometry), documentation, release notes; written files checked in IfcOpenShell. Done: sample 20 (`samples/20 Parametric geometry.gh`, checked by SampleDefinitionTests and in IfcOpenShell, see [step 6](#sweeps-step-6) for the bench), the [1.2 release notes](RELEASE_NOTES.md#120), the developer reference, the component pages and the getting-started guides of the docs site (`--guide-files`, see [RELEASING.md](RELEASING.md#release-12)). Writing the guides showed that in-place edits left the faces and edges of replaced Breps in the file; the editor now deletes them, see [step 4](#new-component-versions-and-cut-bodies-step-4). IfcOpenShell is the geometry check of the written files: the ifclite viewer skips most of these items, so it shows little about them (decided 2026-12-23). The host checks passed in headless Rhino 9.2 on 2026-12-26 (see the [validation](RELEASE_NOTES.md#validation)). To do: Rhino 8 in .NET Framework mode (net48), tested by the maintainer on another machine.
11. Every solid baked and read as a solid. In parts: (a, done) bake: solids and Breps bake as Breps, types as blocks of Breps, an element's objects grouped, see [below](#bake-step-11); (b, done) read as solids what was still faceted or skipped: sweeps trimmed by StartParam and EndParam, `IfcSectionedSurface`, swept surfaces in Breps, polygonal half-space boundaries with arcs, positions along an alignment with other axes and `IfcSectionedSpine`, see [below](#reading-as-solids-step-11b). Where IFC leaves the shape open, IfcHopper follows industry practice (decided 2026-12-23): axes as IfcOpenShell 0.9 reads them, spines as xBIM's geometry engine builds them. `IfcFacetedBrep` stays a closed mesh (decided 2026-12-23). There is no offset surface in IFC to read.

Steps 1 to 4 can ship in an early beta.

## Core body items (step 1)

- `BodyItem` is the base of every item; `MeshGeometry` is one. Items are immutable: `WithColour` and `Transform` return new items, and `ToMesh` facets once and keeps the mesh. A rigid transform keeps a solid a solid; another transform (scaling, mirroring) gives its mesh.
- `ProductDefinition.Body` holds the items. `Geometry` is the faceted view of it and stays the same list while the body is unchanged; changes to that list replace the body with its meshes the next time the body is used, so scripts that edit `Geometry` keep working. It is not marked obsolete yet: that comes with the new components (step 4), when the plugin's own uses move to `Body`.
- Profiles and curves: `ArbitraryProfile`, `DerivedProfile`, `CompositeProfile` and the parameterised profiles the reader already read (rectangle, hollow rectangle, circle, hollow circle, ellipse, I, L, T, U, C), on `CompositeCurve`s of `PolylineSegment`s and `ArcSegment`s (circles and ellipses). Step 2 adds the other profile types and their radii and slopes.
- `ExtrudedAreaSolid` refuses what IFC does not allow (a direction in the profile plane, a depth that is not positive), and so do the profiles (dimensions that are not positive, walls too thick). A file with such an item now lists it in SkippedGeometry instead of drawing a flat or inside-out shape.
- The reader builds Core profiles and extrusions from the file (in file units) and facets them through Core, with the same results as before. It still gives meshes: reading extrusions as solids is step 3. The sectioned solid faceting is in `SolidFaceting`, and the curve frame of linear placements in `AlignmentCurve.Frame`.
- Writing is unchanged: every item that is not a mesh is written faceted until step 3.

Checked by BodyItemTests (volumes of each profile and of slanted and downward extrusions, arcs, refused values, transforms, colours, the mesh view and copies, moved elements and type instances, writing) and by all earlier tests, unchanged.

## Profiles (step 2)

Part a: every IFC profile type is in Core and read from files. Part b: every type is written in each schema. Part c: the components, NURBS profile curves, saved profiles and `IfcIndexedPolyCurve` alignment curves.

- **Types:** rectangle, rounded rectangle, hollow rectangle, circle, hollow circle, ellipse, trapezium, I, asymmetric I, L, T, U, C, Z and the two IFC2X3 crane rails (`ParameterizedProfiles.cs`); arbitrary closed (with or without holes), open, centre line, open cross (4.3), derived, mirrored and composite (`Profile.cs`). Each keeps its IFC attributes, with lengths in metres and slopes in radians; optional radii and slopes are null when not given.
- **Areas and curves:** open and open cross profiles are curves (ProfileType CURVE, `Profile.IsCurve`), for swept surfaces; extruded solids refuse them, as `IfcSweptAreaSolid.SweptAreaType` asks. A composite profile cannot mix the two.
- **Outlines:** each parameterised profile draws its outline as straight edges and exact arcs (`ProfileOutlines.RoundedLoop`: each radius is an arc tangent to both edges of its corner), checks it when created and refuses dimensions that do not make the shape: walls or flanges too thick, radii that do not fit, an outline that crosses itself.
- **Conventions:** the IFC text defines most shapes only through figures. Where the figures leave a choice open, Core follows IfcOpenShell, whose source agrees with the IFC 4.3 figures:
  - I and asymmetric I: the flange thickness is at the tips, and a sloped flange thickens towards the web.
  - U: the flange thickness is at the centre of the bounding box (as the figure shows).
  - L: the leg thickness is at the centre of the bounding box.
  - T: the web thickness is at the centre of the bounding box. The flange thickness is a quarter of the flange width from the tips, as the figure shows. Here Core differs from IfcOpenShell 0.9, which offsets the slope by the whole web thickness instead of half.
  - C: the internal radius rounds the inside of the bends, that radius plus the wall the outside; the lips are sharp.
  - Z: each flange reaches its width from the web's centre line.
  - Trapezium: centred on its bounding box (buildingSMART forum, thread 2945).
  - Open cross: widths step at their slope angle counterclockwise from +X in the profile plane (clockwise in the IFC figure, whose X axis points left); horizontal widths go towards −X.
  - Centre line: mitred joins and square ends, so the thickness stays constant; IfcOpenShell draws nothing for it.
  - Crane rails: straight edges, the head radius kept but not drawn (as IfcOpenShell for the A shape; the F shape follows the IFC2X3 figure).
- **Reading:** every type above, including radii and slopes (converted from the file's angle unit), the IFC2X3 crane rails and asymmetric I sections. Files with rounded or sloped sections, or with the types not read before (rounded rectangle, trapezium, asymmetric I, Z, centre line, mirrored, crane rails), now show those shapes; before, the radii and slopes were ignored and the other types were skipped. Reading still gives meshes until step 3.

Writing (part b, `XbimEntityBuilder.Profiles.cs`):

- **Once per value:** `NewProfile` writes a profile the first time it is given and returns the same entity after that, so solids that share a profile share its entity (step 3 uses it). Parents of derived and mirrored profiles are shared the same way. A composite profile that lists the same profile twice gets two entities, as its Profiles are a SET.
- **Units:** lengths in the file's length unit, slopes, trims and operators' angles in its plane angle unit. Parameterised profiles write their Position only when they have one, except in IFC2X3, where it is mandatory (the identity when there is none).
- **Curves:** an `IfcIndexedPolyCurve` of `IfcLineIndex` and `IfcArcIndex` over one 2D point list (IFC4, IFC4X3): each segment starts on the index the previous one ended on, a closed curve ends on index 1, and arcs give their start, middle and end. A curve with arcs of ellipses, and every curve with arcs in IFC2X3, is an `IfcCompositeCurve` of `IfcPolyline`s and `IfcTrimmedCurve`s of circles and ellipses (Cartesian trims, preferred, and angles; the sense from the arc's direction; all segments continuous when closed, the last discontinuous when open). IFC2X3 curves of lines only are one `IfcPolyline`. A whole circle or ellipse as a boundary is an `IfcCircle` or `IfcEllipse`. Arcs over half a turn are split in two; gaps between segments are bridged by lines and an outline that does not end where it starts is closed by a line, as Core draws them. Curves outside the XY plane are refused.
- **Fallbacks**, each with a warning in Write IFC unless said otherwise:

  | Profile | Schema | Written as | Lost |
  | --- | --- | --- | --- |
  | Mirrored | IFC2X3 | `IfcDerivedProfileDef` with the operator IFC4 derives for a mirror (Axis1 (−1, 0), Axis2 (0, 1)) | nothing; read back as a derived profile |
  | Crane rails A and F | IFC4, IFC4X3 | `IfcArbitraryClosedProfileDef` of the drawn outline at its position, with its name | the type, dimensions and head radius |
  | Open cross | IFC4, IFC2X3 | `IfcArbitraryOpenProfileDef` polyline through its points | widths, slopes and tags as values |
  | I with flange edge radius or slope, asymmetric I with edge radii or slopes | IFC2X3 (no such attributes) | `IfcArbitraryClosedProfileDef` of the exact outline | the type and dimensions |
  | Radius 0 | IFC2X3 (positive length measures) | left unset, the same sharp corner; no warning | 0 reads back as null |
  | Derived with a shear | all (operators cannot shear) | faceted `IfcArbitraryClosedProfileDef` (or open polylines for curves) | exact arcs, the parent |
  | Composite inside a composite | all (`IfcCompositeProfileDef.NoRecursion`) | one composite of all the parts | the inner labels |

- **Reading fix:** xBIM 6.1.605 derives `Scl2` of an IFC4X3 `IfcCartesianTransformationOperator2DnonUniform` as 1 whatever its Scale2; the reader now computes Scl2 and Scl3 from Scale2 and Scale3 itself, so non-uniformly scaled derived profiles and mapped items read correctly.
- **Faceting fix:** arcs read back from three points can sweep π plus a rounding error; their chords are now counted with a tolerance, so such an arc gets the same 12 chords as the written one instead of 13.

Checked by ProfileWriteTests: 34 cases (every type, positions, holes, clockwise arcs, ellipse arcs, open outlines, every operator and each fallback) written in IFC4X3, IFC4 and IFC2X3 and read back through the reader: the same type and values, lengths and angles where the schema has them (also in millimetres and degrees), else the fallback type with its warning, and in all cases the same outline within 1e-9 m and the same area. Further tests check the curve entities of each schema (segment kinds, consecutive and closing indices, shared polyline end point, transitions, senses), sharing, non-uniform operators, zero radii and refused curves. The written files pass IfcOpenShell 0.9's schema and rule validation. IfcOpenShell 0.9.0.post1 draws the same areas within 1 % (chords; and the documented T slope), except: centre line profiles (0.39 instead of 0.2 for the test case), the F crane rail (not drawn), and derived and mirrored profiles, whose operators it applies twice (a move of 1 moves by 2, a quarter turn turns by a half, a mirror cancels out) even in a file written by IfcOpenShell itself. Step 10 should recheck this with the IfcOpenShell then current.

Profile shapes are checked by ProfileTests: 25 cases against outlines drawn by IfcOpenShell 0.9 (`tools/ProfileReference/generate.py` writes them to `IfcHopper.Tests/ProfileReference/ifcopenshell-outlines.txt`). Both outlines lie within about 1 % of the largest radius of each other, so a radius on the wrong corner or a slope the wrong way fails. Hand-computed checks cover the sloped T flange, centre lines, open cross profiles, the F crane rail, mirrored and derived profiles, refused dimensions, and reading in IFC4X3 (millimetres and degrees) and IFC2X3.

Components (part c, panel **6 - Geometry**; Alignment is now panel 7, Utilities 8 and Params 9):

- **Profile:** one component for all parameterised types. Agreed on 2026-12-22: the type is chosen from the component's menu (Profile type), shown as its message and saved with the definition as its IFC entity name; the inputs are that type's dimensions in IFC attribute order (`ProfileType` in Core lists them, with their names, kinds and optionality), then Position (a plane in world XY, facing up) and Name. Lengths are in document units; slopes are angles, so their inputs offer Grasshopper's degrees option. Switching the type keeps the parameters, so the wires and values, of inputs with the same name, drops the others and can be undone. Crane rails give a remark: IFC4 and later write their outline.
- **Curve Profile:** a closed planar curve with optional closed holes gives an arbitrary profile; an open curve an open profile (a curve, for later swept surfaces); a curve with a Thickness a centre line profile. The curves are taken in the XY plane of the Plane input (world XY by default). Rhino curves become lines, arcs, whole ellipses or, for anything else, NURBS segments, so nothing is approximated. Self-intersecting outlines, holes outside the outer curve, open holes and holes with a thickness are errors.
- **Composite, Derived and Mirrored Profile** give the IFC operators. Derived Profile takes a Grasshopper transform in document units; it must keep the XY plane (no tilt, no move along Z, no projection) and not collapse it; a shear gives a warning, because it is written faceted.
- **Deconstruct Profile** gives the IFC entity name, name, dimension names and values (lengths in document units, nulls kept for optional values not given), position, the exact curves in world XY, the parts of operators and composites, the derived transform and the label.
- **Profile parameter:** previews its curves, casts to a curve when there is one, and can be internalised. Agreed on 2026-12-22: a profile is saved in the definition as a small IFC fragment (`IProfileText`; `XbimProfileText` writes the line `IfcHopperProfile 1`, the schema and root entity label, then the STEP data lines of the profile written by the builder in metres). IFC4X3 is used, IFC2X3 for profiles with crane rails; the same fallbacks apply (a shear or a nested composite, with a warning when saving). Text from a later format version, or text that does not read back as a profile, is refused with a message.
- **NURBS:** agreed on 2026-12-22, Core has `NurbsSegment` (degree, control points, complete knot vector, optional weights; evaluated with de Boor's algorithm, faceted with 6 chords per knot span). It is written as `IfcBSplineCurveWithKnots`, or `IfcRationalBSplineCurveWithKnots` with weights, in IFC4 and IFC4X3 (in an `IfcCompositeCurve`, as indexed poly curves have only lines and arcs), and as a polyline through its faceted points in IFC2X3, with a warning. Arcs transformed by a non-uniform derived profile become exact rational NURBS (`ArcSegment.ToNurbs`, a quarter turn per piece at most).
- **Exact curves:** `Profile.Curves()` gives each profile's curves in its XY plane (outer boundary and holes, the lines of curve profiles, operators applied), so previews and Deconstruct Profile show exact arcs and NURBS; areas still facet. `ArbitraryProfile.IsValidArea` checks the outline as solids will.

Alignment curves given as `IfcIndexedPolyCurve` are now read, see [Alignments](ALIGNMENT.md#what-exists-already): lines as polylines, level arcs as horizontal circles, arcs in a vertical plane as vertical circles; tilted 3D arcs are refused.

Checked by ProfileWriteTests (NURBS cases written in each schema, saved text read back, every `ProfileType` created from its values, exact curves against the outline area, arcs as NURBS on their circle), IndexedPolyCurveAlignmentTests (2D and 3D curves, polylines, refused arcs, an alignment read in millimetres), and in headless Rhino 8 (8.27, .NET 8, Windows x64) by SampleBuilder `--check-profiles`: every type solved through the component in a millimetre document to its exact values, the type switch with wires and undo, Curve Profile with a periodic NURBS outline and a hole, open curves and a thickness, the operators and Deconstruct Profile, and save and reopen with internalised composite, NURBS and crane rail profiles. Rhino 9 and macOS were not tested.

## Extruded and revolved solids (step 3)

Part a: the solids in Core, read from files as solids, written as solids and kept on write back. Part b: the components.

- **Core:** `SweptAreaSolid` is the base of `ExtrudedAreaSolid`, `ExtrudedAreaSolidTapered`, `RevolvedAreaSolid` and `RevolvedAreaSolidTapered`. Each keeps its profile, position (rigid, in metres) and the values of its kind: direction and depth; axis (origin and direction in the position's XY plane) and angle in radians; the end profile of the tapered kinds. They refuse what IFC refuses: profiles that are curves, a direction in the profile plane, a depth that is not positive, an axis outside the XY plane (`AxisStartInXY`, `AxisDirectionInXY`), an angle outside (0, 2π], an axis that crosses the profile, and end profiles that `IfcTaperedSweptAreaProfiles` does not allow: an end of a parameterised start must be a derived profile of that same start object or a profile of the same type; any other start needs a derived end of it. Core also refuses ends whose outline cannot be paired with the start's corner by corner (a different set of radii, an arbitrary end of another outline).
- **Faceting** (`TaperedFaceting`): a tapered extrusion joins each start corner to the matching end corner by straight edges; a revolution turns the profile in steps of at most 15° (24 a turn), interpolating between the start and end profiles for the tapered kind. Points on the axis are shared, a whole turn has no caps. Volumes: a frustum and a prismatoid exactly, revolutions within 2 % of Pappus' value (the chords).
- **Transforms:** a rigid transform keeps a solid (moving its position, sharing the faceting already done); a uniform scale keeps it a solid with scaled values and arcs kept as arcs (`Scaled`, used to read files in other length units); any other transform gives its mesh.
- **Reading:** the reader gives these solids as body items, built in file units and scaled to metres, angles converted from the file's angle unit. A solid read directly from a Body keeps its entity (`Source`); solids in type maps are read once per map and placed for each instance. Revolved and tapered solids were skipped before; files with them now show them.
- **Writing** (`XbimEntityBuilder.Solids.cs`): each solid is written relative to the element placement with its profile written once per value (a derived end shares the entity of its start), its depth in the length unit and its angle in the angle unit. Representation types: `SweptSolid` for plain solids only, `AdvancedSweptSolid` when a tapered one is among them, `SurfaceOrSolidModel` with meshes (IFC4, IFC4X3); IFC2X3 has `SweptSolid`, `SolidModel` with closed meshes, else the fallback below. Type maps take solids the same way. Each solid keeps its colour as an `IfcStyledItem`.
- **Fallbacks**, each with a warning in Write IFC:

  | Case | Schema | Written as |
  | --- | --- | --- |
  | Tapered solids | IFC2X3 (no tapered solids) | faceted Brep (`Brep`, or `SolidModel` with plain solids) |
  | Tapered solid whose end IFC cannot pair with its start (crane rail start written as an outline, sheared derived end written faceted) | all | faceted |
  | Solids with open meshes in one Body | IFC2X3 | the whole Body as a faceted `SurfaceModel` |

- **In place:** a Body whose items are all unchanged relative to the element placement is left alone. Solids are compared by their entity, colour and position; a solid moved with its element is unchanged. When a Body changes, its unchanged solids keep their entities (with their profiles and styles) in the new representation; changed ones are written anew.

Checked by SolidTests: the volumes above, refused values, rigid and other transforms, exact scaling of arcs; each kind (with derived and same-type ends) written in IFC4X3, IFC4 and IFC2X3 in millimetres and degrees and read back with the same class, values, colour and volume, or as the fallback with its warning; representation types of mixed Bodies; type maps; values at coordinates of 5,000 km; in place, an unchanged Body left alone and an unchanged solid kept in a changed Body. The written files pass IfcOpenShell 0.9's schema and rule validation. IfcOpenShell 0.9.0.post1 draws the same volumes and bounding boxes for plain extrusions and revolutions (within the chords) and for tapered extrusions between profiles of one type. It differs for tapered extrusions with a derived end, whose operator it applies twice as for derived profiles in step 2 (the end profile moves and shrinks twice as much, and the solid is twice as deep), and for tapered revolutions, whose end profile it ignores (the plain revolution's volume). Step 10 should recheck this with the IfcOpenShell then current.

Components (part b, panel **6 - Geometry**, primary row after the profiles):

- **Extrusion** and **Tapered Extrusion:** Profile (Start Profile and End Profile), Position (a plane, world XY by default: the profile lies in its XY plane), Direction (a vector in world coordinates, the plane's Z by default; IFC keeps it in the position's coordinates) and Depth in document units.
- **Revolution** and **Tapered Revolution:** the profiles and Position as above, Axis (a line in world coordinates that must lie in the plane of Position) and Angle (radians, with Grasshopper's degrees option; a whole turn by default), turning counterclockwise looking against the axis direction, as IFC does.
- **Outputs:** Solid, and Brep, built only when something is connected to it. Breps are exact for extrusions and revolutions; a tapered extrusion has ruled faces between matching segments of its two profiles (corner to corner, as Core facets it); a tapered revolution is lofted through sections every 15°, blended between the two profiles, so it is close to, not exactly, the IFC solid (within 2 % of the faceted volume in the checks, which itself loses about 1 % to chords). A Brep that Rhino cannot close is a warning; the Solid is unaffected.
- **Refusals:** the values Core refuses (see part a) are errors with Core's message, the parameter name .NET appends to it removed (also for the profile components, which showed it before). An axis outside the plane of Position is an error of the component.
- **Solid parameter:** previews its Brep as Grasshopper previews Breps (shaded, with its edges; the faceted mesh only when the solid has no Brep, e.g. a boolean Rhino cannot do), casts to a Brep (as above) and a mesh, and can be internalised: like profiles, a solid is saved as a small IFC fragment (`ISolidText`; `XbimSolidText` writes `IfcHopperSolid 1`, the schema and solid entity label, then the STEP lines of the solid, its profiles and its colour as an `IfcStyledItem`, in metres). IFC4X3, or IFC2X3 for a plain solid with a crane rail; a tapered solid writes a crane rail as its outline (a change reported when saving), and one tapering between two crane rails cannot be saved (a warning; the value is dropped from the file). The goo holds any body item but meshes, so later kinds of solids can use the same parameter.
- **Cap** (last input of the four components, true by default; decided 2026-12-22): false leaves the ends open, so the item is a surface (`SweptAreaSolid.Capped`; `WithCapped` makes the other). Its faceted mesh and Brep are open, and a plain extrusion or revolution may then sweep an open curve profile. A whole turn of a plain revolution of an area has no ends, so it stays capped. IFC solids are always closed, so an uncapped sweep is written as an IFC surface where IFC has one and the body holds nothing else: `IfcSurfaceOfLinearExtrusion` for a plain extrusion, `IfcSurfaceOfRevolution` (which has no angle) for a whole turn, the profile written as a curve (`IfcSweptSurface.SweptCurveType`), as a `Surface3D` Body (IFC4 and later). No representation type mixes surfaces with other items, IFC2X3 has no `Surface3D`, IFC has no tapered or partial surfaces, and `IfcArbitraryProfileDefWithVoids` must be an area: in all those cases the uncapped sweep is written as an open faceted mesh, with a warning. The reader reads both surfaces back as uncapped sweeps, their axis in the coordinates of Position. Saved solids: capped ones keep format 1; surfaces are saved as format 2; other uncapped sweeps as their capped solid under the keyword `IfcHopperUncappedSolid`; an open curve swept where IFC has no surface cannot be saved. Deconstruct Solid gives `IfcSurfaceOfLinearExtrusion` or `IfcSurfaceOfRevolution` as Kind for uncapped plain sweeps, and a Capped output. Checked by UncappedSweepTests and `--check-solids`.
- **Deconstruct Solid** came with step 4 ([below](#new-component-versions-and-cut-bodies-step-4)): it also takes cut bodies, so its outputs were fixed once those were known.

Checked by SolidTests (saved solids of each kind read back, crane rails, refused text) and in headless Rhino 8 (8.27, .NET 8, Windows x64) by SampleBuilder `--check-solids`: in a millimetre document, Extrusion with a turned position and a slanted direction, Tapered Extrusion to a derived end, Revolution (quarter and whole turn) and Tapered Revolution give the expected solids in metres, closed Breps of the exact volumes (tapered revolutions within 2 %) and the bounding boxes of their meshes, turning the IFC way; tapers between rounded rectangles give closed Breps; an unconnected Brep output stays empty; refused values give errors without parameter names; solids of all four kinds internalised in a Solid parameter (one with a colour) reopen the same. `--check-added-parameters` (94 components), `--check-goo` (with the Solid parameter) and the other checks pass. Rhino 9 and macOS were not tested.

## New component versions and cut bodies (step 4)

- **New versions.** Object, Modify Object, Element Type, Modify Element Type, Opening, Deconstruct Object and Deconstruct Element Type have 1.2 versions with new GUIDs and the same inputs and outputs. Each file holds an abstract base, the old version (`…V1`, old GUID, hidden), the new one and a `ComponentUpgrade<TOld, TNew>` (`IGH_UpgradeObject`, version 2026-12-22): the upgrade writes the old component to a chunk and reads it into the new one, so values, names, shown inputs and other saved choices come along, then moves the wires. The old versions behave as in 1.1. Axis and Footprint are appended to Object, Modify Object and Deconstruct Object in step 9, which the compatibility rules allow without another version.
- **Geometry inputs** of the new versions keep IfcHopper solids and cut bodies as they are, and meshes as meshes. Breps, extrusions, surfaces and SubDs are still faceted, until step 5 (now done: see [below](#advanced-breps-step-5)). The old versions facet everything, as before. The Solid goo is now Grasshopper geometry (`IGH_GeometricGoo`), so solids go into Geometry inputs and come out of Geometry outputs. A rigid transform or a uniform scale keeps a solid a solid (the uniform scale is new in Core, for every non-mesh item). Any other transform gives a mesh.
- **Geometry outputs.** Deconstruct Object gives one value per Body item, a mesh or a solid, with a Colour per item. For an element with openings it gives a cut body for each item that an opening's bounding box reaches. Deconstruct Element Type gives its items in type coordinates. The old versions give meshes (Deconstruct Object: cut meshes) as before.
- **Mixed Bodies, types and mapped items.** The writer takes any mix of meshes, solids and cut bodies in element and type bodies (type maps as in step 3).
- **Core:** `CutBody` is a body item: the item that is cut (a solid, a mesh or another cut body) and the items cut from it, at least one. Core cannot subtract meshes, so `ToMesh` uses `CutBody.MeshDifference`, which the plugin sets to Rhino mesh booleans (`DocumentOpenings.Difference`: welded meshes in the fallback units; the body unchanged when nothing reaches it; null when Rhino fails). Without it, or when it fails, the mesh is the uncut body (`IsUncut`). A cut body takes the colour of its body; it moves, scales and recolours as a whole.
- **Deconstruct Solid** (panel 6, secondary row, after Deconstruct Profile) takes a Solid and gives:
  - Kind: the IFC entity, `IfcBooleanResult` for a cut body.
  - Profile and End Profile.
  - Position: a plane in world coordinates.
  - Direction (unit, world) and Depth for extrusions, in document units.
  - Axis for revolutions: a line from a point of the axis, one document unit long in its direction.
  - Angle in radians.
  - Body (the uncut item) and Cuts for a cut body.

  Outputs that do not apply to the kind stay empty. Later kinds of solids add outputs at the end. A cut body that previews uncut gives a remark.
- **Cut body Breps.** A cut body casts to a Brep: the Brep of its body (the solid's Brep, or a Brep from the mesh) minus those of its cuts, with Rhino's Brep booleans. Null when Rhino fails, so the cast fails.
- **Writing:** a cut body is written as nested `IfcBooleanResult`s with DIFFERENCE, one per cut, the first operand the body. Operands are solids, nested differences, or closed meshes: closed `IfcPolygonalFaceSet`s (IFC4 and IFC4X3 operands include `IfcTessellatedFaceSet`), or `IfcFacetedBrep`s in IFC2X3. The colour goes on the outer result. Representation types:
  - A Body of only cut bodies is `CSG`.
  - With other items, each cut body goes into an `IfcCsgSolid`, and the Body is a `SolidModel` (solids only) or `SurfaceOrSolidModel` (with meshes).
  - IFC2X3 uses `SolidModel` whenever booleans or meshes are among solids.

  Fallbacks, with a warning:

  | Case | Schema | Written as |
  | --- | --- | --- |
  | Cut body whose body or a cut is an open mesh (IFC booleans take only closed operands) | all | its body, uncut |
  | Open meshes with any solid or cut body in one Body | IFC2X3 | the whole Body as a faceted `SurfaceModel` (as in step 3) |

- **Reading:** an `IfcBooleanResult` with DIFFERENCE whose second operand is not a half space is read as a cut body, also inside an `IfcCsgSolid`. Nested differences are flattened into one cut body with several cuts. Operands are read as solids (in metres), cut bodies or meshes, and the colour is read from the outer item. Half space clippings stayed as in 1.1 (faceted and capped in Core) until step 8, which reads them as clipped solids ([below](#csg-step-8)).
- **In place:** an unchanged cut body keeps its entities when other items of the Body change. It is unchanged when it has the same entity and colour and its body is unmoved relative to the placement. The in-place editor deletes the items of a replaced Body with the operands below a boolean, and with every other entity they hold that nothing else uses (step 10; before, operands and the topology of advanced Breps stayed orphaned). xBIM 6.1.605 throws when it deletes an `IfcOrientedEdge` whose edge it has already deleted in the same call, so the editor deletes in rounds, referring entities first.
- **Core API:** `ProductDefinition.Geometry` is marked `[Obsolete]`, pointing to Body (decision 7). The plugin and SampleBuilder use Body. Tests that cover the mesh view disable CS0618 per file, with a comment.
- **Not in this step:** block definitions baked from types (`DocumentBlocks`, Breps since [step 11](#bake-step-11)) and the old components still facet solids into meshes. Breps in Geometry stay faceted until step 5 (now done). Cut bodies could not be internalised in a Solid parameter until step 8, which saves those of swept solids, swept disks and CSG items; keep others connected.
- **Cost:** the element preview keeps its shared cut meshes (#55). The cut bodies of the 1.2 Deconstruct Object are separate values: each runs its own Rhino boolean when it is first previewed or cast, keeps the result, and runs it again after the next solve. `--check-cut-bodies` measures the volume of their meshes.

Checked by CutBodyTests: cut bodies written as `CSG` differences in IFC4X3, IFC4 and IFC2X3 (in millimetres) and read back with their body, cut, colour and placement; two cuts as nested results, read back as one cut body; `SurfaceOrSolidModel` and `SolidModel` with `IfcCsgSolid` in mixed Bodies; the open-mesh fallback; faceting without a host; moving, recolouring and uniform scaling; in place, an unchanged cut body keeping its entity. IfcOpenShell 0.9 validates the written files without schema or rule errors. It draws the differences with the expected volumes: 3 m³ for a 4 m³ box less a 1 m³ cube in all three schemas, and 2.7 m³ with a second, overlapping cut. In headless Rhino 8 (8.27, .NET 8, Windows x64), SampleBuilder `--check-geometry` checks two things:
- Upgrades: each of the seven old versions upgrades to its new one in a definition, keeping a text value, the shown inputs, an input wire and an output wire.
- Solids and cuts, in a millimetre document:
  - An Extrusion through the new Object stays a solid, and the old Object facets it.
  - With an Opening, Deconstruct Object gives one cut body, whose mesh and closed Brep both measure 3 m³.
  - Deconstruct Solid splits it (Kind, Body, one Cut) and gives the extrusion's Kind, Position, Profile and Depth in millimetres.
  - The cut body fed into another Object is written as a `CSG` `IfcBooleanResult`.

The other checks pass (see the report of the step). Rhino 9 and macOS were not tested.

## Advanced Breps (step 5)

- **Core:** `BrepGeometry` is a body item: vertices, edges (a B-spline curve between two vertices, which trim it, and its sense), faces (a surface, its sense, and loops of oriented edges, the outer one first, each counterclockwise about the face) and shells (closed or open; when all are closed the Brep is a solid, the first shell its outside and the others voids). Surfaces are B-splines (`NurbsSurface`, rational or not, complete knot vectors) or elementary surfaces (`ElementarySurface`: plane, cylinder, sphere, torus). Any affine transform keeps B-splines and planes exact; cylinders, spheres and tori stay exact under similarities, mirrored ones included, and are faceted under other transforms. A mirror reverses the loops, and the sense of B-spline faces, so that faces still point out of the material. A moved, scaled or recoloured Brep remembers the item it came from (`Original`, `FromOriginal`), so the plugin moves its own Rhino Brep instead of rebuilding it.
- **Faceting:** Core cannot facet trimmed surfaces. `BrepGeometry.Mesher` is the host's, as `CutBody.MeshDifference` is: the plugin meshes the Rhino Brep with Rhino's default meshing, near the origin (#19). Without a host, `ToMesh` throws; the reader skips advanced Breps, and writing that would facet one (IFC2X3) leaves it out with a warning.
- **From Rhino** (`DocumentBreps.ToCore`): the 1.2 Geometry inputs (Object, Modify Object, Element Type, Modify Element Type, Opening) keep Breps, extrusions and surfaces as Breps, one per connected piece, with the voids of a solid inside it (closed pieces pointing inwards). Planar faces get planes, other faces their B-spline form; edges their B-spline curves. Faces whose only edges are seams (spheres: one seam between two poles; tori) are split first, since they bound no area in 3D and IfcOpenShell drops them as degenerate. A Brep that cannot be converted is faceted, with a warning. The old components facet Breps, as before. SubDs stay meshes.
- **Writing:** IFC4 and IFC4X3 write a solid as an `IfcAdvancedBrep` of `IfcAdvancedFace`s on `IfcPlane`, `IfcCylindricalSurface`, `IfcSphericalSurface`, `IfcToroidalSurface` or `IfcBSplineSurfaceWithKnots` (rational where needed), with `IfcEdgeCurve`s on `IfcPolyline`s (straight edges) or `IfcBSplineCurveWithKnots`. Voids are subtracted rather than written as `IfcAdvancedBrepWithVoids`: an `IfcBooleanResult` with DIFFERENCE of the outer Brep and each void turned outwards. IfcOpenShell 0.9 cannot build `IfcAdvancedBrepWithVoids` ("Unexpected configuration of subshapes"), and the rule `VoidsHaveAdvancedFaces`, as written in IFC4 and IFC 4.3, rejects voids made only of advanced faces. An open Brep is an `IfcShellBasedSurfaceModel` of `IfcOpenShell`s. Representation types: `AdvancedBrep` (only solid Breps), `SurfaceModel` (only open Breps), `CSG` (voids), else `SolidModel` or `SurfaceOrSolidModel` as for other items. IFC2X3 facets Breps, with a warning. A Brep with voids is a valid boolean operand; an open one is not (a cut body of one is written uncut, as for open meshes).
- **Reading:** `IfcAdvancedBrep`, `IfcAdvancedBrepWithVoids` and `IfcShellBasedSurfaceModel`s whose faces lie on surfaces are read as Breps in metres, on planes, cylinders, spheres, tori and B-spline surfaces, with edges on lines, polylines, circles, ellipses, B-splines and trimmed curves of those; since step 11b also on surfaces of linear extrusion and revolution, read as B-splines. Other surfaces and curves are skipped, as before. A Brep is faceted once when read, so that one Rhino cannot rebuild is reported as skipped instead of failing later. A solid written with voids reads back as a cut body: the outer Brep less each void.
- **Back to Rhino** (`DocumentBreps.ToRhino`): a Brep read from a file is rebuilt from its topology: each edge trimmed to its vertices and pulled back onto the surfaces of its faces (IFC keeps no curves in surface parameters), across seams by whole periods (the second use of a seam on the other side), with singular trims at poles; planes and cylinders are made just large enough for their edges. Loops whose direction in surface parameters disagrees with their kind (outer or hole) are reversed. The tolerance is 0.01 mm. Deconstruct Object gives Breps as Rhino Breps (their mesh when Rhino cannot rebuild them), and element previews draw them as Breps.
- **In place:** an unchanged Brep keeps its entity, like a solid; it is unchanged when it has the same entity and colour and its vertices are unmoved relative to the placement.
- **Cut body Breps:** when no cut's surface meets the body's, Rhino's Brep difference gives nothing; the plugin then makes the difference itself: a cut inside the body becomes a void, a cut containing the body leaves nothing, and one that misses it changes nothing.

Checked by BrepGeometryTests (refused topology; transforms and mirrors; solids, open Breps, mixed Bodies and voids written in IFC4X3 and IFC4 and read back; IFC2X3 faceting; no host; in place) and in headless Rhino 8 (8.27, .NET 8, Windows x64) by SampleBuilder `--check-breps`: in a millimetre document, a box 600 km from the origin, a sphere, a capped cylinder, a box with a void, a curved open surface and a plane with a hole go through Object and Deconstruct Object unchanged. Each is rebuilt by Rhino from its faces, edges and vertices alone, with the same volume (or area), orientation and bounding box, and so are mirrored copies of the box with a void and of the sphere. All are written in IFC4X3 and IFC4 and read back the same; IFC2X3 facets them, with a warning. IfcOpenShell 0.9 (2026-12-22) draws all eight with the expected volumes (the box with a void 7 m³; the sphere within 0.5 %, its own faceting) and reports no schema or rule errors but `IfcSurfaceWeightsPositive` on rational surfaces. It reports that error for any rational surface, also one it builds itself: a validator bug, not a fault in the files. Not checked: Rhino 9, macOS, net48, and Breps from other software with faces bounded only by seams (a whole cylinder between two circles, which Rhino cannot represent without a seam edge).

## Sweeps (step 6)

- **Core:** `DirectrixSweptAreaSolid` is the base of `FixedReferenceSweptAreaSolid` and `SurfaceCurveSweptAreaSolid`: a profile, a rigid position and a directrix (a `CompositeCurve` of lines, arcs and B-splines in the coordinates of the position). The profile's origin follows the directrix, its normal the tangent; its X axis is the fixed reference projected across the tangent, or the normal of the reference surface (plane, cylinder, sphere or torus). Core refuses a directrix of fewer than two distinct points or with a turn sharper than about 172°, a reference that is zero or parallel to the directrix anywhere, and a directrix more than 0.1 mm (plus a relative 1e-9) off its surface or running along its normal. `SweptDiskSolid` is a disk of a radius, and optionally an inner radius below it, along a directrix in body coordinates; `SweptDiskSolidPolygonal` takes the points of a polyline and an optional fillet radius, at least the radius (`IfcSweptDiskSolidPolygonal`), and refuses fillets that overlap on a segment. Cap works on the area sweeps as on extrusions; swept disks are always solids.
- **Faceting** (`SweepFaceting`): sections at the vertices of polylines, at most every 15° on arcs (as profiles facet them) and six times per knot span of a B-spline. A corner is mitred: its section lies in the plane bisecting the corner, stretched across it. Disks turn with parallel-transport frames, the twist of a closed directrix spread along it, as 24-gons. A polygonal disk is faceted along its polyline with its corners rounded by arcs of the fillet radius.
- **Writing** (`XbimEntityBuilder.Sweeps.cs`): IFC4 and IFC4X3 write `IfcFixedReferenceSweptAreaSolid`, `IfcSurfaceCurveSweptAreaSolid` (the surface as `IfcPlane`, `IfcCylindricalSurface`, `IfcSphericalSurface` or `IfcToroidalSurface`), `IfcSweptDiskSolid` and `IfcSweptDiskSolidPolygonal` (on an `IfcPolyline`), with no StartParam and EndParam (the whole directrix). The directrix is an `IfcIndexedPolyCurve` of lines and circular arcs, an `IfcPolyline`, a bare `IfcBSplineCurveWithKnots` when it is a single B-spline, or else an `IfcCompositeCurve` of polylines, trimmed circles and B-splines. Representation type `AdvancedSweptSolid` (`SweptSolid` holds only plain extrusions and revolutions). An uncapped sweep along a directrix is written as an open faceted mesh with a warning: IFC has no such surface. Fallbacks for IFC2X3, each with a warning:

  | Case | Written as |
  | --- | --- |
  | Fixed reference sweep whose directrix lies in a plane across the reference | `IfcSurfaceCurveSweptAreaSolid` on that plane: the same solid |
  | Other fixed reference sweeps; surface curve sweeps on cylinders, spheres or tori | faceted |
  | Polygonal swept disk | `IfcSweptDiskSolid` along the polyline with its corners rounded: the same solid |
  | B-spline directrix | a polyline through its faceted points |

  IFC2X3 requires StartParam and EndParam: 0 and the parametric length of the whole directrix (one per polyline segment, the angle of an arc in the file's angle unit, summed over a composite curve).
- **Reading:** the four entities are read as these items, in metres; since step 11b, StartParam and EndParam that trim the directrix are read too (see [below](#reading-as-solids-step-11b)). xBIM throws for StartParam and EndParam through the IFC4 interfaces of an IFC4X3 file (`IfcCurveMeasureSelect`), so the reader takes them from the IFC4X3 entity.
- **In place and saved text:** an unchanged sweep keeps its entity (a swept disk is compared by the points of its path). Sweeps are internalised in the Solid parameter as IFC4X3 fragments, uncapped ones as their capped solid under `IfcHopperUncappedSolid`.
- **Components** (panel 6, primary row, after Tapered Revolution):
  - **Sweep:** Profile, Directrix (a curve in world coordinates), Reference (a vector, world Z by default), Surface (optional: a plane, cylinder, sphere or torus within the document tolerance; it makes the sweep a surface curve sweep and Reference is ignored) and Cap. The sweep is placed at the start of the directrix with world axes. The Brep is Rhino's roadlike one-rail sweep with mitred corners for a fixed reference or a plane, and otherwise a sweep through the profile placed at six stations per span of the directrix; open ends are capped with planar faces.
  - **Swept Disk:** Directrix, Radius, Inner Radius and Fillet Radius (both optional; a fillet needs a polyline). A polyline directrix gives a polygonal swept disk, any other curve a swept disk. The Brep is Rhino's pipe (thick pipe with an inner radius) with flat caps, along the path with the fillets.
  - **Deconstruct Solid** gets these outputs at the end: Directrix (world coordinates; the polyline of a polygonal disk before rounding), Reference, Surface (a plane or cylinder trimmed around the directrix, or a whole sphere or torus), Radius, Inner Radius and Fillet Radius. Position is the plane of the profile at the start of the directrix.

Checked by SweepTests: the profile orientation and mitred volumes exactly, arcs within 2 % of Pappus, a plane surface the same as its fixed reference, refused values, swept disk volumes (24-gons), fillets and closed rings, transforms; each kind written in IFC4X3, IFC4 and IFC2X3 in millimetres and degrees and read back with its class, colour and volume or as its fallback with the warning; IFC2X3 parameters (90 for a quarter circle in degrees); a single B-spline written bare; an uncapped sweep written as an open mesh; saved text; in place; trimming parameters reported as skipped. In headless Rhino 8 (8.27, .NET 8, Windows x64), SampleBuilder `--check-sweeps`: in a millimetre document, sweeps along a mitred corner, a quarter circle, a cylinder and a B-spline, a pipe, a filleted bar and a sharp bar give closed Breps of the exact volumes (the B-spline within 2 % of its faceting); Deconstruct Solid gives their kinds, directrices, reference, cylinder, start planes and radii; six refused values give errors; all are written in IFC4X3 and IFC4 without warnings and read back as the same kinds and volumes, and in IFC2X3 with the downgrades above. The other host checks pass (`--check-added-parameters` with 104 components).

IfcOpenShell 0.9.0.post1 (2026-12-22) finds no schema or rule errors in the IFC4X3 and IFC4 files. It draws the mitred corner, quarter circle, cylinder sweep, pipe and sharp bar with the expected volumes and bounding boxes (within its own faceting). It cannot draw two valid entities: an `IfcSweptDiskSolidPolygonal` with a fillet radius (in every variant tried: 2D or 3D points, smaller fillets, an indexed curve; its fillets leave gaps, "BRepAdaptor_Curve::No geometry"), and a fixed reference sweep along a B-spline ("Unsupported directrix"; along a composite curve holding one, it crashed, hence the bare B-spline). It also turns the profile of a fixed reference sweep by a quarter turn: IFC 4.3 puts the profile's x-axis along the projection of FixedReference (IfcFixedReferenceSweptAreaSolid, semantic definition: "the local x-axis is in the direction of the projection of FixedReference onto the normal plane to the directrix"), as Core does, while IfcOpenShell 0.9 puts the y-axis there. Found in sample 20 (2026-12-23): its bench, a 0.05 x 0.4 rectangle swept along a level arc with the reference up, is a flat seat in Core and Rhino (z 0.425 to 0.475) and stands on edge in IfcOpenShell (z 0.25 to 0.65). In IFC2X3 it draws all seven, and reports `SelfIntersect` of `IfcCompositeCurve` as missing: xBIM writes an unknown LOGICAL as `$` in IFC2X3, which also affects open profile curves written since step 2. Not checked: Rhino 9, macOS, net48 in Rhino.

Limits: StartParam and EndParam inside a B-spline segment, parameter values on an `IfcIndexedPolyCurve` and lengths inside an ellipse or B-spline are not read (the item is skipped with that reason; step 11b); uncapped sweeps along a directrix are written faceted; Swept Disk has no Cap; the IFC2X3 downgrades above.

## Solids along alignments (step 7)

- **Core:** `AlignmentSolid` is the base of `SectionedSolidHorizontal` (cross sections: a profile, a distance along, and lateral and vertical offsets) and `AlignmentSweptAreaSolid` (a profile, and optional start and end distances; empty means the ends of the alignment). Both are in world metres and refer to their alignment by GlobalId, as a linear placement does. Each profile is placed across the alignment, its X axis to the left and its Y axis up:
  - **square to the alignment in 3D** by default: its normal is the tangent of the line, so on a gradient the section leans back by the gradient's angle. IFC 4.3 places a section this way on an `IfcAxis2PlacementLinear` without axes (RefDirection defaults to the curve tangent, Axis to the normal in its vertical plane), and so does IfcOpenShell 0.9; a derived reference sweep follows the directrix in 3D the same way;
  - **in a vertical plane** across the horizontal tangent with `VerticalSections` (sectioned solids only), e.g. for walls that stay plumb.

  With Follow Cant, the profile is raised and tilted by the cant, around the tangent. Between two cross sections, every point of the profile moves straight from one to the other. Lateral offsets are horizontal and vertical offsets perpendicular to the line in its vertical plane, either way. Core refuses:
  - offset alignments and alignments without a vertical layout;
  - fewer than two cross sections, or distances that do not increase or that lie off the line;
  - profiles of different types, or with different numbers of loops and points;
  - open profiles.

  `FollowsCant` is false on an alignment without cant. A transform other than the identity, or a scale, gives the faceted mesh. Move Model links the solids to the moved copy of their alignment. `Element.MoveGeometry` makes them meshes, since they would otherwise leave the alignment.
- **Faceting:** `AlignmentPath.Sectioned` places the regions at the alignment's sample distances, within a chord tolerance of 5 mm, and at the cross sections, in frames pitched up by the gradient (`AlignmentCurve.SectionFrame`) unless the sections are vertical. Linear placements keep their level frames. Interpolation is linear between cross sections. A sweep is faceted as two equal cross sections. Uncapped solids are open meshes.
- **Writing** (`XbimEntityBuilder.AlignmentSolids.cs`):
  - Entities, both in IFC4X3 with the representation type `AdvancedSweptSolid`:
    - **`IfcSectionedSolidHorizontal`:** written on the alignment's `IfcGradientCurve`, or on its `IfcSegmentedReferenceCurve` when the solid follows the cant. Each position is an `IfcAxis2PlacementLinear` holding an `IfcPointByDistanceExpression` (a length DistanceAlong, and the lateral and vertical offsets in file units), with no axes for sections square to the alignment. Vertical sections give RefDirection, the horizontal tangent, and Axis, up and tilted by the cant when the solid follows it, as directions in the coordinates of the element, which is how IfcOpenShell 0.9 reads them and how IfcHopper writes the axes of linear placements.
    - **`IfcDirectrixDerivedReferenceSweptAreaSolid`:** written on the same curve. StartParam and EndParam are `IfcLengthMeasure`, written only when set. FixedReference, which IFC requires, is the horizontal left direction at the start.
  - **Conditions:** a solid is written as its entity only in IFC4X3, only when it is capped, and only when its element is placed where the alignment is, because IFC evaluates the directrix in the element's coordinates. Both default to the world origin. Otherwise it is written faceted with a warning: IFC4 and IFC2X3 have no alignments, IFC has no uncapped surfaces of this kind, and an element placed elsewhere would move the solid.
  - **Errors:** a solid along an alignment that is not in the model is an error, as for linear placements.
- **Reading:** the reader rebuilds either entity as these items only when all of the following hold:
  - its directrix is the gradient curve or the segmented reference curve of an alignment of the file;
  - the element is placed where that alignment is;
  - its positions have no axes (sections square to the alignment), all have the axes of vertical sections as IfcHopper writes them, or have other axes, kept on each cross section (step 11b, see [below](#reading-as-solids-step-11b)); no longitudinal offset; and a length DistanceAlong on the same curve.

  The alignment is loaded on first use. Any other case is read as a mesh, as before, including parameter values (`IfcParameterValue`), which are not supported; its sections are vertical when the positions have the axes of vertical sections, turned by other axes (step 11b), and otherwise square to the directrix. **Changed from 1.1** (for the 1.2 release notes): sectioned solids and derived reference sweeps read from files were faceted with vertical sections; their sections are now square to the directrix, as IFC 4.3 and IfcOpenShell place them. The difference grows with the gradient: at 2 % a section leans 1.1°.
- **In place:** a solid along an alignment keeps its entity when it is unchanged: the same cross sections or ends, cant, vertical sections, cap and alignment, with the element placed where it was. Saved text refuses these solids, so Solid parameters do not internalise them, as with Placement.
- **Components** (panel 6, after Swept Disk):
  - **Sectioned Solid:** Alignment; Profiles; Distances (one per profile); Lateral and Vertical (optional lists, one value per profile or one for all); Follow Cant; Vertical Sections (false by default: square to the alignment); Cap. Its Brep lofts each profile curve through sections at the sample distances (5 cm chord) and at the cross sections. Each section is blended point by point between the cross sections on either side, and the ends get planar caps.
  - **Alignment Sweep:** Alignment, Profile, Start, End (optional), Follow Cant and Cap. Its Brep is built the same way, with two equal cross sections.
  - **Deconstruct Solid** gets these outputs at the end:
    - Alignment;
    - Profiles, Lateral and Vertical, for the cross sections of a sectioned solid;
    - Distances: those of the cross sections, or the start and end of a sweep, resolved;
    - Follows Cant;
    - Vertical Sections.

  Kind is `IfcSectionedSolidHorizontal` or `IfcDirectrixDerivedReferenceSweptAreaSolid`. Profile is the profile of a sweep.

**Checked by AlignmentSolidTests:**
- the frame: X to the left and Y up;
- on a 10 % gradient, sections square to the line (a prism of the full section along the sloping length, its start leaning back) and vertical sections (sheared, the same horizontal extent); a sweep the same as the perpendicular sectioned solid; placements of sections pitched, linear placements level;
- interpolation and offsets;
- a sweep equal to two cross sections;
- cant tilt and height;
- arcs within 1e-3 of Pappus;
- refused values and transforms;
- IFC4X3 round trips in millimetres and degrees, with and without cant, keeping the volumes within 1e-6 (relative); both orientations, with and without cant, written with and without axes and read back with their orientation, volume and bounds;
- IFC4 and IFC2X3 faceted with the warning; an element placed elsewhere written faceted; an uncapped solid written as an open mesh;
- an alignment missing from the model gives an error;
- in place keeps the entity, and switching to vertical sections rewrites the positions with axes;
- SectionedSolidTests: a section of a file at the end of a clothoid with cant, pitched back by the gradient of the line with cant;
- Move Model links the solid to the moved alignment.

**In headless Rhino 8** (8.27, .NET 8, Windows x64), SampleBuilder `--check-alignment-solids`, in a millimetre document:
- Sectioned solids (square to the alignment, and with vertical sections) and sweeps along a straight alignment, and along a curved alignment with gradient and cant, give closed Breps. On the straight alignment the Breps have the exact volumes (100 m³). On the curved one the sectioned solid is within 0.01 % of its faceting, and the circle sweep is within 1.3 %: a 24-gon has 1.1 % less area than its circle.
- Deconstruct Solid gives the kinds, alignments, distances, offsets, cant and vertical sections; vertical sections read back as such.
- Seven refused values give errors.
- IFC4X3 is written without warnings and read back as the same kinds and volumes. IFC4 is written faceted with the warning and read back as meshes.
- The other host checks pass; `--check-added-parameters` covers 106 components.

**IfcOpenShell 0.9.0.post1** (2026-12-22) finds no schema or rule errors in the IFC4X3 file.
- It draws both entities in the same frame as Core: profile X to the left and Y up, square to the line in 3D, tilted by the cant on the segmented reference curve, which it raises by half the cant, as Core does. Sections cut across the alignment match Core within 6 mm (Core's chords), and the cant tilt within 0.03°. On a straight line at 10 %, the start section spans the same 19.801 to 20.199 m and 10.01 to 13.99 m in both.
- **Axes of the positions:** IfcOpenShell reads Axis and RefDirection as directions in the coordinates of the element, not relative to the curve: an Axis straight up and a horizontal RefDirection give a vertical section (20 m and 10 to 14 m, as Core's), while the same section given in the curve's frame stays square to the line. Between two positions with axes it follows the curve in plan, but not the cant: along a curved, canted line at 10 %, vertical sections match Core within 12 mm where the cant is the same at both positions, but where the cant changes between them (0 at 20 m to 0.15 at 120 m) it draws them without tilt (0.2 m from Core at the corners of a 2 x 4 m section at 110 m). IFC does not say how sections between positions with axes turn.
- It ignores FixedReference, as this frame expects.
- Its meshes of these solids are not closed, so its volumes cannot be compared.
- It ignores StartParam and EndParam, written either as lengths or as parameter values, and draws a partial sweep along the whole alignment.
- It cannot draw a circle profile swept along the whole curved alignment ("Lofting more than two sections is not supported"); it draws a rectangle along it.

Not checked: Rhino 9, macOS, and net48 in Rhino.

Limits:
- offset alignments and alignments without a vertical layout are refused;
- the element must be placed where the alignment is, else the solid is written faceted;
- positions with axes other than those of vertical sections, longitudinal offsets and parameter values are read as meshes;
- Alignment Sweep has no vertical sections, as IFC sweeps follow the directrix in 3D: use a Sectioned Solid with the profile at both ends;
- between vertical sections whose cant differs, IfcOpenShell does not tilt with the cant (above);
- uncapped solids are written faceted;
- the Brep smooths the kink where the cross sections change rate.

## CSG (step 8)

- **Core:**
  - **Primitives:** `CsgPrimitive` is the base of `Block`, `RectangularPyramid`, `RightCircularCone`, `RightCircularCylinder` and `CsgSphere` (named so as not to clash with `Rhino.Geometry.Sphere` in scripts). Each has a rigid `Position` and its dimensions in metres, also as `Dimensions` in IFC order, and its IFC entity as `Kind`.
    - A block runs from the origin along X, Y and Z. A cone and a cylinder stand on their base, centred on the origin, with their axis along Z, as IFC 4.3 places them. A sphere is centred on the origin.
    - A pyramid's base runs from the origin along X and Y, with the apex above its middle. This follows IfcOpenShell 0.9, which builds it that way; the IFC 4.3 working draft (IFC4X3_ADD2_DEV) describes the origin as the centre of the base.
    - Dimensions that are not positive and finite, and positions that are not rigid, are refused.
    - Curved faces are faceted with 24 segments a turn.
  - **Unions and intersections:** `BooleanResult` has an `Operation` (Union or Intersection) and two operands; differences stay `CutBody` items. Without a host, `ToMesh` gives both meshes together for a union and the first operand for an intersection, and `IsUnresolved` says so. The plugin sets `BooleanResult.MeshBoolean` to Rhino's mesh booleans. Rhino's mesh booleans can give a wrong volume where vertices of one mesh lie exactly on faces of the other, so the plugin checks the result's volume and retries once with the second mesh moved by a hundred-thousandth of its size.
  - **Half spaces:** `HalfSpace` has a plane (a point and its normal as Z) and IFC's `AgreementFlag`. `BoxedHalfSpace` adds an axis-aligned enclosure. `PolygonalBoundedHalfSpace` adds a position and a closed 2D boundary; boundaries of fewer than three points or with no area are refused, and so is a plane parallel to the position's Z axis. A half space is not a body item: it only clips one.
  - **Clipping:** `ClippedSolid` has a body and the half spaces cut away from it, in order. It is faceted in Core without a host. Plain and boxed half spaces are cut by the plane and capped. A polygonal bounded half space is cut away triangle by triangle of its boundary. The mesh is split into its parts that lie outside the half space, or outside a side of a triangle's prism. Together these parts make up the difference, also where the prism is flush with faces of the body. The resulting mesh is closed, but its parts meet along inner faces.
  - **Transforms:** rigid and uniform scaling keep all these items parametric, with half spaces moved alike. A rotated enclosure becomes the axis-aligned box around it, which still encloses the result.
- **The AgreementFlag** follows IFC 4.3 IfcHalfSpaceSolid: when true, the half space is the side the normal points away from; when false, the side it points into. A clipping keeps the other side. IfcOpenShell 0.9 draws it so: a unit block clipped at 0.25 m keeps 0.75 m³ above with true and 0.25 m³ below with false. **Changed from 1.1** (for the 1.2 release notes): the reader kept the wrong side of every half-space clipping, so walls and members clipped by roof planes came in cut on the wrong side. They now keep the side IFC and IfcOpenShell keep.
- **Writing** (`XbimEntityBuilder.Csg.cs`); all of this exists in IFC2X3, IFC4 and IFC4X3:
  - Primitives are written as `IfcBlock`, `IfcRectangularPyramid`, `IfcRightCircularCone`, `IfcRightCircularCylinder` and `IfcSphere`.
  - Unions and intersections are written as `IfcBooleanResult`.
  - A clipping is written as nested differences with `IfcHalfSpaceSolid`, `IfcBoxedHalfSpace` (with its `IfcBoundingBox`) or `IfcPolygonalBoundedHalfSpace` (with a closed `IfcPolyline`).
    - It is an `IfcBooleanClippingResult` where IFC allows one: its first operand is a swept area solid, a swept disk (not in IFC2X3) or another clipping result.
    - Otherwise, a clipped primitive or mesh is an `IfcBooleanResult` with DIFFERENCE.
  - Operands are written as for cut bodies; an open mesh cannot be one, and the item is then written as a mesh, with a warning.
  - **Representation types:**
    - A Body of only clipping results is `Clipping`.
    - A Body of only booleans and primitives is `CSG`.
    - With other items, each boolean or primitive goes into an `IfcCsgSolid`, and the type is `SolidModel` or `SurfaceOrSolidModel`.
    - IFC2X3's `CSG` type takes only boolean results, so there primitives always go into `IfcCsgSolid`s, a `SolidModel`.
- **Reading** (`XbimGeometryReader.Csg.cs`):
  - Primitives are read with their position, also alone in an `IfcCsgSolid` and in a type's map.
  - UNION and INTERSECTION are read as `BooleanResult`, also in an `IfcCsgSolid`.
  - A DIFFERENCE with a half space, also an `IfcBooleanClippingResult`, is read as a `ClippedSolid`. Nested clippings are flattened into one with several half spaces.
  - Operands are read as for cut bodies.
  - A polygonal boundary with arcs is read exact (step 11b). A half space on a surface other than a plane, or a transform that is not a similarity, is faceted as in 1.1, now with the AgreementFlag as above. A polygonal bounded half space read that way is still listed as skipped.
- **In place:** a primitive keeps its entity when unmoved relative to the element. A union, an intersection or a clipping keeps its entity when its operands, and the planes of its half spaces, are unmoved.
- **Saved text:** a Solid parameter internalises primitives, and unions, intersections, cut bodies and clippings whose operands are capped swept solids, swept disks or such items, in format 2 of `XbimSolidText`. Meshes and Breps are not saved as text: keep such solids connected. A Half Space parameter internalises its half spaces, as text in metres.
- **Components** (panel 6):
  - **Tertiary:** Block, Pyramid, Cone, Cylinder and Sphere. Each takes Position (a plane, World XY by default) and its dimensions in document units, and gives Solid and Brep. The Breps are Rhino's box, cone, cylinder and sphere, and a pyramid of planar faces.
    - Block takes X, Y and Z intervals along the axes of Position. Pyramid takes X and Y intervals for its base and a Height. Reversed intervals count from their lower end; intervals of length 0 are refused.
    - Every dimension has a default, so a new component shows a solid at once. The defaults are a metre in the units of the Rhino document when the component is made, and are saved with the definition. Block and Pyramid default to −0.5 to 0.5 m in X and Y, centred on the origin, standing on the XY plane: the block 1 m high, the pyramid 1 m to its apex. Cone and Cylinder default to 1 m high with a 0.5 m radius, and Sphere to a 0.5 m radius.
    - `--check-csg` makes one new component of each and checks these bounds in a millimetre document.
  - **Quaternary:**
    - **Solid Boolean:** A, B, and Operation (0 union, 1 difference, 2 intersection). A difference is a cut body. The operands are IfcHopper solids, closed Breps (kept as advanced Breps) or closed meshes. The Brep is Rhino's Brep boolean of the operands' Breps.
    - **Half Space:** Plane, Flip, and an optional Boundary (a closed planar curve; lines and arcs are kept exact since step 11b) or Box (written as its world-aligned bounds). The half space is the side the plane's Z axis points into, AgreementFlag false. Flip takes the other side.
    - **Clip:** Solid and Half Spaces, giving Solid and Brep. The Brep is the body's Brep minus, for each half space, a box on its side of the plane that covers the body; for a polygonal bounded half space, that box intersected with the boundary's prism. Sides of the prism that the body lies wholly inside are first moved out, which leaves the result unchanged and keeps the prism off the body's faces, where Rhino's Brep booleans fail.
    - Where Rhino's Brep booleans fail, unions, intersections and clippings fall back to the Brep of the faceted solid, which is exact when every face is flat.
  - **Half Space parameter** (9 - Params, quaternary): previews a 1 m square of the plane with an arrow into the half space, and the boundary or enclosure. It casts to its plane.
  - **Deconstruct Solid** gets these outputs at the end:
    - Dimensions, of a primitive;
    - Operation: UNION, INTERSECTION or DIFFERENCE, for cut bodies too;
    - Operands: the two of a union or intersection, the body and cuts of a cut body, the body of a clipping;
    - Half Spaces.

    Kind is the primitive's entity, `IfcBooleanResult`, or `IfcBooleanClippingResult` for a clipped swept solid. Position is a primitive's position, and Body is a clipping's body.

**Checked by CsgTests:**
- volumes and bounds of each primitive: exact for the block and pyramid, the 24-gon for the others;
- refused values;
- rigid, uniform and other transforms;
- the five primitives in IFC4X3, IFC4 and IFC2X3, in millimetres, read back with their kinds, dimensions, positions and colour;
- primitives with a mesh as `IfcCsgSolid`s, `SurfaceOrSolidModel` or `SolidModel`;
- unions and intersections written and read back; their faceting without a host;
- clipping on both sides of the AgreementFlag, boxed, and two half spaces in turn;
- a polygonal bounded half space flush with the block's faces (0.9375 m³), on the other side (0.8125 m³), and an L-shaped, clockwise boundary under a slanted plane, matching its integral;
- a clipped extrusion with all three kinds of half space as nested `IfcBooleanClippingResult`s in three schemas, read back as one clipped solid; a clipped block as an `IfcBooleanResult`;
- moving, scaling and recolouring; saved text; in place, an unchanged block and clipping keeping their entities and a moved block written again.
- GeometryReadTests now expects the side IFC keeps for a clipping with AgreementFlag true, and lists an `IfcSectionedSpine` as skipped where it used to list an `IfcSphere`.

**In headless Rhino 8** (8.27, .NET 8, Windows x64), SampleBuilder `--check-csg`, in a millimetre document:
- Each primitive gives a closed Brep of the exact volume, and its faceting is within 3 %: a 24-gon has 1.1 % less area than its circle, and a faceted sphere 2.8 % less volume.
- Solid Boolean gives the union of a cube and a sphere (11.6652 m³), a slab less a cylinder (a cut body) and the intersection of a cube and a sphere. Their Breps have the exact volumes, and Rhino's mesh booleans resolve their faceting within 3 %.
- Clip gives a plain clip, a boxed clip, a polygonal clip inside the block and a notch flush with two of its faces. All have exact Breps, and the faceting is exact (0.25, 0.75, 0.9375 and 0.9375 m³). Since step 11b also a D-shaped pocket of a line and a half circle of radius 0.3 m, 0.25 m deep: an exact Brep of 0.964657 m³, whose arc reads back in all three schemas.
- Deconstruct Solid gives the kinds, dimensions, position, operations, operands and half spaces.
- Internalised half spaces read back with the same values.
- Five refused inputs give errors.
- All three schemas are written without warnings and read back as the same kinds and volumes. Five runs in a row passed after the volume check of Rhino's mesh booleans was added; before it, about one run in three gave a union of 13.11 m³.
- The other host checks pass; `--check-added-parameters` covers 114 components.

**IfcOpenShell 0.9.0.post1** (2026-12-23) finds no schema or rule errors in the files of CsgTests' cases and of `--check-csg`, in IFC4X3, IFC4 and IFC2X3.
- It draws the block, pyramid and sphere where Core does, and the union, intersection and all clippings with Core's volumes and bounds, including the polygonal bounded half spaces (0.9375 m³) and the AgreementFlag sides.
- It cannot draw `IfcRightCircularCone` or `IfcRightCircularCylinder` ("Failed to convert"), alone, in an `IfcCsgSolid` or as an operand, in any schema or with any of its geometry libraries. This happens even for a file IfcOpenShell builds itself, so the difference with a cylinder draws uncut there.

Not checked: Rhino 9, macOS, and net48 in Rhino.

Limits:
- half spaces on surfaces other than planes are read faceted;
- a clipping's mesh has inner faces where its parts meet;
- unions and intersections need Rhino to facet exactly;
- IfcOpenShell 0.9 does not draw cones and cylinders.

## Axis, Footprint, Box and Meshes Only (step 9)

- **Core:**
  - `Element.Axis` and `Element.Footprint` are lists of `CompositeCurve` in world coordinates and metres, like the Body of an element. They are read on first access, copied with the element and moved by `MoveGeometry` and Move Model. Element types have neither.
  - `PlanarCurves.InXYPlane(curve, placement)` tells whether a curve lies in the XY plane of a placement, within 1 µm; Object and Modify Object use it to check footprints.
  - `IfcHopperModel.MeshesOnly` is the Write IFC setting.
- **Writing** (`XbimEntityBuilder.Representations.cs`), in IFC2X3, IFC4 and IFC4X3. Each representation is in the subcontext of the 3D model context named as its identifier (`Axis`, `FootPrint`, `Box`); the subcontext is created when the file has none.
  - **Axis:** `Curve2D` when every curve lies in the XY plane of the placement; the curves are then flattened and written like profile curves. Otherwise `Curve3D`, with the curves written like directrices.
  - **FootPrint:** `Curve2D` for one curve, else one `IfcGeometricCurveSet` (`GeometricCurveSet`). A curve out of the XY plane of the placement fails the write with an error naming the element. An element without a placement takes its parent's, so its footprint is only checked on write.
  - **Curves in both:** a whole circle or ellipse is written as an `IfcCircle` or `IfcEllipse`. In IFC4 and later, lines and circular arcs are written as an `IfcIndexedPolyCurve`. Otherwise curves are written as an `IfcPolyline` or an `IfcCompositeCurve`; in IFC2X3, NURBS are faceted, as for profiles and directrices.
  - **Box:** one `IfcBoundingBox` around the faceted Body, in the coordinates of the placement and the file's units (`BoundingBox`). It is left out for an element without a Body, for a flat Body (a size under 1 µm), and when an item cannot be faceted without Rhino.
  - **Order:** the shape holds Body, Axis, FootPrint and Box, in that order.
  - **Meshes Only:** every body item is faceted in world coordinates and then moved into the placement's coordinates, exactly as a body of meshes is written. So the file is the same as one written from a model whose items were replaced by `ToMesh()`. Type representation maps are faceted too. Instances still map their type.
  - **IFC2X3 composite curves:** an IFC2X3 `IfcCompositeCurve` that may cross itself now gets `SelfIntersect` `.F.`, instead of the `$` xBIM writes for an unknown LOGICAL; IFC2X3 refuses `$` there. This also fixes the open profiles and directrices with arcs written since steps 2 and 6. IFC4 and later keep `.U.`.
- **Reading** (`XbimGeometryReader.Curves.cs`): the curve items, and the curves of geometric curve sets, of every representation labelled `Axis` or `FootPrint` (case ignored), in world coordinates. Curves that cannot be read, and mapped items, are left out without a message.
- **In place:**
  - A changed Body is written again together with a new Box. An unchanged Body keeps both its entities and its Box.
  - Axis and FootPrint are compared with the file's, relative to the placement, only when they were read. Changed ones are written again; unchanged ones are kept, also when they moved with their element.
  - A shape shared with other products is left to them: the element gets its own shape, with all its representations written anew.
  - Deleting a representation also deletes the corner point of its bounding box.
  - Meshes Only applies to the Bodies written anew; unchanged Bodies keep their solids.
- **Components:**
  - **Object and Modify Object (1.2):** Axis and Footprint curve-list inputs, appended at the end. Modify Object follows the other inputs: unconnected keeps the curves, which move with a new placement (also when new geometry is given); connected but empty removes them. A footprint out of the XY plane of the given placement is refused with an error.
  - **Deconstruct Object (1.2):** Axis and Footprint outputs, appended at the end.
  - **Write IFC:** Meshes Only, a new last input, false by default. It applies to that write only: the shared model is left as it was.
  - The 1.0 versions are unchanged.

**Core tests** (`AxisFootprintTests`, 16 cases) cover:
- a planar axis as `Curve2D` in each schema, read back in world coordinates from a millimetre file;
- a 3D axis as `Curve3D`;
- one footprint as `Curve2D` and two as a curve set with a circle, in IFC4X3 and IFC2X3;
- a footprint out of the plane failing the write;
- the Box in object coordinates and millimetres, and no Box for a flat or empty Body;
- moved and copied curves;
- in place: read curves kept, a changed body rewriting its Box only, and an edited axis and a new footprint written;
- Meshes Only giving the same DATA section as a body of faceted items in IFC4X3, IFC4 and IFC2X3 (GlobalIds and times masked), with a mesh, an extrusion, a block, a clipping and a swept disk;
- Meshes Only in place leaving an unchanged extrusion alone.

Existing tests that took a product's only representation, or the only subcontext, now pick the Body.

**In headless Rhino 8** (8.27, .NET 8, Windows x64), SampleBuilder `--check-axis-footprint`, in a millimetre document:
- Object takes a Block, an axis and a footprint on a turned placement.
- Deconstruct Object gives the curves back where they were.
- Modify Object moves them with a new placement, and its copy alone gets an arc axis and two footprints.
- A footprint out of the plane is refused.
- Write IFC ends with Meshes Only, false by default.
- The model is written in IFC4X3, IFC4 and IFC2X3 with and without Meshes Only, with all five representation kinds; IfcBlock is present only without Meshes Only, and the curves read back.

The other host checks pass; `--check-added-parameters` covers 114 components. Two checks pinned the old input layout and now take the appended inputs:
- `--check-inputs`: the 1.2 Object and Modify Object contracts end with Axis and Footprint.
- `--check-geometry`: the 1.0 → 1.2 upgrades keep the old inputs and outputs as a prefix, with the wire on the old last input, and leave the appended inputs unwired.

**IfcOpenShell 0.9.0.post1** (2026-12-23) checked the six files of `--check-axis-footprint`:
- no schema or rule errors in any of them (the IFC2X3 ones only after the `SelfIntersect` fix);
- it draws the walls at 2.4 m³ where Core puts them, and lists Body, Axis, FootPrint and Box;
- its volume of an `IfcBlock` comes out negative, also for a block it builds itself at the origin: that is its triangle winding.

Not checked: Rhino 9, macOS, and net48 in Rhino.

## Bake (step 11)

Until step 11 every element baked as one joined mesh, and a type's block definition held meshes, so baking threw solids away.

- **Elements** (Element parameters, and the outputs of Object, Read IFC and the other components that give elements; Colour Preview bakes the same way): the element and each of its parts (recursively) bake as one Brep per solid or Brep body item, cut by the element's openings when Rhino can (what the preview draws, `CutBodies.CutBody.Preview`), and one mesh of their other items, with their IFC colours as vertex colours. Each object is named after the element it shows, with its IFC class and GlobalId as user text, and has the item's IFC colour as object colour. The objects of one baked element are put in a Rhino group named after it (numbered when the name is taken); a single object is not grouped. A mesh-only element still bakes as one mesh, as before.
- **Types:** an element that places its type's geometry once (no parts or openings) still bakes as an instance of the type's block definition (Bake as blocks, on by default). A new definition holds a Brep for each solid or Brep item of the type, and a mesh for each mesh item and for a solid Rhino cannot make a Brep of. A definition with the type's GlobalId already in the document is reused as it is, so blocks baked by 1.1 stay meshes.
- **Bake as meshes**, a new option in the Element parameter menu, off by default and saved with the definition, bakes as 1.1 did: one joined mesh per element and mesh block definitions.
- **Solids:** the Solid parameter, and so every component output of solids (geometry components, Deconstruct Object, Deconstruct Solid), bakes each solid as its Brep, or its mesh when it has no Brep, with its IFC colour.
- **Checked:** `--check-goo` bakes in millimetres a wall of an extrusion and a mesh (a Brep of 2.4 m³ in the wall's colour and a mesh, grouped as Wall), a wall with an opening (one ungrouped Brep of 2.2 m³), an assembly with a part (two Breps with their own names in the assembly's group), a column of a Block type (a block whose definition holds a Brep of 0.27 m³), Bake as meshes (one mesh; the setting survives a round trip and is off by default) and a Solid parameter (its Brep). `--check-custom-preview` checks that a baked Brep keeps the IFC colour as object colour and that an unstyled one gets none.

## Reading as solids (step 11b)

What step 10 still faceted or skipped on reading, now read as solids and Breps. Decided 2026-12-23: `IfcFacetedBrep` stays a closed mesh; `IfcSectionedSurface` is read as an open Brep.

- **Trimmed sweeps:** StartParam and EndParam that trim the directrix of a sweep or swept disk now sweep the part between them, with IFC's parameterisation (`XbimGeometryReader.Trims.cs`): 1 per `IfcPolyline` segment, the angle of a conic in the file's angle unit, the knot span of a B-spline, summed over the segments of an `IfcCompositeCurve`, with reversed segments. IFC4X3 lengths (`IfcLengthMeasure`) are measured along the curve. Pieces are cut by lerp on lines and by angle on arcs. Refused, with the reason: a cut inside a B-spline segment; a length inside an ellipse or B-spline; parameter values on an `IfcIndexedPolyCurve`, which IFC does not parameterise (IFC4 writes directrices that way; lengths are accepted); a value outside the curve, or a start not before the end.
- **Swept surfaces in Breps:** faces on `IfcSurfaceOfLinearExtrusion` and `IfcSurfaceOfRevolution` are read as B-splines (`XbimGeometryReader.SweptSurfaces.cs`), from profiles of an `IfcArbitraryOpenProfileDef` or an `IfcArbitraryClosedProfileDef` without voids, placed by Position (the object's coordinates when absent). With ISO 10303-42's parameterisation, which sets the normal SameSense refers to: an extrusion has U along the curve and V along the extrusion, degree 1; a revolution has U the angle, a rational quadratic full turn right-handed about the axis, and V along the curve. IFC does not say in which frame ExtrudedDirection and AxisPosition are given; they are read in Position's, as for swept surfaces as items.
- **Half spaces with curved boundaries:** an `IfcPolygonalBoundedHalfSpace` whose boundary has arcs or B-splines keeps the exact curve (`PolygonalBoundedHalfSpace.BoundaryCurve`, with `Boundary` its faceted polygon). It is written exact, in two dimensions: an `IfcIndexedPolyCurve` in IFC4X3, an `IfcCompositeCurve` in IFC4, whose rule on PolygonalBoundary takes only an `IfcPolyline` or `IfcCompositeCurve` (IfcOpenShell reported the indexed curve there), and in IFC2X3. Clip's Brep uses the exact prism. The Half Space component takes any closed planar curve. The Half Space parameter previews the curve; internalising it saves the polygon, with a warning.
- **`IfcSectionedSurface`** (IFC 4.3) is read as an open Brep of one face (`XbimGeometryReader.SectionedSurfaces.cs`). Its sections are placed as those of `IfcSectionedSolidHorizontal` are read: square to the directrix in 3D, or in vertical planes when the positions have the axes of vertical sections. Consecutive sections are interpolated linearly point by point, as IFC 4.3 states for sections without guide curves. The face is a degree 1 B-spline through the section points at the stations the sectioned solid is faceted at, so it follows the directrix within the chord tolerance. Sections must be curves with the same number of points and, when tagged, the same tags in the same order (other tags are guide curves, refused with that reason). Without a host to facet Breps, it is skipped.
- **Positions along an alignment with other axes** (`IfcAxis2PlacementLinear` of `IfcSectionedSolidHorizontal` and `IfcSectionedSurface`). IFC 4.3 (the 4.3.2.0 draft) gives Axis and RefDirection "relative to the curve" and says no more, not even how sections turn between positions. Decided 2026-12-23: follow industry practice, here IfcOpenShell 0.9, whose reading was measured on edited files:
  - Axis and RefDirection are directions in the coordinates of the element, as IfcHopper already wrote vertical sections.
  - Axis (default up) is the profile's Y axis. RefDirection, made square to Axis, is the section's normal; without it, the tangent of the line in 3D made square to Axis is. The profile's X axis is Axis × RefDirection. Axis up and RefDirection along the horizontal tangent give the vertical section, unturned.
  - When no position has axes, the sections lie square to the line in 3D, as before. When any has, a position without axes is a vertical section, as IfcOpenShell draws it.
  - Between positions the turn relative to the frame of the line is blended (slerp), so sections with the same axes relative to the line follow it. On lines and circular arcs this is exactly what IfcOpenShell draws, for example a fixed heading along an arc.
  - In Core, `AlignmentCrossSection.Axis` and `RefDirection` hold them in the frame of the line at the section (X along the horizontal tangent, Y to the left, Z up, tilted by cant), and `SectionedSolidHorizontal.HasAxes` says whether any section has them. They are read into these, faceted, built as Rhino Breps (`AlignmentSolid.SectionPlacement`) and written back as directions in the element's coordinates. Files written by IfcHopper read back as before.
  - Where IfcOpenShell differs: it takes only the first position's Axis for every section (with each position's own RefDirection). For sections whose Axis turns with the line, such as tilted sections along a curve, or vertical sections on a line with changing cant, IfcOpenShell keeps the first tilt to the end while IfcHopper tilts each section by its own Axis. That looks like a fault in IfcOpenShell, not a rule, so it is not followed.
  - Not offered: the Sectioned Solid component has no inputs for axes, and Deconstruct Solid does not give them.
- **`IfcSectionedSpine`** (all three schemas) is read as a closed Brep (`XbimGeometryReader.SectionedSpines.cs`). IFC places a cross section at the start of each segment of the spine and the last at its end, by `IfcAxis2Placement3D`s, and says that "the interpolation of the shape between the cross sections is not defined". IfcOpenShell 0.9 does not draw it ("No operation defined"). Decided 2026-12-23: follow industry practice, here xBIM's geometry engine, which sweeps along the spine through the placed sections (`BRepOffsetAPI_MakePipeShell`, sections carried along without twist). So each segment is swept from the section at its start to the one at its end:
  - the sections are carried along the spine without twist, as swept disks are, and their turn and offset from it are blended by length along the segment, their points interpolated linearly;
  - where the sections turn, stations are added so the blended sections stay within the 5 mm chord tolerance; corners inside a segment are mitred, the sections at segment ends stay where they are placed;
  - the sides are degree 1 B-spline strips between consecutive profile points through the stations, so arcs of the profiles are faceted, and the ends are planar caps; sections facing back along the spine give the same solid.
  - Refused, with the reason: segment and section counts that do not match, profiles that are curves or have different point counts, a missing spine. Without a host to facet Breps, it is skipped.
- **Checked:**
  - SweepTests: the trimmed sweeps above, and each refusal.
  - BrepGeometryTests: an extrusion face and a revolution face of a cube read as B-splines with the expected degrees, knots, weights and points.
  - CsgTests: a quarter-disc boundary written and read in three schemas, exact, with the expected volume; not an `IfcPolyline`, of dimension 2, an `IfcCompositeCurve` in IFC4; moved with its curve.
  - SectionedSurfaceTests: a trapezoid between sections of 4 and 6 m along a straight alignment, its corners, its middle row and its normal; unequal point counts and reordered tags refused.
  - SectionAxesTests: sections tilted half a radian, their corners and volume, written and read back with their axes; Axis up and RefDirection along X on the curved alignment, read with IfcOpenShell's end sections (within 0.1 mm) and every section at a constant X; a section without axes among sections with them, vertical and read back without; refused axes.
  - SectionedSpineTests: a taper of 2 x 1 to 4 x 1 m along 10 m (30 m³), the same with sections facing back, a quarter turn blended in proportion to the length along, a spine bent at a right angle joined at its corner section, mismatched counts refused. GeometryReadTests now lists an `IfcPlane` as skipped where it listed an `IfcSectionedSpine`.
  - Host checks: `--check-breps` reads the cylinder with its caps as linear extrusions and its side as a revolution, and Rhino builds the same solid. It also reads a sectioned surface 4 m wide to the right of an arc of radius 200 m rising at 2 %: Rhino builds a valid open Brep of 282.846 m², against 282.855 m² for the exact band of a helicoid, within 10 mm of IfcOpenShell's bounds. `--check-csg` checks the D-shaped pocket. `--check-breps` also checks, in Rhino, sections tilted half a radian along that arc (70.0032 m³, exactly 70), the file with Axis up and RefDirection along X (67.026423 m³, its exact 1 m² times its length in X, and the ends where IfcOpenShell puts them), and three spines: the taper (30 m³), a twisted bar (19.899 m³, against 20: ruled between stations 10° apart) and a right-angled bend (35.939 m³, against 36.013 for the blended sections).
- **IfcOpenShell 0.9.0.post1** (2026-12-23):
  - It finds no errors in the CSG files in three schemas once IFC4 writes a composite curve. It draws the D-shaped pocket with 0.96473 m³ in each schema, against Core's exact 0.964657 m³: 0.2 % less pocket, its own faceting of the arc.
  - It finds no errors in the sectioned surface, and gives 282.8551 m².
  - It finds no errors in the files with section axes and spines; it draws the file with fixed axes over the same X (119.96668 to 186.99311 m), and no spine. Its volumes of sectioned solids are not usable: 149.96 m³ for sections of 1 m² along 70 m, so the sections, not the volumes, were compared.
  - It does not draw the face on the `IfcSurfaceOfRevolution` ("Triangulation missing for face"). It drops it also with a trimmed `IfcLine` profile and with AxisPosition in the object's coordinates, so the swept-surface reading is checked against Rhino only.
  - Its `IfcSurfaceWeightsPositive` reports on these files are the known one (Known issues of 1.2).

## Tests

- Each solid kind: write, read back and compare in metres and millimetres, at large coordinates, in each schema, with the downgrades.
- Faceted volume of each solid against its exact volume.
- Mixed Bodies: representation types valid by `IfcShapeRepresentationTypes` in each schema.
- In place: unchanged solids keep their entities; changed ones are replaced; solids along an edited alignment follow.
- Upgrade objects: an old definition with wires and internalised values opens with the new components and writes the same file (checked in SampleBuilder).
- Meshes Only: the same file as with every item faceted, in each schema; in place, unchanged Bodies untouched.
- IfcOpenShell: no schema or EXPRESS rule errors, and the same volumes within the tolerance.

## Decisions

Agreed on 2026-12-22:

1. **Geometry means meshes and solids.** The components whose Geometry inputs or outputs change get new versions; the old ones stay hidden with an upgrade object.
2. **Scope:** all parametric geometry IFC supports, read and written. Reading moves from 1.3 to 1.2; 1.3 keeps presentation.
3. **Profiles:** a Profile component in 1.2, with all IFC profile types.
4. **Box:** computed from the Body on write, no input.
5. **No switch on the geometry components:** the new components always write what they are given. Rhino Breps are always advanced Breps; extrusions, revolutions and the other solids come from IfcHopper's own components, which give the Solid for IFC and the Brep for Rhino.
6. **Meshes only:** a Meshes Only input on Write IFC, false by default, facets everything on write.
7. **Core API:** `ProductDefinition.Geometry` stays, marked obsolete, as the faceted Body.
8. **SubDs** are meshes.
9. **Cut bodies:** Deconstruct Object gives the body cut by its openings, which Deconstruct Solid splits into the uncut body and the cutting solids.
10. **Toolbar:** a new panel 6 - Geometry; Alignment, Utilities and Params move one panel on.
11. **Faceting:** the fastest route per kind: analytic items in Core, advanced Breps and booleans with Rhino, cached; checked by measurement in step 1.
12. **Open Breps:** an `IfcShellBasedSurfaceModel` of an `IfcOpenShell` of `IfcAdvancedFace`s (IFC4 and IFC4X3: `IfcShell` selects open shells, and the rules of `IfcAdvancedFace` do not require a closed shell), as a `SurfaceModel` or in a `SurfaceOrSolidModel` Body, keeping the exact trimmed surfaces. Step 5 checks that IfcOpenShell and ifclite display it; if one does not, open Breps are faceted, with a warning. IfcOpenShell 0.9 displays them (checked 2026-12-22); ifclite is not checked yet.
