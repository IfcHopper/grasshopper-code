# Alignment and linear referencing (1.1 design draft)

Status: **draft.** Steps 1 to 6 and Move Model are implemented. Scope comes from the [release plan](DEVELOPMENT.md#release-plan). Statements about IFC were checked against the [specification source](https://github.com/buildingSMART/IFC4.3.x-development/tree/master/docs) on 2026-12-16; recheck them against the formal release before implementing. Scope decisions are listed [at the end](#decisions).

## Goal

1. Read `IfcAlignment` as an object: layouts, curve, stations and referents.
2. Create alignments in Grasshopper and write them as valid IFC4X3.
3. Place objects along an alignment and write the placement as `IfcLinearPlacement`, so that it stays linked to the alignment.

Out of scope for 1.1: solids swept along an alignment (1.2). Added on 2026-12-21 (steps 10 to 13): facilities that reference alignments, offset alignments (`IfcOffsetCurveByDistances`), width and superelevation events, and fitting transition curves to freeform Rhino curves.

## What 1.0 needs before release

**Nothing has to change in existing inputs or outputs.**

| Contract frozen at 1.0 | Effect of 1.1 | 1.0 change |
| --- | --- | --- |
| Placement inputs (`PlacementParam`) | Accept linear placements; the value keeps its plane and gains an optional link to an alignment | None |
| Placement outputs of Deconstruct components (plane) | Stay world planes; a Linear Placement output is added at the end | None |
| Project, Modify Project, Deconstruct Project | Alignments added at the end (index 10 on each) | None |
| Alignments in files edited with 1.0 | Not mapped, kept in the file | None |

### Added parameters make old definitions report errors

[Compatibility after 1.0](DEVELOPMENT.md#compatibility-after-10) relies on adding parameters at the end. Tested headless on Rhino 8.38 and Rhino 9.0 with a minimal component saved with one input and output and loaded with two:

- Parameter ids and internalised values are kept, so wires restore.
- Grasshopper still records two errors: "Input parameter chunk is missing. Archive is corrupt." and the same for the output.

Every 1.0 definition with a Project component would therefore report corruption in 1.1. Filling in the missing `param_input` and `param_output` chunks from the component's defaults, before `base.Read`, removed the errors on both versions. `IfcComponent.Read` does this; SampleBuilder checks it with `--check-added-parameters` for every component and for a wired definition. It only affects loading in the newer version, so 1.0 does not need it.

Not tested yet: a definition saved with 1.0 and opened in the Grasshopper window after a parameter was added.

## What exists already

- `Geometry/Alignment.cs` and `Spirals.cs` evaluate horizontal and vertical curves made of lines, circles, polynomials and spirals, and cant.
- `XbimAlignments` builds those curves from `IfcCompositeCurve`, `IfcGradientCurve`, `IfcSegmentedReferenceCurve`, `IfcPolyline` and `IfcIndexedPolyCurve`, and resolves `IfcLinearPlacement`.
- `Alignment`, `AlignmentLayout`, `Referent` and `AlignmentPath` read alignments as objects, see [step 2](#read-support-step-2).
- The pinned fixture `linear-placement-of-signal.ifc` has an alignment with horizontal, vertical and cant layouts and 23 referents.

- `XbimEntityBuilder.NewAlignments` writes alignments with their layouts, curves and start station, see [step 5](#writing-alignments-step-5).
- `XbimInPlaceEditor.Alignments` edits and deletes alignments of a file, see [step 6](#editing-alignments-step-6).

`IfcIndexedPolyCurve` (1.2) is read like `IfcPolyline` for its lines. A 2D arc, or a 3D arc whose three points are at one height, is a horizontal circular segment on a level grade. A 3D arc in a vertical plane is a straight segment in plan with a circular vertical segment, and must run forwards in plan. Other 3D arcs are tilted circles, which are ellipses in plan; alignment curves have no ellipses, so they are refused as not supported. Without segments the curve is a polyline through all its points.

## IFC rules that shape the design

- An alignment is aggregated to the project, directly or through a parent alignment. It must not be contained in a spatial element.
- Layouts (`IfcAlignmentHorizontal`, `Vertical`, `Cant`) are nested in the alignment with `IfcRelNests`; segments are nested in their layout.
- Each layout ends with a **zero-length segment**. When geometry is written, its curve ends with a matching zero-length `IfcCurveSegment`.
- An alignment carries its design parameters (layouts) and its geometry (curves). A file may have either or both.
- Several vertical layouts on one horizontal layout are child alignments aggregated to a parent that holds the horizontal layout.
- `IfcLinearPlacement.PlacementRelTo` is the placement of the alignment, not that of the object's spatial parent. `CartesianPosition` is the fallback for software without linear placement.
- `IfcAxis2PlacementLinear.Axis` and `RefDirection` are ambiguous: the specification calls them "relative to the curve ... maintaining the relationship to the tangent", and Axis "the exact direction of the local Z Axis". IfcOpenShell reads them as directions in the coordinate system of `PlacementRelTo`. Without them, readers differ: IfcOpenShell tilts objects with the gradient, buildingSMART's signal example keeps them upright.
- `IfcRelPositions` states which alignment or referent positions an object. It does not affect geometry.
- Distance along is measured on the horizontal curve. Station values can differ from it: they start at the first station referent and can jump.
- Radii are positive when turning left and negative when turning right; 0 means straight in horizontal segments.

## Core model

`Alignment` derives from `ModelObject`, so it gets a GlobalId, property sets, classifications and lazy loading. It is not an `Element`.

| Type | Content |
| --- | --- |
| `Alignment` | Optional horizontal, vertical and cant layouts, referents, child alignments |
| Horizontal segment | Type, start point, start direction, start and end radius, length |
| Vertical segment | Type, start distance, horizontal length, start height, start and end gradient, radius |
| Cant segment | Type, start distance, horizontal length, start and end cant, left and right; rail head distance on the layout |
| `Referent` | Type, distance along, optional station value |
| `LinearPlacement` | Alignment and its GlobalId, distance along, lateral and vertical offsets, the direction of the vertical offset (perpendicular to the line or straight up), optional axes, whether it follows the cant |

Rules:

- **Layouts are the source of truth.** Curves are derived from them on write.
- A file with geometry only is readable: it has a curve and no layouts. Its layouts are not guessed.
- If a file has both and they disagree, use the geometry, since placements refer to it, and report the largest deviation.
- `Project` accepts `Alignment` children in `SpatialRules`; `Alignment` accepts `Alignment`.
- A linear placement also stores the resulting world placement, so code that only needs a plane does not change.

## Components

| Component | Purpose |
| --- | --- |
| Horizontal Layout | From a start plane and lists of types, lengths and radii, or from a Rhino curve of lines and arcs |
| Vertical Layout | From lists of types, lengths, gradients and radii, or from a distance/height curve |
| Horizontal Layout from Vertices | From vertices (points of intersection of the straights) and, at each vertex, a radius, transition lengths in and out and a transition type, see [designing from vertices](#designing-from-vertices-step-9) |
| Vertical Layout from Vertices | From the stations and heights of vertices and, at each vertex, a circular arc by its radius or a parabola by its lengths in and out (or radius) |
| Ground Profile | The existing ground along an alignment: its horizontal curve draped over meshes, surfaces or Breps |
| Cant Layout | From lists of types, lengths and cant values, and the rail head distance |
| Alignment | Name, description, type, layouts, start station, property sets, classifications, GlobalId, referents |
| Referent | Name, description, type, distance along, station value, property sets, classifications, GlobalId |
| Linear Placement | Alignment, distance along, offsets, axes, follow cant; gives a Placement for any Placement input |
| Deconstruct Linear Placement | The same values of an existing placement |
| Deconstruct Alignment | Layouts, curve, length, referents, child alignments |
| Deconstruct Layout | Segment types and parameters as lists |
| Modify Alignment | Same rules as the other Modify components |
| Alignment Plan View, Profile View, 3D View | Draw an alignment in the viewport with stations, segment types and referents, see [viewing](#viewing-alignments-step-8) |

New parameters: Alignment, Alignment Layout, Referent.

- Rhino has no clothoid type, so transition curves come from the list inputs. A Rhino curve with spans other than lines and arcs is an error that names the span; it is never approximated silently.
- The output curve is a polycurve, split where the horizontal or vertical segment changes or the cant changes the height. Exact values stay in the layouts.
  - Lines: straights with a constant gradient. Arcs: circular curves at constant height, and vertical arcs on a straight.
  - NURBS: everything else. A circular curve with a gradient is a helix, so it cannot be a Rhino arc; the Plan Curve output, the horizontal curve in the XY plane of the alignment's placement, has true arcs. These are quintic splines with the exact position, tangent and curvature at their knots, with knots added until the deviation is within the document tolerance. Parabolas on a straight are exact.
  - Gaps in the file up to the tolerance are closed by moving the end of a segment, larger ones with a line.
- The object and the alignment it is placed on must be in the same model. Otherwise Write IFC reports an error, as it does for elements filling an opening.

## Writing

- Write alignments before the spatial tree, so placements can refer to them.
- Representations: `FootPrint`/`Curve2D` with the horizontal curve, and `Axis`/`Curve3D` with the gradient or segmented reference curve. A horizontal-only alignment has one representation, `Axis`/`Curve2D`.
- Write `SegmentStart` and `SegmentLength` as length measures, as the specification asks.
- Always write `CartesianPosition`, and `IfcRelPositions` for objects placed on an alignment.
- IFC4 and IFC2X3 have no `IfcAlignment`: leave alignments out with a warning and write linear placements as local placements.
- **In place:** unchanged alignments keep their entities. In 1.0, moving an object that has a linear placement fails with an error; 1.1 writes the new placement.

**Main risk: editing an alignment that objects are placed on.** In IFC these objects move with it, but Core meshes are stored in world coordinates. The writer has to resolve their placements again and move their geometry by the same transform, or it would write geometry that no longer matches its placement.

## Steps

Each step can be merged into this branch separately.

1. (Done) Load old definitions without errors when parameters were added, with a check in SampleBuilder.
2. (Done) Read alignments: model, layouts, referents, Deconstruct Alignment, Alignments output on Deconstruct Project.
3. (Done) Remaining spirals and cant, see [below](#transition-curves-and-cant-step-3).
4. (Done) Linear Placement component, output and writing for alignments already in a file, see [below](#linear-placement-step-4).
5. (Done) Layout and Alignment components, writing new alignments, Alignments input on Project and Modify Project, see [below](#writing-alignments-step-5).
6. (Done) Referent component, and Modify Alignment with in-place editing, including the objects placed on it, see [referents](#referents-step-6) and [editing](#editing-alignments-step-6).
7. (Done) Move Model support (see [below](#moving-models-step-7)), documentation pages and release notes. Sample 18 shows creating alignments and placing objects along them.
8. (Done) Plan, profile and 3D views, see [below](#viewing-alignments-step-8).
9. (Done) Design from vertices, see [below](#designing-from-vertices-step-9).
10. (Done) Facilities and facility parts that reference alignments, see [below](#facilities-that-reference-alignments-step-10).
11. (Done) Offset alignments (`IfcOffsetCurveByDistances`), see [below](#offset-alignments-step-11).
12. (Done) Width and superelevation events, and road edges from widths, see [below](#width-and-superelevation-events-step-12).
13. (Done) Fitting a horizontal layout to a freeform Rhino curve, see [below](#fitting-a-layout-to-a-curve-step-13).

Steps 1 and 2 can ship in an early beta: they are useful on their own and do not write anything.

## Read support (step 2)

- The closing zero-length segment of a layout is not listed.
- The path uses the curve in the file when it can be evaluated, otherwise the layouts. From layouts it supports all horizontal and cant types, and constant gradients, arcs and parabolas. A vertical clothoid gives a warning and no curve: its layout does not fix the curve and the reference files have none. Its values are still read.
- The curve and the layouts are compared, and a difference of more than 1 mm at the line or at the rails is a warning.
- The sign of the radius of a vertical arc is ignored: some files leave it out on crests, so the gradients give the direction.
- Alignments that are not aggregated to the project or to another alignment (contained in or aggregated to a spatial element, or without a parent) are read as alignments of the project, with a warning. IFC 4.3 does not allow this, but older files do it, including the buildingSMART rail test set. Editing keeps their relationships as they are. When the spatial element is deleted, the alignment is kept and aggregated to the project.
- The station comes from `Pset_Stationing`. The restart distance of a referent is not available: xBIM Essentials 6.1.605 has no such attribute on `IfcReferent`.
- SampleBuilder checks the components with `--check-alignments`.

## Transition curves and cant (step 3)

- **Horizontal:** the heading is the integral of the curvature formula of each type; points come from integrating it. A cubic is y = x³·Δκ / (6·L), starting where the clothoid it approximates has the start curvature.
- **Viennese bend:** needs the cant layout and the height of the gravity centre line. The cant angle in its formula is taken as cant / rail head distance. Its end direction depends on the cant, so a new layout places the segments after the first bend again once the cant is known (`HorizontalLayout.WithCant`, called by the Alignment constructor and `SetLayouts`). A child alignment evaluates the shared horizontal curve with the cant of its parent.
- **Vertical clothoid:** the curvature changes linearly along the sloping length, as the specification says, and the segment covers its horizontal length. Its end gradient follows from the radii at the start and end. The layout in IFC has no field for these radii (`RadiusOfCurvature` should be empty), so they are read from the `IfcClothoid` of the segment curve; without that curve the layout cannot be evaluated.
- **Cant:** the track centre rises by the mean of both rails, and the frame tilts around the horizontal tangent by arcsin((right - left) / rail head distance).
- **Cant in curves:** a segment of `IfcSegmentedReferenceCurve` is placed at (distance, height of the track centre) with the tilted up direction as Axis. Height and tilt change to the values of the next segment in proportion to the curvature of the parent curve, or linearly when the parent is a line.
- **Offsets** of linear placements stay in the vertical plane of the tangent, as `IfcPointByDistanceExpression` measures them: the lateral offset horizontal, the vertical one at right angles to the sloping tangent (or straight up, see decision 10). Cant does not tilt them; only the axes tilt, including those of sectioned solids.
- As before, frames do not pitch with the gradient.

Checked on 2026-12-16 against the [buildingSMART rail test set](https://github.com/bSI-RailwayRoom/IFC-Rail-Unit-Test-Reference-Code) (not part of the repository, no licence stated). Plan coordinates of all transitions agree with its expert tables within 0.01 µm, from the curves and from the layouts. Known faults in that set: its cubic tables contain clothoids, the curves of its Helmert cant files have wrong tilts at the middle, some cant files put the end cant on the other rail, and its parabolas store the horizontal length as the curve length.

## Linear placement (step 4)

- **Link:** `Placement.Linear` holds the position along the alignment. Placements computed from a linear one are free, and so is a plane made from it. An internalised Linear Placement keeps its plane only.
- **Cant:** an object refers either to the line with cant (`IfcSegmentedReferenceCurve`) or to the gradient curve under it. The second keeps it upright at the height of the vertical layout; the signals in the buildingSMART example do this, so it is the default.
- **By station:** Linear Placement takes a Distance or a Station. `Stationing.DistancesOf` gives the distances where a station value occurs: none in the gap of a forward jump, several where a backward jump repeats values (the first is used, with a warning). At a jump the value after it counts. Deconstruct Linear Placement gives the station of a placement.
- **Vertical offsets** are perpendicular to the line by default, as IFC measures `OffsetVertical`: tilted back by the gradient θ, v·sin θ along the line and v·cos θ up. Linear Placement's Perpendicular input set to false puts them straight up, written as `OffsetVertical` v·cos θ and `OffsetLongitudinal` v·sin θ, which add up to v straight up (decision 10).
- **Reading:** the alignment is found by its curve. The position follows the text of `IfcPointByDistanceExpression`: `OffsetLongitudinal` along the sloping tangent, after the other offsets. A longitudinal offset of v·tan θ for an `OffsetVertical` v reads as v / cos θ straight up; any other moves the distance along by its horizontal part, which keeps the point on a straight grade. For objects on the horizontal curve under a gradient curve, the missing height goes into a vertical offset straight up. A linear placement on another curve, or in another coordinate system than its alignment, gets no link.
- **Writing:** `PlacementRelTo` is the placement of the alignment. `CartesianPosition` is always written, in the same coordinate system. `Axis` and `RefDirection` are always written too, as directions in that coordinate system, equal to those of `CartesianPosition` (decision 9), also for upright objects. `IfcRelPositions` is kept when it names the alignment or one of its referents, and otherwise changed to the alignment.
- **Axes:** the model keeps the axes of a linear placement relative to the curve frame (X along the horizontal tangent, Y to the left, Z up, tilted by cant when the object follows it), so objects turn with the curve when the alignment changes. Reading turns the directions of the file into that frame; axes equal to the curve frame within 1e-7 become no axes. When `CartesianPosition` is there, it tells whether the file gives directions of the alignment or directions in the curve frame (as the 1.1 previews did); without it they are read as directions of the alignment. Without `Axis` and `RefDirection` an object has the curve frame. An in-place edit of the alignment writes new directions for the objects along it that had them, and leaves those without them so.
- **In place:** objects can change between local and linear placements. Parts, openings and other placements relative to the object follow. An object whose alignment is not in the file is an error.
- **Fixed position instead, with a warning:** IFC4 and IFC2X3 files, alignments that are left out of a new file, and alignments without a usable curve in the file (layouts only).
- **Moved parents:** an object on an alignment does not move with its site or facility, unless the alignment is placed relative to it.

## Writing alignments (step 5)

- **New files and existing IFC4X3 files.** In an existing file the new alignment comes next to those of the file. With the GlobalId of one of them it [replaces that one](#editing-alignments-step-6).
- **Left out, with a warning:** all alignments in IFC4 and IFC2X3; alignments without a horizontal layout (also child alignments connected to Project instead of to their parent), and alignments with cant but no vertical layout. Objects on them get a fixed position. An object on an alignment that is not in the model at all is an error.
- **Gaps:** layouts made from lists are continuous: each segment starts at the end point and direction, or the end height, of the one before. Gradients and directions may jump; the components warn. The heights and cant should cover the length of the horizontal layout; Alignment warns when they do not.
- **Start station:** a referent of type `STATION` at distance 0 with `Pset_Stationing`.
- **Vertical arcs:** `SegmentStart` is measured on the parent circle from its own start, as in the reference files. Starting at 0 instead is also valid by the text of the specification, but IfcOpenShell 0.9 then gives the arc a wrong length.
- **Cant transitions:** only the ratio of the parent curve's curvatures has a meaning in IfcHopper, and the specification does not define its scale. The writer makes the height equal to curvature × length², as IfcOpenShell reads it.
- **Helmert curve:** two `IfcCurveSegment`s with `IfcSecondOrderPolynomialSpiral` parents, one per half, both in the representation of the one layout segment. The same for Helmert cant.
- **Viennese bend:** one `IfcSeventhOrderPolynomialSpiral`, whose coefficients hold the gravity term 420·h·Δψ/L²; the segment has `GravityCenterLineHeight`. Viennese cant is a seventh order spiral too.
- **Vertical clothoid:** an `IfcClothoid` parent with the radii of the layout; `RadiusOfCurvature` stays empty.
- **Child alignments:** aggregated to their parent with `IfcRelAggregates`. They nest only their vertical and cant layouts, and their `IfcGradientCurve` uses the horizontal `IfcCompositeCurve` of the parent, new or in the file. `Alignment.AddChild` gives a copy of the child the horizontal layout and placement of its parent; a child read from a file is added as it is.
- **Tilt:** the file stores the tilt at the ends of a segment and interpolates it, while the layout interpolates the cant. For 120 mm cant the rails differ by at most 0.025 mm within a transition.

Checked on 2026-12-17 with IfcOpenShell 0.9.0: ten files (clothoid, cubic, Bloss, cosine and sine transitions with vertical arcs, parabolas and cant, in metres and millimetres) have no schema or WHERE rule errors, and its curves agree with those of IfcHopper within 0.001 mm. Its frames pitch with the gradient, those of IfcHopper do not. This was a manual check; the tests only validate attributes, cardinalities and inverses. Written files were also opened in the ifclite viewer on 2026-12-17.

## Referents (step 6)

- **Placing:** a Referent has a distance, and gets its placement when it is connected to an alignment. It stands on the line without cant.
- **Order:** IFC takes the first referent nested in an alignment as its starting station, so they are written in the order of their distance, with Start Station first. Alignment warns when the first station is not at the start, and when two give the station there.
- **GlobalId:** derived from the component, the iteration and the alignment, so one referent can be used in several alignments. Referents read from a file keep their offsets and get a new id in another alignment.
- **Jumps in the stationing:** give the new value as Station. The value before the jump is `IncomingStation`, which can be given with a Pset component for `Pset_Stationing`; Station is added to that set.
- **In a file:** the Referents input of Modify Alignment replaces the list. Referents with the GlobalId of one in the file are edited, others are added, and missing ones are deleted. Objects that a deleted referent positioned (`IfcRelPositions`) are then positioned by the alignment.

## Editing alignments (step 6)

- **Entities are kept.** The alignment, its layouts and its curves keep their entities and GlobalIds. Only the segments of the layouts that changed are written anew, so everything that refers to the curves follows: objects along the alignment with their parts and openings, sectioned solids, and child alignments. Geometry is stored relative to the placement of the object, so it needs no change. The result has the same entities as a file written with the new layouts at once.
- **Cartesian positions** of all linear placements along the changed curves are computed again. Write IFC tells how many objects moved, and warns about objects that are now beyond the ends.
- **In Grasshopper** the objects of the model keep the position they were read with until the file is written and read again. Objects placed along the output of Modify Alignment are on the new line at once.
- **Added heights:** objects that were on the horizontal curve follow the new heights. **Removed heights or cant:** the objects go to the curve that is left. After adding cant, objects stay upright until they are placed with Follow Cant. A sectioned solid needs a line with heights, so removing them gives a warning.
- **Other curves:** a line that the file gives as a polyline, or only as a curve without layouts, is replaced by curves of the layouts. The horizontal layout is needed then.
- **Viennese bends:** changing the cant of an alignment with Viennese bends writes its horizontal layout anew too, since their shape depends on the cant.
- **Child alignments** have the horizontal layout of their parent, so it can only be changed there. The Alignments input of Modify Alignment replaces them: new ones are added, missing ones are deleted. New children follow a changed horizontal layout of their parent.
- **Coordinate system:** layouts are in that of the alignment. A new alignment that replaces one of the file by its GlobalId is in world coordinates, like any new alignment.
- **Deleting:** an alignment left out of the Alignments input of Modify Project is deleted with its layouts, referents, child alignments and curves. The objects along it get a local placement at the same position, with a warning. Curves that something else uses, such as a sectioned solid, stay.
- **Other schemas:** converting an edited model to IFC4 or IFC2X3 writes the objects at their position before the edit, with a warning. Write an IFC4X3 file first, then read and convert that.

Checked on 2026-12-17 with IfcOpenShell 0.9.0 on sample 18 with other heights, another horizontal layout and the alignment deleted: no schema or WHERE rule errors, and the positions of the 102 objects and referents on its own evaluation of the curves agree with the written Cartesian positions within 0.001 mm. This was a manual check.

## Moving models (step 7)

- **Placement only:** Move Model moves the placement of an alignment. Layouts and curves keep their coordinates, so large coordinates inside a layout stay in the file.
- **Links:** objects along the alignment keep their distance and offsets, and point to the moved alignment. In the file they follow it without a change when they are placed relative to it, as IfcHopper and the reference files do. Otherwise they get a new linear placement.
- **Parts:** layouts, segments and referents move once, also when they are placed relative to something else, such as a site. A child alignment usually follows its parent.
- **With other edits:** the model can also be moved before or after Modify Alignment; both changes are written.
- **Unsupported products** along an alignment, such as annotations, move too. They need no readable curve, since only the coordinate system of their placement moves.
- **Refused:** objects placed on a curve that is not the line of an alignment, or in another coordinate system than their alignment, and alignments that share their placement entity with another object.

Checked on 2026-12-17 with IfcOpenShell 0.9.0 on sample 18 and both reference files after a move: no schema or WHERE rule errors. In sample 18 only the placements of the two alignments, the site and its facility changed. This was a manual check.

## Viewing alignments (step 8)

Three components in their own row of the Alignment panel draw an alignment in the Rhino viewport. They take an alignment, an Interval and a Text Size, both in document units, and give the Distances and Stations of the labelled ticks. Distances can go straight into Linear Placement.

| Component | Draws | Own inputs |
| --- | --- | --- |
| Alignment Plan View | Horizontal curve in the XY plane of the alignment's placement, coloured by segment type; ticks with station labels on the left; segment ends, and the type, radii and length of each segment on the right; an arrow at the start with the name; referents as a point marker on their exact position, with a leader to their name and station on the right | |
| Alignment Profile View | Long section on a plane: distance along to the right (plane X), height up (plane Y). Grid of stations and round heights; constant gradients with gradient and length; vertical arcs and parabolas with radius and length, their tangents and PVI; referents as dashed lines; the existing ground in brown | Plane (World XY), Vertical Scale (1), Datum (empty: round height below the lowest point), Ground (distance/height curves, as Ground Profile gives them); outputs Curve and Datum |
| Alignment 3D View | The line coloured by horizontal segment type; the profile as a transparent surface hanging from the line down to the datum along the horizontal curve, with the plan curve at the datum; station posts with labels facing the screen; referents as a point marker with a vertical leader to their name | Vertical Scale (1), Datum; output Datum |

- **Colours:** blue lines and constant gradients, red circular arcs and vertical curves, purple transitions, from the IFC colours of the icons. Without a horizontal layout the plan curve gives the type: line, arc or spline.
- **Stations:** `Stationing` takes the referents with a distance and a station; stations grow with the distance from each one, so they start at any value and can jump. Labels are at whole multiples of the interval, counted after a jump from its new value, with 5 ticks per interval. Before the first referent the station counts back. Without such referents the station is the distance. Text is `1+234.5` in metres, `12+34.5` in feet, and the plain value in other units.
- **Automatic values:** the interval is 1, 2 or 5 times a power of ten that gives about 10 labels; the text is a tenth of it. The datum is a round height of the height grid.
- **Heights** of the profile are world Z of the line without cant, as referents and upright objects are placed. The 3D line is the track centre with cant. The vertical scale multiplies heights above the datum.
- **Accuracy:** sampled lines (profile, 3D surface) deviate less than the document tolerance divided by the vertical scale. Line work is drawn exactly as in Deconstruct Alignment.
- **Preview and bake:** the components draw only their drawing, not their outputs, and honour Preview, selection (the line takes the selection colour) and Locked. The drawing is computed in the solve and freed on the next solve. Bake adds curves, text, points and dots with the colour of each part and the given attributes; each bake adds new objects; dashes become continuous and the surface becomes opaque. Text in the 3D view faces the screen and is baked as dots. Bake into a document with the units of the definition's document, since everything is in its units.
- **Referents** are not drawn as text dots: a dot is centred on its point and hides the position it marks. A marker of fixed screen size sits on the position, and the text is at the end of a leader.
- **Label direction in plan:** labels keep their direction in the frame of the line, so they read the same way all along it for someone walking along it: station and referent labels across the line from left to right with their top ahead, segment labels and the name along it. They are not turned by their direction in the world, which would turn some over where the line changes direction.

Checked headless with `--check-alignment-views` on the signal fixture in metres and millimetres: labelled stations from -100 to 800, the profile on World XY and, scaled by 10, on World ZX, preview bounds, the same bake after a second solve, and errors for an Interval, Text Size or Vertical Scale that is not positive or gives too many stations. On 2026-12-18 the maintainers looked at the views in the Rhino window and found them correct.

## Designing from vertices (step 9)

A designer sets out a line in another order than IFC stores it: the straights between vertices first, then a radius and transitions at each vertex; the line draped over the terrain for the existing ground; then the gradients between vertical vertices, then the vertical curves. Three components follow that order and give the usual layouts, so nothing changes in IFC, the views or Modify Alignment.

- **Horizontal Layout from Vertices** (LayoutDesign.Horizontal): at each vertex between the first and the last, a transition in, a circular arc and a transition out. The transitions are evaluated with the same curves as everywhere else, so their turn and the tangent lengths are exact for every type, not the classical series for clothoids. The arc gets what the transitions leave of the deflection. The straights are what the legs keep between the curves.
  - Errors name the vertex: no radius where the line turns, transitions turning further than the vertex, a line turning back, and curves needing more than the straight between them (two vertices) or the straight to an end (one vertex).
  - A vertex where the line does not turn has no curve, and the straight goes on through it. The radius is given without sign: the side follows from the vertices.
  - Viennese bends are not offered: they turn with the cant and need the gravity centre line; give them by segments.
  - Outputs per vertex: deflection, tangent lengths in and out, distances of the start and end of the curve, arc length.
- **Vertical Layout from Vertices** (LayoutDesign.Vertical): vertices by station and height, with the Start Station of the alignment (stations with jumps are not supported here). At each vertex a parabola or a circular arc (tangent R·tan(Δθ/2) along the slope, each side projected on the horizontal curve), its side from the gradients. A parabola is given by Length In and Length Out, measured horizontally from its start to the vertex and from the vertex to its end (Length Out empty: the same as Length In), or by its radius at its vertex (length R·|Δg|, half on each side). Unequal lengths give an unsymmetrical vertical curve: two parabolas meeting at the vertex station with the gradient (g1·L1 + g2·L2) / (L1 + L2), so that each starts and ends on its gradient, written as two `PARABOLICARC` segments. A radius and lengths at one vertex, lengths for a circular arc, or a Length Out without a Length In are errors. 0 and no lengths is no curve and a warning: the gradient changes abruptly. Overlaps are errors as in plan. Length In and Length Out were added in 1.2, as the last inputs.
- **Ground Profile** samples the horizontal curve at an interval (default: a round value for about 200 samples; the end is sampled too) with vertical lines through the terrain's bounding box, taking the highest hit over all meshes, surfaces, Breps and SubDs. Samples outside the terrain give empty heights and points, and split the Profile curves. The ground is not written: IFC 4.3 keeps the design profile in IfcAlignmentVertical and has no place in the alignment for the existing ground.
- **Profile View, Ground:** distance/height curves (the convention of Vertical Layout's Curve input), drawn in brown and included in the height grid. Without a vertical layout, the line at height 0 is not drawn, only the ground, so an alignment in plan only can be designed against the ground.
- Designers draw over an exaggerated profile, so vertical curves are given by radius, not drawn: an arc drawn at ×20 is not an arc at true scale, and Rhino has no parabolic fillet.
- Not covered: cant from radius and design speed (each railway has its own rules), reading vertices back from a file (they are not stored), and editing a file by vertices other than by giving Modify Alignment a whole new layout.

Checked by LayoutDesignTests (tangent lengths against the classical clothoid formulas, quarter-turn arcs, right turns, Bloss and Helmert transitions, overlaps and other errors; parabolas by radius and by equal and unequal lengths, and circular arcs in height) and headless by --check-alignments in metres and millimetres, far from the origin: a clothoid curve between straights, draped over a sloping plane mesh every 10 m, the profile view with only the ground and with the heights, gradients with a parabola along the whole line, by radius and then unsymmetrical by lengths in and out (its length, start and end, and an error for a radius with lengths), and an error for a curve larger than its straights.

## Facilities that reference alignments (step 10)

IFC 4.3 aggregates every alignment to the project or to a parent alignment and does not allow it to be contained in a spatial element. A spatial element can reference it with `IfcRelReferencedInSpatialStructure` ("Alignments can be related to a spatial element using IfcRelReferencedInSpatialStructure", concept Alignment Spatial Reference). The specification allows this; it neither requires nor recommends it.

- **Core:** `Facility` and `FacilityPart` implement `IReferencesAlignments`: `ReferencedAlignments`, loaded on first access like the children. They are references, not children, so an alignment must also be in the project. Other spatial elements (sites, storeys, spaces) are not covered.
- **Read:** the alignments in the `ReferencesElements` of the facility or part, by the IFC4X3 classes: xBIM 6.1 does not implement `RelatedElements` of the IFC4X3 relationship through the IFC4 interface. Each is the same object as in the project.
- **Write:** one `IfcRelReferencedInSpatialStructure` per element, after the alignments. An alignment that is not in the model is an error, as for an object placed on it; one that is not written (IFC4, IFC2X3, or left out) is left out with a warning.
- **In place:** only when the list was accessed. Alignments left out are removed from the element's relationships, which are deleted when empty; others in them (e.g. groups) stay. A deleted alignment leaves the relationships that referred to it.
- **Components:** a last input Alignments on the six facility components, Railway Part and the other part components, Modify Facility and Modify Facility Part, and a last output on Deconstruct Facility and Deconstruct Facility Part. They are shown with the advanced parameters, unlike the Alignments of Project. Sample 18 references the track from the railway.

Checked by AlignmentReferenceTests (write, read, refusal, IFC4, in-place edit and deletion, copies) and the sample 18 test.

## Offset alignments (step 11)

IFC 4.3 lists `IfcOffsetCurveByDistances` among the shape representations of `IfcAlignment`, "as a 2D or 3D curve defined relative to an IfcGradientCurve or another IfcOffsetCurveByDistances". Its `OffsetValues` are `IfcPointByDistanceExpression`s along the basis curve; with one, the offset is constant, and beyond the first and last the offsets "implicitly continue with the same value". The specification does not say how offsets vary between the points, nor how far along an offset curve its own distances are, and the entity belongs to no implementation level.

- **Core:** `Alignment.Offsets` (`AlignmentOffsets`, points of distance, lateral and vertical offset in metres, and the `Direction` of the vertical offsets: perpendicular to the parent's line, the default, or straight up) for an offset alignment, null for others. An offset alignment has no layouts. `new Alignment(name, offsets)` waits for a parent like a child alignment; `AddChild` gives it the line of the parent without cant, moved by the offsets, which change linearly between the points. Distances along it, and the axes of its frames, are those of the parent. Offsets that reach the centre of a curve on their side, where the line would turn back, are refused. When the parent gets other layouts, new offset alignments follow its new line. Offsets of offsets are not supported.
- **Line:** `AlignmentCurve.Offset`; `Segments` gives lines and arcs where the offsets are constant in plan, else quintic splines from the exact first derivatives (the second uses a numerical derivative of the curvature), split at the offset points.
- **Read:** an alignment whose Axis is an offset curve has offsets and no layouts. Distances along the offset curve are taken as distances along its basis. Offsets given at parameter values are not supported.
- **Write:** a child of the parent (`IfcRelAggregates`) in its coordinate system, without layouts, with an Axis representation (`Curve3D`, or `Curve2D` on a parent without heights) of an offset curve on the parent's `IfcGradientCurve` or horizontal `IfcCompositeCurve`, never on the curve with cant. Every point has its lateral offset. A vertical offset straight up is written with the `OffsetLongitudinal` that makes it so at the gradient of its point, and reads back as straight up when all points have it. Between points IFC interpolates both values, so such a line differs from straight up by up to |v|·Δθ²/8 where the angle of the gradient changes by Δθ (0.1 mm for 1 m over 3 %). When the heights of the parent change in place, these values are written again for the new gradients. Vertical offsets on a parent without heights, an offset alignment of the project and one whose offsets do not fit the parent in the file are left out with a warning.
- **Placements:** objects and referents along an offset alignment are written along the parent's curve, with the offsets added to theirs (vertical and longitudinal ones each in their direction), and related to the offset alignment with `IfcRelPositions`. Other software then places them right; they read back as placed along the parent.
- **In place:** an Offset Alignment with the GlobalId of one of the file, connected to its parent, gives it new offsets: the points of its curve are written anew. Objects placed along the offset curve itself move with it; those written along the parent keep their position, with a warning. A parent whose layouts change keeps its curve entities, so the offset curve follows it; when heights are added or removed, the basis is redirected. Deleting a parent deletes its offset alignments. Layouts given to an offset alignment, and offsets given to another alignment, are refused.
- **Components:** Offset Alignment (Distances, Lateral, Vertical; one value for all, or one per distance; Perpendicular, last), and four last outputs on Deconstruct Alignment: Offset Distances, Lateral Offsets, Vertical Offsets and Offsets Perpendicular. Sample 18 has a cable trough along the track.

Checked by OffsetAlignmentTests (interpolation, line against the parent, segments within the tolerance, lines and arcs kept, refused offsets, writing and reading, 2D parents, placements along the parent, schema validity, in-place edits of the offsets and of the parent, deletion, Move Model), VerticalOffsetDirectionTests (perpendicular and straight-up offsets of placements and offset alignments, their IFC values, reading back, mixed directions, in-place changes of the gradient), the sample 18 test and `--check-alignments`.

## Width and superelevation events (step 12)

IFC 4.3 gives the width and the cross slope of a road at points along its alignment as referents: `IfcReferent` of type WIDTHEVENT with `Pset_Width` (Side, NominalWidth, TransitionWidth) and of type SUPERELEVATIONEVENT with `Pset_Superelevation` (Side, Superelevation, TransitionSuperelevation). Side is BOTH, LEFT or RIGHT ("the same value is applied to BOTH sides"); TransitionWidth is CONST or LINEAR "between the previous event and this event"; TransitionSuperelevation is LINEAR. The specification does not define CONST further, nor the sign of the ratio.

- **Core:** `Referent.NewWidthEvent` and `Referent.NewSuperelevationEvent` set the type and the property set; `Referent.Width` and `Referent.Superelevation` read them, from any referent with the property set. Choices where IFC is silent: CONST keeps the previous width up to the event, where it changes; a positive superelevation rises away from the line. Without Side, an event applies to both sides.
- **Road edges:** `RoadEdges.Of` turns the events into the offsets of a left and a right offset alignment: the width on the side, and the width times the cross slope in height, straight up. Widths follow their transitions, cross slopes change linearly, and both keep their values before the first and after the last event. A CONST change is spread over 1 mm (`RoadEdges.Step`), since an offset curve cannot jump. Width times slope is quadratic between events, so points are added until the linear offsets are within the tolerance (|Δw·Δs| / 4n² per part). Two events of a kind for one side at one distance are an error.
- **Components:** Width Event and Superelevation Event (Name, Description, Distance, Side, their values, Station, property sets, classifications, GlobalId; a referent to connect to Alignment). Road Edges takes the referents and gives Left and Right as offset alignments with ids derived from the component, to connect to the Alignments input of the road: taking the referents instead of the alignment avoids a cycle. Deconstruct Referent has four new last outputs: Side, Width, Superelevation and Transition. The plan view draws a width event across the line on its sides, and the views add the values of events to their labels. Sample 19 has widths, cross slopes and the edges of its road.

Checked by RoadEventTests (property sets, writing and reading in millimetres, edges against the widths and slopes, CONST changes, refused events, edges written as offset alignments) and the sample 19 test.

## Fitting a layout to a curve (step 13)

A sketched line is a freeform curve; a layout is lines, arcs and transitions. Horizontal Layout keeps refusing freeform spans, so nothing is approximated without asking; Horizontal Layout from Curve fits them.

- **Model:** the curvature of a layout is constant on lines and arcs and follows the shape of its transition type between their curvatures (`TransitionShape`), so clothoid, Bloss, cosine, sine and Helmert transitions can be fitted. Cubic transitions are polynomials in x rather than a shape of the curvature, and Viennese bends need a gravity centre line: they are not offered.
- **Segmentation:** the curvature diagram of the samples, smoothed over about 1 % of them, is simplified (Douglas-Peucker in curvature). Flat runs at least Min Length long become lines (near 0) and arcs; between two of them is one transition, or two that meet at curvature 0 between curves that turn opposite ways. If that is not within the tolerance, transitions are split where the simplified diagram bends, with a free curvature there, which follows sketches whose curvature changes all along. Both are tried from a coarse diagram to a fine one, and the first layout within the tolerance is kept, so designed lines come back with their own segments.
- **Fit:** Levenberg-Marquardt on the lengths and the free curvatures, with the points of the layout at the distances of the samples against the samples, and the length of the layout against that of the curve. The layout starts at the start of the curve in its direction. The deviation is the largest distance from a sample to the layout.
- **Component:** Horizontal Layout from Curve (Curve, Tolerance (default ten times the document tolerance), Transition, Min Length; Layout and Deviation). It samples the plan of the curve every 0.5 m, from 200 to 2000 samples, warns when the result is not within the tolerance (corners cannot be followed) and lists the segment types in a remark. Sample 19 fits a sketched path.

Checked by LayoutFitTests: layouts of clothoids and of reverse Bloss curves come back with their own segments (within 1e-11 m); with noisy curvature; a sine wave and a cubic within 5 cm in 7 parts; refused inputs. In Rhino 8, the interpolated curve of sample 19 fits within 5 cm in 7 clothoids.

## Tests

- Positions of the fixture's signals and referents against the `CartesianPosition` values in the file.
- Curves rebuilt from the fixture's layouts against its own geometry.
- Each segment type: end point, end direction and end radius against its curvature formula, for left and right turns.
- Write, read back and compare, in metres and millimetres, at large coordinates.
- `segmented-reference-curve.ifc`, from the same repository revision, covers a cosine transition with cosine cant.
- (Done: ifclite) Open a written file in at least one other IFC viewer that supports alignments.

## Decisions

Agreed on 2026-12-16:

1. **Toolbar:** the alignment components get their own Alignment panel; the Project panel already uses four rows.
2. **Transition types:** all horizontal, vertical and cant types of IFC 4.3 can be created. (Until 2026-12-18 Helmert, Viennese bend and vertical clothoid were read only.)
3. **Linear Placement input:** a distance along or a station value. Where a station occurs more than once the first place is used, with a warning; in the gap of a forward jump it is an error. (Until 2026-12-18 distance only.)
4. **Child alignments** (several vertical layouts on one horizontal layout) can be created: Alignment without a horizontal layout, connected to the Alignments input of its parent. (Until 2026-12-18 read only.)

Agreed on 2026-12-21:

5. **Scope:** the features that were out of scope go into 1.1 rather than a later release.
6. **Offsets:** offset curves are offset alignments, children of the alignment they follow, whose line is an `IfcOffsetCurveByDistances` on the line of the parent. Offsets change linearly with the distance along, which the specification does not prescribe.
7. **Events:** width and superelevation events get their own components and are read and drawn; widths can also give the edges as offset alignments.
8. **Fitting:** a new Horizontal Layout from Curve component fits lines, arcs and transitions to a freeform curve within a tolerance. Horizontal Layout keeps refusing freeform spans.
9. **Placement axes:** `Axis` and `RefDirection` of linear placements are always written, as directions in the coordinate system of `PlacementRelTo`, as IfcOpenShell reads them. A reader that takes them relative to the tangent turns the objects by the bearing of the alignment; leaving them out would leave the tilt along gradients to each reader.
10. **Vertical offsets:** perpendicular to the line by default, as IFC 4.3 measures `OffsetVertical`; Linear Placement and Offset Alignment can put them straight up instead (Perpendicular input), written with an `OffsetLongitudinal`, and road edges are straight up. Until 2026-12-21 they were always straight up and written as `OffsetVertical` alone, so other software placed them up to vertical offset × gradient further back along the line.

## Other software

Checked on 2026-12-21 with IfcOpenShell 0.9.0 on samples 18 and 19 (offset alignments, events, a facility that references an alignment):

- No schema or EXPRESS rule errors.
- Offset curves: IfcOpenShell's points are within 0.4 mm, laterally and in height, of the reading of IFC 4.3 that IfcHopper follows: the vertical offset at right angles to the sloping tangent, the longitudinal one along it. This holds for the perpendicular cable trough of sample 18 and for the straight-up road edges and footpath of sample 19 and the guide (checked again after decision 10, on 2026-12-21). Along the line the comparison is limited by IfcOpenShell's chords.
- Linear placements: the same positions, and since decision 9 the same axes, except objects with a vertical offset on a line with cant: IfcOpenShell also tilts the offset with the cant, IfcHopper keeps it in the vertical plane of the tangent, as `IfcPointByDistanceExpression` says (20 mm across for the sleepers of sample 18, 0.3 m below the track). A placement on a 1 % grade given `OffsetVertical` 2 / √1.0001 and `OffsetLongitudinal` 0.02 / √1.0001 is 2 m straight up in IfcOpenShell, and 2 m perpendicular without the longitudinal offset.
- Events: `Pset_Width` and `Pset_Superelevation` and the referents' stations read as written.
