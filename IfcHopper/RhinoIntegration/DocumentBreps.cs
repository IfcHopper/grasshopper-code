using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using IfcHopper.Core.Geometry;
using IfcHopper.Core.Model;
using Rhino.Geometry;
using CoreNurbsSurface = IfcHopper.Core.Model.NurbsSurface;
using RhinoNurbsSurface = Rhino.Geometry.NurbsSurface;
using CoreEdge = IfcHopper.Core.Model.BrepEdge;
using CoreFace = IfcHopper.Core.Model.BrepFace;

namespace IfcHopper
{
    /// <summary>
    /// Converts Rhino Breps (document units) to Core Breps (metres) and back, and facets Core Breps for Core (<see cref="BrepGeometry.Mesher"/>).
    /// </summary>
    /// <remarks>
    /// Each Core Brep keeps its Rhino Brep in metres, made once: the Brep it was converted from, the Brep of the item it was moved from
    /// (<see cref="BrepGeometry.Original"/>) moved the same way, or a Brep rebuilt from its faces, edges and vertices (Breps read from files).
    /// Rebuilding pulls each edge back onto the surfaces of its faces, so it needs no curves in surface parameters, which IFC does not keep.
    /// </remarks>
    internal static class DocumentBreps
    {
        /// <summary>Tolerance of rebuilt Breps, in metres: edges and vertices may be this far from their surfaces.</summary>
        private const double RebuildTolerance = 1e-5;

        private sealed class Entry
        {
            public Brep Brep;
        }

        /// <summary>Why the last rebuild on this thread failed, for checks and bug reports; null after a rebuild that worked.</summary>
        [ThreadStatic] internal static string LastFailure;

        private static readonly ConditionalWeakTable<BrepGeometry, Entry> Metres = new ConditionalWeakTable<BrepGeometry, Entry>();

        /// <summary>
        /// The Core Breps of a Rhino Brep in document units: one per connected piece, with the voids of a solid inside it. Null when Rhino's Brep
        /// is invalid or a piece cannot be converted.
        /// </summary>
        public static List<BrepGeometry> ToCore(Brep brep, DocumentUnits units)
        {
            if (brep == null || !brep.IsValid || brep.Faces.Count == 0) return null;
            var metres = brep.DuplicateBrep();
            metres.Transform(Transform.Scale(Point3d.Origin, units.MetresPerUnit));
            // A face whose only edges are its seam (a sphere: the seam both ways between two poles; a torus: two seams) bounds no area in
            // 3D, and IfcOpenShell 0.9 drops it as degenerate ("Degenerate face", checked 2026-12-22). Splitting such faces gives each
            // part edges around an area; the shape is unchanged.
            metres.Faces.SplitBipolarFaces();
            if (metres.Faces.Any(f => f.IsClosed(0) && f.IsClosed(1))) metres.Faces.SplitClosedFaces(0);
            metres.Compact();
            var pieces = metres.GetConnectedComponents();
            if (pieces == null || pieces.Length == 0) pieces = new[] { metres };

            // Closed pieces pointing inwards are voids: each goes with the outward piece it lies in.
            var outward = pieces.Where(p => !p.IsSolid || p.SolidOrientation != BrepSolidOrientation.Inward).ToList();
            var voids = outward.ToDictionary(p => p, p => new List<Brep>());
            foreach (var v in pieces.Where(p => p.IsSolid && p.SolidOrientation == BrepSolidOrientation.Inward))
            {
                var point = v.Vertices.Count > 0 ? v.Vertices[0].Location : v.GetBoundingBox(false).Center;
                var box = v.GetBoundingBox(false);
                var host = outward.FirstOrDefault(o => o.IsSolid && o.GetBoundingBox(false).Contains(box, false) && o.IsPointInside(point, RebuildTolerance, false));
                if (host != null) voids[host].Add(v);
                else
                {
                    // A void outside every solid: keep it as a solid of its own, turned outwards.
                    v.Flip();
                    outward.Add(v);
                    voids[v] = new List<Brep>();
                }
            }

            var items = new List<BrepGeometry>();
            foreach (var piece in outward)
            {
                var whole = piece.DuplicateBrep();
                var counts = new List<int> { piece.Faces.Count };
                foreach (var v in voids[piece])
                {
                    whole.Append(v);
                    counts.Add(v.Faces.Count);
                }
                var item = Convert(whole, counts, piece.IsSolid);
                if (item == null) return null;
                Metres.Add(item, new Entry { Brep = whole });
                items.Add(item);
            }
            return items;
        }

        /// <summary>A new Rhino Brep of the item in document units (the caller owns it), or null when it cannot be rebuilt.</summary>
        public static Brep ToRhino(BrepGeometry item, DocumentUnits units)
        {
            var brep = MetresBrep(item)?.DuplicateBrep();
            brep?.Transform(Transform.Scale(Point3d.Origin, 1 / units.MetresPerUnit));
            return brep;
        }

        /// <summary>
        /// The mesh of a Brep in metres (<see cref="BrepGeometry.Mesher"/>), with Rhino's default meshing as for faceted Breps; made near the
        /// origin, so that survey coordinates keep their precision. Null when the Brep cannot be rebuilt or meshes to nothing.
        /// </summary>
        public static MeshGeometry Facet(BrepGeometry item)
        {
            var brep = MetresBrep(item);
            if (brep == null) return null;
            var centre = brep.GetBoundingBox(false).Center;
            using (var local = brep.DuplicateBrep())
            {
                local.Translate(-new Vector3d(centre));
                var mesh = DocumentGeometry.ToMesh(local, DocumentUnits.ForRhino(null));
                return mesh?.Transform(new Affine(new[] { centre.X, centre.Y, centre.Z }, new[] { 1.0, 0, 0 }, new[] { 0, 1.0, 0 }, new[] { 0, 0, 1.0 }));
            }
        }

        /// <summary>The item's Rhino Brep in metres, made once; shared, never change it.</summary>
        private static Brep MetresBrep(BrepGeometry item)
        {
            return Metres.GetValue(item, i =>
            {
                Brep brep = null;
                try
                {
                    if (i.Original != null && MetresBrep(i.Original) is Brep original)
                    {
                        brep = original.DuplicateBrep();
                        brep.Transform(ToTransform(i.FromOriginal));
                        // Rhino moves the faces with a mirror but keeps their orientation, so they point into the material: turn them back.
                        if (i.FromOriginal.IsMirrored) brep.Flip();
                    }
                    else brep = Build(i);
                }
                catch (Exception)
                {
                    brep = null;
                }
                return new Entry { Brep = brep };
            }).Brep;
        }

        /// <summary>The Rhino transform of a Core affine transform.</summary>
        public static Transform ToTransform(Affine a)
        {
            double[] o = a.Origin, x = a.X, y = a.Y, z = a.Z;
            var t = Transform.Identity;
            t.M00 = x[0]; t.M10 = x[1]; t.M20 = x[2];
            t.M01 = y[0]; t.M11 = y[1]; t.M21 = y[2];
            t.M02 = z[0]; t.M12 = z[1]; t.M22 = z[2];
            t.M03 = o[0]; t.M13 = o[1]; t.M23 = o[2];
            return t;
        }

        // ---- Rhino to Core ----

        /// <summary>The Core Brep of a Rhino Brep in metres whose faces are shells in order of <paramref name="shellFaceCounts"/>.</summary>
        private static BrepGeometry Convert(Brep brep, List<int> shellFaceCounts, bool solid)
        {
            var tolerance = RebuildTolerance;
            var vertices = brep.Vertices.Select(v => Point(v.Location)).ToList();
            var edges = new List<CoreEdge>();
            foreach (var edge in brep.Edges)
            {
                var curve = edge.DuplicateCurve();
                var nurbs = curve?.ToNurbsCurve();
                if (nurbs == null) return null;
                int start = edge.StartVertex.VertexIndex, end = edge.EndVertex.VertexIndex;
                // A Brep edge runs from its start vertex to its end vertex; check, as reading IFC does not rely on it either.
                var sameSense = nurbs.PointAtStart.DistanceTo(edge.StartVertex.Location) <= nurbs.PointAtStart.DistanceTo(edge.EndVertex.Location) || start == end;
                edges.Add(new CoreEdge(start, end, ToCore(nurbs), sameSense));
            }

            var faces = new List<CoreFace>();
            foreach (var face in brep.Faces)
            {
                var surface = face.UnderlyingSurface();
                var reversed = face.OrientationIsReversed;
                var domainU = surface.Domain(0);
                var domainV = surface.Domain(1);
                double u = domainU.Mid, v = domainV.Mid;
                var at = surface.PointAt(u, v);
                var faceNormal = surface.NormalAt(u, v) * (reversed ? -1 : 1);

                BrepSurface core;
                bool sameSense;
                if (face.IsPlanar(tolerance) && face.TryGetPlane(out var plane, tolerance))
                {
                    core = new ElementarySurface(ElementarySurfaceKind.Plane, new Affine(Point(plane.Origin), Vector(plane.XAxis), Vector(plane.YAxis), Vector(plane.ZAxis)));
                    sameSense = faceNormal * plane.ZAxis > 0;
                }
                else
                {
                    var nurbs = surface.ToNurbsSurface();
                    if (nurbs == null) return null;
                    core = ToCore(nurbs);
                    // The B-spline may be parameterised unlike the surface it comes from: compare normals at the same point.
                    nurbs.ClosestPoint(at, out var nu, out var nv);
                    sameSense = nurbs.NormalAt(nu, nv) * faceNormal > 0;
                }

                // Rhino's loops run counterclockwise about the surface normal; Core's about the face's.
                var loops = new[] { face.OuterLoop }.Concat(face.Loops.Where(l => l.LoopIndex != face.OuterLoop.LoopIndex &&
                        (l.LoopType == BrepLoopType.Inner || l.LoopType == BrepLoopType.Slit)))
                    .Select(loop =>
                    {
                        var oriented = loop.Trims.Where(t => t.Edge != null && t.TrimType != BrepTrimType.Singular)
                            .Select(t => new BrepOrientedEdge(t.Edge.EdgeIndex, !t.IsReversed())).ToList();
                        if (reversed)
                        {
                            oriented.Reverse();
                            oriented = oriented.Select(o => new BrepOrientedEdge(o.Edge, !o.Forward)).ToList();
                        }
                        return oriented;
                    })
                    .Where(l => l.Count > 0).ToList();
                if (loops.Count == 0) return null;
                faces.Add(new CoreFace(core, loops, sameSense));
            }

            var shells = new List<BrepShell>();
            var first = 0;
            foreach (var count in shellFaceCounts)
            {
                shells.Add(new BrepShell(Enumerable.Range(first, count), solid));
                first += count;
            }
            try
            {
                return new BrepGeometry(vertices, edges, faces, shells);
            }
            catch (ArgumentException)
            {
                return null;
            }
        }

        private static NurbsSegment ToCore(NurbsCurve curve)
        {
            var points = new List<double[]>();
            var weights = new List<double>();
            for (int i = 0; i < curve.Points.Count; i++)
            {
                var cp = curve.Points[i];
                points.Add(Point(cp.Location));
                weights.Add(cp.Weight);
            }
            return new NurbsSegment(curve.Degree, points, Complete(curve.Knots.ToList()), curve.IsRational ? weights : null);
        }

        private static CoreNurbsSurface ToCore(RhinoNurbsSurface surface)
        {
            int countU = surface.Points.CountU, countV = surface.Points.CountV;
            var points = Enumerable.Range(0, countU).Select(u => Enumerable.Range(0, countV).Select(v => Point(surface.Points.GetControlPoint(u, v).Location))).ToList();
            var weights = surface.IsRational
                ? Enumerable.Range(0, countU).Select(u => Enumerable.Range(0, countV).Select(v => surface.Points.GetControlPoint(u, v).Weight)).ToList()
                : null;
            return new CoreNurbsSurface(surface.Degree(0), surface.Degree(1), points, Complete(surface.KnotsU.ToList()), Complete(surface.KnotsV.ToList()), weights);
        }

        /// <summary>Rhino's knots with the first and last repeated once more: the complete vector IFC and Core use.</summary>
        private static List<double> Complete(List<double> knots)
        {
            var complete = new List<double> { knots[0] };
            complete.AddRange(knots);
            complete.Add(knots[knots.Count - 1]);
            return complete;
        }

        private static double[] Point(Point3d p) => new[] { p.X, p.Y, p.Z };
        private static double[] Vector(Vector3d v) => new[] { v.X, v.Y, v.Z };
        private static Point3d ToPoint(double[] p) => new Point3d(p[0], p[1], p[2]);

        // ---- Core to Rhino ----

        /// <summary>A Rhino Brep rebuilt from the Core Brep (metres), or null when Rhino finds it invalid.</summary>
        private static Brep Build(BrepGeometry g)
        {
            const double tolerance = RebuildTolerance;
            var brep = new Brep();
            var vertices = g.Vertices;
            foreach (var v in vertices) brep.Vertices.Add(ToPoint(v), tolerance);

            var edgeCurves = new Curve[g.Edges.Count];
            for (int i = 0; i < g.Edges.Count; i++)
            {
                var e = g.Edges[i];
                Curve curve = ToRhino(e.Curve);
                if (!e.SameSense) curve.Reverse();
                curve = Trimmed(curve, ToPoint(vertices[e.Start]), ToPoint(vertices[e.End]), e.Start == e.End, tolerance);
                if (curve == null) return Failed($"edge {i} could not be trimmed to its vertices");
                edgeCurves[i] = curve;
                brep.Edges.Add(e.Start, e.End, brep.AddEdgeCurve(curve), tolerance);
            }

            for (int fi = 0; fi < g.Faces.Count; fi++)
            {
                var f = g.Faces[fi];
                var surface = ToRhino(f, edgeCurves, tolerance);
                if (surface == null) return Failed($"face {fi} has no valid surface");
                var face = brep.Faces.Add(brep.AddSurface(surface));
                var reversed = Reversed(f, surface, edgeCurves);
                face.OrientationIsReversed = reversed;
                for (int k = 0; k < f.Loops.Count; k++)
                {
                    // About the surface normal, as Rhino wants its loops.
                    var oriented = reversed
                        ? f.Loops[k].Reverse().Select(o => (o.Edge, Forward: !o.Forward)).ToList()
                        : f.Loops[k].Select(o => (o.Edge, o.Forward)).ToList();
                    if (!AddLoop(brep, face, surface, oriented, k == 0, g, edgeCurves, tolerance)) return Failed($"loop {k} of face {fi}: {LastFailure}");
                }
            }

            brep.SetTolerancesBoxesAndFlags(false, true, true, true, true, true, true, true);
            brep.Compact();
            if (!brep.IsValid) brep.Repair(tolerance);
            if (!brep.IsValidWithLog(out var log)) return Failed(log);
            LastFailure = null;
            return brep;
        }

        private static Brep Failed(string reason)
        {
            LastFailure = reason;
            return null;
        }

        /// <summary>
        /// Adds one loop to a face: each edge pulled back onto the surface, moved by whole periods to follow on from the previous one across
        /// the seam of a closed surface, with singular trims where the loop crosses a pole (sphere tops, cone tips).
        /// </summary>
        private static bool AddLoop(Brep brep, Rhino.Geometry.BrepFace face, Surface surface, List<(int Edge, bool Forward)> oriented, bool outer,
            BrepGeometry g, Curve[] edgeCurves, double tolerance)
        {
            var pieces = new List<(Curve Curve, int Edge, bool Forward, int Vertex)>();
            foreach (var (edge, forward) in oriented)
            {
                var curve3d = edgeCurves[edge].DuplicateCurve();
                if (!forward) curve3d.Reverse();
                var curve2d = surface.Pullback(curve3d, tolerance);
                if (curve2d == null) { LastFailure = $"edge {edge} could not be pulled back onto the surface"; return false; }
                var e = g.Edges[edge];
                pieces.Add((curve2d, edge, forward, forward ? e.End : e.Start));
            }

            // Whole periods across seams, then the loop's direction: counterclockwise for an outer loop, clockwise for a hole.
            Place(pieces.Select(p => (p.Curve, p.Edge)).ToList(), surface);
            var area = SignedArea(pieces.Select(p => p.Curve));
            if (outer ? area < 0 : area > 0)
            {
                pieces.Reverse();
                pieces = pieces.Select(p =>
                {
                    var c = p.Curve.DuplicateCurve();
                    c.Reverse();
                    var e = g.Edges[p.Edge];
                    return (c, p.Edge, !p.Forward, !p.Forward ? e.End : e.Start);
                }).ToList();
                Place(pieces.Select(p => (p.Curve, p.Edge)).ToList(), surface);
            }

            // The gap after each piece: closed by moving the next start when tiny (pullbacks meet only up to their tolerance), else by a
            // singular trim along a collapsed side (a pole).
            var scale2d = Math.Max(surface.Domain(0).Length, surface.Domain(1).Length);
            var singular = new IsoStatus[pieces.Count];
            for (int i = 0; i < pieces.Count; i++)
            {
                var next = pieces[(i + 1) % pieces.Count].Curve;
                var end = pieces[i].Curve.PointAtEnd;
                var start = next.PointAtStart;
                var gap = end.DistanceTo(start);
                if (gap <= 1e-6 * scale2d)
                {
                    if (gap > 0) next.SetStartPoint(end);
                    continue;
                }
                singular[i] = Side(surface, end, start);
                if (singular[i] == IsoStatus.None) { LastFailure = $"a gap of {gap} in surface parameters after edge {pieces[i].Edge} is not at a pole (from {end} to {start}; domain {surface.Domain(0)} x {surface.Domain(1)}; closed {surface.IsClosed(0)}/{surface.IsClosed(1)}; singular {surface.IsSingular(0)}/{surface.IsSingular(1)}/{surface.IsSingular(2)}/{surface.IsSingular(3)}; 3D {surface.PointAt(end.X, end.Y)} to {surface.PointAt(start.X, start.Y)}; pieces {string.Join(" ", pieces.Select(p => $"[{p.Edge}{(p.Forward ? "+" : "-")} {p.Curve.PointAtStart}->{p.Curve.PointAtEnd}]"))})"; return false; }
            }

            var loop = brep.Loops.Add(outer ? BrepLoopType.Outer : BrepLoopType.Inner, face);
            for (int i = 0; i < pieces.Count; i++)
            {
                var piece = pieces[i];
                var trim = brep.Trims.Add(brep.Edges[piece.Edge], !piece.Forward, loop, brep.AddTrimCurve(piece.Curve));
                trim.IsoStatus = surface.IsIsoparametric(piece.Curve);
                trim.SetTolerances(tolerance, tolerance);
                if (singular[i] == IsoStatus.None) continue;
                var end = piece.Curve.PointAtEnd;
                var start = pieces[(i + 1) % pieces.Count].Curve.PointAtStart;
                var pole = new LineCurve(new Point2d(end.X, end.Y), new Point2d(start.X, start.Y));
                brep.Trims.AddSingularTrim(brep.Vertices[piece.Vertex], loop, singular[i], brep.AddTrimCurve(pole)).SetTolerances(tolerance, tolerance);
            }
            return true;
        }

        /// <summary>
        /// Moves the 2D curves of a loop by whole periods of a closed surface: each follows on from the previous one, except the second use of a
        /// seam edge, which goes on the other side of the seam, one period from the first. Following there would put both on the same side
        /// when a pole lies between them (a hemisphere: the seam up to the pole, then down again from the other side).
        /// </summary>
        private static void Place(List<(Curve Curve, int Edge)> pieces, Surface surface)
        {
            for (int i = 1; i < pieces.Count; i++)
            {
                var first = pieces.Take(i).Where(p => p.Edge == pieces[i].Edge).Select(p => p.Curve).FirstOrDefault();
                if (first == null || !Opposite(first, pieces[i].Curve, surface)) Follow(pieces[i - 1].Curve.PointAtEnd, pieces[i].Curve, surface);
            }
        }

        /// <summary>
        /// Puts <paramref name="curve"/>, the second use of a seam, one period away from <paramref name="first"/> across the closed direction
        /// the seam runs along, inside the domain; false when the edge is no seam there.
        /// </summary>
        private static bool Opposite(Curve first, Curve curve, Surface surface)
        {
            for (int d = 0; d < 2; d++)
            {
                if (!surface.IsClosed(d)) continue;
                var domain = surface.Domain(d);
                var tolerance = 1e-6 * domain.Length;
                double a = first.PointAtStart[d], b = first.PointAtEnd[d];
                if (Math.Abs(a - b) > tolerance) continue;
                var target = Math.Abs(a - domain.Min) < Math.Abs(a - domain.Max) ? a + domain.Length : a - domain.Length;
                var shift = new Vector3d(0, 0, 0);
                shift[d] = target - curve.PointAtStart[d];
                curve.Translate(shift);
                return true;
            }
            return false;
        }

        /// <summary>Moves a 2D curve by whole periods of a closed surface so that it starts next to <paramref name="previousEnd"/>.</summary>
        private static void Follow(Point3d previousEnd, Curve curve, Surface surface)
        {
            var start = curve.PointAtStart;
            var shift = new Vector3d(0, 0, 0);
            for (int d = 0; d < 2; d++)
            {
                if (!surface.IsClosed(d)) continue;
                var period = surface.Domain(d).Length;
                var delta = d == 0 ? previousEnd.X - start.X : previousEnd.Y - start.Y;
                var turns = Math.Round(delta / period);
                if (turns != 0) shift[d] = turns * period;
            }
            if (!shift.IsZero) curve.Translate(shift);
        }

        /// <summary>The side of the surface's domain where a gap between two 2D points lies along a singular (collapsed) side; None otherwise.</summary>
        private static IsoStatus Side(Surface surface, Point3d a, Point3d b)
        {
            Interval u = surface.Domain(0), v = surface.Domain(1);
            var tolerance = 1e-6 * Math.Max(u.Length, v.Length);
            if (Math.Abs(a.Y - v.Min) < tolerance && Math.Abs(b.Y - v.Min) < tolerance && surface.IsSingular(0)) return IsoStatus.South;
            if (Math.Abs(a.X - u.Max) < tolerance && Math.Abs(b.X - u.Max) < tolerance && surface.IsSingular(1)) return IsoStatus.East;
            if (Math.Abs(a.Y - v.Max) < tolerance && Math.Abs(b.Y - v.Max) < tolerance && surface.IsSingular(2)) return IsoStatus.North;
            if (Math.Abs(a.X - u.Min) < tolerance && Math.Abs(b.X - u.Min) < tolerance && surface.IsSingular(3)) return IsoStatus.West;
            return IsoStatus.None;
        }

        /// <summary>Signed area enclosed by 2D curves in order (positive when counterclockwise), from points along them.</summary>
        private static double SignedArea(IEnumerable<Curve> curves)
        {
            var points = new List<Point3d>();
            foreach (var c in curves)
            {
                var count = c.Degree <= 1 && c.SpanCount <= 1 ? 1 : 16;
                for (int i = 0; i < count; i++) points.Add(c.PointAt(c.Domain.ParameterAt((double)i / count)));
            }
            double area = 0;
            for (int i = 0; i < points.Count; i++)
            {
                var p = points[i];
                var q = points[(i + 1) % points.Count];
                area += p.X * q.Y - q.X * p.Y;
            }
            return area / 2;
        }

        /// <summary>Whether the Rhino face must be reversed so that it points the way the Core face does.</summary>
        private static bool Reversed(CoreFace face, Surface surface, Curve[] edgeCurves)
        {
            if (face.Surface is CoreNurbsSurface) return !face.SameSense;
            var elementary = (ElementarySurface)face.Surface;
            var edge = edgeCurves[face.Loops[0][0].Edge];
            var point = edge.PointAt(edge.Domain.Mid);
            surface.ClosestPoint(point, out var u, out var v);
            var normal = surface.NormalAt(u, v);
            var expected = elementary.NormalAt(Point(point));
            var along = normal.X * expected[0] + normal.Y * expected[1] + normal.Z * expected[2];
            return face.SameSense ? along < 0 : along > 0;
        }

        private static NurbsCurve ToRhino(NurbsSegment segment)
        {
            var count = segment.ControlPoints.Count;
            var curve = new NurbsCurve(3, segment.IsRational, segment.Degree + 1, count);
            var points = segment.ControlPoints;
            for (int i = 0; i < count; i++) curve.Points.SetPoint(i, ToPoint(points[i]), segment.Weights?[i] ?? 1);
            for (int i = 0; i < curve.Knots.Count; i++) curve.Knots[i] = segment.Knots[i + 1];
            return curve;
        }

        /// <summary>The part of an edge curve between its vertices; the whole curve, its seam moved to the vertex, for a closed edge.</summary>
        private static Curve Trimmed(Curve curve, Point3d start, Point3d end, bool closedEdge, double tolerance)
        {
            if (curve.PointAtStart.DistanceTo(start) <= tolerance && curve.PointAtEnd.DistanceTo(end) <= tolerance) return curve;
            if (!curve.ClosestPoint(start, out var t0)) return null;
            if (closedEdge)
            {
                if (!curve.IsClosed) return null;
                curve.ChangeClosedCurveSeam(t0);
                return curve;
            }
            if (!curve.ClosestPoint(end, out var t1)) return null;
            if (!curve.IsClosed && t0 >= t1) return null;
            return curve.Trim(t0, t1);
        }

        /// <summary>The Rhino surface of a face: B-splines as they are, elementary surfaces made large enough for the face's edges.</summary>
        private static Surface ToRhino(CoreFace face, Curve[] edgeCurves, double tolerance)
        {
            if (face.Surface is CoreNurbsSurface n)
            {
                var surface = RhinoNurbsSurface.Create(3, n.IsRational, n.DegreeU + 1, n.DegreeV + 1, n.CountU, n.CountV);
                for (int u = 0; u < n.CountU; u++)
                    for (int v = 0; v < n.CountV; v++)
                        surface.Points.SetPoint(u, v, ToPoint(n.ControlPoint(u, v)), n.Weight(u, v));
                for (int i = 0; i < surface.KnotsU.Count; i++) surface.KnotsU[i] = n.KnotsU[i + 1];
                for (int i = 0; i < surface.KnotsV.Count; i++) surface.KnotsV[i] = n.KnotsV[i + 1];
                return surface.IsValid ? surface : null;
            }

            // The face's extent, from points along its edges.
            var points = face.Loops.SelectMany(l => l).Select(o => edgeCurves[o.Edge]).Distinct()
                .SelectMany(c => Enumerable.Range(0, 17).Select(i => c.PointAt(c.Domain.ParameterAt(i / 16.0)))).ToList();
            return ToRhino((ElementarySurface)face.Surface, points, tolerance);
        }

        /// <summary>
        /// The Rhino surface of an elementary surface (in the units of <paramref name="points"/>): a plane or cylinder just large enough for
        /// the points, padded by 5 %; a whole sphere or torus.
        /// </summary>
        internal static Surface ToRhino(ElementarySurface e, IReadOnlyList<Point3d> points, double tolerance)
        {
            var position = e.Position;
            var plane = new Plane(ToPoint(position.Origin), ToVector(position.X), ToVector(position.Y));
            var local = points.Select(p => { plane.RemapToPlaneSpace(p, out var q); return q; }).ToList();
            double minX = local.Min(p => p.X), maxX = local.Max(p => p.X), minY = local.Min(p => p.Y), maxY = local.Max(p => p.Y);
            double minZ = local.Min(p => p.Z), maxZ = local.Max(p => p.Z);
            var size = Math.Max(Math.Max(maxX - minX, maxY - minY), Math.Max(maxZ - minZ, e.Radius));
            var pad = 0.05 * size + 10 * tolerance;
            switch (e.Kind)
            {
                case ElementarySurfaceKind.Plane:
                    return new PlaneSurface(plane, new Interval(minX - pad, maxX + pad), new Interval(minY - pad, maxY + pad));
                case ElementarySurfaceKind.Cylinder:
                    {
                        var cylinder = new Cylinder(new Circle(plane, e.Radius)) { Height1 = minZ - pad, Height2 = maxZ + pad };
                        return cylinder.ToRevSurface();
                    }
                case ElementarySurfaceKind.Sphere:
                    return new Sphere(plane, e.Radius).ToRevSurface();
                default:
                    return new Torus(plane, e.Radius, e.MinorRadius).ToRevSurface();
            }
        }

        private static Vector3d ToVector(double[] v) => new Vector3d(v[0], v[1], v[2]);
    }
}
