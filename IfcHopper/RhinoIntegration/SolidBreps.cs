using System;
using System.Collections.Generic;
using System.Linq;
using IfcHopper.Core.Model;
using Rhino.Geometry;

namespace IfcHopper
{
    /// <summary>
    /// Rhino Breps of Breps (<see cref="DocumentBreps"/>), cut bodies and extruded and revolved solids (open when uncapped), in document units: exact for plain solids and tapered extrusions (ruled faces between
    /// matching segments of the start and end profiles), lofted through sections every 15° for tapered revolutions.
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
            if (item is BrepGeometry boundary) return DocumentBreps.ToRhino(boundary, units);
            if (!(item is SweptAreaSolid solid)) return null;
            var tolerance = Math.Max(units.FromMetres(units.ToleranceMetres), 1e-6);
            List<Brep> faces;
            switch (solid)
            {
                case ExtrudedAreaSolidTapered t: faces = TaperedExtrusion(t, units, tolerance); break;
                case ExtrudedAreaSolid e: faces = Extrusion(e, units, tolerance); break;
                case RevolvedAreaSolidTapered t: faces = TaperedRevolution(t, units, tolerance); break;
                case RevolvedAreaSolid r: faces = Revolution(r, units, tolerance); break;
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
            Brep BrepOf(BodyItem item) => item is MeshGeometry mesh ? Brep.CreateFromMesh(DocumentGeometry.ToRhino(mesh, units), true) : Of(item, units);
            var body = BrepOf(cut.Body);
            var cuts = cut.Cuts.Select(BrepOf).ToList();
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
