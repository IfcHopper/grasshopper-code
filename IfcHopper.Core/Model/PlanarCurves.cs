using System;
using System.Collections.Generic;
using System.Linq;
using IfcHopper.Core.Geometry;

namespace IfcHopper.Core.Model
{
    /// <summary>Checks whether curves lie in the XY plane of a placement, as Axis curves written as Curve2D and footprints must.</summary>
    public static class PlanarCurves
    {
        /// <summary>Largest distance from the XY plane, in metres, of a curve that counts as lying in it.</summary>
        public const double Tolerance = 1e-6;

        /// <summary>True when the curve lies in the XY plane of <paramref name="placement"/>, within <see cref="Tolerance"/>.</summary>
        /// <param name="curve">The curve in world coordinates, metres.</param>
        /// <param name="placement">The placement whose XY plane is meant.</param>
        public static bool InXYPlane(CompositeCurve curve, Placement placement)
        {
            if (curve == null) throw new ArgumentNullException(nameof(curve));
            if (placement == null) throw new ArgumentNullException(nameof(placement));
            return Flattened(curve.Transform(placement.ToAffine().Inverse())) != null;
        }

        /// <summary>
        /// The curve with Z set to 0 when it lies in the XY plane within <see cref="Tolerance"/>, so that writers that need Z = 0 exactly
        /// take it; null when it does not lie in the plane.
        /// </summary>
        /// <param name="local">The curve in the coordinates of the plane, metres.</param>
        internal static CompositeCurve Flattened(CompositeCurve local)
        {
            var segments = new List<CurveSegment>();
            foreach (var segment in local.Segments)
            {
                var flat = Flattened(segment);
                if (flat == null) return null;
                segments.Add(flat);
            }
            return new CompositeCurve(segments);
        }

        private static CurveSegment Flattened(CurveSegment segment)
        {
            bool Near(IEnumerable<double[]> points) => points.All(p => Math.Abs(p[2]) <= Tolerance);
            double[] Flat(double[] p) => p == null ? null : new[] { p[0], p[1], 0.0 };
            switch (segment)
            {
                case PolylineSegment line:
                    var vertices = line.Vertices;
                    return Near(vertices) ? new PolylineSegment(vertices.Select(Flat)) : null;
                case NurbsSegment nurbs:
                    var control = nurbs.ControlPoints;
                    return Near(control) ? new NurbsSegment(nurbs.Degree, control.Select(Flat), nurbs.Knots, nurbs.Weights) : null;
                case ArcSegment arc:
                    var position = arc.Position;
                    var z = position.Z;
                    // The arc's plane must be the XY plane: centre on it and normal along ±Z.
                    // A tilt moves the arc out of the plane by up to its radius times the horizontal part of the normal.
                    if (Math.Abs(position.Origin[2]) > Tolerance || Math.Sqrt(z[0] * z[0] + z[1] * z[1]) * Math.Max(arc.SemiAxis1, arc.SemiAxis2) > Tolerance) return null;
                    var x = Vector3.Normalize(new[] { position.X[0], position.X[1], 0.0 });
                    var normal = new[] { 0.0, 0.0, Math.Sign(z[2]) };
                    var flatPosition = new Affine(Flat(position.Origin), x, Vector3.Cross(normal, x), normal);
                    return new ArcSegment(flatPosition, arc.SemiAxis1, arc.SemiAxis2, arc.StartAngle, arc.Sweep, Flat(arc.StartPoint), Flat(arc.EndPoint));
                default:
                    return null;
            }
        }
    }
}
