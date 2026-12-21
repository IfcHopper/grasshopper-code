using System;
using System.Collections.Generic;
using System.Linq;
using IfcHopper.Core.Geometry;
using Rhino.Geometry;

namespace IfcHopper
{
    /// <summary>Converts the line of an alignment to a Rhino polycurve of lines, arcs and NURBS curves.</summary>
    internal static class PathCurves
    {
        /// <summary>The line in document units, within the document tolerance.</summary>
        public static PolyCurve ToRhino(AlignmentPath path, DocumentUnits units)
        {
            var result = new PolyCurve();
            foreach (var (segment, curve) in Segments(path, units))
                if (!result.AppendSegment(curve)) throw new InvalidOperationException($"The alignment curve cannot be built at {segment.StartDistance} m.");
            return result;
        }

        /// <summary>
        /// Each segment of the line in document units, within the document tolerance, with its curve. Parameters follow the distance along the
        /// alignment in document units, as far as the type of curve allows.
        /// </summary>
        public static IEnumerable<(PathSegment Segment, Curve Curve)> Segments(AlignmentPath path, DocumentUnits units)
        {
            foreach (var segment in path.Segments(units.ToleranceMetres))
            {
                var curve = ToRhino(segment, units);
                if (segment.EndDistance > segment.StartDistance)
                    curve.Domain = new Interval(units.FromMetres(segment.StartDistance), units.FromMetres(segment.EndDistance));
                yield return (segment, curve);
            }
        }

        private static Curve ToRhino(PathSegment segment, DocumentUnits units)
        {
            var points = segment.Points.Select(p => new Point3d(units.FromMetres(p[0]), units.FromMetres(p[1]), units.FromMetres(p[2]))).ToArray();
            switch (segment.Kind)
            {
                case PathSegmentKind.Line:
                    return new LineCurve(points[0], points[1]);
                case PathSegmentKind.Arc:
                    var arc = new Arc(points[0], points[1], points[2]);
                    // Too short for its radius to differ from a line.
                    return arc.IsValid ? (Curve)new ArcCurve(arc) : new LineCurve(points[0], points[2]);
                default:
                    var spline = new NurbsCurve(3, false, segment.Degree + 1, points.Length);
                    for (int i = 0; i < points.Length; i++) spline.Points.SetPoint(i, points[i]);
                    for (int i = 0; i < segment.Knots.Count; i++) spline.Knots[i] = units.FromMetres(segment.Knots[i]);
                    return spline;
            }
        }
    }
}
