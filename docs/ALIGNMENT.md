# Alignment and linear referencing (1.1 design draft)

Status: **draft.** Steps 1 and 2 are implemented. Scope comes from the [release plan](DEVELOPMENT.md#release-plan). Statements about IFC were checked against the [specification source](https://github.com/buildingSMART/IFC4.3.x-development/tree/master/docs) on 2026-12-16; recheck them against the formal release before implementing. Scope decisions are listed [at the end](#decisions).

## Goal

1. Read `IfcAlignment` as an object: layouts, curve, stations and referents.
2. Create alignments in Grasshopper and write them as valid IFC4X3.
3. Place objects along an alignment and write the placement as `IfcLinearPlacement`, so that it stays linked to the alignment.

Out of scope for 1.1: solids swept along an alignment (1.2), offset curves (`IfcOffsetCurveByDistances`), width and superelevation events, and fitting transition curves to freeform Rhino curves.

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

- `Geometry/Alignment.cs` evaluates horizontal and vertical curves made of lines, circles, clothoids and polynomials.
- `XbimAlignments` builds those curves from `IfcCompositeCurve`, `IfcGradientCurve`, `IfcSegmentedReferenceCurve` (cant ignored) and `IfcPolyline`, and resolves `IfcLinearPlacement`.
- `Alignment`, `AlignmentLayout`, `Referent` and `AlignmentPath` read alignments as objects, see [step 2](#read-support-step-2).
- The pinned fixture `linear-placement-of-signal.ifc` has an alignment with horizontal, vertical and cant layouts and 23 referents.

Missing: applying cant, the other spirals, `IfcIndexedPolyCurve`, and all writing.

## IFC rules that shape the design

- An alignment is aggregated to the project, directly or through a parent alignment. It must not be contained in a spatial element.
- Layouts (`IfcAlignmentHorizontal`, `Vertical`, `Cant`) are nested in the alignment with `IfcRelNests`; segments are nested in their layout.
- Each layout ends with a **zero-length segment**. When geometry is written, its curve ends with a matching zero-length `IfcCurveSegment`.
- An alignment carries its design parameters (layouts) and its geometry (curves). A file may have either or both.
- Several vertical layouts on one horizontal layout are child alignments aggregated to a parent that holds the horizontal layout.
- `IfcLinearPlacement.PlacementRelTo` is the placement of the alignment, not that of the object's spatial parent. `CartesianPosition` is the fallback for software without linear placement.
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
| `LinearPlacement` | GlobalId of the alignment, distance along, lateral, vertical and longitudinal offsets, optional axes |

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
| Cant Layout | From lists of types, lengths and cant values, and the rail head distance |
| Alignment | Name, description, type, layouts, referents, start station, property sets, classifications, GlobalId |
| Referent | Type, name, distance along, station value |
| Linear Placement | Alignment, distance along, offsets; gives a Placement for any Placement input |
| Deconstruct Alignment | Layouts, curve, length, referents, child alignments |
| Deconstruct Layout | Segment types and parameters as lists |
| Modify Alignment | Same rules as the other Modify components |

New parameters: Alignment, Alignment Layout, Referent.

- Rhino has no clothoid type, so transition curves come from the list inputs. A Rhino curve with spans other than lines and arcs is an error that names the span; it is never approximated silently.
- The output curve is sampled within the document tolerance for display and modelling. Exact values stay in the layouts.
- The object and the alignment it is placed on must be in the same model. Otherwise Write IFC reports an error, as it does for elements filling an opening.

## Evaluation

- Add cosine, sine and second, third and seventh order polynomial spirals. Each has a closed heading formula θ(s); points come from integrating it, as for the clothoid.
- The specification page of `IfcSineSpiral` gives a curvature formula that is not the derivative of its own heading formula. Implement the heading formula and check it against the curvature formulas of the segment types.
- Cosine and sine spirals depend on the segment length, which the spiral entity does not store. The evaluator must receive it from the segment.
- The Helmert transition has separate formulas for its two halves. A Viennese bend also depends on cant and on the height of the gravity centre line.
- Cant rotates the frame around the curve. Objects placed on an `IfcSegmentedReferenceCurve` will therefore read with a different orientation than in 1.0. This is a correction, and needs a release note.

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
3. Remaining spirals and cant.
4. Linear Placement component, output and writing for alignments already in a file.
5. Layout and Alignment components, writing new alignments, Alignments input on Project.
6. Modify Alignment and in-place editing, including objects placed on it.
7. Move Model support, samples, icons, documentation pages and release notes.

Steps 1 and 2 can ship in an early beta: they are useful on their own and do not write anything.

## Read support (step 2)

- The closing zero-length segment of a layout is not listed.
- The path uses the curve in the file when it can be evaluated, otherwise the layouts. It supports lines, arcs and clothoids, with constant gradients, arcs and parabolas. Other segment types give a warning and no curve; their layout values are still read.
- The curve and the layouts are compared, and a difference of more than 1 mm is a warning.
- Cant values are read, but the curve and placements ignore them until step 3.
- The station comes from `Pset_Stationing`. The restart distance of a referent is not available: xBIM Essentials 6.1.605 has no such attribute on `IfcReferent`.
- Alignments cannot be added to or removed from a file. Writing a new file leaves them out with a warning, and Move Model refuses models that contain them.
- SampleBuilder checks the components with `--check-alignments`.

## Tests

- Positions of the fixture's signals and referents against the `CartesianPosition` values in the file.
- Curves rebuilt from the fixture's layouts against its own geometry.
- Each segment type: end point, end direction and end radius against its curvature formula, for left and right turns.
- Write, read back and compare, in metres and millimetres, at large coordinates.
- Consider pinning `segmented-reference-curve.ifc` from the same repository revision for cant.
- Open a written file in at least one other IFC viewer that supports alignments.

## Decisions

Agreed on 2026-12-16:

1. **Toolbar:** the alignment components get their own Alignment panel; the Project panel already uses four rows.
2. **Transition types:** clothoid, cubic, Bloss, cosine and sine can be created. Helmert and Viennese bend are read but not created in 1.1.
3. **Linear Placement input:** distance along only. Station values need rules for jumps and overlaps and come later.
4. **Child alignments** (several vertical layouts on one horizontal layout): read only in 1.1.
