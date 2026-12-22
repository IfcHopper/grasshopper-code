using System;
using System.Collections.Generic;
using System.Linq;
using IfcHopper.Core.Model;
using static IfcHopper.Core.Geometry.Vector3;

namespace IfcHopper.Core.Geometry
{
    internal static class ProfileOutlines
    {
        internal const int CircleSegments = 24;

        internal static double Area(List<double[]> loop)
        {
            double area = 0;
            for (int i = 0; i < loop.Count; i++)
            {
                var a = loop[i];
                var b = loop[(i + 1) % loop.Count];
                area += a[0] * b[1] - b[0] * a[1];
            }
            return area / 2;
        }

        internal sealed class Region
        {
            public List<double[]> Outer;
            public List<List<double[]>> Holes = new List<List<double[]>>();

            public Region Transform(Affine transform) =>
                new Region { Outer = Outer.Select(transform.Apply).ToList(), Holes = Holes.Select(h => h.Select(transform.Apply).ToList()).ToList() };
        }

        /// <summary>A corner of a profile outline in its XY plane, rounded by an arc of <see cref="Radius"/> when that is above 0.</summary>
        internal readonly struct Corner
        {
            public Corner(double x, double y, double radius = 0)
            {
                X = x;
                Y = y;
                Radius = radius;
            }

            public double X { get; }
            public double Y { get; }
            public double Radius { get; }
        }

        /// <summary>
        /// The closed outline through <paramref name="corners"/>, each rounded by a circular arc tangent to both of its edges. Straight edges
        /// between arcs are kept as polylines, so the outline stays exact for later Brep output.
        /// </summary>
        /// <exception cref="ArgumentException">A radius is negative or does not fit: the arcs of two corners would overlap on their shared edge.</exception>
        internal static CompositeCurve RoundedLoop(IReadOnlyList<Corner> corners)
        {
            var n = corners.Count;
            var points = corners.Select(c => new[] { c.X, c.Y, 0.0 }).ToArray();
            var setbacks = new double[n];
            var arcs = new CurveSegment[n];
            var entries = new double[n][];
            var exits = new double[n][];
            for (int i = 0; i < n; i++)
            {
                var radius = corners[i].Radius;
                if (!(radius >= 0) || double.IsInfinity(radius)) throw new ArgumentException("Radii must be 0 or more and finite.", nameof(corners));
                entries[i] = exits[i] = points[i];
                if (radius == 0) continue;

                var corner = points[i];
                var u = Normalize(Subtract(points[(i + n - 1) % n], corner));
                var v = Normalize(Subtract(points[(i + 1) % n], corner));
                var angle = Math.Acos(Math.Max(-1, Math.Min(1, Dot(u, v))));
                // A straight corner (angle π) needs no arc; a corner that folds back (angle 0) cannot be rounded.
                if (Math.PI - angle < 1e-9) continue;
                if (angle < 1e-9) throw new ArgumentException("A corner that folds back cannot be rounded.", nameof(corners));

                setbacks[i] = radius / Math.Tan(angle / 2);
                var start = Add(corner, Scale(u, setbacks[i]));
                var end = Add(corner, Scale(v, setbacks[i]));
                var centre = Add(corner, Scale(Normalize(Add(u, v)), radius / Math.Sin(angle / 2)));
                double[] a = Subtract(start, centre), b = Subtract(end, centre);
                var sweep = Math.Atan2(a[0] * b[1] - a[1] * b[0], Dot(a, b));
                arcs[i] = new ArcSegment(new Affine(centre, new[] { 1.0, 0, 0 }, new[] { 0, 1.0, 0 }, new[] { 0, 0, 1.0 }),
                    radius, radius, Math.Atan2(a[1], a[0]), sweep, start, end);
                entries[i] = start;
                exits[i] = end;
            }

            for (int i = 0; i < n; i++)
            {
                var length = Distance(points[i], points[(i + 1) % n]);
                if (setbacks[i] + setbacks[(i + 1) % n] > length * (1 + 1e-9) + 1e-12)
                    throw new ArgumentException("A fillet or edge radius is too large for the edges it rounds.", nameof(corners));
            }

            // Start after the first corner, so the loop closes on it: lines from each corner's exit to the next corner's entry, then its arc.
            var segments = new List<CurveSegment>();
            var run = new List<double[]> { exits[0] };
            for (int k = 1; k <= n; k++)
            {
                var i = k % n;
                if (!Same(run[run.Count - 1], entries[i])) run.Add(entries[i]);
                if (arcs[i] == null && k < n) continue;
                if (run.Count > 1) segments.Add(new PolylineSegment(run));
                if (arcs[i] != null) segments.Add(arcs[i]);
                run = new List<double[]> { exits[i] };
            }
            return new CompositeCurve(segments);
        }

        /// <summary>The closed outline through the corners, with sharp corners.</summary>
        internal static CompositeCurve Polygon(params double[] xy) =>
            RoundedLoop(Enumerable.Range(0, xy.Length / 2).Select(i => new Corner(xy[2 * i], xy[2 * i + 1])).ToList());

        /// <summary>A whole ellipse (a circle when the semi-axes are equal) centred on the origin, starting on +X.</summary>
        internal static CompositeCurve Ellipse(double semiAxis1, double semiAxis2) =>
            new CompositeCurve(new[] { new ArcSegment(Affine.Identity, semiAxis1, semiAxis2, 0, 2 * Math.PI) });

        /// <summary>
        /// Whether the loops make a valid area: each loop has 3 or more points and does not cross itself or another loop, and the holes
        /// (every loop after the first) lie inside the first.
        /// </summary>
        internal static bool IsValidRegion(List<List<double[]>> loops)
        {
            if (loops.Count == 0 || loops.Any(l => l.Count < 3 || Math.Abs(Area(l)) < 1e-18)) return false;
            var edges = loops.SelectMany((loop, l) => loop.Select((p, i) => (Loop: l, Index: i, A: p, B: loop[(i + 1) % loop.Count]))).ToList();
            for (int i = 0; i < edges.Count; i++)
                for (int j = i + 1; j < edges.Count; j++)
                {
                    var (e, f) = (edges[i], edges[j]);
                    var count = loops[e.Loop].Count;
                    var adjacent = e.Loop == f.Loop && ((e.Index + 1) % count == f.Index || (f.Index + 1) % count == e.Index);
                    if (!adjacent && Cross2(e.A, e.B, f.A, f.B)) return false;
                }
            return loops.Skip(1).All(hole => Inside(hole[0], loops[0]));
        }

        /// <summary>Whether the closed segments ab and cd touch or cross.</summary>
        private static bool Cross2(double[] a, double[] b, double[] c, double[] d)
        {
            double Side(double[] p, double[] q, double[] r) => (q[0] - p[0]) * (r[1] - p[1]) - (q[1] - p[1]) * (r[0] - p[0]);
            var scale = Math.Max(Distance(a, b), Distance(c, d));
            var tolerance = 1e-12 * scale * scale;
            double d1 = Side(a, b, c), d2 = Side(a, b, d), d3 = Side(c, d, a), d4 = Side(c, d, b);
            if (((d1 > tolerance && d2 < -tolerance) || (d1 < -tolerance && d2 > tolerance))
                && ((d3 > tolerance && d4 < -tolerance) || (d3 < -tolerance && d4 > tolerance))) return true;
            bool On(double[] p, double[] q, double[] r, double side) => Math.Abs(side) <= tolerance
                && Math.Min(p[0], q[0]) - 1e-12 <= r[0] && r[0] <= Math.Max(p[0], q[0]) + 1e-12
                && Math.Min(p[1], q[1]) - 1e-12 <= r[1] && r[1] <= Math.Max(p[1], q[1]) + 1e-12;
            return On(a, b, c, d1) || On(a, b, d, d2) || On(c, d, a, d3) || On(c, d, b, d4);
        }

        private static bool Inside(double[] point, List<double[]> loop)
        {
            var inside = false;
            for (int i = 0, j = loop.Count - 1; i < loop.Count; j = i++)
            {
                double[] a = loop[i], b = loop[j];
                if ((a[1] > point[1]) != (b[1] > point[1]) && point[0] < (b[0] - a[0]) * (point[1] - a[1]) / (b[1] - a[1]) + a[0]) inside = !inside;
            }
            return inside;
        }

        /// <summary>
        /// The area within <paramref name="halfThickness"/> of an open or closed polyline in the XY plane (IfcCenterLineProfileDef): the
        /// sides are offset with mitred joins, so the thickness stays constant along straight parts, and the ends are cut square. A closed
        /// polyline gives a ring: an outer loop and a hole.
        /// </summary>
        /// <exception cref="ArgumentException">The polyline has fewer than two distinct points, or turns back on itself.</exception>
        internal static List<List<double[]>> Thickened(List<double[]> line, double halfThickness)
        {
            var points = new List<double[]>();
            foreach (var p in line) if (points.Count == 0 || !Same(points[points.Count - 1], p)) points.Add(p);
            var closed = points.Count > 2 && Same(points[0], points[points.Count - 1]);
            if (closed) points.RemoveAt(points.Count - 1);
            if (points.Count < 2) throw new ArgumentException("A centre line needs two or more distinct points.", nameof(line));

            var n = points.Count;
            var edges = closed ? n : n - 1;
            var normals = Enumerable.Range(0, edges).Select(i =>
            {
                var d = Normalize(Subtract(points[(i + 1) % n], points[i]));
                return new[] { -d[1], d[0], 0.0 };
            }).ToList();

            var left = new List<double[]>();
            var right = new List<double[]>();
            for (int i = 0; i < n; i++)
            {
                double[] before = closed || i > 0 ? normals[(i + edges - 1) % edges] : normals[0];
                double[] after = closed || i < n - 1 ? normals[i % edges] : normals[edges - 1];
                var bisector = Add(before, after);
                var cos = Dot(before, after);
                if (cos < -1 + 1e-9) throw new ArgumentException("A centre line cannot turn back on itself.", nameof(line));
                // The mitre point is where both offset edges meet: along the bisector, at halfThickness / cos(half the turn).
                var offset = Scale(Normalize(bisector), halfThickness / Math.Sqrt((1 + cos) / 2));
                left.Add(Add(points[i], offset));
                right.Add(Subtract(points[i], offset));
            }

            if (closed) return new List<List<double[]>> { left, right }.OrderByDescending(l => Math.Abs(Area(l))).ToList();
            right.Reverse();
            return new List<List<double[]>> { left.Concat(right).ToList() };
        }

        /// <summary>Points of the circular arc from <paramref name="a"/> through <paramref name="b"/> to <paramref name="c"/>.</summary>
        internal static List<double[]> Arc(double[] a, double[] b, double[] c)
        {
            double[] u = Subtract(b, a), v = Subtract(c, a), w = Cross(u, v);
            var w2 = Dot(w, w);
            if (w2 < 1e-24) return new List<double[]> { a, c };

            var center = Add(a, Scale(Cross(Subtract(Scale(v, Dot(u, u)), Scale(u, Dot(v, v))), w), 1.0 / (2 * w2)));
            var radius = Math.Sqrt(Dot(Subtract(a, center), Subtract(a, center)));
            var e1 = Scale(Subtract(a, center), 1.0 / radius);
            var e2 = Cross(Normalize(w), e1);
            var end = Subtract(c, center);
            var angle = Math.Atan2(Dot(end, e2), Dot(end, e1));
            if (angle <= 0) angle += 2 * Math.PI;

            var segments = Math.Max(2, (int)Math.Ceiling(angle / (2 * Math.PI / CircleSegments) - 1e-9));
            return Enumerable.Range(0, segments + 1).Select(i => angle * i / segments)
                .Select(t => Add(center, Add(Scale(e1, radius * Math.Cos(t)), Scale(e2, radius * Math.Sin(t))))).ToList();
        }

        internal static void Append(List<double[]> points, List<double[]> segment)
        {
            if (points.Count > 0 && segment.Count > 0 && Same(points[points.Count - 1], segment[0])) segment = segment.Skip(1).ToList();
            points.AddRange(segment);
        }

        /// <summary>The loop with counter-clockwise (or clockwise) winding seen from +Z.</summary>
        internal static List<double[]> Oriented(List<double[]> loop, bool counterClockwise)
        {
            return (Area(loop) > 0) == counterClockwise ? loop : Enumerable.Reverse(loop).ToList();
        }

    }
}
