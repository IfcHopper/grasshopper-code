using System;
using System.Collections.Generic;
using System.Linq;
using IfcHopper.Core.Model;
using Rhino;
using Rhino.Geometry;

namespace IfcHopper
{
    /// <summary>
    /// Rhino Breps of Breps (<see cref="DocumentBreps"/>), cut bodies and extruded and revolved solids (open when uncapped), in document units: exact for plain solids and tapered extrusions (ruled faces between
    /// matching segments of the start and end profiles), lofted through sections every 15° for tapered revolutions; swept along directrices (sweeps and pipes) and
    /// lofted through sections along alignments.
    /// </summary>
    internal static class SolidBreps
    {
        /// <summary>
        /// The Brep of the solid, or null when the item has none or its faces do not join into one closed Brep; an uncapped sweep gives its
        /// open Brep, without the end faces.
        /// </summary>
        public static Brep Of(BodyItem item, DocumentUnits units)
        {
            if (item is CutBody cut) return Difference(cut, units);
            if (item is CsgPrimitive primitive) return Primitive(primitive, units);
            if (item is BooleanResult boolean) return Combined(boolean, units) ?? Faceted(boolean, units);
            if (item is ClippedSolid clipped) return Clipped(clipped, units) ?? Faceted(clipped, units);
            if (item is BrepGeometry boundary) return DocumentBreps.ToRhino(boundary, units);
            var tolerance = Math.Max(units.FromMetres(units.ToleranceMetres), 1e-6);
            if (item is SweptDiskSolid disk) return Pipe(disk, units, tolerance);
            if (item is AlignmentSolid along) return AlongAlignment(along, units, tolerance);
            if (!(item is SweptAreaSolid solid)) return null;
            List<Brep> faces;
            switch (solid)
            {
                case ExtrudedAreaSolidTapered t: faces = TaperedExtrusion(t, units, tolerance); break;
                case ExtrudedAreaSolid e: faces = Extrusion(e, units, tolerance); break;
                case RevolvedAreaSolidTapered t: faces = TaperedRevolution(t, units, tolerance); break;
                case RevolvedAreaSolid r: faces = Revolution(r, units, tolerance); break;
                case DirectrixSweptAreaSolid d: faces = AlongDirectrix(d, units, tolerance); break;
                default: return null;
            }
            if (faces == null || faces.Count == 0 || faces.Any(f => f == null)) return null;

            // Composite profiles give one closed shell per region: one Brep holds them all.
            var joined = faces.Count == 1 ? faces.ToArray() : Brep.JoinBreps(faces, tolerance);
            if (joined == null || joined.Length == 0 || solid.Capped && joined.Any(b => !b.IsSolid)) return null;
            var brep = new Brep();
            foreach (var shell in joined)
            {
                if (shell.IsSolid && shell.SolidOrientation == BrepSolidOrientation.Inward) shell.Flip();
                brep.Append(shell);
            }
            brep.Transform(DocumentBlocks.ToTransform(solid.Position, units));
            return brep;
        }

        /// <summary>The Brep of a cut body: the Brep of its item minus those of its cuts (meshes as faceted Breps); null when Rhino fails.</summary>
        private static Brep Difference(CutBody cut, DocumentUnits units)
        {
            var tolerance = Math.Max(units.FromMetres(units.ToleranceMetres), 1e-6);
            var body = OperandBrep(cut.Body, units);
            var cuts = cut.Cuts.Select(c => OperandBrep(c, units)).ToList();
            if (body == null || cuts.Any(c => c == null)) return null;
            var result = Brep.CreateBooleanDifference(new[] { body }, cuts, tolerance);
            // Rhino gives nothing when no cut's surface meets the body's: then each cut lies inside the body (a void), contains it, or misses it.
            if ((result == null || result.Length == 0) && Separate(body, cuts, tolerance) is Brep apart) return apart;
            if (result == null) return null;
            if (result.Length == 0) return new Brep();
            var joined = new Brep();
            foreach (var piece in result) joined.Append(piece);
            return joined;
        }

        /// <summary>The Brep of an operand: a mesh as a faceted Brep, any other item as its Brep; null when there is none.</summary>
        private static Brep OperandBrep(BodyItem item, DocumentUnits units) =>
            item is MeshGeometry mesh ? Brep.CreateFromMesh(DocumentGeometry.ToRhino(mesh, units), true) : Of(item, units);

        /// <summary>
        /// The Brep of an item's faceted solid, when Rhino's Brep booleans fail (often on coplanar faces): exact for results with flat faces,
        /// faceted otherwise. Null when the mesh is open, does not join into one solid (the parts of a polygonal bounded clipping meet along
        /// inner faces), or the booleans of the faceting failed too.
        /// </summary>
        private static Brep Faceted(BodyItem item, DocumentUnits units)
        {
            if (item is BooleanResult b && b.IsUnresolved) return null;
            var mesh = item.ToMesh();
            if (!mesh.IsClosed || mesh.Faces.Count == 0) return null;
            var tolerance = Math.Max(units.FromMetres(units.ToleranceMetres), 1e-6);
            // The parts of a polygonal bounded clipping are separate closed meshes: each its own Brep, then united.
            var parts = DocumentGeometry.ToRhino(mesh, units).SplitDisjointPieces()
                .Select(p => Brep.CreateFromMesh(p, true)).Where(b => b != null).ToList();
            foreach (var part in parts) part.MergeCoplanarFaces(tolerance);
            if (parts.Count == 0 || parts.Any(p => !p.IsSolid)) return null;
            var brep = parts.Count == 1 ? parts[0] : Brep.CreateBooleanUnion(parts, tolerance)?.FirstOrDefault();
            if (brep == null || !brep.IsSolid) return null;
            brep.MergeCoplanarFaces(tolerance);
            return brep;
        }

        /// <summary>One Brep holding every piece of a boolean's result (an empty Brep for none); null when Rhino failed.</summary>
        private static Brep Joined(Brep[] pieces)
        {
            if (pieces == null) return null;
            var joined = new Brep();
            foreach (var piece in pieces) joined.Append(piece);
            return joined;
        }

        /// <summary>The Brep of a CSG primitive, built in document units about its position, then placed.</summary>
        private static Brep Primitive(CsgPrimitive primitive, DocumentUnits units)
        {
            double L(double metres) => units.FromMetres(metres);
            Brep brep;
            switch (primitive)
            {
                case Block b:
                    brep = new Box(Plane.WorldXY, new Interval(0, L(b.XLength)), new Interval(0, L(b.YLength)), new Interval(0, L(b.ZLength))).ToBrep();
                    break;
                case RectangularPyramid p:
                    var mesh = new Mesh();
                    mesh.Vertices.Add(0, 0, 0);
                    mesh.Vertices.Add(L(p.XLength), 0, 0);
                    mesh.Vertices.Add(L(p.XLength), L(p.YLength), 0);
                    mesh.Vertices.Add(0, L(p.YLength), 0);
                    mesh.Vertices.Add(L(p.XLength) / 2, L(p.YLength) / 2, L(p.Height));
                    mesh.Faces.AddFace(3, 2, 1, 0);
                    for (int k = 0; k < 4; k++) mesh.Faces.AddFace(k, (k + 1) % 4, 4);
                    brep = Brep.CreateFromMesh(mesh, false);
                    break;
                case RightCircularCone c:
                    // Rhino's cone has its apex at the plane's origin and its base along the plane's Z axis: put the apex at the height, Z downwards.
                    var apex = new Plane(new Point3d(0, 0, L(c.Height)), Vector3d.XAxis, -Vector3d.YAxis);
                    brep = new Cone(apex, L(c.Height), L(c.BottomRadius)).ToBrep(true);
                    break;
                case RightCircularCylinder c:
                    brep = new Cylinder(new Circle(Plane.WorldXY, L(c.Radius)), L(c.Height)).ToBrep(true, true);
                    break;
                case CsgSphere s:
                    brep = new Rhino.Geometry.Sphere(Point3d.Origin, L(s.Radius)).ToBrep();
                    break;
                default:
                    return null;
            }
            if (brep == null) return null;
            if (brep.IsSolid && brep.SolidOrientation == BrepSolidOrientation.Inward) brep.Flip();
            brep.Transform(DocumentBlocks.ToTransform(primitive.Position, units));
            return brep;
        }

        /// <summary>The Brep of a union or intersection of the operands' Breps; null when Rhino fails.</summary>
        private static Brep Combined(BooleanResult boolean, DocumentUnits units)
        {
            var tolerance = Math.Max(units.FromMetres(units.ToleranceMetres), 1e-6);
            var first = OperandBrep(boolean.First, units);
            var second = OperandBrep(boolean.Second, units);
            if (first == null || second == null) return null;
            var apart = !BoundingBox.Intersection(first.GetBoundingBox(false), second.GetBoundingBox(false)).IsValid;
            if (boolean.Operation == BooleanOperation.Union)
                return Joined(apart ? new[] { first, second } : Brep.CreateBooleanUnion(new[] { first, second }, tolerance));
            return apart ? new Brep() : Joined(Brep.CreateBooleanIntersection(first, second, tolerance));
        }

        /// <summary>
        /// The Brep of a clipped solid: its body's Brep minus, for each half space, a box on the half space's side of the plane covering the
        /// body (for a polygonal bounded one, that box intersected with the prism of its boundary). Null when Rhino fails.
        /// </summary>
        private static Brep Clipped(ClippedSolid clipped, DocumentUnits units)
        {
            var tolerance = Math.Max(units.FromMetres(units.ToleranceMetres), 1e-6);
            var result = OperandBrep(clipped.Body, units);
            foreach (var halfSpace in clipped.HalfSpaces)
            {
                if (result == null || !result.IsValid || result.Faces.Count == 0) return result;
                var box = result.GetBoundingBox(false);
                var plane = Types.HalfSpaceGoo.ToPlane(halfSpace.Plane, units);
                var cutter = HalfSpaceBox(plane, halfSpace.AgreementFlag, box);
                if (cutter == null) continue;
                if (halfSpace is PolygonalBoundedHalfSpace bounded)
                {
                    var position = Types.HalfSpaceGoo.ToPlane(bounded.Position, units);
                    var reach = box.Diagonal.Length + cutter.GetBoundingBox(false).Diagonal.Length;
                    var local = bounded.Boundary.Select(p => new Point2d(units.FromMetres(p[0]), units.FromMetres(p[1]))).ToList();
                    var pushed = Pushed(local, position, box, box.Diagonal.Length * 0.1 + 1e-3);
                    Curve start;
                    // An exact boundary (arcs, B-splines) is swept as it is when no side lies wholly outside the body and so needs no push.
                    if (bounded.BoundaryCurve != null && pushed.Zip(local, (a, b) => a.DistanceTo(b)).All(d => d == 0))
                    {
                        start = ProfileCurves.ToRhino(bounded.BoundaryCurve, units);
                        start.Transform(Transform.PlaneToPlane(Plane.WorldXY, position));
                        start.Translate(-position.ZAxis * reach);
                    }
                    else
                    {
                        var outline = pushed.Select(p => position.PointAt(p.X, p.Y)).ToList();
                        outline.Add(outline[0]);
                        start = new Polyline(outline.Select(p => p - position.ZAxis * reach)).ToNurbsCurve();
                    }
                    var side = Surface.CreateExtrusion(start, position.ZAxis * 2 * reach);
                    var prism = side == null ? null : Brep.CreateFromSurface(side)?.CapPlanarHoles(tolerance);
                    if (prism == null) return null;
                    if (prism.SolidOrientation == BrepSolidOrientation.Inward) prism.Flip();
                    var region = Brep.CreateBooleanIntersection(cutter, prism, tolerance);
                    if (region == null) return null;
                    if (region.Length == 0) continue;
                    cutter = Joined(region);
                }
                var pieces = Brep.CreateBooleanDifference(result, cutter, tolerance);
                if (pieces == null) return null;
                if (pieces.Length == 0)
                {
                    // Rhino gives nothing when the surfaces do not meet: the body is wholly inside the cutter (all cut away) or outside it (kept).
                    var inside = result.Vertices.Count > 0 && cutter.IsPointInside(result.Vertices[0].Location, tolerance, false);
                    result = inside ? new Brep() : result;
                    continue;
                }
                result = Joined(pieces);
            }
            return result;
        }

        /// <summary>
        /// The boundary with each side that <paramref name="box"/> lies wholly inside moved out by <paramref name="margin"/>: nothing of the
        /// body is beyond such a side, so the clipping is the same, and the prism no longer shares faces with the body (where Rhino's Brep
        /// booleans fail, as for a notch at a corner).
        /// </summary>
        private static List<Point2d> Pushed(List<Point2d> boundary, Plane position, BoundingBox box, double margin)
        {
            var n = boundary.Count;
            var ccw = Enumerable.Range(0, n).Sum(i => boundary[i].X * boundary[(i + 1) % n].Y - boundary[(i + 1) % n].X * boundary[i].Y) > 0;
            var corners = box.GetCorners().Select(c => { position.ClosestParameter(c, out var u, out var v); return new Point2d(u, v); }).ToList();
            // Unit outward normal and offset of each side i (from vertex i to i + 1).
            var normals = new Vector2d[n];
            var offsets = new double[n];
            for (int i = 0; i < n; i++)
            {
                var d = boundary[(i + 1) % n] - boundary[i];
                var normal = ccw ? new Vector2d(d.Y, -d.X) : new Vector2d(-d.Y, d.X);
                normal.Unitize();
                normals[i] = normal;
                var tolerance = 1e-9 * Math.Max(1, box.Diagonal.Length);
                offsets[i] = corners.All(c => (c - boundary[i]) * normal <= tolerance) ? margin : 0;
            }
            var result = new List<Point2d>();
            for (int i = 0; i < n; i++)
            {
                int before = (i + n - 1) % n;
                Vector2d a = normals[before], b = normals[i];
                // The corner where the two moved sides meet: p + x with x·a = offset before and x·b = offset after.
                var det = a.X * b.Y - a.Y * b.X;
                if (Math.Abs(det) < 1e-12) result.Add(boundary[i] + a * Math.Max(offsets[before], offsets[i]));
                else result.Add(boundary[i] + new Vector2d((offsets[before] * b.Y - offsets[i] * a.Y) / det, (a.X * offsets[i] - b.X * offsets[before]) / det));
            }
            return result;
        }

        /// <summary>
        /// A box on the half space's side of the plane, covering <paramref name="box"/> with a margin: the half space as a closed Brep for
        /// subtracting from what lies in <paramref name="box"/>. Null when the box lies wholly outside the half space.
        /// </summary>
        private static Brep HalfSpaceBox(Plane plane, bool agreementFlag, BoundingBox box)
        {
            var corners = box.GetCorners();
            var local = corners.Select(c => { plane.ClosestParameter(c, out var u, out var v); return (u, v, z: (c - plane.Origin) * plane.ZAxis); }).ToList();
            var margin = box.Diagonal.Length * 0.1 + 1e-3;
            double zIn = agreementFlag ? -local.Min(p => p.z) : local.Max(p => p.z);
            if (zIn <= 0) return null;
            var x = new Interval(local.Min(p => p.u) - margin, local.Max(p => p.u) + margin);
            var y = new Interval(local.Min(p => p.v) - margin, local.Max(p => p.v) + margin);
            var z = agreementFlag ? new Interval(-zIn - margin, 0) : new Interval(0, zIn + margin);
            return new Box(plane, x, y, z).ToBrep();
        }

        /// <summary>
        /// The difference when no cut's surface meets the body's: the body with each cut inside it as a void (turned inwards), an empty Brep when
        /// a cut contains the body, the body itself when the cuts miss it. Null when some surfaces do meet: that difference is Rhino's to make.
        /// </summary>
        private static Brep Separate(Brep body, List<Brep> cuts, double tolerance)
        {
            var result = body.DuplicateBrep();
            foreach (var cut in cuts)
            {
                if (!Rhino.Geometry.Intersect.Intersection.BrepBrep(body, cut, tolerance, out var curves, out var points) || curves.Length > 0 || points.Length > 0)
                    return null;
                Point3d Any(Brep b) => b.Vertices.Count > 0 ? b.Vertices[0].Location : b.Faces[0].PointAt(b.Faces[0].Domain(0).Mid, b.Faces[0].Domain(1).Mid);
                if (cut.IsSolid && cut.IsPointInside(Any(body), tolerance, false)) return new Brep();
                if (!body.IsPointInside(Any(cut), tolerance, false)) continue;
                var hollow = cut.DuplicateBrep();
                hollow.Flip();
                result.Append(hollow);
            }
            return result;
        }

        /// <summary>
        /// The Brep of a swept disk: Rhino's pipe along its path (the polyline with its corners rounded, for a polygonal one), hollow with an
        /// inner radius, with flat ends; null when Rhino cannot make one closed Brep.
        /// </summary>
        private static Brep Pipe(SweptDiskSolid disk, DocumentUnits units, double tolerance)
        {
            var rail = ProfileCurves.ToRhino(disk.Path, units);
            var radius = units.FromMetres(disk.Radius);
            var angle = RhinoMath.ToRadians(1);
            // Not fitted: a fitted rail would round the sharp corners of a polyline, which IFC mitres.
            var pipes = disk.InnerRadius is double inner
                ? Brep.CreateThickPipe(rail, units.FromMetres(inner), radius, false, PipeCapMode.Flat, false, tolerance, angle)
                : Brep.CreatePipe(rail, radius, false, PipeCapMode.Flat, false, tolerance, angle);
            if (pipes == null || pipes.Length == 0) return null;
            var joined = pipes.Length == 1 ? pipes : Brep.JoinBreps(pipes, tolerance);
            if (joined == null || joined.Length != 1 || !joined[0].IsSolid) return null;
            var brep = joined[0];
            if (brep.SolidOrientation == BrepSolidOrientation.Inward) brep.Flip();
            return brep;
        }

        /// <summary>
        /// The Brep of a solid along an alignment: each profile curve lofted through sections across the alignment at its sample distances
        /// (every 5 cm of chord deviation) and at the cross sections, each blended point by point between the cross sections on either side
        /// and placed with its X axis to the left and Y up, square to the alignment in 3D or in a vertical plane, tilted by the cant when the solid
        /// follows it; planar caps when capped. Null when
        /// the profiles of consecutive cross sections give curves of different structures, or Rhino cannot join the faces.
        /// </summary>
        private static Brep AlongAlignment(AlignmentSolid solid, DocumentUnits units, double tolerance)
        {
            var path = solid.Alignment.Path;
            List<(Profile Profile, double Distance, double Lateral, double Vertical)> sections;
            if (solid is SectionedSolidHorizontal sectioned)
                sections = sectioned.CrossSections.Select(c => (c.Profile, c.DistanceAlong, c.OffsetLateral, c.OffsetVertical)).ToList();
            else
            {
                var sweep = (AlignmentSweptAreaSolid)solid;
                sections = new[] { sweep.StartDistance ?? 0, sweep.EndDistance ?? path.Length }.Select(d => (sweep.SweptArea, d, 0.0, 0.0)).ToList();
            }
            var curves = sections.Select(s => ProfileCurves.Of(s.Profile, units).Select(Normalised).ToList()).ToList();
            if (curves.Any(c => c.Count != curves[0].Count || c.Any(n => n == null))) return null;

            // The distances of the lofts' sections, and for each the cross section it starts from and how far it is to the next one.
            var first = sections[0].Distance;
            var last = sections[sections.Count - 1].Distance;
            var distances = path.SampleDistances(0.05).Where(d => d > first && d < last).Concat(sections.Select(s => s.Distance))
                .OrderBy(d => d).ToList();
            var stations = new List<(int Section, double Fraction, Plane Frame)>();
            foreach (var d in distances)
            {
                var i = Math.Max(0, Math.Min(sections.Count - 2, sections.FindLastIndex(s => s.Distance <= d)));
                var t = (d - sections[i].Distance) / (sections[i + 1].Distance - sections[i].Distance);
                if (stations.Count > 0 && stations[stations.Count - 1].Section == i && Math.Abs(stations[stations.Count - 1].Fraction - t) < 1e-9) continue;
                var at = path.PlacementAt(d, sections[i].Lateral + (sections[i + 1].Lateral - sections[i].Lateral) * t,
                    sections[i].Vertical + (sections[i + 1].Vertical - sections[i].Vertical) * t, solid.FollowsCant, perpendicular: !solid.VerticalSections);
                Vector3d V(double[] v) => new Vector3d(v[0], v[1], v[2]);
                var o = at.Origin;
                stations.Add((i, t, new Plane(new Point3d(units.FromMetres(o[0]), units.FromMetres(o[1]), units.FromMetres(o[2])), V(at.YAxis), V(at.ZAxis))));
            }
            // A cross section ends one span and starts the next: its curves are those of the next span at fraction 0.
            for (int k = 1; k < stations.Count; k++)
                if (stations[k].Fraction >= 1 - 1e-9 && stations[k].Section < sections.Count - 2) stations[k] = (stations[k].Section + 1, 0, stations[k].Frame);

            var faces = new List<Brep>();
            var ends = new List<Curve>[] { new List<Curve>(), new List<Curve>() };
            for (int c = 0; c < curves[0].Count; c++)
            {
                var placed = new List<Curve>();
                foreach (var (section, fraction, frame) in stations)
                {
                    var shape = Blend(curves[section][c], curves[section + 1][c], fraction);
                    if (shape == null) return null;
                    shape.Transform(Transform.PlaneToPlane(Plane.WorldXY, frame));
                    placed.Add(shape);
                }
                var loft = Brep.CreateFromLoft(placed, Point3d.Unset, Point3d.Unset, LoftType.Normal, false);
                if (loft == null || loft.Length == 0) return null;
                faces.AddRange(loft);
                ends[0].Add(placed[0]);
                ends[1].Add(placed[placed.Count - 1]);
            }
            if (solid.Capped)
                foreach (var end in ends)
                {
                    var caps = Brep.CreatePlanarBreps(end, tolerance);
                    if (caps == null) return null;
                    faces.AddRange(caps);
                }
            var joined = Brep.JoinBreps(faces, tolerance);
            if (joined == null || joined.Length == 0 || solid.Capped && joined.Any(b => !b.IsSolid)) return null;
            var brep = new Brep();
            foreach (var shell in joined)
            {
                if (shell.IsSolid && shell.SolidOrientation == BrepSolidOrientation.Inward) shell.Flip();
                brep.Append(shell);
            }
            return brep;
        }

        /// <summary>
        /// The curve at <paramref name="t"/> between two curves of one structure (the same degree, knots and weights), their control points
        /// blended, so that corners move straight from one to the other as Core facets them; null for curves of different structures.
        /// </summary>
        private static Curve Blend(NurbsCurve a, NurbsCurve b, double t)
        {
            if (t <= 0) return a.DuplicateCurve();
            if (t >= 1) return b.DuplicateCurve();
            if (a.Degree != b.Degree || a.Points.Count != b.Points.Count || a.Knots.Count != b.Knots.Count) return null;
            var na = (NurbsCurve)a.Duplicate();
            var nb = (NurbsCurve)b.Duplicate();
            na.Domain = nb.Domain = new Interval(0, 1);
            for (int i = 0; i < na.Knots.Count; i++) if (Math.Abs(na.Knots[i] - nb.Knots[i]) >= 1e-9) return null;
            for (int i = 0; i < na.Points.Count; i++) if (Math.Abs(na.Points[i].Weight - nb.Points[i].Weight) >= 1e-9) return null;
            for (int i = 0; i < na.Points.Count; i++)
                na.Points.SetPoint(i, na.Points[i].Location + (nb.Points[i].Location - na.Points[i].Location) * t, na.Points[i].Weight);
            return na;
        }

        /// <summary>
        /// The faces of a sweep along a directrix, in the coordinates of its position: each profile curve swept along the directrix with
        /// Rhino's one-rail sweep, its corners mitred. A fixed reference sweep, and a surface curve sweep on a plane (the same solid), are
        /// roadlike sweeps with the reference as up direction, which keeps the profile's X axis towards it as IFC does; on other surfaces the
        /// profile is placed at sections every 15° or so of the directrix, with its X axis along the surface normal, and swept through them.
        /// The ends are capped with the loops the sweeps leave open.
        /// </summary>
        private static List<Brep> AlongDirectrix(DirectrixSweptAreaSolid solid, DocumentUnits units, double tolerance)
        {
            var rail = ProfileCurves.ToRhino(solid.Directrix, units);
            if (solid.IsClosed && !rail.IsClosed) rail = rail.ToNurbsCurve();
            var sweep = new SweepOneRail { SweepTolerance = tolerance, AngleToleranceRadians = RhinoMath.ToRadians(1), ClosedSweep = solid.IsClosed, MiterType = 1 };
            double[] up = solid is FixedReferenceSweptAreaSolid f ? f.FixedReference
                : solid is SurfaceCurveSweptAreaSolid s && s.ReferenceSurface.Kind == ElementarySurfaceKind.Plane ? s.ReferenceSurface.Position.Z : null;
            if (up != null) sweep.SetRoadlikeUpDirection(new Vector3d(up[0], up[1], up[2]));

            // Sections where the profile is placed: the start only for a roadlike sweep, else stations along the rail.
            var parameters = up != null ? new[] { rail.Domain.Min }.ToList() : Stations(rail);
            var pieces = new List<Brep>();
            foreach (var curve in ProfileCurves.Of(solid.SweptArea, units))
            {
                var shapes = parameters.Select(t => Placed(curve, solid, rail, t, units)).ToList();
                if (shapes.Any(c => c == null)) return null;
                var result = up != null ? sweep.PerformSweep(rail, shapes[0]) : sweep.PerformSweep(rail, shapes, parameters);
                if (result == null || result.Length == 0) return null;
                pieces.AddRange(result);
            }
            var joined = Brep.JoinBreps(pieces, tolerance)?.ToList();
            if (joined == null || !solid.Capped || solid.IsClosed) return joined;

            // The ends: the open loops of the sweeps, grouped into planar faces with their holes.
            var loops = joined.SelectMany(b => b.DuplicateNakedEdgeCurves(true, false)).ToList();
            var closedLoops = Curve.JoinCurves(loops, tolerance);
            if (closedLoops == null || closedLoops.Any(c => !c.IsClosed)) return null;
            // Each end section lies across the rail's tangent there; every open loop lies in one of the two.
            var ends = new[] { new Plane(rail.PointAtStart, rail.TangentAtStart), new Plane(rail.PointAtEnd, rail.TangentAtEnd) };
            bool InSection(Curve loop, Plane plane) =>
                Enumerable.Range(0, 9).All(i => Math.Abs(plane.DistanceTo(loop.PointAt(loop.Domain.ParameterAt(i / 8.0)))) <= 10 * tolerance);
            if (closedLoops.Any(c => !ends.Any(plane => InSection(c, plane)))) return null;
            foreach (var plane in ends)
            {
                var caps = Brep.CreatePlanarBreps(closedLoops.Where(c => InSection(c, plane)), tolerance);
                if (caps == null) return null;
                joined.AddRange(caps);
            }
            return joined;
        }

        /// <summary>Parameters of the rail every 15° of turning or so: its span ends, and 6 points within each span.</summary>
        private static List<double> Stations(Curve rail)
        {
            var spans = Enumerable.Range(0, rail.SpanCount).Select(rail.SpanDomain).ToList();
            var parameters = new List<double>();
            foreach (var span in spans)
                for (int i = 0; i < 6; i++) parameters.Add(span.ParameterAt(i / 6.0));
            parameters.Add(rail.Domain.Max);
            return parameters;
        }

        /// <summary>A profile curve placed in the section at rail parameter <paramref name="t"/>, its X axis where the solid says, in document units.</summary>
        private static Curve Placed(Curve curve, DirectrixSweptAreaSolid solid, Curve rail, double t, DocumentUnits units)
        {
            var point = rail.PointAt(t);
            var tangent = rail.TangentAt(t);
            if (!tangent.IsValid || tangent.IsTiny()) return null;
            var x = solid.ProfileXAxis(new[] { units.ToMetres(point.X), units.ToMetres(point.Y), units.ToMetres(point.Z) }, new[] { tangent.X, tangent.Y, tangent.Z });
            var xAxis = new Vector3d(x[0], x[1], x[2]);
            var frame = new Plane(point, xAxis, Vector3d.CrossProduct(tangent, xAxis));
            var placed = curve.DuplicateCurve();
            placed.Transform(Transform.PlaneToPlane(Plane.WorldXY, frame));
            return placed;
        }

        private static Vector3d Offset(ExtrudedAreaSolid solid, DocumentUnits units)
        {
            var d = solid.Direction;
            var v = new Vector3d(d[0], d[1], d[2]);
            v.Unitize();
            return v * units.FromMetres(solid.Depth);
        }

        private static List<Brep> Extrusion(ExtrudedAreaSolid solid, DocumentUnits units, double tolerance)
        {
            if (!solid.Capped)
            {
                // Each segment of each curve (outer boundaries, holes, open lines) swept into a side face, one face per side as when capped;
                // no end faces.
                var offset = Offset(solid, units);
                return ProfileCurves.Of(solid.SweptArea, units).SelectMany(Segments).Select(c => Surface.CreateExtrusion(c, offset)?.ToBrep()).ToList();
            }
            var regions = Brep.CreatePlanarBreps(ProfileCurves.Of(solid.SweptArea, units), tolerance);
            if (regions == null) return null;
            var path = new LineCurve(Point3d.Origin, Point3d.Origin + Offset(solid, units));
            // Each region extruded and capped is a closed shell of its own.
            var shells = regions.Select(r => r.Faces[0].CreateExtrusion(path, true)).ToList();
            if (shells.Count == 0 || shells.Any(b => b == null)) return null;
            var brep = new Brep();
            foreach (var shell in shells) brep.Append(shell);
            return new List<Brep> { brep };
        }

        private static List<Brep> TaperedExtrusion(ExtrudedAreaSolidTapered solid, DocumentUnits units, double tolerance)
        {
            var offset = Transform.Translation(Offset(solid, units));
            var start = ProfileCurves.Of(solid.SweptArea, units);
            var end = ProfileCurves.Of(solid.EndSweptArea, units);
            foreach (var curve in end) curve.Transform(offset);
            return Swept(start, end, tolerance, (a, b) => Ruled(a, b), solid.Capped);
        }

        private static List<Brep> Revolution(RevolvedAreaSolid solid, DocumentUnits units, double tolerance)
        {
            var axis = Axis(solid, units);
            var start = ProfileCurves.Of(solid.SweptArea, units);
            var faces = new List<Brep>();
            foreach (var segment in start.SelectMany(Segments))
            {
                if (OnAxis(segment, axis, tolerance)) continue;
                var surface = RevSurface.Create(segment, axis, 0, solid.Angle);
                if (surface == null) return null;
                faces.Add(Brep.CreateFromRevSurface(surface, false, false));
            }
            return solid.Capped ? WithCaps(faces, start, Rotated(start, solid.Angle, axis), solid.Angle, tolerance) : faces;
        }

        private static List<Brep> TaperedRevolution(RevolvedAreaSolidTapered solid, DocumentUnits units, double tolerance)
        {
            var axis = Axis(solid, units);
            var start = ProfileCurves.Of(solid.SweptArea, units);
            var end = ProfileCurves.Of(solid.EndSweptArea, units);
            if (start.Count != end.Count) return null;
            var steps = Math.Max(1, (int)Math.Ceiling(solid.Angle / (2 * Math.PI / 24) - 1e-9));
            // One loft per closed curve through sections every 15°, each blended between the start and end curves and turned: the faces of
            // one loft share their edges by construction, which separate lofts per segment do not quite.
            var faces = new List<Brep>();
            for (int i = 0; i < start.Count; i++)
            {
                var a = Normalised(start[i]);
                var b = Normalised(end[i]);
                var tweens = a == null || b == null ? null : Tweens(a, b, steps - 1, tolerance);
                if (tweens == null) return null;
                var sections = new[] { a }.Concat(tweens).Concat(new[] { b }).Select((c, k) =>
                {
                    var section = c.DuplicateCurve();
                    section.Transform(Transform.Rotation(solid.Angle * k / steps, axis.Direction, axis.From));
                    return section;
                }).ToList();
                var loft = Brep.CreateFromLoft(sections, Point3d.Unset, Point3d.Unset, LoftType.Uniform, false);
                if (loft == null || loft.Length != 1) return null;
                faces.Add(loft[0]);
            }
            return solid.Capped ? WithCaps(faces, start, Rotated(end, solid.Angle, axis), solid.Angle, tolerance, tapered: true) : faces;
        }

        /// <summary>
        /// The curve as one NURBS curve whose segments each span one unit of its domain, so that the start and end profiles of a tapered solid,
        /// made of the same kinds of segments, give compatible curves whatever their sizes.
        /// </summary>
        private static NurbsCurve Normalised(Curve curve)
        {
            var segments = Segments(curve);
            var poly = new PolyCurve();
            for (int i = 0; i < segments.Count; i++)
            {
                segments[i].Domain = new Interval(i, i + 1);
                if (!poly.Append(segments[i])) return null;
            }
            return poly.ToNurbsCurve();
        }

        /// <summary>
        /// <paramref name="count"/> curves evenly between two curves. Curves of one structure (the same degree, knots and weights) blend their
        /// control points, so corners move straight from the start to the end as Core facets them; others are tweened by Rhino.
        /// </summary>
        private static Curve[] Tweens(Curve a, Curve b, int count, double tolerance)
        {
            if (count <= 0) return new Curve[0];
            var na = a.ToNurbsCurve();
            var nb = b.ToNurbsCurve();
            if (na != null && nb != null && na.Degree == nb.Degree && na.Points.Count == nb.Points.Count && na.Knots.Count == nb.Knots.Count)
            {
                na.Domain = nb.Domain = new Interval(0, 1);
                var same = true;
                for (int i = 0; i < na.Knots.Count && same; i++) same = Math.Abs(na.Knots[i] - nb.Knots[i]) < 1e-9;
                for (int i = 0; i < na.Points.Count && same; i++) same = Math.Abs(na.Points[i].Weight - nb.Points[i].Weight) < 1e-9;
                if (same)
                    return Enumerable.Range(1, count).Select(k =>
                    {
                        var t = (double)k / (count + 1);
                        var blend = (NurbsCurve)na.Duplicate();
                        for (int i = 0; i < blend.Points.Count; i++)
                        {
                            var p = na.Points[i].Location + (nb.Points[i].Location - na.Points[i].Location) * t;
                            blend.Points.SetPoint(i, p, na.Points[i].Weight);
                        }
                        return (Curve)blend;
                    }).ToArray();
            }
            var tweens = Curve.CreateTweenCurves(a, b, count, tolerance);
            return tweens != null && tweens.Length == count ? tweens : null;
        }

        /// <summary>The faces between matching segments of the start and end curves, and the two caps when <paramref name="capped"/>.</summary>
        private static List<Brep> Swept(List<Curve> start, List<Curve> end, double tolerance, Func<Curve, Curve, Brep> face, bool capped)
        {
            if (start.Count != end.Count) return null;
            var faces = new List<Brep>();
            for (int i = 0; i < start.Count; i++)
            {
                var a = Segments(start[i]);
                var b = Segments(end[i]);
                if (a.Count != b.Count) return null;
                for (int j = 0; j < a.Count; j++)
                {
                    var f = face(a[j], b[j]);
                    if (f == null) return null;
                    faces.Add(f);
                }
            }
            if (!capped) return faces;
            var caps = new[] { start, end }.Select(c => Brep.CreatePlanarBreps(c, tolerance)).ToList();
            if (caps.Any(c => c == null)) return null;
            faces.AddRange(caps.SelectMany(c => c));
            return faces;
        }

        private static List<Brep> WithCaps(List<Brep> faces, List<Curve> start, List<Curve> end, double angle, double tolerance, bool tapered = false)
        {
            // A whole turn closes on itself, unless the end profile differs from the start.
            if (angle >= 2 * Math.PI - 1e-9 && !tapered) return faces;
            var caps = new[] { start, end }.Select(c => Brep.CreatePlanarBreps(c, tolerance)).ToList();
            if (caps.Any(c => c == null)) return null;
            faces.AddRange(caps.SelectMany(c => c));
            return faces;
        }

        private static Brep Ruled(Curve a, Curve b)
        {
            var loft = Brep.CreateFromLoft(new[] { a, b }, Point3d.Unset, Point3d.Unset, LoftType.Straight, false);
            return loft != null && loft.Length == 1 ? loft[0] : null;
        }

        private static Line Axis(RevolvedAreaSolid solid, DocumentUnits units)
        {
            var o = solid.AxisOrigin;
            var d = solid.AxisDirection;
            var from = new Point3d(units.FromMetres(o[0]), units.FromMetres(o[1]), 0);
            return new Line(from, new Vector3d(d[0], d[1], 0) / Math.Sqrt(d[0] * d[0] + d[1] * d[1]));
        }

        private static List<Curve> Rotated(List<Curve> curves, double angle, Line axis) => curves.Select(c =>
        {
            var copy = c.DuplicateCurve();
            copy.Transform(Transform.Rotation(angle, axis.Direction, axis.From));
            return copy;
        }).ToList();

        private static bool OnAxis(Curve segment, Line axis, double tolerance) =>
            new[] { segment.PointAtStart, segment.PointAtNormalizedLength(0.5), segment.PointAtEnd }.All(p => axis.DistanceTo(p, false) <= tolerance);

        /// <summary>
        /// The segments of a profile curve in order: polycurves split into their segments and polylines into lines, so that the start and
        /// end profiles of a tapered solid pair corner to corner, as Core facets them.
        /// </summary>
        private static List<Curve> Segments(Curve curve)
        {
            var segments = new List<Curve>();
            void Add(Curve c)
            {
                switch (c)
                {
                    case PolyCurve poly:
                        foreach (var s in poly.Explode()) Add(s);
                        break;
                    case PolylineCurve polyline:
                        var points = polyline.ToPolyline();
                        for (int i = 0; i < points.Count - 1; i++)
                            if (points[i].DistanceTo(points[i + 1]) > 0) segments.Add(new LineCurve(points[i], points[i + 1]));
                        break;
                    default:
                        segments.Add(c.DuplicateCurve());
                        break;
                }
            }
            Add(curve);
            return segments;
        }
    }
}
