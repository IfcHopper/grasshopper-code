using System;
using System.Linq;
using IfcHopper.Core.Model;
using Xunit;

namespace IfcHopper.Tests
{
    public class LayoutDesignTests
    {
        private const double Precision = 1e-6;

        private static (double X, double Y) Point(Alignment alignment, double distance)
        {
            var origin = alignment.Path.PlacementAt(distance).Origin;
            return (origin[0], origin[1]);
        }

        private static double Height(Alignment alignment, double distance) => alignment.Path.PlacementAt(distance).Origin[2];

        private static void Near((double X, double Y) expected, (double X, double Y) actual, double tolerance = Precision)
        {
            Assert.InRange(actual.X, expected.X - tolerance, expected.X + tolerance);
            Assert.InRange(actual.Y, expected.Y - tolerance, expected.Y + tolerance);
        }

        [Fact]
        public void TwoVertices_GiveOneStraight()
        {
            var design = LayoutDesign.Horizontal(new[] { (10.0, 20.0), (40.0, 60.0) }, Array.Empty<(double, double, double, string)>());

            var segment = Assert.Single(design.Layout.Segments);
            Assert.Equal("LINE", segment.Type);
            Assert.Equal(50, segment.Length, 9);
            Assert.Equal(Math.Atan2(40, 30), segment.StartDirection, 12);
            Assert.Empty(design.Curves);
        }

        [Fact]
        public void ArcOnly_TouchesBothStraightsAtTheTangentLength()
        {
            const double radius = 100;
            var design = LayoutDesign.Horizontal(new[] { (0.0, 0.0), (300.0, 0.0), (300.0, 300.0) }, new[] { (radius, 0.0, 0.0, (string)null) });

            var curve = Assert.Single(design.Curves);
            Assert.Equal(Math.PI / 2, curve.Deflection, 12);
            Assert.Equal(radius, curve.Radius, 12);
            // T = R tan(Δ/2) = R for a quarter turn.
            Assert.Equal(radius, curve.TangentIn, 6);
            Assert.Equal(radius, curve.TangentOut, 6);
            Assert.Equal(new[] { "LINE", "CIRCULARARC", "LINE" }, design.Layout.Segments.Select(s => s.Type));
            Assert.Equal(200, design.Layout.Segments[0].Length, 6);
            Assert.Equal(radius * Math.PI / 2, design.Layout.Segments[1].Length, 6);
            Assert.Equal(200, curve.StartDistance, 6);
            Assert.Equal(200 + radius * Math.PI / 2, curve.EndDistance, 6);

            var alignment = new Alignment("A", design.Layout);
            Near((300, 300), Point(alignment, alignment.Path.Length));
            Near((300, 100), Point(alignment, curve.EndDistance));
        }

        [Fact]
        public void Clothoids_FollowTheClassicalShiftAndTangentLength()
        {
            const double radius = 400, transition = 80;
            var deflection = 40 * Math.PI / 180;
            var vertices = new[] { (0.0, 0.0), (500.0, 0.0), (500 + 500 * Math.Cos(deflection), 500 * Math.Sin(deflection)) };
            var design = LayoutDesign.Horizontal(vertices, new[] { (radius, transition, transition, "clothoid") });

            var curve = design.Curves[0];
            Assert.Equal(new[] { "LINE", "CLOTHOID", "CIRCULARARC", "CLOTHOID", "LINE" }, design.Layout.Segments.Select(s => s.Type));
            Assert.Equal(radius * deflection - transition, curve.ArcLength, 6);
            // Shift p and the distance k of its foot from the start, to the terms that matter here.
            double p = transition * transition / (24 * radius) - Math.Pow(transition, 4) / (2688 * Math.Pow(radius, 3));
            double k = transition / 2 - Math.Pow(transition, 3) / (240 * radius * radius);
            Assert.Equal((radius + p) * Math.Tan(deflection / 2) + k, curve.TangentIn, 3);
            Assert.Equal(curve.TangentIn, curve.TangentOut, 6);

            var alignment = new Alignment("A", design.Layout);
            Near(vertices[2], Point(alignment, alignment.Path.Length));
            var end = alignment.Path.PlacementAt(alignment.Path.Length);
            Assert.Equal(Math.Cos(deflection), end.XAxis[0], 9);
            Assert.Equal(Math.Sin(deflection), end.XAxis[1], 9);
        }

        [Fact]
        public void RightTurnsAndOtherTransitions_ReachTheLastVertex()
        {
            var vertices = new[] { (0.0, 0.0), (600.0, 100.0), (1200.0, -300.0), (1800.0, -200.0) };
            var design = LayoutDesign.Horizontal(vertices, new[] { (350.0, 60.0, 40.0, "BLOSSCURVE"), (500.0, 0.0, 90.0, "HELMERTCURVE") });

            Assert.True(design.Curves[0].Radius < 0);
            Assert.True(design.Curves[1].Radius > 0);
            Assert.Contains(design.Layout.Segments, s => s.Type == "BLOSSCURVE");
            Assert.Contains(design.Layout.Segments, s => s.Type == "HELMERTCURVE");
            var alignment = new Alignment("A", design.Layout);
            Near(vertices[3], Point(alignment, alignment.Path.Length));
            Assert.True(design.Curves[0].EndDistance < design.Curves[1].StartDistance);
        }

        [Fact]
        public void StraightVertex_GivesNoCurveAndOneStraight()
        {
            var design = LayoutDesign.Horizontal(new[] { (0.0, 0.0), (100.0, 0.0), (250.0, 0.0) }, new[] { (300.0, 50.0, 50.0, "CLOTHOID") });

            var segment = Assert.Single(design.Layout.Segments);
            Assert.Equal(250, segment.Length, 9);
            Assert.Equal(0, design.Curves[0].Radius);
        }

        [Fact]
        public void OverlappingCurves_NameBothVertices()
        {
            var vertices = new[] { (0.0, 0.0), (1000.0, 0.0), (1100.0, 100.0), (2100.0, 100.0) };
            var error = Assert.Throws<ArgumentException>(() => LayoutDesign.Horizontal(vertices, new[] { (500.0, 0.0, 0.0, (string)null), (500.0, 0.0, 0.0, (string)null) }));

            Assert.Contains("vertex 1 and vertex 2 overlap", error.Message);
        }

        [Theory]
        [InlineData(400, 300, 300, "transitions turn")]
        [InlineData(0, 0, 0, "radius larger than 0")]
        [InlineData(400, -10, 0, "cannot be negative")]
        public void UnusableCurves_NameTheVertex(double radius, double transitionIn, double transitionOut, string problem)
        {
            var vertices = new[] { (0.0, 0.0), (1000.0, 0.0), (2000.0, 300.0) };
            var error = Assert.Throws<ArgumentException>(() => LayoutDesign.Horizontal(vertices, new[] { (radius, transitionIn, transitionOut, "CLOTHOID") }));

            Assert.StartsWith("Vertex 1:", error.Message);
            Assert.Contains(problem, error.Message);
        }

        [Fact]
        public void TurningBackAndUnknownTypes_AreErrors()
        {
            Assert.Contains("turns back", Assert.Throws<ArgumentException>(() =>
                LayoutDesign.Horizontal(new[] { (0.0, 0.0), (100.0, 0.0), (0.0, 0.0) }, new[] { (10.0, 0.0, 0.0, (string)null) })).Message);
            Assert.Contains("VIENNESEBEND", Assert.Throws<ArgumentException>(() =>
                LayoutDesign.Horizontal(new[] { (0.0, 0.0), (500.0, 0.0), (900.0, 300.0) }, new[] { (400.0, 50.0, 50.0, "VIENNESEBEND") })).Message);
            Assert.Contains("curves for 1", Assert.Throws<ArgumentException>(() =>
                LayoutDesign.Horizontal(new[] { (0.0, 0.0), (500.0, 0.0), (900.0, 300.0) }, Array.Empty<(double, double, double, string)>())).Message);
        }

        [Fact]
        public void VerticalParabolas_HaveTheirLengthFromRadiusAndGradients()
        {
            var vertices = new[] { (0.0, 10.0), (100.0, 12.0), (200.0, 10.0) };
            var design = LayoutDesign.Vertical(vertices, new[] { (2500.0, (string)null) });

            var curve = design.Curves[0];
            Assert.Equal(100, curve.Length, 9);
            Assert.Equal(-2500, curve.Radius, 9);
            Assert.Equal(50, curve.StartDistance, 9);
            Assert.Equal(new[] { "CONSTANTGRADIENT", "PARABOLICARC", "CONSTANTGRADIENT" }, design.Layout.Segments.Select(s => s.Type));
            Assert.Equal(-2500, design.Layout.Segments[1].Radius.Value, 6);

            var alignment = new Alignment("A", LayoutDesign.Horizontal(new[] { (0.0, 0.0), (200.0, 0.0) }, Array.Empty<(double, double, double, string)>()).Layout, design.Layout);
            Assert.Equal(10, Height(alignment, 200), 6);
            // The parabola passes half way between the vertex and the chord of its ends: 12 - (12 - 11) / 2.
            Assert.Equal(11.5, Height(alignment, 100), 6);
        }

        [Fact]
        public void VerticalArcs_TouchTheGradients()
        {
            var vertices = new[] { (20.0, 0.0), (220.0, -8.0), (420.0, 4.0) };
            var design = LayoutDesign.Vertical(vertices, new[] { (3000.0, "circulararc") });

            var curve = design.Curves[0];
            Assert.True(curve.Radius > 0);
            Assert.Equal("CIRCULARARC", design.Layout.Segments[1].Type);
            Assert.Equal(20, design.Layout.Segments[0].StartDistance, 9);
            var alignment = new Alignment("A", LayoutDesign.Horizontal(new[] { (0.0, 0.0), (500.0, 0.0) }, Array.Empty<(double, double, double, string)>()).Layout, design.Layout);
            // On the gradients before and after the curve.
            Assert.Equal(-0.04 * (curve.StartDistance - 20), Height(alignment, curve.StartDistance), 6);
            Assert.Equal(-8 + 0.06 * curve.TangentOut, Height(alignment, curve.EndDistance), 6);
            Assert.Equal(4, Height(alignment, 420), 6);
        }

        [Fact]
        public void VerticalVertexWithoutRadius_ChangesGradientAbruptly()
        {
            var design = LayoutDesign.Vertical(new[] { (0.0, 0.0), (100.0, 1.0), (200.0, 1.0) }, new[] { (0.0, (string)null) });

            Assert.Equal(new[] { 0.01, 0.0 }, design.Layout.Segments.Select(s => Math.Round(s.StartGradient, 9)));
            Assert.Equal(0, design.Curves[0].Length);
        }

        [Fact]
        public void VerticalProblems_AreErrors()
        {
            Assert.Contains("vertex 1 and vertex 2 overlap", Assert.Throws<ArgumentException>(() =>
                LayoutDesign.Vertical(new[] { (0.0, 0.0), (200.0, 3.0), (250.0, 0.0), (450.0, 3.0) }, new[] { (5000.0, (string)null), (5000.0, (string)null) })).Message);
            Assert.Contains("distances must increase", Assert.Throws<ArgumentException>(() =>
                LayoutDesign.Vertical(new[] { (0.0, 0.0), (100.0, 3.0), (100.0, 0.0) }, new[] { (500.0, (string)null) })).Message);
            Assert.StartsWith("Vertex 1:", Assert.Throws<ArgumentException>(() =>
                LayoutDesign.Vertical(new[] { (0.0, 0.0), (100.0, 3.0), (200.0, 0.0) }, new[] { (-500.0, (string)null) })).Message);
        }
    }
}
