using System;
using System.Collections.Generic;
using System.Linq;
using IfcHopper.Core.Geometry;
using IfcHopper.Core.Model;
using Xunit;
using Xunit.Abstractions;

namespace IfcHopper.Tests
{
    /// <summary>Layouts fitted to the samples of known layouts, and of curves without transitions.</summary>
    public class LayoutFitTests
    {
        private readonly ITestOutputHelper _output;

        public LayoutFitTests(ITestOutputHelper output) => _output = output;

        /// <summary>Samples every <paramref name="spacing"/> metres, with the curvature from the change of direction.</summary>
        private static List<CurveSample> Samples(AlignmentPath path, double spacing = 1, double noise = 0)
        {
            var random = new Random(7);
            var count = (int)Math.Round(path.Length / spacing);
            double Direction(double d) => Math.Atan2(path.PlacementAt(d).XAxis[1], path.PlacementAt(d).XAxis[0]);
            return Enumerable.Range(0, count + 1).Select(i =>
            {
                var d = path.Length * i / count;
                var p = path.PlacementAt(d).Origin;
                const double h = 0.01;
                var curvature = Math.IEEERemainder(Direction(d + h) - Direction(d - h), 2 * Math.PI) / (2 * h);
                return new CurveSample(d, p[0], p[1], Direction(d), curvature + noise * (random.NextDouble() - 0.5));
            }).ToList();
        }

        private static AlignmentPath Path(HorizontalLayout layout) => new Alignment("A", layout).Path;

        [Fact]
        public void ClothoidLayout_IsFoundAgain()
        {
            var layout = HorizontalLayout.Create(100, 200, 0.3, new[]
            {
                ("LINE", 100.0, 0.0, 0.0), ("CLOTHOID", 80, 0, 300), ("CIRCULARARC", 120, 300, 300), ("CLOTHOID", 80, 300, 0), ("LINE", 60, 0, 0),
                ("CLOTHOID", 50, 0, -250), ("CIRCULARARC", 70, -250, -250), ("CLOTHOID", 50, -250, 0), ("LINE", 40, 0, 0),
            });
            var fit = LayoutFit.Horizontal(Samples(Path(layout)), 0.005);
            _output.WriteLine($"{fit.Deviation} at {fit.DeviationAt}: " + string.Join(" | ", fit.Layout.Segments.Select(s => $"{s.Type} {s.Length:0.##} {s.StartRadius:0.#}→{s.EndRadius:0.#}")));
            Assert.True(fit.Deviation <= 0.005, $"{fit.Deviation}");
            Assert.Equal(layout.Segments.Select(s => s.Type), fit.Layout.Segments.Select(s => s.Type));
            for (int i = 0; i < layout.Segments.Count; i++)
            {
                Assert.Equal(layout.Segments[i].Length, fit.Layout.Segments[i].Length, 0);
                Assert.True(Math.Abs(layout.Segments[i].StartRadius - fit.Layout.Segments[i].StartRadius) <= 2, $"{i}: {fit.Layout.Segments[i].StartRadius}");
            }
            // It starts where the curve starts, in its direction.
            Assert.Equal((100.0, 200.0, 0.3), (fit.Layout.Segments[0].StartX, fit.Layout.Segments[0].StartY, Math.Round(fit.Layout.Segments[0].StartDirection, 12)));
        }

        /// <summary>Reverse transitions meet at a curvature of their own; Bloss curves fit with their own shape.</summary>
        [Fact]
        public void ReverseBlossCurves_AreFound()
        {
            var layout = HorizontalLayout.Create(0, 0, 0, new[]
            {
                ("CIRCULARARC", 90.0, 400.0, 400.0), ("BLOSSCURVE", 70, 400, 0), ("BLOSSCURVE", 60, 0, -350), ("CIRCULARARC", 100, -350, -350),
            });
            var fit = LayoutFit.Horizontal(Samples(Path(layout)), 0.005, "BLOSSCURVE");
            _output.WriteLine($"{fit.Deviation}: " + string.Join(" | ", fit.Layout.Segments.Select(s => $"{s.Type} {s.Length:0.##} {s.StartRadius:0.#}→{s.EndRadius:0.#}")));
            Assert.True(fit.Deviation <= 0.005, $"{fit.Deviation}");
            Assert.Equal(new[] { "CIRCULARARC", "BLOSSCURVE", "BLOSSCURVE", "CIRCULARARC" }, fit.Layout.Segments.Select(s => s.Type));
        }

        /// <summary>A curve with noisy curvature, such as a freeform spline, still gives a layout within the tolerance.</summary>
        [Fact]
        public void NoisyCurvature_StillFits()
        {
            var layout = HorizontalLayout.Create(0, 0, 1, new[] { ("LINE", 80.0, 0.0, 0.0), ("CLOTHOID", 60, 0, 200), ("CIRCULARARC", 90, 200, 200), ("CLOTHOID", 60, 200, 0), ("LINE", 80, 0, 0) });
            var fit = LayoutFit.Horizontal(Samples(Path(layout), noise: 2e-4), 0.01);
            _output.WriteLine($"{fit.Deviation}: " + string.Join(" | ", fit.Layout.Segments.Select(s => $"{s.Type} {s.Length:0.##} {s.StartRadius:0.#}→{s.EndRadius:0.#}")));
            Assert.True(fit.Deviation <= 0.01, $"{fit.Deviation}");
            Assert.Equal(5, fit.Layout.Segments.Count);
        }

        /// <summary>A freeform curve, here a sine wave 400 m long, is approximated within the tolerance by more parts.</summary>
        [Fact]
        public void FreeformCurve_IsApproximated()
        {
            // y = 15 sin(x / 60), sampled by arc length.
            var samples = new List<CurveSample>();
            double x = 0, s = 0;
            const double dx = 0.05;
            for (int i = 0; x <= 400; i++, x += dx)
            {
                double slope = 0.25 * Math.Cos(x / 60), second = -0.25 / 60 * Math.Sin(x / 60);
                if (i % 20 == 0) samples.Add(new CurveSample(s, x, 15 * Math.Sin(x / 60), Math.Atan(slope), second / Math.Pow(1 + slope * slope, 1.5)));
                s += dx * Math.Sqrt(1 + slope * slope);
            }
            var fit = LayoutFit.Horizontal(samples, 0.05);
            _output.WriteLine($"{fit.Deviation} at {fit.DeviationAt}, {fit.Layout.Segments.Count} parts: " + string.Join(" | ", fit.Layout.Segments.Select(seg => $"{seg.Type} {seg.Length:0.#} {seg.StartRadius:0}→{seg.EndRadius:0}")));
            Assert.True(fit.Deviation <= 0.05, $"{fit.Deviation}");
            Assert.Equal(samples.Last().Distance, fit.Layout.Length, 1);
        }

        /// <summary>A cubic through four points, like a curve interpolated through them: its curvature changes all along.</summary>
        [Fact]
        public void CubicCurve_IsApproximated()
        {
            double[] xs = { 0, 120, 260, 400 }, ys = { -250, -215, -280, -240 };
            double Y(double x, int derivative)
            {
                // Lagrange form, differentiated numerically.
                double Value(double v) => Enumerable.Range(0, 4).Sum(i => ys[i] * Enumerable.Range(0, 4).Where(j => j != i).Aggregate(1.0, (p, j) => p * (v - xs[j]) / (xs[i] - xs[j])));
                const double h = 1e-3;
                return derivative == 0 ? Value(x) : derivative == 1 ? (Value(x + h) - Value(x - h)) / (2 * h) : (Value(x + h) - 2 * Value(x) + Value(x - h)) / (h * h);
            }
            var samples = new List<CurveSample>();
            double s = 0;
            const double dx = 0.05;
            for (int i = 0; i * dx <= 400; i++)
            {
                var x = i * dx;
                double slope = Y(x, 1), second = Y(x, 2);
                if (i % 40 == 0) samples.Add(new CurveSample(s, x, Y(x, 0), Math.Atan(slope), second / Math.Pow(1 + slope * slope, 1.5)));
                s += dx * Math.Sqrt(1 + slope * slope);
            }
            var fit = LayoutFit.Horizontal(samples, 0.05);
            _output.WriteLine($"{fit.Deviation} at {fit.DeviationAt}, {fit.Layout.Segments.Count} parts: " + string.Join(" | ", fit.Layout.Segments.Select(seg => $"{seg.Type} {seg.Length:0.#} {seg.StartRadius:0}→{seg.EndRadius:0}")));
            Assert.True(fit.Deviation <= 0.05, $"{fit.Deviation}");
        }

        [Fact]
        public void InvalidInput_IsRefused()
        {
            var samples = Samples(Path(HorizontalLayout.Create(0, 0, 0, new[] { ("LINE", 10.0, 0.0, 0.0) })));
            Assert.Throws<ArgumentException>(() => LayoutFit.Horizontal(samples.Take(2).ToList(), 0.01));
            Assert.Throws<ArgumentException>(() => LayoutFit.Horizontal(samples, 0));
            Assert.Throws<ArgumentException>(() => LayoutFit.Horizontal(samples, 0.01, "CUBIC"));
            var line = LayoutFit.Horizontal(samples, 0.001);
            Assert.Equal("LINE", Assert.Single(line.Layout.Segments).Type);
            Assert.Equal(10, line.Layout.Length, 6);
        }
    }
}
