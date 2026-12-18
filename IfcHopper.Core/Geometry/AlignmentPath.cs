using System;
using System.Collections.Generic;
using System.Linq;
using IfcHopper.Core.Model;

namespace IfcHopper.Core.Geometry
{
    /// <summary>The line of an alignment in world coordinates. All lengths are in metres; distances are measured along the horizontal curve.</summary>
    public sealed class AlignmentPath
    {
        private readonly AlignmentCurve _curve, _upright;
        private readonly double _toMetres;
        private readonly Placement _world;
        private readonly Affine _toWorld;

        /// <summary>Length of the horizontal curve.</summary>
        public double Length => _curve.Length * _toMetres;

        /// <summary>True when the line includes cant: the height of the track centre, and the tilt of the frames.</summary>
        public bool HasCant => _curve.HasCant;

        /// <summary>The horizontal curve only, in the XY plane of the alignment's placement. Distances along are the same.</summary>
        public AlignmentPath Plan => new AlignmentPath(_curve.Plan, _toMetres, _world);

        /// <summary>The same line for another world placement of the alignment.</summary>
        internal AlignmentPath In(Placement world) => new AlignmentPath(_curve, _toMetres, world);

        /// <param name="curve">Curve in the coordinate system of the alignment.</param>
        /// <param name="toMetres">Length of the curve's unit in metres.</param>
        /// <param name="world">World placement of the alignment, in metres.</param>
        internal AlignmentPath(AlignmentCurve curve, double toMetres, Placement world)
        {
            _curve = curve;
            _upright = curve.HasCant ? curve.WithCant(null) : curve;
            _toMetres = toMetres;
            _world = world;
            _toWorld = world.ToAffine();
        }

        /// <summary>
        /// Frame at a distance along: X along the horizontal tangent, Y to the left, Z up, tilted around X by the cant.
        /// Beyond the ends the line continues along its end tangents.
        /// </summary>
        /// <param name="distance">Distance along the horizontal curve.</param>
        /// <param name="lateral">Horizontal offset, positive to the left.</param>
        /// <param name="vertical">Vertical offset, positive upwards.</param>
        /// <param name="cant">False for the frame without cant: upright, at the height of the vertical layout.</param>
        public Placement PlacementAt(double distance, double lateral = 0, double vertical = 0, bool cant = true)
        {
            var (point, angle, tilt) = (cant ? _curve : _upright).At(distance / _toMetres);
            var axes = AlignmentCurve.Axes(angle, tilt);
            // The offsets are horizontal and vertical, also when cant tilts the axes.
            point[0] -= lateral / _toMetres * Math.Sin(angle);
            point[1] += lateral / _toMetres * Math.Cos(angle);
            point[2] += vertical / _toMetres;
            return new Placement(ToWorld(point), _toWorld.ApplyVector(axes.X), _toWorld.ApplyVector(axes.Z));
        }

        /// <summary>
        /// The line as connected lines, arcs and splines, in order. Lines and arcs are exact. Splines, used for transition curves, for curves with a
        /// gradient and for changing cant, have continuous curvature and deviate less than <paramref name="tolerance"/> from the line.
        /// </summary>
        public IReadOnlyList<PathSegment> Segments(double tolerance) =>
            _curve.Segments(tolerance / _toMetres).Select(s => new PathSegment(s.Kind, s.StartDistance * _toMetres, s.EndDistance * _toMetres,
                s.Points.Select(ToWorld).ToList(), s.Degree, s.Knots.Select(k => k * _toMetres).ToList())).ToList();

        /// <summary>
        /// Distances from 0 to <see cref="Length"/>, sorted and including both ends and the ends of all segments, at which straight lines between
        /// the points of the line deviate less than <paramref name="tolerance"/> from it in plan, in height and by cant.
        /// </summary>
        /// <param name="tolerance">Largest deviation in metres; finite and positive.</param>
        /// <exception cref="ArgumentOutOfRangeException">The tolerance is not finite and positive.</exception>
        public IReadOnlyList<double> SampleDistances(double tolerance)
        {
            if (!(tolerance > 0) || double.IsInfinity(tolerance))
                throw new ArgumentOutOfRangeException(nameof(tolerance), "Tolerance must be finite and positive.");
            return _curve.Stations(0, _curve.Length, tolerance / _toMetres).Select(s => s * _toMetres).ToList();
        }

        private double[] ToWorld(double[] point) => _world.PointToWorld(new[] { point[0] * _toMetres, point[1] * _toMetres, point[2] * _toMetres });
    }

    /// <summary>Builds alignment curves from design parameters, in metres and in the coordinate system of the alignment.</summary>
    internal static class LayoutCurves
    {
        /// <exception cref="NotSupportedException">A segment type has no curve here yet.</exception>
        /// <exception cref="ArgumentException">A segment has contradictory or degenerate parameters.</exception>
        public static AlignmentCurve Build(HorizontalLayout horizontal, VerticalLayout vertical, CantLayout cant = null)
        {
            var cantCurve = cant == null || cant.Segments.Count == 0 ? null : new CantCurve(cant.Segments.Select(s => Cant(s, cant.RailHeadDistance)));
            return new AlignmentCurve(new Polycurve2D(horizontal.Segments.Select(s => Horizontal(s, cantCurve))),
                vertical == null || vertical.Segments.Count == 0 ? null : new Polycurve2D(vertical.Segments.Select(Vertical)), cantCurve);
        }

        internal static CurveSegment2D Horizontal(HorizontalSegment segment, CantCurve cant)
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
                case "CUBIC":
                    if (start == end)
                        return start == 0 ? Line(segment.Length, origin, segment.StartDirection) : Arc(segment.Length, 1 / start, origin, segment.StartDirection);
                    // y = x³·Δκ / (6·L), without curvature at x = 0; the segment starts where the clothoid it approximates has the start curvature.
                    var change = (end - start) / segment.Length;
                    return new CurveSegment2D(new PolynomialCurve(new[] { 0.0, 0 }, 0, new[] { 0.0, 1 }, new[] { 0, 0, 0, change / 6 }),
                        start / change, segment.Length, origin, segment.StartDirection);
                default:
                    var shape = TransitionShape.Of(segment.Type) ?? throw new NotSupportedException($"Horizontal segments of type {segment.Type} are not supported.");
                    return Transition(segment, shape, start, end, origin, segment.Type == "VIENNESEBEND" ? GravityTerm(segment, cant) : 0);
            }
        }

        /// <summary>
        /// Curvature changing from start to end by a shape. <paramref name="gravity"/> is 420·h·Δψ/L² of the Viennese bend, whose curvature also
        /// contains -gravity·ξ²·(1 - 4ξ + 5ξ² - 2ξ³).
        /// </summary>
        private static CurveSegment2D Transition(HorizontalSegment segment, TransitionShape shape, double start, double end, double[] origin, double gravity)
        {
            double length = segment.Length, change = end - start;
            double Heading(double s)
            {
                var x = s / length;
                return start * s + length * (change * shape.Integral(x) - gravity * x * x * x * (1.0 / 3 + x * (-1 + x * (1 - x / 3))));
            }
            double CurvatureAt(double s)
            {
                var x = s / length;
                return start + change * shape.Value(x) - gravity * x * x * (1 + x * (-4 + x * (5 - 2 * x)));
            }
            return new CurveSegment2D(new SpiralCurve(new[] { 0.0, 0 }, 0, Heading, CurvatureAt), 0, length, origin, segment.StartDirection);
        }

        /// <summary>The term by which the cant shifts a Viennese bend; 0 when the cant does not change.</summary>
        private static double GravityTerm(HorizontalSegment segment, CantCurve cant)
        {
            if (cant == null) throw new ArgumentException("A Viennese bend needs the cant layout.");
            // As in common practice, and allowed by the specification, the angle is taken as its sine: cant / rail head distance.
            var change = Math.Sin(cant.At(segment.StartDistance + segment.Length).Tilt) - Math.Sin(cant.At(segment.StartDistance).Tilt);
            if (Math.Abs(change) < 1e-12) return 0;
            if (!segment.GravityCenterLineHeight.HasValue) throw new ArgumentException("A Viennese bend needs the height of the gravity centre line.");
            return 420 * segment.GravityCenterLineHeight.Value * change / (segment.Length * segment.Length);
        }

        private static CantCurve.Segment Cant(CantSegment segment, double railHeadDistance)
        {
            if (!(railHeadDistance > 0)) throw new ArgumentException("The cant layout needs a rail head distance.");
            double Tilt(double cant) => Math.Abs(cant) < railHeadDistance ? Math.Asin(cant / railHeadDistance)
                : throw new ArgumentException("The cant is larger than the rail head distance.");
            double start = segment.StartRight - segment.StartLeft, end = segment.EndRight - segment.EndLeft;
            double startTilt = Tilt(start), startHeight = (segment.StartLeft + segment.StartRight) / 2;
            if (segment.Type == "CONSTANTCANT")
                return new CantCurve.Segment(segment.StartDistance, segment.Length, startHeight, startHeight, f => startTilt, x => x);
            var shape = TransitionShape.Of(segment.Type) ?? throw new NotSupportedException($"Cant segments of type {segment.Type} are not supported.");
            Tilt(end);
            return new CantCurve.Segment(segment.StartDistance, segment.Length, startHeight, (segment.EndLeft + segment.EndRight) / 2,
                f => Tilt(start + f * (end - start)), shape.Value);
        }

        internal static CurveSegment2D Vertical(VerticalSegment segment)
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
                    // The horizontal extent of an arc is R·(sin θ1 - sin θ0). Files differ in the sign of the radius, so the gradients give the direction.
                    double sine = Math.Sin(angle), endSine = Math.Sin(Math.Atan(segment.EndGradient));
                    if (segment.Radius.HasValue && segment.Radius != 0)
                        endSine = sine + (endSine == sine ? length / segment.Radius.Value : Math.Sign(endSine - sine) * length / Math.Abs(segment.Radius.Value));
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
