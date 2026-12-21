using System;
using System.Collections.Generic;
using System.Linq;
using IfcHopper.Core.Geometry;
using IfcHopper.Core.IO;
using IfcHopper.Core.Model;
using Xunit;

namespace IfcHopper.Tests
{
    /// <summary>The line of an alignment as lines, arcs and splines. Splines are evaluated here with de Boor's algorithm.</summary>
    public class PathSegmentTests
    {
        private const double Gauge = 1.5;

        // Turned about the vertical, far from the origin.
        private static readonly Placement World = new Placement(new[] { 600000.0, 5000000, 300 }, new[] { 0.6, 0.8, 0 }, new[] { 0.0, 0, 1 });

        private static AlignmentPath Path(HorizontalSegment[] horizontal, VerticalSegment[] vertical = null, CantSegment[] cant = null) =>
            new AlignmentPath(LayoutCurves.Build(new HorizontalLayout(horizontal), vertical == null ? null : new VerticalLayout(vertical),
                cant == null ? null : new CantLayout(cant, Gauge)), 1, World);

        private static HorizontalSegment Straight(double length) => new HorizontalSegment("LINE", 0, length, 0, 0, 0.3, 0, 0);
        private static HorizontalSegment Curve(double length, double radius) => new HorizontalSegment("CIRCULARARC", 0, length, 0, 0, 0.3, radius, radius);
        private static VerticalSegment Grade(double start, double length, double height, double gradient) =>
            new VerticalSegment("CONSTANTGRADIENT", start, length, height, gradient, gradient, null);

        private static PathSegmentKind[] Kinds(IEnumerable<PathSegment> segments) => segments.Select(s => s.Kind).ToArray();

        [Fact]
        public void Straights_AreLines()
        {
            var path = Path(new[] { Straight(100) }, new[] { Grade(0, 40, 5, 0.02), Grade(40, 60, 5.8, -0.01) });
            var segments = path.Segments(0.001);
            Assert.Equal(new[] { PathSegmentKind.Line, PathSegmentKind.Line }, Kinds(segments));
            Assert.Equal(40, segments[0].EndDistance, 1e-9);
            AssertFollows(path, segments, 0.001, 1e-8);
        }

        [Theory]
        [InlineData(300)]
        [InlineData(-300)]
        public void LevelCurve_IsAnArc(double radius)
        {
            var path = Path(new[] { Curve(200, radius) }, new[] { Grade(0, 200, 5, 0) });
            var arc = Assert.Single(path.Segments(0.001));
            Assert.Equal(PathSegmentKind.Arc, arc.Kind);
            Assert.Equal(300, Radius(arc), 1e-4);
        }

        [Fact]
        public void LongCurve_IsSplitIntoArcsOfHalfATurn()
        {
            var path = Path(new[] { Curve(2 * Math.PI * 50 * 0.9, 50) });
            var segments = path.Segments(0.001);
            Assert.Equal(new[] { PathSegmentKind.Arc, PathSegmentKind.Arc }, Kinds(segments));
            AssertFollows(path, segments, 0.001);
        }

        [Fact]
        public void VerticalCurveOnAStraight_IsAnArc()
        {
            var end = Math.Tan(Math.Asin(Math.Sin(Math.Atan(0.02)) - 80.0 / 2000));
            var path = Path(new[] { Straight(80) }, new[] { new VerticalSegment("CIRCULARARC", 0, 80, 5, 0.02, end, -2000) });
            var arc = Assert.Single(path.Segments(0.001));
            Assert.Equal(PathSegmentKind.Arc, arc.Kind);
            Assert.Equal(2000, Radius(arc), 1e-2);
        }

        /// <summary>A curve with a gradient is a helix, which is not an arc.</summary>
        [Fact]
        public void CurveWithAGradient_IsASpline()
        {
            var path = Path(new[] { Curve(200, 300) }, new[] { Grade(0, 200, 5, 0.02) });
            var segments = path.Segments(0.001);
            Assert.Equal(PathSegmentKind.Spline, Assert.Single(segments).Kind);
            AssertFollows(path, segments, 0.001);
        }

        [Fact]
        public void ParabolaOnAStraight_IsExact()
        {
            var path = Path(new[] { Straight(100) }, new[] { new VerticalSegment("PARABOLICARC", 0, 100, 5, 0.03, -0.04, null) });
            var spline = Assert.Single(path.Segments(0.01));
            Assert.Equal(6, spline.Points.Count);
            AssertFollows(path, new[] { spline }, 0.01, 1e-8);
        }

        [Theory]
        [InlineData("CLOTHOID", 0.001)]
        [InlineData("CLOTHOID", 1e-6)]
        [InlineData("CUBIC", 1e-6)]
        [InlineData("BLOSSCURVE", 1e-6)]
        [InlineData("COSINECURVE", 1e-6)]
        [InlineData("SINECURVE", 1e-6)]
        [InlineData("HELMERTCURVE", 1e-6)]
        [InlineData("VIENNESEBEND", 1e-6)]
        public void Transition_IsASplineWithinTheTolerance(string type, double tolerance)
        {
            const double length = 120, radius = 200;
            var path = Path(new[] { new HorizontalSegment(type, 0, length, 10, 20, 0.3, 0, -radius, 1.8) },
                new[] { Grade(0, length, 5, 0.025) },
                new[] { new CantSegment(type == "CLOTHOID" || type == "CUBIC" ? "LINEARTRANSITION" : type, 0, length, 0, 0.15, 0, 0) });
            var spline = Assert.Single(path.Segments(tolerance));
            Assert.Equal(PathSegmentKind.Spline, spline.Kind);
            Assert.InRange(spline.Points.Count, 6, tolerance < 0.001 ? 100 : 12);
            AssertFollows(path, new[] { spline }, tolerance);

            // Tangents and curvature at the ends are those of the transition: straight at the start, the radius at the end.
            Assert.Equal(0, PlanCurvature(spline, 0), 1e-6);
            // A cubic parabola only comes near its end radius.
            if (type != "CUBIC") Assert.Equal(-1 / radius, PlanCurvature(spline, length), 1e-6);
            foreach (var distance in new[] { 0.3 * length, 0.97 * length })
            {
                double[] before = path.PlacementAt(distance - 0.1).XAxis, after = path.PlacementAt(distance + 0.1).XAxis;
                Assert.Equal((before[0] * after[1] - before[1] * after[0]) / 0.2, PlanCurvature(spline, distance), 1e-5);
            }
            foreach (var distance in new[] { 0, length })
            {
                double[] tangent = Derivative(spline, distance), expected = path.PlacementAt(distance).XAxis;
                Assert.Equal(expected[0], tangent[0], 1e-6);
                Assert.Equal(expected[1], tangent[1], 1e-6);
            }
            // The curvature does not jump at the inner knots.
            foreach (var knot in spline.Knots.Distinct().Where(k => k > 0 && k < length))
                Assert.Equal(PlanCurvature(spline, knot - 0.02), PlanCurvature(spline, knot + 0.02), 1e-5);
        }

        /// <summary>The public fixture: lines, clothoids, arcs, vertical arcs and cant, from a file with rounded values.</summary>
        [Theory]
        [InlineData(0.1)]
        [InlineData(0.001)]
        [InlineData(1e-5)]
        public void PublicAlignment_IsFollowedWithinTheTolerance(double tolerance)
        {
            var path = Assert.Single(IfcBackend.Reader.Read(TestFiles.PublicFixture("linear-placement-of-signal.ifc")).Project.Alignments).Path;
            var segments = path.Segments(tolerance);
            // The file is rounded: ends are moved up to the tolerance to connect them.
            AssertFollows(path, segments, tolerance, 2 * tolerance);
            Assert.Contains(segments, s => s.Kind == PathSegmentKind.Line);
            Assert.All(segments, s => Assert.True(s.EndDistance - s.StartDistance > 0.5));
        }

        /// <summary>Without its gradient, vertical curve and cant, a curve is an arc again.</summary>
        [Fact]
        public void Plan_HasArcsForCurvesWithAGradient()
        {
            var path = Path(new[] { Curve(200, 300) }, new[] { Grade(0, 80, 5, 0.02), new VerticalSegment("PARABOLICARC", 80, 120, 6.6, 0.02, -0.01, null) },
                new[] { new CantSegment("LINEARTRANSITION", 0, 200, 0, 0, 0, 0.1) });
            Assert.All(path.Segments(0.001), s => Assert.Equal(PathSegmentKind.Spline, s.Kind));
            var arc = Assert.Single(path.Plan.Segments(0.001));
            Assert.Equal(PathSegmentKind.Arc, arc.Kind);
            Assert.Equal(300, Radius(arc), 1e-4);
            Assert.All(arc.Points, p => Assert.Equal(300, p[2], 1e-9));
        }

        /// <summary>One curve per horizontal segment, straight above or below the 3D line.</summary>
        [Fact]
        public void PublicAlignment_PlanFollowsTheHorizontalLayout()
        {
            var alignment = Assert.Single(IfcBackend.Reader.Read(TestFiles.PublicFixture("linear-placement-of-signal.ifc")).Project.Alignments);
            var plan = alignment.Path.Plan;
            var segments = plan.Segments(0.001);
            Assert.Equal(alignment.Horizontal.Segments.Select(s => s.Type == "LINE" ? PathSegmentKind.Line : s.Type == "CIRCULARARC" ? PathSegmentKind.Arc : PathSegmentKind.Spline),
                Kinds(segments));
            AssertFollows(plan, segments, 0.001, 0.002);
            Assert.Equal(alignment.Path.Length, plan.Length);
            Assert.False(plan.HasCant);
            for (var distance = 0.0; distance < plan.Length; distance += 50)
            {
                double[] expected = alignment.Path.PlacementAt(distance).Origin, actual = plan.PlacementAt(distance).Origin;
                Assert.Equal(expected[0], actual[0], 1e-9);
                Assert.Equal(expected[1], actual[1], 1e-9);
                Assert.Equal(alignment.Placement.Origin[2], actual[2], 1e-9);
            }
        }

        [Fact]
        public void BoundariesWithinTheTolerance_AreOne()
        {
            var path = Path(new[] { Straight(50), new HorizontalSegment("LINE", 50, 50, 50 * Math.Cos(0.3), 50 * Math.Sin(0.3), 0.3, 0, 0) },
                new[] { Grade(0, 50.0004, 0, 0.01), Grade(50.0004, 49.9996, 0.500004, 0.03) });
            var segments = path.Segments(0.001);
            Assert.Equal(2, segments.Count);
            AssertFollows(path, segments, 0.001);
        }

        /// <summary>A step in height between two vertical segments is closed with a line, a small one by moving the end.</summary>
        [Theory]
        [InlineData(0.5, 3)]
        [InlineData(0.0005, 2)]
        public void Gap_IsClosed(double step, int count)
        {
            var path = Path(new[] { Straight(100) }, new[] { Grade(0, 50, 0, 0), Grade(50, 50, step, 0) });
            var segments = path.Segments(0.001);
            Assert.Equal(count, segments.Count);
            for (int i = 1; i < segments.Count; i++) Assert.Equal(segments[i - 1].Points.Last(), segments[i].Points[0]);
        }

        [Theory]
        [InlineData(0)]
        [InlineData(-1)]
        [InlineData(double.NaN)]
        [InlineData(double.PositiveInfinity)]
        public void InvalidTolerance_IsRejected(double tolerance) =>
            Assert.Throws<ArgumentOutOfRangeException>(() => Path(new[] { Straight(10) }).Segments(tolerance));

        /// <summary>Segments are in order, connected, cover the line and lie on it; splines also at the same distance.</summary>
        private static void AssertFollows(AlignmentPath path, IReadOnlyList<PathSegment> segments, double tolerance, double? allowed = null)
        {
            Assert.Equal(0, segments[0].StartDistance);
            Assert.Equal(path.Length, segments[segments.Count - 1].EndDistance, 1e-9);
            for (int i = 1; i < segments.Count; i++)
            {
                Assert.Equal(segments[i - 1].EndDistance, segments[i].StartDistance);
                Assert.Equal(segments[i - 1].Points.Last(), segments[i].Points[0]);
            }
            foreach (var segment in segments)
            {
                if (segment.Kind == PathSegmentKind.Spline) Assert.Equal(segment.Points.Count + segment.Degree - 1, segment.Knots.Count);
                for (int i = 0; i <= 200; i++)
                {
                    var distance = segment.StartDistance + (segment.EndDistance - segment.StartDistance) * i / 200;
                    var deviation = Deviation(segment, distance, path.PlacementAt(distance).Origin);
                    Assert.True(deviation <= (allowed ?? tolerance + 1e-8), $"The {segment.Kind} is {deviation} m away at {distance} m.");
                }
            }
        }

        internal static double Deviation(PathSegment segment, double distance, double[] point)
        {
            if (segment.Kind == PathSegmentKind.Spline) return Length(Minus(Evaluate(segment, distance), point));
            if (segment.Kind == PathSegmentKind.Line)
            {
                double[] along = Minus(segment.Points[1], segment.Points[0]), to = Minus(point, segment.Points[0]);
                return Length(Cross(along, to)) / Length(along);
            }
            var (center, normal, radius) = Circle(segment);
            var offset = Minus(point, center);
            double up = Dot(offset, normal), across = Math.Sqrt(Math.Max(0, Dot(offset, offset) - up * up));
            return Math.Sqrt(up * up + (across - radius) * (across - radius));
        }

        private static double Radius(PathSegment arc) => Circle(arc).Radius;

        private static (double[] Center, double[] Normal, double Radius) Circle(PathSegment arc)
        {
            double[] a = Minus(arc.Points[1], arc.Points[0]), b = Minus(arc.Points[2], arc.Points[0]), n = Cross(a, b);
            double aa = Dot(a, a), bb = Dot(b, b), nn = Dot(n, n);
            double[] u = Cross(b, n), v = Cross(n, a);
            var offset = Enumerable.Range(0, 3).Select(i => (aa * u[i] + bb * v[i]) / (2 * nn)).ToArray();
            return (offset.Select((c, i) => c + arc.Points[0][i]).ToArray(), n.Select(c => c / Math.Sqrt(nn)).ToArray(), Length(offset));
        }

        private static double[] Evaluate(PathSegment spline, double t)
        {
            // de Boor with the two superfluous knots that this convention leaves out.
            int p = spline.Degree;
            var knots = new[] { spline.Knots[0] }.Concat(spline.Knots).Append(spline.Knots.Last()).ToArray();
            var k = p;
            while (k < spline.Points.Count - 1 && knots[k + 1] <= t) k++;
            var d = Enumerable.Range(0, p + 1).Select(j => (double[])spline.Points[j + k - p].Clone()).ToArray();
            for (int r = 1; r <= p; r++)
                for (int j = p; j >= r; j--)
                {
                    var alpha = (t - knots[j + k - p]) / (knots[j + 1 + k - r] - knots[j + k - p]);
                    for (int i = 0; i < 3; i++) d[j][i] = (1 - alpha) * d[j - 1][i] + alpha * d[j][i];
                }
            return d[p];
        }

        // Relative to the first point: the coordinates are too large for differences.
        private static PathSegment Local(PathSegment s) => new PathSegment(s.Kind, s.StartDistance, s.EndDistance,
            s.Points.Select(p => Minus(p, s.Points[0])).ToList(), s.Degree, s.Knots);

        private const double H = 0.01;

        private static double[] Derivative(PathSegment spline, double t)
        {
            var local = Local(spline);
            return Minus(Evaluate(local, t + H), Evaluate(local, t - H)).Select(c => c / (2 * H)).ToArray();
        }

        private static double PlanCurvature(PathSegment spline, double t)
        {
            var local = Local(spline);
            double[] a = Evaluate(local, t - H), b = Evaluate(local, t), c = Evaluate(local, t + H);
            double[] first = Minus(c, a).Select(x => x / (2 * H)).ToArray(), second = a.Select((x, i) => (x - 2 * b[i] + c[i]) / (H * H)).ToArray();
            return (first[0] * second[1] - first[1] * second[0]) / Math.Pow(first[0] * first[0] + first[1] * first[1], 1.5);
        }

        private static double[] Minus(double[] a, double[] b) => new[] { a[0] - b[0], a[1] - b[1], a[2] - b[2] };
        private static double Dot(double[] a, double[] b) => a[0] * b[0] + a[1] * b[1] + a[2] * b[2];
        private static double Length(double[] a) => Math.Sqrt(Dot(a, a));
        private static double[] Cross(double[] a, double[] b) =>
            new[] { a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0] };
    }
}
