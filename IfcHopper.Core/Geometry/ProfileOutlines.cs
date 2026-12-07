using System;
using System.Collections.Generic;
using System.Linq;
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

        internal static Region ISection(double b, double h, double w, double f) =>
            Polygon(-b, -h, b, -h, b, -h + f, w, -h + f, w, h - f, b, h - f, b, h, -b, h, -b, h - f, -w, h - f, -w, -h + f, -b, -h + f);

        internal static Region Angle(double d, double b, double t) =>
            Polygon(-b, -d, b, -d, b, -d + t, -b + t, -d + t, -b + t, d, -b, d);

        internal static Region Tee(double d, double b, double w, double f) =>
            Polygon(-w, -d, w, -d, w, d - f, b, d - f, b, d, -b, d, -b, d - f, -w, d - f);

        internal static Region Channel(double d, double b, double w, double f) =>
            Polygon(-b, -d, b, -d, b, -d + f, -b + w, -d + f, -b + w, d - f, b, d - f, b, d, -b, d);

        internal static Region LippedChannel(double d, double b, double t, double g) =>
            Polygon(-b, -d, b, -d, b, -d + g, b - t, -d + g, b - t, -d + t, -b + t, -d + t,
                -b + t, d - t, b - t, d - t, b - t, d - g, b, d - g, b, d, -b, d);

        private static Region Polygon(params double[] xy) =>
            new Region { Outer = Enumerable.Range(0, xy.Length / 2).Select(i => new[] { xy[2 * i], xy[2 * i + 1], 0.0 }).ToList() };

        internal static List<double[]> Rectangle(double x, double y) =>
            new List<double[]> { new[] { -x, -y, 0.0 }, new[] { x, -y, 0.0 }, new[] { x, y, 0.0 }, new[] { -x, y, 0.0 } };

        internal static List<double[]> Ellipse(double a, double b) =>
            Enumerable.Range(0, CircleSegments).Select(i => 2 * Math.PI * i / CircleSegments).Select(t => new[] { a * Math.Cos(t), b * Math.Sin(t), 0.0 }).ToList();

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

            var segments = Math.Max(2, (int)Math.Ceiling(angle / (2 * Math.PI / CircleSegments)));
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
