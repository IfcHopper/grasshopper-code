using System;
using System.Collections.Generic;
using System.Linq;
using IfcHopper.Core.Geometry;
using static IfcHopper.Core.Geometry.Vector3;

namespace IfcHopper.Core.Model
{
    /// <summary>Part of a <see cref="CompositeCurve"/>. Segments are immutable.</summary>
    public abstract class CurveSegment
    {
        private protected CurveSegment() { }

        /// <summary>A copy of the first point.</summary>
        public abstract double[] StartPoint { get; }

        /// <summary>A copy of the last point.</summary>
        public abstract double[] EndPoint { get; }

        /// <summary>The same segment run from its end to its start.</summary>
        public abstract CurveSegment Reversed();

        /// <summary>Points from start to end; arcs are divided as <see cref="ProfileOutlines.CircleSegments"/> says.</summary>
        internal abstract List<double[]> Points();

        /// <summary>The segment moved by <paramref name="transform"/>, which must be rigid and not mirror (arcs keep their shape).</summary>
        internal abstract CurveSegment Transform(Affine transform);

        private protected static double[] CheckedPoint(double[] point, string parameter)
        {
            if (point == null || point.Length != 3 || point.Any(c => double.IsNaN(c) || double.IsInfinity(c)))
                throw new ArgumentException("Points need 3 finite coordinates.", parameter);
            return (double[])point.Clone();
        }
    }

    /// <summary>Straight lines through two or more points (IfcPolyline, IfcLineIndex, a trimmed IfcLine).</summary>
    public sealed class PolylineSegment : CurveSegment
    {
        private readonly double[][] _points;

        /// <summary>Creates a polyline through copies of <paramref name="points"/>, with 3 coordinates each.</summary>
        /// <exception cref="ArgumentException">Fewer than two points, or a point without 3 finite coordinates.</exception>
        public PolylineSegment(IEnumerable<double[]> points)
        {
            _points = (points ?? throw new ArgumentNullException(nameof(points))).Select(p => CheckedPoint(p, nameof(points))).ToArray();
            if (_points.Length < 2) throw new ArgumentException("A polyline needs at least two points.", nameof(points));
        }

        /// <summary>Copies of the points.</summary>
        public IReadOnlyList<double[]> Vertices => _points.Select(p => (double[])p.Clone()).ToList();

        /// <inheritdoc />
        public override double[] StartPoint => (double[])_points[0].Clone();

        /// <inheritdoc />
        public override double[] EndPoint => (double[])_points[_points.Length - 1].Clone();

        /// <inheritdoc />
        public override CurveSegment Reversed() => new PolylineSegment(_points.Reverse());

        internal override CurveSegment Transform(Affine transform) => new PolylineSegment(_points.Select(transform.Apply));

        internal override List<double[]> Points() => _points.Select(p => (double[])p.Clone()).ToList();
    }

    /// <summary>
    /// Arc of a circle or an ellipse (a trimmed IfcCircle or IfcEllipse, or an IfcArcIndex): the points
    /// <c>Position.Apply(SemiAxis1·cos t, SemiAxis2·sin t, 0)</c> for t from <see cref="StartAngle"/> to <see cref="StartAngle"/> + <see cref="Sweep"/>.
    /// </summary>
    public sealed class ArcSegment : CurveSegment
    {
        private readonly double[] _start, _end;

        /// <summary>Creates an arc.</summary>
        /// <param name="position">Centre and axes: X towards angle 0, Y towards angle π/2. Must be rigid (unit, perpendicular axes).</param>
        /// <param name="semiAxis1">Radius along X; positive.</param>
        /// <param name="semiAxis2">Radius along Y; positive. Equal to <paramref name="semiAxis1"/> for a circle.</param>
        /// <param name="startAngle">Angle of the start in radians.</param>
        /// <param name="sweep">Angle from start to end in radians: positive counter-clockwise about Z, negative clockwise; at most 2π either way.</param>
        /// <param name="startPoint">
        /// Exact start point, when the arc is trimmed by a Cartesian point (IfcTrimmedCurve); null for the point at <paramref name="startAngle"/>.
        /// </param>
        /// <param name="endPoint">Exact end point, likewise.</param>
        /// <exception cref="ArgumentException">A value is out of range, or a point has no 3 finite coordinates.</exception>
        public ArcSegment(Affine position, double semiAxis1, double semiAxis2, double startAngle, double sweep, double[] startPoint = null, double[] endPoint = null)
        {
            Position = position ?? throw new ArgumentNullException(nameof(position));
            if (!IsRigid(position)) throw new ArgumentException("The position of an arc needs unit, perpendicular axes.", nameof(position));
            SemiAxis1 = Positive(semiAxis1, nameof(semiAxis1));
            SemiAxis2 = Positive(semiAxis2, nameof(semiAxis2));
            if (double.IsNaN(startAngle) || double.IsInfinity(startAngle)) throw new ArgumentException("The start angle must be finite.", nameof(startAngle));
            if (!(Math.Abs(sweep) > 0 && Math.Abs(sweep) <= 2 * Math.PI + 1e-12)) throw new ArgumentException("The sweep must be between 0 and 2π, not 0.", nameof(sweep));
            StartAngle = startAngle;
            Sweep = sweep;
            _start = startPoint == null ? null : CheckedPoint(startPoint, nameof(startPoint));
            _end = endPoint == null ? null : CheckedPoint(endPoint, nameof(endPoint));
        }

        /// <summary>
        /// The circular arc from <paramref name="start"/> through <paramref name="middle"/> to <paramref name="end"/> (IfcArcIndex), or a line
        /// from start to end when the three points are on a line.
        /// </summary>
        public static CurveSegment Through(double[] start, double[] middle, double[] end)
        {
            double[] u = Subtract(middle, start), v = Subtract(end, start), w = Cross(u, v);
            var w2 = Dot(w, w);
            if (w2 < 1e-24) return new PolylineSegment(new[] { start, end });

            var center = Add(start, Scale(Cross(Subtract(Scale(v, Dot(u, u)), Scale(u, Dot(v, v))), w), 1.0 / (2 * w2)));
            var radius = Math.Sqrt(Dot(Subtract(start, center), Subtract(start, center)));
            var e1 = Scale(Subtract(start, center), 1.0 / radius);
            var normal = Normalize(w);
            var e2 = Cross(normal, e1);
            var toEnd = Subtract(end, center);
            var angle = Math.Atan2(Dot(toEnd, e2), Dot(toEnd, e1));
            if (angle <= 0) angle += 2 * Math.PI;
            return new ArcSegment(new Affine(center, e1, e2, normal), radius, radius, 0, angle);
        }

        /// <summary>Centre and axes; X points to angle 0.</summary>
        public Affine Position { get; }

        /// <summary>Radius along X.</summary>
        public double SemiAxis1 { get; }

        /// <summary>Radius along Y.</summary>
        public double SemiAxis2 { get; }

        /// <summary>Angle of the start, in radians.</summary>
        public double StartAngle { get; }

        /// <summary>Signed angle from start to end, in radians.</summary>
        public double Sweep { get; }

        /// <inheritdoc />
        public override double[] StartPoint => _start != null ? (double[])_start.Clone() : At(StartAngle);

        /// <inheritdoc />
        public override double[] EndPoint => _end != null ? (double[])_end.Clone() : At(StartAngle + Sweep);

        /// <inheritdoc />
        public override CurveSegment Reversed() => new ArcSegment(Position, SemiAxis1, SemiAxis2, StartAngle + Sweep, -Sweep, _end, _start);

        internal override CurveSegment Transform(Affine transform) =>
            new ArcSegment(transform.Compose(Position), SemiAxis1, SemiAxis2, StartAngle, Sweep, _start == null ? null : transform.Apply(_start),
                _end == null ? null : transform.Apply(_end));

        /// <summary>The point at <paramref name="angle"/> (radians) on the full circle or ellipse.</summary>
        internal double[] At(double angle) => Position.Apply(new[] { SemiAxis1 * Math.Cos(angle), SemiAxis2 * Math.Sin(angle), 0.0 });

        internal override List<double[]> Points()
        {
            var segments = Math.Max(2, (int)Math.Ceiling(Math.Abs(Sweep) / (2 * Math.PI / ProfileOutlines.CircleSegments) - 1e-9));
            var points = Enumerable.Range(0, segments + 1).Select(i => At(StartAngle + Sweep * i / segments)).ToList();
            if (_start != null) points[0] = (double[])_start.Clone();
            if (_end != null) points[segments] = (double[])_end.Clone();
            return points;
        }

        private static double Positive(double value, string parameter) =>
            value > 0 && !double.IsInfinity(value) ? value : throw new ArgumentException("Radii must be positive and finite.", parameter);

        internal static bool IsRigid(Affine a)
        {
            double[] x = a.X, y = a.Y, z = a.Z;
            const double tolerance = 1e-9;
            return Math.Abs(Dot(x, x) - 1) < tolerance && Math.Abs(Dot(y, y) - 1) < tolerance && Math.Abs(Dot(z, z) - 1) < tolerance
                && Math.Abs(Dot(x, y)) < tolerance && Math.Abs(Dot(y, z)) < tolerance && Math.Abs(Dot(z, x)) < tolerance && !a.IsMirrored;
        }
    }

    /// <summary>
    /// Curve made of segments that follow each other (IfcCompositeCurve, IfcIndexedPolyCurve, IfcPolyline, closed conics). Immutable.
    /// </summary>
    /// <remarks>Coordinates are in metres in a model; profile curves lie in the XY plane of their profile (Z = 0).</remarks>
    public sealed class CompositeCurve
    {
        private readonly CurveSegment[] _segments;

        /// <summary>Creates a curve of <paramref name="segments"/>, in order.</summary>
        /// <exception cref="ArgumentException">No segments, or a null segment.</exception>
        public CompositeCurve(IEnumerable<CurveSegment> segments)
        {
            _segments = (segments ?? throw new ArgumentNullException(nameof(segments))).ToArray();
            if (_segments.Length == 0) throw new ArgumentException("A curve needs at least one segment.", nameof(segments));
            if (_segments.Any(s => s == null)) throw new ArgumentException("Segments cannot be null.", nameof(segments));
        }

        /// <summary>The segments, in order.</summary>
        public IReadOnlyList<CurveSegment> Segments => _segments;

        /// <summary>
        /// Points from start to end. A segment starting where the previous one ended (within 1e-9) does not repeat that point;
        /// otherwise the gap is bridged by a straight line.
        /// </summary>
        internal List<double[]> Points()
        {
            var points = new List<double[]>();
            foreach (var segment in _segments) ProfileOutlines.Append(points, segment.Points());
            return points;
        }

        /// <summary>The curve moved by <paramref name="transform"/>, which must be rigid and not mirror.</summary>
        internal CompositeCurve Transform(Affine transform) => new CompositeCurve(_segments.Select(s => s.Transform(transform)));

        /// <summary>The points of a closed curve, without repeating the first point at the end.</summary>
        internal List<double[]> LoopPoints()
        {
            var points = Points();
            if (points.Count > 1 && Same(points[0], points[points.Count - 1])) points.RemoveAt(points.Count - 1);
            return points;
        }
    }
}
