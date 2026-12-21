using System;
using System.Collections.Generic;
using System.Linq;

namespace IfcHopper.Core.Geometry
{
    /// <summary>Splits the line into lines, arcs and splines.</summary>
    internal sealed partial class AlignmentCurve
    {
        private const int Degree = 5;

        /// <summary>Point with its first and second derivatives by distance along.</summary>
        private readonly struct Jet
        {
            public readonly double[] Point, First, Second;

            public Jet(double[] point, double[] first, double[] second)
            {
                Point = point;
                First = first;
                Second = second;
            }

            /// <summary>
            /// Control point of a quintic B-spline that passes here with these derivatives: its blossom at this knot, three times, and at the
            /// knots at distances <paramref name="u"/> and <paramref name="v"/> from it.
            /// </summary>
            public double[] Control(double u, double v)
            {
                var result = new double[3];
                for (int i = 0; i < 3; i++) result[i] = Point[i] + First[i] * (u + v) / 5 + Second[i] * u * v / 20;
                return result;
            }
        }

        /// <summary>
        /// Connected curves that follow the line, split where the horizontal or vertical segment or the cant changes. Straight parts are lines. Arcs
        /// at constant height and vertical arcs on a straight are arcs. Everything else is a quintic spline that has the position, tangent and
        /// curvature of the line at its knots and deviates less than <paramref name="tolerance"/> in between.
        /// </summary>
        public List<PathSegment> Segments(double tolerance)
        {
            if (!(tolerance > 0) || double.IsInfinity(tolerance))
                throw new ArgumentOutOfRangeException(nameof(tolerance), "Tolerance must be finite and positive.");

            var result = new List<PathSegment>();
            var breaks = Breaks(tolerance);
            for (int i = 1; i < breaks.Count; i++)
                foreach (var segment in Fit(breaks[i - 1], breaks[i], tolerance)) Append(result, segment, tolerance);
            return result;
        }

        /// <summary>Segment boundaries. Those closer together than the tolerance are one: files round the distances of each layout differently.</summary>
        private List<double> Breaks(double tolerance)
        {
            var result = new List<double> { 0, Length };
            var candidates = _horizontal.Starts;
            if (_vertical != null) candidates = candidates.Concat(_vertical.BoundariesByX);
            if (_cant != null) candidates = candidates.Concat(_cant.HeightBoundaries);
            // The offsets change their slope there.
            if (_offset != null) candidates = candidates.Concat(_offset.Distances);
            foreach (var s in candidates)
            {
                if (!(s > tolerance && s < Length - tolerance)) continue;
                var next = result.BinarySearch(s);
                if (next >= 0) continue;
                next = ~next;
                if (s - result[next - 1] > tolerance && result[next] - s > tolerance) result.Insert(next, s);
            }
            return result;
        }

        private IEnumerable<PathSegment> Fit(double from, double to, double tolerance)
        {
            // Evaluate the segments of this part only, so that its ends have the derivatives of this side.
            var middle = (from + to) / 2;
            var plan = _horizontal.PartAt(middle, out var start);
            var planShape = plan.Shape;
            var heightShape = SegmentShape.Straight;
            var heights = _vertical?.HeightsNear(middle, out heightShape);
            var level = true;
            var cantHeights = _cant?.HeightsNear(middle, out level);

            Jet At(double s)
            {
                var (point, angle) = plan.At(s - start);
                var curvature = plan.CurvatureAt(s - start);
                var (z, slope, second) = heights?.Invoke(s) ?? (0, 0, 0);
                var (cz, cslope, csecond) = cantHeights?.Invoke(s) ?? (0, 0, 0);
                double cos = Math.Cos(angle), sin = Math.Sin(angle);
                if (_offset == null)
                    return new Jet(new[] { point[0], point[1], z + cz }, new[] { cos, sin, slope + cslope }, new[] { -curvature * sin, curvature * cos, second + csecond });

                // Q = P + l·N + u·T + w·up, with the tangent T and the normal N = (-sin, cos) to the left in plan. A vertical offset v straight up
                // has u = 0 and w = v; one perpendicular to the line, rising at θ = atan z', has u = -v·sin θ and w = v·cos θ. As T' = κN and
                // N' = -κT: Q' = (1 - κl + u')·T + (l' + κu)·N + (z' + w')·up and, as l and v are linear here,
                // Q'' = (u'' - κ'l - 2κl' - κ²u)·T + (κ(1 - κl + u') + κ'u + κu')·N + (z'' + w'')·up.
                var (l, v, dl, dv) = _offset.At(s);
                const double step = 1e-3;
                var change = (plan.CurvatureAt(s - start + step) - plan.CurvatureAt(s - start - step)) / (2 * step);
                double u = 0, du = 0, ddu = 0, w = v, dw = dv, ddw = 0;
                if (!_offset.StraightUp)
                {
                    // θ' = z'' / (1 + z'²). θ'' depends on z''', which is 0 on lines and parabolas and tiny on arcs: it is left out, which only
                    // makes the spline need more knots where it matters.
                    double norm = Math.Sqrt(1 + slope * slope), c = 1 / norm, sn = slope / norm, turn = second / (1 + slope * slope);
                    u = -v * sn;
                    du = -dv * sn - v * c * turn;
                    ddu = -2 * dv * c * turn + v * sn * turn * turn;
                    w = v * c;
                    dw = dv * c - v * sn * turn;
                    ddw = -2 * dv * sn * turn - v * c * turn * turn;
                }
                double along = 1 - curvature * l + du, side = dl + curvature * u;
                double tangential = ddu - change * l - 2 * curvature * dl - curvature * curvature * u, normal = curvature * along + change * u + curvature * du;
                return new Jet(new[] { point[0] - l * sin + u * cos, point[1] + l * cos + u * sin, z + cz + w },
                    new[] { along * cos - side * sin, along * sin + side * cos, slope + cslope + dw },
                    new[] { tangential * cos - normal * sin, tangential * sin + normal * cos, second + csecond + ddw });
            }

            var first = At(from);
            // Where an offset changes, lines and arcs of the basis are not lines and arcs.
            var (_, _, lateralSlope, verticalSlope) = _offset?.At(middle) ?? (0, 0, 0, 0);
            level &= lateralSlope == 0 && verticalSlope == 0;
            if (level && planShape == SegmentShape.Straight && heightShape == SegmentShape.Straight)
                return new[] { new PathSegment(PathSegmentKind.Line, from, to, new[] { first.Point, At(to).Point }) };

            // An arc in plan with a gradient is a helix. Ignore a rise that is far below the tolerance.
            var isLevelArc = planShape == SegmentShape.Circular && heightShape == SegmentShape.Straight && Math.Abs(first.First[2]) * (to - from) <= tolerance / 100;
            if (level && (isLevelArc || planShape == SegmentShape.Straight && heightShape == SegmentShape.Circular))
            {
                var turn = Math.Abs(plan.CurvatureAt(0)) * (to - from);
                var parts = Math.Max(1, (int)Math.Ceiling(turn / Math.PI - 1e-9));
                double Station(int half) => half == 2 * parts ? to : from + (to - from) * half / (2 * parts);
                return Enumerable.Range(0, parts).Select(i => new PathSegment(PathSegmentKind.Arc, Station(2 * i), Station(2 * i + 2),
                    new[] { At(Station(2 * i)).Point, At(Station(2 * i + 1)).Point, At(Station(2 * i + 2)).Point })).ToList();
            }

            var stations = new List<double> { from };
            var jets = new List<Jet> { first };
            Subdivide(At, from, first, to, At(to), tolerance, 0, stations, jets);
            return new[] { Spline(stations, jets) };
        }

        /// <summary>Adds the knots after <paramref name="a"/> up to and including <paramref name="b"/>.</summary>
        private static void Subdivide(Func<double, Jet> at, double a, Jet start, double b, Jet end, double tolerance, int depth, List<double> stations, List<Jet> jets)
        {
            const int maxDepth = 12;
            var h = b - a;
            var control = new[] { start.Point, start.Control(0, h), start.Control(h, h), end.Control(-h, -h), end.Control(0, -h), end.Point };
            var fits = Enumerable.Range(1, 7).All(i =>
            {
                var t = i / 8.0;
                double[] actual = Bezier(control, t), expected = at(a + t * h).Point;
                return Distance(actual, expected) <= tolerance;
            });
            if (fits || depth == maxDepth)
            {
                stations.Add(b);
                jets.Add(end);
                return;
            }
            var middle = (a + b) / 2;
            var jet = at(middle);
            Subdivide(at, a, start, middle, jet, tolerance, depth + 1, stations, jets);
            Subdivide(at, middle, jet, b, end, tolerance, depth + 1, stations, jets);
        }

        /// <summary>Quintic B-spline with triple inner knots, which makes its curvature continuous: each knot determines three control points.</summary>
        private static PathSegment Spline(List<double> stations, List<Jet> jets)
        {
            var points = new List<double[]>();
            var knots = new List<double>();
            var last = stations.Count - 1;
            for (int i = 0; i <= last; i++)
            {
                double before = i == 0 ? 0 : stations[i - 1] - stations[i], after = i == last ? 0 : stations[i + 1] - stations[i];
                points.Add(jets[i].Control(before, before));
                points.Add(jets[i].Control(before, after));
                points.Add(jets[i].Control(after, after));
                knots.AddRange(Enumerable.Repeat(stations[i], i == 0 || i == last ? Degree : 3));
            }
            return new PathSegment(PathSegmentKind.Spline, stations[0], stations[last], points, Degree, knots);
        }

        /// <summary>Adds a segment, connected to the last one: small gaps are closed by moving the end of that one, others with a line.</summary>
        private static void Append(List<PathSegment> segments, PathSegment next, double tolerance)
        {
            if (segments.Count > 0)
            {
                var previous = segments[segments.Count - 1];
                double[] end = previous.Points[previous.Points.Count - 1], start = next.Points[0];
                if (Distance(end, start) > tolerance)
                    segments.Add(new PathSegment(PathSegmentKind.Line, next.StartDistance, next.StartDistance, new[] { end, start }));
                else
                {
                    // Moving the last three control points of a spline keeps its end tangent and curvature.
                    var points = previous.Points.ToArray();
                    for (int i = points.Length - (previous.Kind == PathSegmentKind.Spline ? 3 : 1); i < points.Length - 1; i++)
                        points[i] = points[i].Select((c, k) => c + start[k] - end[k]).ToArray();
                    points[points.Length - 1] = start;
                    segments[segments.Count - 1] = new PathSegment(previous.Kind, previous.StartDistance, previous.EndDistance, points, previous.Degree, previous.Knots);
                }
            }
            segments.Add(next);
        }

        private static double[] Bezier(double[][] control, double t)
        {
            var points = control.Select(p => (double[])p.Clone()).ToArray();
            for (int n = points.Length - 1; n > 0; n--)
                for (int i = 0; i < n; i++)
                    for (int k = 0; k < 3; k++) points[i][k] += t * (points[i + 1][k] - points[i][k]);
            return points[0];
        }

        private static double Distance(double[] a, double[] b)
        {
            double x = a[0] - b[0], y = a[1] - b[1], z = a[2] - b[2];
            return Math.Sqrt(x * x + y * y + z * z);
        }
    }
}
