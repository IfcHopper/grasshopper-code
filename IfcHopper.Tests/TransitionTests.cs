using System;
using System.Linq;
using IfcHopper.Core.Geometry;
using IfcHopper.Core.IO;
using IfcHopper.Core.Model;
using Xbim.Ifc4x3.GeometricConstraintResource;
using Xbim.Ifc4x3.GeometryResource;
using Xbim.Ifc4x3.MeasureResource;
using Xbim.Ifc4x3.ProductExtension;
using Xbim.IO.Memory;
using Xunit;

namespace IfcHopper.Tests
{
    /// <summary>
    /// Transition curves and cant. Expected values come from integrating the curvature formulas of the specification numerically, and from the
    /// worked example that accompanies the public cosine cant fixture.
    /// </summary>
    public class TransitionTests
    {
        private const string CantFixture = "segmented-reference-curve.ifc";
        private const double L = 100, Gauge = 1.5, GravityHeight = 1.8;

        /// <summary>Share of the change in curvature or cant at ξ = s / L, as printed in the segment type enumerations of the specification.</summary>
        private static double Share(string type, double x)
        {
            switch (type)
            {
                case "CLOTHOID":
                case "LINEARTRANSITION": return x;
                case "HELMERTCURVE": return x <= 0.5 ? 2 * x * x : 1 - 2 * Math.Pow(1 - x, 2);
                case "BLOSSCURVE": return (3 - 2 * x) * x * x;
                case "COSINECURVE": return 0.5 * (1 - Math.Cos(Math.PI * x));
                case "SINECURVE": return x - Math.Sin(2 * Math.PI * x) / (2 * Math.PI);
                case "VIENNESEBEND": return Math.Pow(x, 4) * (35 - 84 * x + 70 * x * x - 20 * x * x * x);
                default: throw new ArgumentOutOfRangeException(nameof(type));
            }
        }

        [Theory]
        [InlineData("CLOTHOID", 0, 300)]
        [InlineData("CLOTHOID", -1000, -300)]
        [InlineData("CLOTHOID", 300, -300)]
        [InlineData("CLOTHOID", 1000, 999.99)]
        [InlineData("HELMERTCURVE", 0, 300)]
        [InlineData("HELMERTCURVE", -300, -1000)]
        [InlineData("BLOSSCURVE", 0, 300)]
        [InlineData("BLOSSCURVE", -300, 0)]
        [InlineData("COSINECURVE", 0, -300)]
        [InlineData("COSINECURVE", 1000, 300)]
        [InlineData("SINECURVE", 0, 300)]
        [InlineData("SINECURVE", -1000, -300)]
        [InlineData("VIENNESEBEND", 0, 300)]
        [InlineData("VIENNESEBEND", -300, -1000)]
        public void HorizontalTransition_FollowsItsCurvature(string type, double startRadius, double endRadius)
        {
            double k0 = startRadius == 0 ? 0 : 1 / startRadius, k1 = endRadius == 0 ? 0 : 1 / endRadius;
            // The outer rail is raised: the right one in left turns.
            double cant0 = 30 * k0, cant1 = 30 * k1;
            var cant = new CantLayout(new[] { Cant(type == "CLOTHOID" ? "LINEARTRANSITION" : type, cant0, cant1) }, Gauge);
            var curve = LayoutCurves.Build(new HorizontalLayout(new[] { new HorizontalSegment(type, 0, L, 10, 20, 0.4, startRadius, endRadius, GravityHeight) }), null, cant);

            double Curvature(double s)
            {
                var x = s / L;
                var gravity = type == "VIENNESEBEND"
                    ? -420 * GravityHeight * (cant1 - cant0) / Gauge / (L * L) * (1 - 4 * x + 5 * x * x - 2 * x * x * x) * x * x : 0;
                return k0 + (k1 - k0) * Share(type, x) + gravity;
            }

            foreach (var distance in new[] { 17.0, 50, 83, L })
            {
                var (point, heading) = Integrate(Curvature, distance, 10, 20, 0.4);
                var actual = curve.At(distance);
                Assert.Equal(point[0], actual.Point[0], 1e-7);
                Assert.Equal(point[1], actual.Point[1], 1e-7);
                Assert.Equal(heading, actual.Angle, 1e-9);
            }
        }

        /// <summary>The cubic y = x³·(κ1 - κ0) / (6·L), used from where the clothoid it approximates has the start curvature.</summary>
        [Theory]
        [InlineData(0, 300)]
        [InlineData(1000, 300)]
        [InlineData(-300, 0)]
        public void CubicTransition_IsACubicParabola(double startRadius, double endRadius)
        {
            double k0 = startRadius == 0 ? 0 : 1 / startRadius, k1 = endRadius == 0 ? 0 : 1 / endRadius, a = (k1 - k0) / (6 * L);
            var curve = LayoutCurves.Build(new HorizontalLayout(new[] { new HorizontalSegment("CUBIC", 0, L, 0, 0, 0, startRadius, endRadius) }), null);

            // Walk along the cubic by arc length from its straight point.
            double AtLength(double u)
            {
                const int steps = 200000;
                double x = 0, h = u / steps;
                for (int i = 0; i < steps; i++)
                {
                    var middle = x + h / 2 / Math.Sqrt(1 + Math.Pow(3 * a * x * x, 2));
                    x += h / Math.Sqrt(1 + Math.Pow(3 * a * middle * middle, 2));
                }
                return x;
            }
            double start = k0 / (k1 - k0) * L, x0 = AtLength(start), x1 = AtLength(start + L), turn = -Math.Atan(3 * a * x0 * x0);
            double dx = x1 - x0, dy = a * (x1 * x1 * x1 - x0 * x0 * x0);
            var end = curve.At(L);
            Assert.Equal(dx * Math.Cos(turn) - dy * Math.Sin(turn), end.Point[0], 1e-6);
            Assert.Equal(dx * Math.Sin(turn) + dy * Math.Cos(turn), end.Point[1], 1e-6);
            Assert.Equal(Math.Atan(3 * a * x1 * x1) + turn, end.Angle, 1e-8);
        }

        /// <summary>The spirals of IFC, with the terms that express each transition from κ0 = 1/1000 to κ1 = 1/300, give the curve of the layout.</summary>
        [Theory]
        [InlineData("BLOSSCURVE")]
        [InlineData("COSINECURVE")]
        [InlineData("SINECURVE")]
        public void Spirals_MatchTheLayout(string type)
        {
            double k0 = 1.0 / 1000, change = 1.0 / 300 - k0;
            var origin = new[] { 0.0, 0 };
            // A term A_i stands for the coefficient sign(A_i)/|A_i|^(i+1) of s^i.
            double Term(double coefficient, int power) => Math.Sign(coefficient) * Math.Pow(Math.Abs(coefficient), -1.0 / (power + 1));
            var spiral = type == "BLOSSCURVE" ? SpiralCurve.Polynomial(origin, 0, 1 / k0, null, Term(3 * change / (L * L), 2), Term(-2 * change / (L * L * L), 3))
                : type == "COSINECURVE" ? SpiralCurve.Cosine(origin, 0, -2 / change, 1 / (k0 + change / 2), L)
                : SpiralCurve.Sine(origin, 0, -2 * Math.PI / change, Term(change / L, 1), 1 / k0, L);

            var layout = LayoutCurves.Build(new HorizontalLayout(new[] { new HorizontalSegment(type, 0, L, 0, 0, 0, 1000, 300) }), null);
            foreach (var distance in new[] { 25.0, 60, L })
            {
                var expected = layout.At(distance);
                Assert.Equal(expected.Point[0], spiral.Point(distance)[0], 1e-9);
                Assert.Equal(expected.Point[1], spiral.Point(distance)[1], 1e-9);
                Assert.Equal(expected.Angle, spiral.Angle(distance), 1e-12);
            }
        }

        [Fact]
        public void Spirals_RejectZeroTerms()
        {
            Assert.Throws<ArgumentException>(() => SpiralCurve.Polynomial(new[] { 0.0, 0 }, 0, null, 0));
            Assert.Throws<ArgumentException>(() => SpiralCurve.Cosine(new[] { 0.0, 0 }, 0, 0, null, L));
        }

        [Theory]
        [InlineData("LINEARTRANSITION")]
        [InlineData("HELMERTCURVE")]
        [InlineData("BLOSSCURVE")]
        [InlineData("COSINECURVE")]
        [InlineData("SINECURVE")]
        [InlineData("VIENNESEBEND")]
        public void CantTransition_RaisesAndTilts(string type)
        {
            var cant = new CantLayout(new[]
            {
                new CantSegment("CONSTANTCANT", 0, 50, 0, 0, 0.03, 0.03),
                new CantSegment(type, 50, L, 0, 0, 0.03, 0.12),
            }, Gauge);
            var curve = LayoutCurves.Build(new HorizontalLayout(new[] { new HorizontalSegment("LINE", 0, 200, 0, 0, 0, 0, 0) }), null, cant);

            foreach (var (distance, share) in new[] { (20.0, 0.0), (50, 0), (80, Share(type, 0.3)), (130, Share(type, 0.8)), (150, 1), (190, 1) })
            {
                var raised = 0.03 + share * 0.09;
                var at = curve.At(distance);
                Assert.Equal(raised / 2, at.Point[2], 1e-12);
                Assert.Equal(Math.Asin(raised / Gauge), at.Tilt, 1e-12);

                // The right rail is raised and the left one stays at the height of the vertical layout.
                var (_, y, _) = AlignmentCurve.Axes(at.Angle, at.Tilt);
                Assert.Equal(raised, at.Point[2] - Gauge / 2 * y[2], 1e-12);
                Assert.Equal(0, at.Point[2] + Gauge / 2 * y[2], 1e-12);
            }
        }

        [Fact]
        public void VienneseBend_NeedsCantAndGravityHeight()
        {
            HorizontalLayout Bend(double? height) => new HorizontalLayout(new[] { new HorizontalSegment("VIENNESEBEND", 0, L, 0, 0, 0, 0, 300, height) });
            var cant = new CantLayout(new[] { Cant("VIENNESEBEND", 0, 0.1) }, Gauge);
            Assert.Contains("cant layout", Assert.Throws<ArgumentException>(() => LayoutCurves.Build(Bend(GravityHeight), null)).Message);
            Assert.Contains("gravity", Assert.Throws<ArgumentException>(() => LayoutCurves.Build(Bend(null), null, cant)).Message);
        }

        /// <summary>Files differ in whether the radius of a crest is negative: the gradients decide.</summary>
        [Theory]
        [InlineData(5000)]
        [InlineData(-5000)]
        public void VerticalArc_TurnsTowardsItsEndGradient(double radius)
        {
            var horizontal = new HorizontalLayout(new[] { new HorizontalSegment("LINE", 0, L, 0, 0, 0, 0, 0) });
            var end = Math.Sin(Math.Atan(0.01)) - L / 5000;
            var vertical = new VerticalLayout(new[] { new VerticalSegment("CIRCULARARC", 0, L, 5, 0.01, Math.Tan(Math.Asin(end)), radius) });
            // A crest of radius R from 1 % to about -1 %: the height changes by R·(cos θ1 - cos θ0).
            Assert.Equal(5 + 5000 * (Math.Cos(Math.Asin(end)) - Math.Cos(Math.Atan(0.01))), LayoutCurves.Build(horizontal, vertical).At(L).Point[2], 1e-6);
            Assert.True(LayoutCurves.Build(horizontal, vertical).At(L / 2).Point[2] > 5.2);
        }

        /// <summary>The worked example of the fixture's README: cosine cant from 0.16 m on the right rail to none over 100 m, rail head distance 1.5 m.</summary>
        [Fact]
        public void PublicCosineCant_MatchesItsWorkedExample()
        {
            var alignment = Assert.Single(IfcBackend.Reader.Read(TestFiles.PublicFixture(CantFixture)).Project.Alignments);
            Assert.Empty(alignment.PathWarnings);
            Assert.True(alignment.Path.HasCant);
            Assert.Equal("COSINECURVE", Assert.Single(alignment.Horizontal.Segments).Type);

            var start = alignment.Path.PlacementAt(0);
            Assert.Equal(0.08, start.Origin[2], 1e-9);
            AssertClose(new[] { 0, 0.10606, 0.99436 }, start.ZAxis, 1e-5);

            var middle = alignment.Path.PlacementAt(50);
            Assert.Equal(0.04, middle.Origin[2], 1e-9);
            // Half the tilt at the start, as the example explains. (Its printed result, 0.05234, does not follow from its own start angle of 1.46454.)
            var left = new[] { -middle.XAxis[1], middle.XAxis[0], 0 };
            Assert.Equal(0.05313, middle.ZAxis.Zip(left, (a, b) => a * b).Sum(), 1e-4);
            Assert.Equal(0, middle.ZAxis.Zip(middle.XAxis, (a, b) => a * b).Sum(), 1e-12);

            var end = alignment.Path.PlacementAt(100);
            // Position after the transition as stored in the file.
            AssertClose(new[] { 98.9298874325988, 13.1346246945757, 0 }, end.Origin, 1e-6);
            AssertClose(new[] { 0.0, 0, 1 }, end.ZAxis, 1e-9);
        }

        /// <summary>A linear placement on a curve with cant has tilted axes; its offsets stay horizontal and vertical.</summary>
        [Fact]
        public void LinearPlacement_OnCant_IsTilted()
        {
            var path = TestFiles.NewPath();
            using (var ifc = MemoryModel.OpenRead(TestFiles.PublicFixture(CantFixture)))
            {
                using (var txn = ifc.BeginTransaction("Place the referent on the cant curve"))
                {
                    var i = ifc.Instances;
                    i.OfType<IfcReferent>().Single().ObjectPlacement = i.New<IfcLinearPlacement>(p => p.RelativePlacement = i.New<IfcAxis2PlacementLinear>(a =>
                        a.Location = i.New<IfcPointByDistanceExpression>(e =>
                        {
                            e.DistanceAlong = new IfcLengthMeasure(0);
                            e.OffsetLateral = 2;
                            e.OffsetVertical = 3;
                            e.BasisCurve = i.OfType<IfcSegmentedReferenceCurve>().Single();
                        })));
                    txn.Commit();
                }
                using (var stream = System.IO.File.Create(path)) ifc.SaveAsStep21(stream);
            }
            var placement = Assert.Single(Assert.Single(IfcBackend.Reader.Read(path).Project.Alignments).Referents).Placement;
            AssertClose(new[] { 0, 2, 3.08 }, placement.Origin, 1e-9);
            AssertClose(new[] { 1.0, 0, 0 }, placement.XAxis, 1e-9);
            AssertClose(new[] { 0, 0.10606, 0.99436 }, placement.ZAxis, 1e-5);
        }

        [Fact]
        public void CantThatDiffersFromTheLayout_IsReported()
        {
            var path = TestFiles.NewPath();
            using (var ifc = MemoryModel.OpenRead(TestFiles.PublicFixture(CantFixture)))
            {
                using (var txn = ifc.BeginTransaction("Raise the other rail"))
                {
                    // The same height at the track centre, but tilted to the other side.
                    var segment = ifc.Instances.OfType<IfcAlignmentSegment>().Select(s => s.DesignParameters).OfType<IfcAlignmentCantSegment>()
                        .Single(s => (double)s.HorizontalLength > 0);
                    segment.StartCantLeft = 0.16;
                    segment.StartCantRight = 0;
                    txn.Commit();
                }
                using (var stream = System.IO.File.Create(path)) ifc.SaveAsStep21(stream);
            }
            var alignment = Assert.Single(IfcBackend.Reader.Read(path).Project.Alignments);
            Assert.Contains("0.16 m", Assert.Single(alignment.PathWarnings));
        }

        /// <summary>Height and tilt by cant are sampled too, though the line itself is straight.</summary>
        [Fact]
        public void Stations_FollowTheCant()
        {
            var cant = new CantLayout(new[] { Cant("SINECURVE", 0, 0.15) }, Gauge);
            var curve = LayoutCurves.Build(new HorizontalLayout(new[] { new HorizontalSegment("LINE", 0, L, 0, 0, 0, 0, 0) }), null, cant);
            const double tolerance = 0.001, reach = 5;
            var stations = curve.Stations(0, L, tolerance, reach);
            double Height(double s) => curve.At(s).Point[2] - reach * AlignmentCurve.Axes(0, curve.At(s).Tilt).Y[2];
            for (var s = 0.1; s < L; s += 0.37)
            {
                var i = stations.FindIndex(t => t >= s);
                double a = stations[i - 1], b = stations[i], f = (s - a) / (b - a);
                Assert.InRange(Math.Abs(Height(s) - (1 - f) * Height(a) - f * Height(b)), 0, tolerance);
            }
            Assert.True(stations.Count < 40);
        }

        /// <summary>Cant given as the height difference of the rails, positive when the right one is higher.</summary>
        private static CantSegment Cant(string type, double start, double end) =>
            new CantSegment(type, 0, L, Math.Max(0, -start), Math.Max(0, -end), Math.Max(0, start), Math.Max(0, end));

        private static (double[] Point, double Heading) Integrate(Func<double, double> curvature, double distance, double x, double y, double heading)
        {
            const int steps = 100000;
            var h = distance / steps;
            for (int i = 0; i < steps; i++)
            {
                var turn = curvature((i + 0.5) * h) * h;
                x += h * Math.Cos(heading + turn / 2);
                y += h * Math.Sin(heading + turn / 2);
                heading += turn;
            }
            return (new[] { x, y }, heading);
        }

        private static void AssertClose(double[] expected, double[] actual, double tolerance)
        {
            Assert.Equal(expected.Length, actual.Length);
            for (int i = 0; i < expected.Length; i++) Assert.Equal(expected[i], actual[i], tolerance);
        }
    }
}
