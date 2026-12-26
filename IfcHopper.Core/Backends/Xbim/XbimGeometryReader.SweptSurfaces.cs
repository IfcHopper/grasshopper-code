using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using IfcHopper.Core.Geometry;
using IfcHopper.Core.Model;
using Xbim.Ifc4.Interfaces;
using static IfcHopper.Core.Geometry.Vector3;

namespace IfcHopper.Core.Backends.Xbim
{
    internal partial class XbimGeometryReader
    {
        /// <summary>
        /// The face surface of a surface of linear extrusion or of revolution as the same surface in B-spline form, in file units: its swept
        /// curve (the curve of an arbitrary open or closed profile) as one B-spline, extruded along ExtrudedDirection times Depth, or turned
        /// all the way round AxisPosition as a rational quadratic circle. The curve lies in the XY plane of Position; ExtrudedDirection and
        /// AxisPosition are read in the coordinates of Position, as for the surfaces read as uncapped sweeps (<see cref="Solid"/>).
        /// </summary>
        /// <remarks>
        /// The parameters are those of ISO 10303-42, which give the surface normal that a face's SameSense refers to: for a linear extrusion
        /// U along the curve and V along the extrusion; for a revolution U the angle, turning right-handed about the axis, and V along the
        /// curve.
        /// </remarks>
        /// <exception cref="NotSupportedException">The profile is not an arbitrary profile, or its curve's pieces cannot be joined into one B-spline.</exception>
        private NurbsSurface SweptSurface(IIfcSweptSurface surface)
        {
            var at = surface.Position != null ? Axis(surface.Position) : Affine.Identity;
            IIfcCurve curve;
            switch (surface.SweptCurve)
            {
                case IIfcArbitraryClosedProfileDef closed when !(closed is IIfcArbitraryProfileDefWithVoids withVoids && withVoids.InnerCurves.Any()):
                    curve = closed.OuterCurve;
                    break;
                case IIfcArbitraryOpenProfileDef open when open.ExpressType.Name == "IfcArbitraryOpenProfileDef":
                    curve = open.Curve;
                    break;
                default:
                    throw new NotSupportedException($"a swept surface of an {surface.SweptCurve?.ExpressType.Name ?? "absent profile"}");
            }
            var spline = Joined(ClosedCurve(curve).Segments.Select(ToNurbs).ToList());
            var points = spline.ControlPoints;
            var weights = spline.Weights?.ToList() ?? Enumerable.Repeat(1.0, points.Count).ToList();

            switch (surface)
            {
                case IIfcSurfaceOfLinearExtrusion linear:
                    {
                        var depth = Double(linear.Depth);
                        var offset = Scale(Normalize(Direction(linear.ExtrudedDirection ?? throw new InvalidDataException("A surface of linear extrusion has no direction."))), depth);
                        var rows = points.Select(p => new[] { at.Apply(p), at.Apply(Add(p, offset)) });
                        return new NurbsSurface(spline.Degree, 1, rows, spline.Knots, new[] { 0.0, 0, 1, 1 }, weights.Select(w => new[] { w, w }));
                    }
                case IIfcSurfaceOfRevolution revolution:
                    {
                        var axis = revolution.AxisPosition ?? throw new InvalidDataException("A surface of revolution has no axis.");
                        var origin = Point(axis.Location);
                        var direction = Normalize(axis.Axis != null ? Direction(axis.Axis) : new[] { 0.0, 0, 1 });
                        var circle = new ArcSegment(Affine.Identity, 1, 1, 0, 2 * Math.PI).ToNurbs();
                        var circlePoints = circle.ControlPoints;
                        var circleWeights = circle.Weights;
                        // Each curve control point turned round the axis: its circle's control points, one row per angle (U).
                        var turned = new List<double[][]>();
                        foreach (var p in points)
                        {
                            var centre = Add(origin, Scale(direction, Dot(Subtract(p, origin), direction)));
                            var radial = Subtract(p, centre);
                            var radius = Math.Sqrt(Dot(radial, radial));
                            var x = radius > 1e-12 ? Scale(radial, 1 / radius) : Perpendicular(direction);
                            var y = Cross(direction, x);
                            turned.Add(circlePoints.Select(c => at.Apply(Add(centre, Add(Scale(x, radius * c[0]), Scale(y, radius * c[1]))))).ToArray());
                        }
                        var rows = Enumerable.Range(0, circlePoints.Count).Select(j => turned.Select(column => column[j]));
                        return new NurbsSurface(2, spline.Degree, rows, circle.Knots, spline.Knots,
                            circleWeights.Select(c => weights.Select(w => w * c)));
                    }
                default:
                    throw Unsupported(surface);
            }
        }

        /// <summary>A unit vector perpendicular to <paramref name="direction"/>.</summary>
        private static double[] Perpendicular(double[] direction)
        {
            var other = Math.Abs(direction[0]) < 0.9 ? new[] { 1.0, 0, 0 } : new[] { 0.0, 1, 0 };
            return Normalize(Cross(direction, other));
        }

        /// <summary>A curve piece as a clamped B-spline: a polyline of degree 1, an arc as rational quadratic, a B-spline as it is.</summary>
        private static NurbsSegment ToNurbs(CurveSegment segment)
        {
            switch (segment)
            {
                case PolylineSegment line: return Polyline(line.Vertices);
                case ArcSegment arc: return arc.ToNurbs();
                case NurbsSegment nurbs: return nurbs;
                default: throw new NotSupportedException(segment.GetType().Name);
            }
        }

        /// <summary>
        /// Clamped B-splines that meet end to end joined into one, of the highest degree among them. Pieces of degree 1 are raised to that
        /// degree exactly (each span as a Bézier with evenly spaced points); other pieces must have it already.
        /// </summary>
        /// <exception cref="NotSupportedException">A piece of degree 2 or more has a lower degree than another, or a piece is not clamped.</exception>
        /// <exception cref="InvalidDataException">The pieces do not meet.</exception>
        private static NurbsSegment Joined(IReadOnlyList<NurbsSegment> pieces)
        {
            if (pieces.Count == 1) return pieces[0];
            var degree = pieces.Max(p => p.Degree);
            var raised = pieces.Select(p => p.Degree == degree ? p : p.Degree == 1 ? Raised(p, degree)
                : throw new NotSupportedException($"a swept curve joining B-splines of degree {p.Degree} and {degree}")).ToList();
            var rational = raised.Any(p => p.IsRational);

            var points = new List<double[]>();
            var weights = new List<double>();
            var knots = new List<double>();
            foreach (var piece in raised)
            {
                var k = piece.Knots;
                var p = piece.ControlPoints;
                var w = piece.Weights?.ToList() ?? Enumerable.Repeat(1.0, p.Count).ToList();
                if (Enumerable.Range(0, degree + 1).Any(i => k[i] != k[0] || k[k.Count - 1 - i] != k[k.Count - 1]))
                    throw new NotSupportedException("a swept curve with an unclamped B-spline");
                if (points.Count == 0)
                {
                    points.AddRange(p);
                    weights.AddRange(w);
                    knots.AddRange(k.Take(k.Count - 1));
                    continue;
                }
                if (Distance(points[points.Count - 1], p[0]) > 1e-6 * (1 + Math.Sqrt(Dot(p[0], p[0]))))
                    throw new InvalidDataException("The pieces of a swept curve do not meet.");
                // The next piece starts where this one ends: shift its knots, and scale its weights to agree at the shared point.
                var shift = knots[knots.Count - 1] - k[0];
                var scale = weights[weights.Count - 1] / w[0];
                points.AddRange(p.Skip(1));
                weights.AddRange(w.Skip(1).Select(x => x * scale));
                knots.AddRange(k.Skip(degree + 1).Take(k.Count - degree - 2).Select(x => x + shift));
            }
            knots.Add(knots[knots.Count - 1]);
            return new NurbsSegment(degree, points, knots, rational ? weights : null);
        }

        /// <summary>A clamped polyline B-spline of degree 1 as the same polyline of <paramref name="degree"/>: each span a Bézier of evenly spaced points.</summary>
        private static NurbsSegment Raised(NurbsSegment line, int degree)
        {
            var corners = line.ControlPoints;
            var points = new List<double[]> { corners[0] };
            var knots = Enumerable.Repeat(0.0, degree + 1).ToList();
            for (int span = 1; span < corners.Count; span++)
            {
                for (int i = 1; i <= degree; i++)
                {
                    var f = (double)i / degree;
                    points.Add(Add(corners[span - 1], Scale(Subtract(corners[span], corners[span - 1]), f)));
                }
                knots.AddRange(Enumerable.Repeat((double)span, span == corners.Count - 1 ? degree + 1 : degree));
            }
            return new NurbsSegment(degree, points, knots);
        }
    }
}
