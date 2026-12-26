using System;
using System.Collections.Generic;
using System.Linq;
using IfcHopper.Core.Geometry;
using IfcHopper.Core.Model;
using Rhino.Geometry;

namespace IfcHopper
{
    /// <summary>
    /// Converts between Rhino curves in document units and Core profile curves (metres, in the XY plane of the profile): lines and
    /// polylines, circular arcs, whole ellipses and NURBS. Exact both ways; elliptical arcs come back from Core as NURBS.
    /// </summary>
    internal static class ProfileCurves
    {
        /// <summary>A Core curve of <paramref name="curve"/>, in the coordinates of <paramref name="plane"/>.</summary>
        /// <param name="tolerance">Document tolerance in document units, for telling whether a curve lies in the plane and is a line, arc or ellipse.</param>
        /// <exception cref="ArgumentException">The curve does not lie in the plane.</exception>
        public static CompositeCurve ToCore(Curve curve, Plane plane, DocumentUnits units, double tolerance)
        {
            var local = curve.DuplicateCurve();
            local.Transform(Transform.ChangeBasis(Plane.WorldXY, plane));
            if (!local.IsInPlane(Plane.WorldXY, tolerance)) throw new ArgumentException("The curve does not lie in the profile plane.");

            var segments = new List<CurveSegment>();
            foreach (var part in Parts(local)) segments.Add(Segment(part, units.MetresPerUnit, tolerance, flat: true));
            return new CompositeCurve(segments);
        }

        /// <summary>A Core curve of a curve in 3D (a directrix), in world coordinates and metres; exact as for profile curves.</summary>
        /// <param name="tolerance">Document tolerance in document units, for telling whether a curve is a line, arc or ellipse.</param>
        public static CompositeCurve ToCore3D(Curve curve, DocumentUnits units, double tolerance) =>
            new CompositeCurve(Parts(curve).Select(part => Segment(part, units.MetresPerUnit, tolerance, flat: false)).ToList());

        /// <summary>The segments of a polycurve, nested ones included; other curves are one segment.</summary>
        private static IEnumerable<Curve> Parts(Curve curve) =>
            curve is PolyCurve poly ? poly.Explode().SelectMany(Parts) : new[] { curve };

        /// <param name="flat">True for a curve in the XY plane (a profile curve): Z is dropped.</param>
        private static CurveSegment Segment(Curve curve, double scale, double tolerance, bool flat)
        {
            double[] P(Point3d p) => new[] { p.X * scale, p.Y * scale, flat ? 0.0 : p.Z * scale };
            if (curve.TryGetPolyline(out var polyline)) return new PolylineSegment(polyline.Select(P));
            if (flat && curve.TryGetArc(Plane.WorldXY, out var arc, tolerance) || curve.TryGetArc(out arc, tolerance))
            {
                var segment = ToSegment(arc, scale, flat);
                // The arc's own direction may run against the curve's.
                return Distance(segment.StartPoint, P(curve.PointAtStart)) <= tolerance * scale ? segment : segment.Reversed();
            }
            if (curve.IsClosed && curve.TryGetEllipse(out var ellipse, tolerance))
            {
                var e = ellipse.Plane;
                return new ArcSegment(new Affine(P(e.Origin), V(e.XAxis), V(e.YAxis), V(e.ZAxis)), ellipse.Radius1 * scale, ellipse.Radius2 * scale, 0,
                    e.ZAxis.Z > 0 ? 2 * Math.PI : -2 * Math.PI);
            }

            var nurbs = curve.ToNurbsCurve();
            var points = nurbs.Points.Select(c => P(c.Location)).ToList();
            var weights = nurbs.IsRational ? nurbs.Points.Select(c => c.Weight).ToList() : null;
            // Rhino lists two knots fewer than the complete vector; repeating the end knots completes it without changing the curve.
            // Indexed, not enumerated: the knot list's enumerator throws "Index must be less than the number of knots" in Rhino 8 (seen on 8.38).
            var rhinoKnots = Enumerable.Range(0, nurbs.Knots.Count).Select(i => nurbs.Knots[i]).ToList();
            var knots = new[] { rhinoKnots[0] }.Concat(rhinoKnots).Concat(new[] { rhinoKnots[rhinoKnots.Count - 1] });
            return new NurbsSegment(nurbs.Degree, points, knots, weights);
        }

        private static double[] V(Vector3d v) => new[] { v.X, v.Y, v.Z };

        private static double Distance(double[] a, double[] b) => Math.Sqrt((a[0] - b[0]) * (a[0] - b[0]) + (a[1] - b[1]) * (a[1] - b[1]) + (a[2] - b[2]) * (a[2] - b[2]));

        private static Plane Rotated(Plane plane, double angle)
        {
            plane.Rotate(angle, plane.ZAxis);
            return plane;
        }

        private static ArcSegment ToSegment(Arc arc, double scale, bool flat)
        {
            var p = arc.Plane;
            return new ArcSegment(new Affine(new[] { p.OriginX * scale, p.OriginY * scale, flat ? 0.0 : p.OriginZ * scale }, V(p.XAxis), V(p.YAxis), V(p.ZAxis)),
                arc.Radius * scale, arc.Radius * scale, arc.AngleDomain.T0, arc.AngleDomain.Length);
        }

        /// <summary>The Rhino curve of a Core curve: a polycurve of its segments, or the single segment; in world XY, document units.</summary>
        public static Curve ToRhino(CompositeCurve curve, DocumentUnits units)
        {
            var scale = 1 / units.MetresPerUnit;
            var parts = curve.Segments.Select(s => ToRhino(s, scale)).ToList();
            if (parts.Count == 1) return parts[0];
            var poly = new PolyCurve();
            foreach (var part in parts)
            {
                // Core bridges gaps between segments with lines; so does the polycurve.
                if (poly.SegmentCount > 0 && poly.PointAtEnd.DistanceTo(part.PointAtStart) > 1e-9 * scale) poly.Append(new Line(poly.PointAtEnd, part.PointAtStart));
                poly.Append(part);
            }
            return poly;
        }

        private static Curve ToRhino(CurveSegment segment, double scale)
        {
            Point3d P(double[] p) => new Point3d(p[0] * scale, p[1] * scale, p[2] * scale);
            switch (segment)
            {
                case PolylineSegment polyline:
                    return new PolylineCurve(polyline.Vertices.Select(P));
                case ArcSegment arc when Math.Abs(arc.SemiAxis1 - arc.SemiAxis2) <= 1e-12 * arc.SemiAxis1:
                    {
                        var x = arc.Position.X;
                        var y = arc.Position.Y;
                        double start = arc.StartAngle, sweep = arc.Sweep;
                        // Rhino arcs run counterclockwise about their plane: a clockwise arc runs counterclockwise about the flipped plane.
                        if (sweep < 0)
                        {
                            y = y.Select(c => -c).ToArray();
                            start = -start;
                            sweep = -sweep;
                        }
                        var plane = new Plane(P(arc.Position.Origin), new Vector3d(x[0], x[1], x[2]), new Vector3d(y[0], y[1], y[2]));
                        var radius = arc.SemiAxis1 * scale;
                        return sweep >= 2 * Math.PI - 1e-12 ? (Curve)new ArcCurve(new Circle(plane, radius)) : new ArcCurve(new Arc(Rotated(plane, start), radius, sweep));
                    }
                case ArcSegment ellipse:
                    return ToRhino(ellipse.ToNurbs(), scale);
                case NurbsSegment nurbs:
                    {
                        var count = nurbs.ControlPoints.Count;
                        var result = new NurbsCurve(3, nurbs.IsRational, nurbs.Degree + 1, count);
                        for (int i = 0; i < count; i++) result.Points.SetPoint(i, P(nurbs.ControlPoints[i]), nurbs.Weights?[i] ?? 1);
                        for (int i = 0; i < result.Knots.Count; i++) result.Knots[i] = nurbs.Knots[i + 1];
                        return result;
                    }
                default:
                    throw new NotSupportedException(segment.GetType().Name);
            }
        }

        /// <summary>The curves of a profile in world XY, document units.</summary>
        public static List<Curve> Of(Profile profile, DocumentUnits units) => profile.Curves().Select(c => ToRhino(c, units)).ToList();
    }
}
