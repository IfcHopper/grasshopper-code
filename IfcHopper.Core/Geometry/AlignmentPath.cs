using System;
using System.Collections.Generic;
using System.Linq;
using IfcHopper.Core.Model;

namespace IfcHopper.Core.Geometry
{
    /// <summary>The line of an alignment in world coordinates. All lengths are in metres; distances are measured along the horizontal curve.</summary>
    public sealed class AlignmentPath
    {
        private readonly AlignmentCurve _curve;
        private readonly double _toMetres;
        private readonly Placement _world;
        private readonly Affine _toWorld;

        /// <summary>Length of the horizontal curve.</summary>
        public double Length => _curve.Length * _toMetres;

        /// <summary>True when the alignment has cant, which is not applied to this line.</summary>
        public bool CantIgnored { get; }

        /// <param name="curve">Curve in the coordinate system of the alignment.</param>
        /// <param name="toMetres">Length of the curve's unit in metres.</param>
        /// <param name="world">World placement of the alignment, in metres.</param>
        /// <param name="cantIgnored">Whether the source includes cant.</param>
        internal AlignmentPath(AlignmentCurve curve, double toMetres, Placement world, bool cantIgnored)
        {
            _curve = curve;
            _toMetres = toMetres;
            _world = world;
            _toWorld = world.ToAffine();
            CantIgnored = cantIgnored;
        }

        /// <summary>
        /// Frame at a distance along: X along the horizontal tangent, Y to the left, Z up. Beyond the ends the line continues along its end tangents.
        /// </summary>
        public Placement PlacementAt(double distance)
        {
            var (point, angle) = _curve.At(distance / _toMetres);
            return new Placement(ToWorld(point), _toWorld.ApplyVector(new[] { Math.Cos(angle), Math.Sin(angle), 0 }), _world.ZAxis);
        }

        /// <summary>Points along the line, including both ends and all segment ends, whose chords deviate less than <paramref name="tolerance"/>.</summary>
        public IReadOnlyList<double[]> Sample(double tolerance) =>
            // Stations bound the deviation in plan and in height separately; both can occur at the same place.
            _curve.Stations(0, _curve.Length, tolerance / Math.Sqrt(2) / _toMetres).Select(s => ToWorld(_curve.At(s).Point)).ToList();

        private double[] ToWorld(double[] point) => _world.PointToWorld(new[] { point[0] * _toMetres, point[1] * _toMetres, point[2] * _toMetres });
    }

    /// <summary>Builds alignment curves from design parameters, in metres and in the coordinate system of the alignment.</summary>
    internal static class LayoutCurves
    {
        /// <exception cref="NotSupportedException">A segment type has no curve here yet.</exception>
        /// <exception cref="ArgumentException">A segment has contradictory or degenerate parameters.</exception>
        public static AlignmentCurve Build(HorizontalLayout horizontal, VerticalLayout vertical) =>
            new AlignmentCurve(new Polycurve2D(horizontal.Segments.Select(Horizontal)),
                vertical == null || vertical.Segments.Count == 0 ? null : new Polycurve2D(vertical.Segments.Select(Vertical)));

        private static CurveSegment2D Horizontal(HorizontalSegment segment)
        {
            double start = Curvature(segment.StartRadius), end = Curvature(segment.EndRadius);
            var origin = new[] { segment.StartX, segment.StartY };
            switch (segment.Type)
            {
                case "LINE":
                    return Line(segment.Length, origin, segment.StartDirection);
                case "CIRCULARARC":
                    if (start == 0) throw new ArgumentException("A circular arc needs a radius.");
                    return Arc(segment.Length, 1 / start, origin, segment.StartDirection);
                case "CLOTHOID":
                    // Without a change in curvature the clothoid constant is infinite: the segment is an arc or a line.
                    if (start == end)
                        return start == 0 ? Line(segment.Length, origin, segment.StartDirection) : Arc(segment.Length, 1 / start, origin, segment.StartDirection);
                    // Curvature is u / (A·|A|) at u, so the segment starts where that equals the start curvature.
                    var square = segment.Length / (end - start);
                    return new CurveSegment2D(new ClothoidCurve(new[] { 0.0, 0 }, 0, Math.Sign(square) * Math.Sqrt(Math.Abs(square))),
                        start * square, segment.Length, origin, segment.StartDirection);
                default:
                    throw new NotSupportedException($"Horizontal segments of type {segment.Type} are not supported.");
            }
        }

        private static CurveSegment2D Vertical(VerticalSegment segment)
        {
            var origin = new[] { segment.StartDistance, segment.StartHeight };
            double length = segment.Length, angle = Math.Atan(segment.StartGradient);
            switch (segment.Type)
            {
                case "CONSTANTGRADIENT":
                    return Line(length / Math.Cos(angle), origin, angle);
                case "PARABOLICARC":
                    var parabola = new PolynomialCurve(new[] { 0.0, 0 }, 0, new[] { 0.0, 1 },
                        new[] { 0, segment.StartGradient, (segment.EndGradient - segment.StartGradient) / (2 * length) });
                    return new CurveSegment2D(parabola, 0, parabola.ArcLength(length), origin, angle);
                case "CIRCULARARC":
                    // The horizontal extent of an arc is R·(sin θ1 - sin θ0).
                    var sine = Math.Sin(angle);
                    var endSine = segment.Radius.HasValue && segment.Radius != 0 ? sine + length / segment.Radius.Value : Math.Sin(Math.Atan(segment.EndGradient));
                    if (Math.Abs(endSine) >= 1) throw new ArgumentException("The radius of a vertical arc is too small for its length.");
                    if (endSine == sine) return Line(length / Math.Cos(angle), origin, angle);
                    var radius = length / (endSine - sine);
                    return Arc(radius * (Math.Asin(endSine) - angle), radius, origin, angle);
                default:
                    throw new NotSupportedException($"Vertical segments of type {segment.Type} are not supported.");
            }
        }

        private static double Curvature(double radius) => radius == 0 || double.IsInfinity(radius) ? 0 : 1 / radius;

        private static CurveSegment2D Line(double length, double[] origin, double angle) =>
            new CurveSegment2D(new LineCurve(new[] { 0.0, 0 }, 0), 0, length, origin, angle);

        /// <summary>Arc turning left for a positive radius; right turns run backwards along the counter-clockwise circle.</summary>
        private static CurveSegment2D Arc(double length, double radius, double[] origin, double angle) =>
            new CurveSegment2D(new CircleCurve(new[] { 0.0, 0 }, 0, Math.Abs(radius)), 0, radius > 0 ? length : -length, origin, angle);
    }
}
