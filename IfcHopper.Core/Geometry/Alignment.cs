using System;
using System.Collections.Generic;
using System.Linq;

namespace IfcHopper.Core.Geometry
{
    /// <summary>Planar parent curve of an alignment segment, in its own coordinates and parameterised by arc length.</summary>
    internal abstract class PlanarCurve
    {
        public abstract double[] Point(double u);

        /// <summary>Tangent direction in radians.</summary>
        public abstract double Angle(double u);

        /// <summary>Curvature: positive turning left as u grows, 0 when straight.</summary>
        public abstract double Curvature(double u);

        /// <summary>Vector from the point at <paramref name="u0"/> to the point at <paramref name="u1"/>.</summary>
        public virtual double[] Displacement(double u0, double u1)
        {
            double[] a = Point(u0), b = Point(u1);
            return new[] { b[0] - a[0], b[1] - a[1] };
        }

        /// <summary>Smallest radius of curvature for u in [u0, u1], from samples including both ends; infinity when straight.</summary>
        public virtual double MinRadius(double u0, double u1) => MinRadius(u0, u1, 32);

        protected double MinRadius(double u0, double u1, int samples)
        {
            double curvature = 0;
            for (int i = 0; i <= samples; i++) curvature = Math.Max(curvature, Math.Abs(Curvature(u0 + (u1 - u0) * i / samples)));
            return curvature > 0 ? 1 / curvature : double.PositiveInfinity;
        }

        protected static double[] Rotate(double[] v, double angle) =>
            new[] { v[0] * Math.Cos(angle) - v[1] * Math.Sin(angle), v[0] * Math.Sin(angle) + v[1] * Math.Cos(angle) };
    }

    internal sealed class LineCurve : PlanarCurve
    {
        private readonly double[] _origin;
        private readonly double _angle;

        public LineCurve(double[] origin, double angle)
        {
            _origin = origin;
            _angle = angle;
        }

        public override double[] Point(double u) => new[] { _origin[0] + u * Math.Cos(_angle), _origin[1] + u * Math.Sin(_angle) };
        public override double Angle(double u) => _angle;
        public override double Curvature(double u) => 0;
        public override double MinRadius(double u0, double u1) => double.PositiveInfinity;
    }

    /// <summary>Counter-clockwise circle; u = 0 is the point on the reference direction.</summary>
    internal sealed class CircleCurve : PlanarCurve
    {
        private readonly double[] _center;
        private readonly double _refAngle, _radius;

        public CircleCurve(double[] center, double refAngle, double radius)
        {
            if (!(radius > 0) || double.IsInfinity(radius))
                throw new ArgumentOutOfRangeException(nameof(radius), "Radius must be finite and positive.");
            _center = center;
            _refAngle = refAngle;
            _radius = radius;
        }

        public override double[] Point(double u)
        {
            var phi = _refAngle + u / _radius;
            return new[] { _center[0] + _radius * Math.Cos(phi), _center[1] + _radius * Math.Sin(phi) };
        }

        public override double Angle(double u) => _refAngle + u / _radius + Math.PI / 2;
        public override double Curvature(double u) => 1 / _radius;
        public override double MinRadius(double u0, double u1) => _radius;
    }

    /// <summary>Planar polynomial curve (x, y) = (Σ cx·p^i, Σ cy·p^i), parameterised here by arc length from p = 0.</summary>
    internal sealed class PolynomialCurve : PlanarCurve
    {
        private readonly double[] _origin;
        private readonly double _refAngle;
        private readonly double[] _cx, _cy;

        public PolynomialCurve(double[] origin, double refAngle, double[] cx, double[] cy)
        {
            _origin = origin;
            _refAngle = refAngle;
            if (cx == null || cx.Length == 0) throw new ArgumentException("X coefficients are required.", nameof(cx));
            if (cy == null || cy.Length == 0) throw new ArgumentException("Y coefficients are required.", nameof(cy));
            _cx = cx;
            _cy = cy;
        }

        private static double Eval(double[] coefficients, double p)
        {
            double result = 0;
            for (int i = coefficients.Length - 1; i >= 0; i--) result = result * p + coefficients[i];
            return result;
        }

        private static double Derivative(double[] coefficients, double p)
        {
            double result = 0;
            for (int i = coefficients.Length - 1; i >= 1; i--) result = result * p + i * coefficients[i];
            return result;
        }

        private static double Second(double[] coefficients, double p)
        {
            double result = 0;
            for (int i = coefficients.Length - 1; i >= 2; i--) result = result * p + i * (i - 1) * coefficients[i];
            return result;
        }

        private double Speed(double p)
        {
            var x = Derivative(_cx, p);
            var y = Derivative(_cy, p);
            return Math.Sqrt(x * x + y * y);
        }

        /// <summary>Arc length from p = 0 to <paramref name="p"/>.</summary>
        internal double ArcLength(double p)
        {
            const int n = 64;
            var h = p / n;
            double sum = 0;
            for (int i = 0; i <= n; i++) sum += (i == 0 || i == n ? 1 : i % 2 == 1 ? 4 : 2) * Speed(i * h);
            return sum * h / 3;
        }

        /// <summary>Parameter at arc length <paramref name="u"/> (Newton iteration).</summary>
        private double Parameter(double u)
        {
            var p = u;
            for (int i = 0; i < 30; i++)
            {
                var speed = Speed(p);
                if (speed < 1e-12) break;
                var step = (ArcLength(p) - u) / speed;
                p -= step;
                if (Math.Abs(step) < 1e-10) break;
            }
            return p;
        }

        public override double[] Point(double u)
        {
            var p = Parameter(u);
            var local = Rotate(new[] { Eval(_cx, p), Eval(_cy, p) }, _refAngle);
            return new[] { _origin[0] + local[0], _origin[1] + local[1] };
        }

        public override double Angle(double u)
        {
            var p = Parameter(u);
            return _refAngle + Math.Atan2(Derivative(_cy, p), Derivative(_cx, p));
        }

        public override double Curvature(double u)
        {
            var p = Parameter(u);
            double dx = Derivative(_cx, p), dy = Derivative(_cy, p), ddx = Second(_cx, p), ddy = Second(_cy, p);
            return (dx * ddy - dy * ddx) / Math.Pow(dx * dx + dy * dy, 1.5);
        }

        /// <remarks>Fewer samples than other curves: each needs the parameter at an arc length.</remarks>
        public override double MinRadius(double u0, double u1) => MinRadius(u0, u1, 8);
    }

    /// <summary>Segments that are straight or have a constant radius can be represented exactly by lines and arcs.</summary>
    internal enum SegmentShape { Straight, Circular, Other }

    /// <summary>
    /// IfcCurveSegment: the parent curve from Start over Length (negative: backwards), moved so that its start point and
    /// travel direction coincide with the segment placement.
    /// </summary>
    internal sealed class CurveSegment2D
    {
        private readonly PlanarCurve _curve;
        private readonly double _start, _direction, _rotation;
        private readonly double[] _origin;

        public double Length { get; }

        public CurveSegment2D(PlanarCurve curve, double start, double length, double[] origin, double angle)
        {
            _curve = curve;
            _start = start;
            _direction = length < 0 ? -1 : 1;
            Length = Math.Abs(length);
            _origin = origin;
            _rotation = angle - TravelAngle(start);
        }

        private double TravelAngle(double u) => _curve.Angle(u) + (_direction < 0 ? Math.PI : 0);

        /// <summary>Point and tangent angle at distance <paramref name="t"/> from the segment start.</summary>
        public (double[] Point, double Angle) At(double t)
        {
            var u = _start + _direction * t;
            var d = _curve.Displacement(_start, u);
            double dx = d[0], dy = d[1], cos = Math.Cos(_rotation), sin = Math.Sin(_rotation);
            return (new[] { _origin[0] + dx * cos - dy * sin, _origin[1] + dx * sin + dy * cos }, TravelAngle(u) + _rotation);
        }

        /// <summary>Curvature at distance <paramref name="t"/> from the segment start, positive turning left in the direction of travel.</summary>
        public double CurvatureAt(double t) => _direction * _curve.Curvature(_start + _direction * t);

        public SegmentShape Shape => _curve is LineCurve ? SegmentShape.Straight : _curve is CircleCurve ? SegmentShape.Circular : SegmentShape.Other;

        public double MinRadius => _curve.MinRadius(_start, _start + _direction * Length);
    }

    /// <summary>Planar curve made of segments, evaluated by arc length; extended along the end tangents beyond its ends.</summary>
    internal sealed class Polycurve2D
    {
        private readonly List<CurveSegment2D> _segments;
        private readonly double[] _starts;
        private readonly Lazy<(double[] Point, double Angle)[]> _ends;

        public double Length { get; }

        public Polycurve2D(IEnumerable<CurveSegment2D> segments)
        {
            _segments = segments.Where(s => s.Length > 0).ToList();
            if (_segments.Count == 0) throw new ArgumentException("The curve has no segments.");
            _starts = new double[_segments.Count];
            for (int i = 1; i < _segments.Count; i++) _starts[i] = _starts[i - 1] + _segments[i - 1].Length;
            Length = _starts[_segments.Count - 1] + _segments[_segments.Count - 1].Length;
            _ends = new Lazy<(double[] Point, double Angle)[]>(() => _segments.Select(s => s.At(s.Length)).ToArray());
        }

        public IReadOnlyList<CurveSegment2D> Segments => _segments;

        public (double[] Point, double Angle) At(double s)
        {
            if (s <= 0) return Extend(_segments[0].At(0), s);
            if (s >= Length) return Extend(_segments[_segments.Count - 1].At(_segments[_segments.Count - 1].Length), s - Length);
            return PartAt(s, out var start).At(s - start);
        }

        /// <summary>Arc length at the start of each segment.</summary>
        public IEnumerable<double> Starts => _starts;

        /// <summary>Segment at arc length <paramref name="s"/> within the curve, and the arc length at its start.</summary>
        public CurveSegment2D PartAt(double s, out double start)
        {
            var i = Array.BinarySearch(_starts, s);
            if (i < 0) i = ~i - 1;
            start = _starts[i];
            return _segments[i];
        }

        /// <summary>X at the start of each segment and at the end.</summary>
        public IEnumerable<double> BoundariesByX => _segments.Select(s => s.At(0).Point[0]).Append(_ends.Value[_segments.Count - 1].Point[0]);

        /// <summary>
        /// Y with its first and second derivative as a function of X, for the segment at X = <paramref name="x"/> only, or the straight extension
        /// beyond the ends; see <see cref="YAtX"/>.
        /// </summary>
        public Func<double, (double Y, double Slope, double Second)> HeightsNear(double x, out SegmentShape shape)
        {
            var first = _segments[0].At(0);
            var index = x <= first.Point[0] ? -1 : Array.FindIndex(_ends.Value, end => end.Point[0] >= x);
            if (index < 0)
            {
                shape = SegmentShape.Straight;
                var (point, angle) = x <= first.Point[0] ? first : _ends.Value[_segments.Count - 1];
                var slope = Math.Tan(angle);
                return at => (point[1] + (at - point[0]) * slope, slope, 0);
            }

            var segment = _segments[index];
            shape = segment.Shape;
            return at =>
            {
                var station = StationAtX(index, at);
                var (point, angle) = segment.At(station);
                return (point[1], Math.Tan(angle), segment.CurvatureAt(station) / Math.Pow(Math.Cos(angle), 3));
            };
        }

        private static (double[] Point, double Angle) Extend((double[] Point, double Angle) end, double distance) =>
            (new[] { end.Point[0] + distance * Math.Cos(end.Angle), end.Point[1] + distance * Math.Sin(end.Angle) }, end.Angle);

        /// <summary>Y at X = <paramref name="x"/>, for curves whose X grows along the curve (vertical alignments: X distance, Y height).</summary>
        public double YAtX(double x)
        {
            var first = _segments[0].At(0);
            if (x <= first.Point[0]) return first.Point[1] + (x - first.Point[0]) * Math.Tan(first.Angle);

            var ends = _ends.Value;
            int index = Array.FindIndex(ends, end => end.Point[0] >= x);
            if (index < 0)
            {
                var end = ends[ends.Length - 1];
                return end.Point[1] + (x - end.Point[0]) * Math.Tan(end.Angle);
            }
            return _segments[index].At(StationAtX(index, x)).Point[1];
        }

        /// <summary>Arc length in a segment at X = <paramref name="x"/>.</summary>
        private double StationAtX(int index, double x)
        {
            var segment = _segments[index];
            double lo = 0, hi = segment.Length, startX = segment.At(0).Point[0], endX = _ends.Value[index].Point[0];
            var station = endX > startX ? hi * Math.Max(0, Math.Min(1, (x - startX) / (endX - startX))) : hi / 2;
            for (int k = 0; k < 60 && hi - lo > 1e-9; k++)
            {
                var sample = segment.At(station);
                var distance = sample.Point[0] - x;
                var slope = Math.Cos(sample.Angle);
                if (distance == 0) return station;
                var step = distance / slope;
                if (slope > 0 && Math.Abs(step) < 1e-10) return station;
                if (distance < 0) lo = station;
                else hi = station;

                // Newton's station estimate is fast on gentle grades. Keep a bracket for steep or irregular segments.
                var next = station - step;
                station = slope > 0 && next > lo && next < hi ? next : (lo + hi) / 2;
            }
            return (lo + hi) / 2;
        }

        /// <summary>
        /// Stations (in arc length, or X when <paramref name="byX"/>) in [from, to] at segment ends and along curved segments,
        /// spaced so chords deviate less than <paramref name="tolerance"/>.
        /// </summary>
        public IEnumerable<double> Stations(double from, double to, double tolerance, bool byX)
        {
            if (!(tolerance > 0) || double.IsInfinity(tolerance))
                throw new ArgumentOutOfRangeException(nameof(tolerance), "Tolerance must be finite and positive.");

            for (int i = 0; i < _segments.Count; i++)
            {
                var segment = _segments[i];
                double a = byX ? segment.At(0).Point[0] : _starts[i], b = byX ? segment.At(segment.Length).Point[0] : _starts[i] + segment.Length;
                if (b < from || a > to) continue;
                yield return a;
                var radius = segment.MinRadius;
                if (double.IsInfinity(radius)) continue;
                var step = Math.Max(tolerance * 10, Math.Sqrt(8 * radius * tolerance));
                for (var s = a; s + step > s && s + step < b;)
                {
                    s += step;
                    yield return s;
                }
            }
        }
    }

    /// <summary>
    /// 3D alignment curve: a horizontal curve with an optional vertical curve (heights by horizontal distance) and optional cant, or an offset curve
    /// along such a curve. Distances along are measured on the horizontal curve, also for an offset curve: those of its basis.
    /// </summary>
    internal sealed partial class AlignmentCurve
    {
        private readonly Polycurve2D _horizontal;
        private readonly Polycurve2D _vertical;
        private readonly CantCurve _cant;
        private readonly OffsetProfile _offset;

        public AlignmentCurve(Polycurve2D horizontal, Polycurve2D vertical = null, CantCurve cant = null) : this(horizontal, vertical, cant, null) { }

        private AlignmentCurve(Polycurve2D horizontal, Polycurve2D vertical, CantCurve cant, OffsetProfile offset)
        {
            _horizontal = horizontal;
            _vertical = vertical;
            _cant = cant;
            _offset = offset;
        }

        /// <summary>The same line with the given cant.</summary>
        public AlignmentCurve WithCant(CantCurve cant) => new AlignmentCurve(_horizontal, _vertical, cant, _offset);

        /// <summary>The horizontal curve only, at height 0.</summary>
        public AlignmentCurve Plan => _vertical == null && _cant == null && _offset == null ? this : new AlignmentCurve(_horizontal, null, null, _offset?.LateralOnly);

        public bool HasCant => _cant != null;

        /// <summary>True for an offset curve.</summary>
        public bool IsOffset => _offset != null;

        /// <summary>
        /// The offset curve along this line without cant (IfcOffsetCurveByDistances): moved by the lateral offsets horizontally, and by the vertical
        /// ones perpendicular to this line or straight up (<see cref="OffsetProfile.StraightUp"/>), as for linear placements. Its frames keep the
        /// axes of this line, and its distances along are those of this line.
        /// </summary>
        /// <remarks>
        /// The offsets are taken from the line without cant, as IFC asks for an offset curve on an alignment (relative to its IfcGradientCurve).
        /// </remarks>
        /// <exception cref="NotSupportedException">This is an offset curve already.</exception>
        /// <exception cref="ArgumentException">A lateral offset reaches the centre of a curve on its side, where the offset line would turn back.</exception>
        public AlignmentCurve Offset(OffsetProfile offset)
        {
            if (_offset != null) throw new NotSupportedException("An offset of an offset curve is not supported.");
            var result = new AlignmentCurve(_horizontal, _vertical, null, offset ?? throw new ArgumentNullException(nameof(offset)));
            result.CheckOffsets();
            return result;
        }

        /// <summary>Throws where 1 - κ·offset, the speed of the offset line in plan, is not positive.</summary>
        private void CheckOffsets()
        {
            if (_offset.MaxLateral == 0) return;
            var starts = _horizontal.Starts.ToList();
            for (int i = 0; i < _horizontal.Segments.Count; i++)
            {
                var segment = _horizontal.Segments[i];
                if (double.IsInfinity(segment.MinRadius)) continue;
                const int samples = 32;
                var stations = Enumerable.Range(0, samples + 1).Select(k => segment.Length * k / samples)
                    .Concat(_offset.Distances.Select(d => d - starts[i]).Where(t => t > 0 && t < segment.Length));
                foreach (var t in stations)
                {
                    var curvature = segment.CurvatureAt(t);
                    var lateral = _offset.At(starts[i] + t).Lateral;
                    if (1 - curvature * lateral <= 1e-9)
                        throw new ArgumentException(FormattableString.Invariant(
                            $"The offset of {lateral:0.###} reaches the centre of the curve of radius {Math.Abs(1 / curvature):0.###} at {starts[i] + t:0.###} along: the offset line would turn back."));
                }
            }
        }

        /// <summary>Length of the horizontal curve.</summary>
        public double Length => _horizontal.Length;

        /// <summary>
        /// Point (x, y, z), horizontal tangent angle and tilt around the tangent at distance <paramref name="s"/>. The height includes that of
        /// the cant; the tilt is positive when the right side is higher.
        /// </summary>
        /// <remarks>On an offset curve, the angle is that of the basis: frames keep its axes, as linear placements along the basis do.</remarks>
        public (double[] Point, double Angle, double Tilt) At(double s)
        {
            var h = _horizontal.At(s);
            var (height, tilt) = _cant?.At(s) ?? (0, 0);
            var point = new[] { h.Point[0], h.Point[1], (_vertical?.YAtX(s) ?? 0) + height };
            if (_offset != null)
            {
                var (lateral, vertical, _, _) = _offset.At(s);
                Displace(point, h.Angle, _offset.StraightUp || vertical == 0 ? 0 : Gradient(s), lateral, vertical);
            }
            return (point, h.Angle, tilt);
        }

        /// <summary>
        /// Rise per unit of horizontal distance at <paramref name="s"/>: of the vertical curve and of the height of the cant. On an offset curve,
        /// that of its basis. Beyond the ends, that of the end tangents.
        /// </summary>
        public double Gradient(double s)
        {
            var slope = _vertical?.HeightsNear(s, out _)(s).Slope ?? 0;
            if (_cant != null) slope += _cant.HeightsNear(s, out _)(s).Slope;
            return slope;
        }

        /// <summary>
        /// Moves a point of the line, with horizontal tangent <paramref name="angle"/> and <paramref name="gradient"/> there, by a lateral offset
        /// horizontally to the left and a vertical offset perpendicular to the line in its vertical plane: tilted back by the gradient, not by the
        /// cant, as IFC 4.3 measures OffsetVertical. A gradient of 0 gives an offset straight up.
        /// </summary>
        public static void Displace(double[] point, double angle, double gradient, double lateral, double vertical)
        {
            double cos = Math.Cos(angle), sin = Math.Sin(angle), norm = Math.Sqrt(1 + gradient * gradient), back = vertical * gradient / norm;
            point[0] += -lateral * sin - back * cos;
            point[1] += lateral * cos - back * sin;
            point[2] += vertical / norm;
        }

        /// <summary>Unit axes for a tangent angle and tilt: X along the horizontal tangent, Y to the left, Z up, the last two tilted around X.</summary>
        public static (double[] X, double[] Y, double[] Z) Axes(double angle, double tilt)
        {
            double cos = Math.Cos(angle), sin = Math.Sin(angle), up = Math.Cos(tilt), left = Math.Sin(tilt);
            return (new[] { cos, sin, 0 }, new[] { -sin * up, cos * up, -left }, new[] { -sin * left, cos * left, up });
        }

        /// <summary>
        /// Sorted sampling stations from <paramref name="from"/> to <paramref name="to"/>, including both. The deviation in plan, in height and by
        /// cant is each within the tolerance, the last for points up to <paramref name="reach"/> from the line.
        /// </summary>
        public List<double> Stations(double from, double to, double tolerance, double reach = 0)
        {
            // An offset to the inside of a curve has a smaller radius, so the chords of the basis need to be closer.
            var planTolerance = _offset == null ? tolerance : tolerance / (1 + _offset.MaxLateral * _horizontal.Segments.Max(s => 1 / s.MinRadius));
            var stations = _horizontal.Stations(from, to, planTolerance, false);
            if (_vertical != null) stations = stations.Concat(_vertical.Stations(from, to, tolerance, true));
            if (_cant != null) stations = stations.Concat(_cant.Stations(tolerance, reach));
            if (_offset != null) stations = stations.Concat(_offset.Distances);
            var sorted = stations.Where(s => s > from && s < to).Append(from).Append(to).OrderBy(s => s).ToList();
            var result = new List<double>();
            foreach (var s in sorted)
                if (result.Count == 0 || s - result[result.Count - 1] > tolerance) result.Add(s);
            if (result[result.Count - 1] < to) result[result.Count - 1] = to;
            return result;
        }
    }
}
