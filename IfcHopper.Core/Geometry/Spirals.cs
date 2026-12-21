using System;
using System.Collections.Generic;
using System.Linq;

namespace IfcHopper.Core.Geometry
{
    /// <summary>Curve starting at its origin along a reference direction, given by its heading and curvature as functions of arc length.</summary>
    internal sealed class SpiralCurve : PlanarCurve
    {
        // 5-point Gauss-Legendre rule on [-1, 1].
        private static readonly double[] Nodes = { -0.9061798459386640, -0.5384693101056831, 0, 0.5384693101056831, 0.9061798459386640 };
        private static readonly double[] Weights = { 0.2369268850561891, 0.4786286704993665, 0.5688888888888889, 0.4786286704993665, 0.2369268850561891 };

        private readonly double[] _origin;
        private readonly double _refAngle;
        private readonly Func<double, double> _heading, _curvature;

        /// <param name="heading">Heading relative to the reference direction: the integral of the curvature from 0.</param>
        /// <param name="curvature">Curvature, positive turning left.</param>
        public SpiralCurve(double[] origin, double refAngle, Func<double, double> heading, Func<double, double> curvature)
        {
            _origin = origin;
            _refAngle = refAngle;
            _heading = heading;
            _curvature = curvature;
        }

        /// <summary>
        /// Curvature Σ s^i·sign(A_i)/|A_i|^(i+1), as in the clothoid and the polynomial spirals of IFC; <paramref name="terms"/> are A_0, A_1, ...,
        /// null when absent.
        /// </summary>
        public static SpiralCurve Polynomial(double[] origin, double refAngle, params double?[] terms)
        {
            var coefficients = terms.Select((a, i) => a.HasValue ? Math.Sign(Term(a.Value)) / Math.Pow(Math.Abs(a.Value), i + 1) : 0).ToArray();
            return new SpiralCurve(origin, refAngle,
                s =>
                {
                    double sum = 0;
                    for (int i = coefficients.Length - 1; i >= 0; i--) sum = (sum + coefficients[i] / (i + 1)) * s;
                    return sum;
                },
                s =>
                {
                    double sum = 0;
                    for (int i = coefficients.Length - 1; i >= 0; i--) sum = sum * s + coefficients[i];
                    return sum;
                });
        }

        /// <summary>IfcCosineSpiral; <paramref name="length"/> is the length of the curve segment using it, which the spiral does not store.</summary>
        public static SpiralCurve Cosine(double[] origin, double refAngle, double cosine, double? constant, double length)
        {
            double k0 = Inverse(constant), k1 = 1 / Term(cosine), w = Math.PI / length;
            return new SpiralCurve(origin, refAngle, s => k0 * s + k1 / w * Math.Sin(w * s), s => k0 + k1 * Math.Cos(w * s));
        }

        /// <summary>
        /// IfcSineSpiral; <paramref name="length"/> as for <see cref="Cosine"/>. The heading follows the specification, and the curvature is its
        /// derivative: the curvature formula printed in the specification does not match its heading.
        /// </summary>
        public static SpiralCurve Sine(double[] origin, double refAngle, double sine, double? linear, double? constant, double length)
        {
            double k0 = Inverse(constant), k2 = 1 / Term(sine), w = 2 * Math.PI / length;
            var k1 = linear.HasValue ? Math.Sign(Term(linear.Value)) / (linear.Value * linear.Value) : 0;
            return new SpiralCurve(origin, refAngle,
                s => k0 * s + k1 * s * s / 2 - k2 / w * (Math.Cos(w * s) - 1),
                s => k0 + k1 * s + k2 * Math.Sin(w * s));
        }

        private static double Inverse(double? term) => term.HasValue ? 1 / Term(term.Value) : 0;

        private static double Term(double value) =>
            value == 0 || double.IsNaN(value) || double.IsInfinity(value) ? throw new ArgumentException("The terms of a spiral must be finite and nonzero.") : value;

        public override double[] Point(double u)
        {
            var d = Displacement(0, u);
            return new[] { _origin[0] + d[0], _origin[1] + d[1] };
        }

        /// <summary>Integrated directly between both parameters: spirals between similar radii lie far from their origin.</summary>
        public override double[] Displacement(double u0, double u1)
        {
            // The integrand turns with the heading: short panels where the curve turns, and enough of them for varying curvature.
            var turn = Math.Abs(u1 - u0) / MinRadius(u0, u1);
            var panels = Math.Max(32, (int)Math.Min(1e6, Math.Ceiling(turn / 0.25)));
            double half = (u1 - u0) / panels / 2, x = 0, y = 0;
            for (int i = 0; i < panels; i++)
                for (int k = 0; k < Nodes.Length; k++)
                {
                    var angle = Angle(u0 + half * (2 * i + 1 + Nodes[k]));
                    x += Weights[k] * Math.Cos(angle);
                    y += Weights[k] * Math.Sin(angle);
                }
            return new[] { x * half, y * half };
        }

        public override double Angle(double u) => _refAngle + _heading(u);

        public override double Curvature(double u) => _curvature(u);
    }

    /// <summary>
    /// Variation between two values over a transition: 0 at ξ = 0 and 1 at ξ = 1. The formulas are the base formulas of
    /// IfcAlignmentHorizontalSegmentTypeEnum and IfcAlignmentCantSegmentTypeEnum.
    /// </summary>
    internal sealed class TransitionShape
    {
        public static readonly TransitionShape Linear = new TransitionShape(x => x, x => x * x / 2);
        public static readonly TransitionShape Bloss = new TransitionShape(x => x * x * (3 - 2 * x), x => x * x * x * (1 - x / 2));
        public static readonly TransitionShape Cosine = new TransitionShape(
            x => (1 - Math.Cos(Math.PI * x)) / 2, x => x / 2 - Math.Sin(Math.PI * x) / (2 * Math.PI));
        public static readonly TransitionShape Sine = new TransitionShape(
            x => x - Math.Sin(2 * Math.PI * x) / (2 * Math.PI), x => x * x / 2 + (Math.Cos(2 * Math.PI * x) - 1) / (4 * Math.PI * Math.PI));
        public static readonly TransitionShape Helmert = new TransitionShape(
            x => x < 0.5 ? 2 * x * x : 1 - 2 * (1 - x) * (1 - x),
            x => x < 0.5 ? 2 * x * x * x / 3 : x - 0.5 + 2 * (1 - x) * (1 - x) * (1 - x) / 3);
        public static readonly TransitionShape Viennese = new TransitionShape(
            x => x * x * x * x * (35 + x * (-84 + x * (70 - 20 * x))),
            x => x * x * x * x * x * (7 + x * (-14 + x * (10 - 2.5 * x))));

        public Func<double, double> Value { get; }

        /// <summary>Integral of <see cref="Value"/> from 0.</summary>
        public Func<double, double> Integral { get; }

        private TransitionShape(Func<double, double> value, Func<double, double> integral)
        {
            Value = value;
            Integral = integral;
        }

        /// <summary>Shape of an IFC transition type of a horizontal or cant segment; null for types that are not given by such a shape.</summary>
        public static TransitionShape Of(string type)
        {
            switch (type)
            {
                case "CLOTHOID":
                case "LINEARTRANSITION": return Linear;
                case "BLOSSCURVE": return Bloss;
                case "COSINECURVE": return Cosine;
                case "SINECURVE": return Sine;
                case "HELMERTCURVE": return Helmert;
                case "VIENNESEBEND": return Viennese;
                default: return null;
            }
        }
    }

    /// <summary>
    /// Effect of cant along the horizontal curve: the height of the track centre above the vertical curve, and the tilt around the track
    /// direction in radians, positive when the right rail is higher. Both keep their end values beyond the ends.
    /// </summary>
    internal sealed class CantCurve
    {
        internal sealed class Segment
        {
            private readonly Func<double, double> _shape, _tilt;
            private readonly double _startHeight, _endHeight;

            public double Start { get; }
            public double Length { get; }

            /// <summary>Change in height over the segment.</summary>
            public double HeightChange => Math.Abs(_endHeight - _startHeight);

            /// <summary>Change in tilt over the segment.</summary>
            public double TiltChange => Math.Abs(_tilt(1) - _tilt(0));

            /// <param name="tilt">Tilt by the value of <paramref name="shape"/>.</param>
            /// <param name="shape">Variation from 0 to 1 over the segment, by relative length.</param>
            public Segment(double start, double length, double startHeight, double endHeight, Func<double, double> tilt, Func<double, double> shape)
            {
                Start = start;
                Length = length;
                _startHeight = startHeight;
                _endHeight = endHeight;
                _tilt = tilt;
                _shape = shape;
            }

            public (double Height, double Tilt) At(double distance)
            {
                var f = _shape(Math.Max(0, Math.Min(1, (distance - Start) / Length)));
                return (_startHeight + f * (_endHeight - _startHeight), _tilt(f));
            }

            public double StartHeight => _startHeight;
            public double EndHeight => _endHeight;

            /// <summary>Height within the segment, with its first and second derivative by distance.</summary>
            public (double Height, double Slope, double Second) HeightAt(double distance)
            {
                // Shapes are given by their values only: use finite differences, one-sided at the ends.
                const double h = 1e-3;
                double x = Math.Max(0, Math.Min(1, (distance - Start) / Length)), change = _endHeight - _startHeight, f = _shape(x), first, second;
                if (x >= h && x <= 1 - h)
                {
                    double before = _shape(x - h), after = _shape(x + h);
                    first = (after - before) / (2 * h);
                    second = (after - 2 * f + before) / (h * h);
                }
                else
                {
                    var step = x < h ? h : -h;
                    double f1 = _shape(x + step), f2 = _shape(x + 2 * step), f3 = _shape(x + 3 * step);
                    first = (-11 * f + 18 * f1 - 9 * f2 + 2 * f3) / (6 * step);
                    second = (2 * f - 5 * f1 + 4 * f2 - f3) / (h * h);
                }
                return (_startHeight + f * change, first * change / Length, second * change / (Length * Length));
            }
        }

        private readonly Segment[] _segments;

        public CantCurve(IEnumerable<Segment> segments)
        {
            _segments = segments.OrderBy(s => s.Start).ToArray();
            if (_segments.Length == 0) throw new ArgumentException("The cant has no segments.");
        }

        public (double Height, double Tilt) At(double distance) => PartAt(distance).At(distance);

        private Segment PartAt(double distance)
        {
            var i = _segments.Length - 1;
            while (i > 0 && _segments[i].Start > distance) i--;
            return _segments[i];
        }

        /// <summary>Distances where a change in height starts or ends, or where the height jumps.</summary>
        public IEnumerable<double> HeightBoundaries
        {
            get
            {
                for (int i = 0; i < _segments.Length; i++)
                {
                    var segment = _segments[i];
                    if (segment.HeightChange > 1e-12)
                    {
                        yield return segment.Start;
                        yield return segment.Start + segment.Length;
                    }
                    else if (i > 0 && Math.Abs(segment.StartHeight - _segments[i - 1].EndHeight) > 1e-12) yield return segment.Start;
                }
            }
        }

        /// <summary>
        /// Height with its first and second derivative as a function of distance, for the segment at <paramref name="distance"/> only;
        /// <paramref name="level"/> when it is constant there.
        /// </summary>
        public Func<double, (double Height, double Slope, double Second)> HeightsNear(double distance, out bool level)
        {
            var segment = PartAt(distance);
            level = segment.HeightChange <= 1e-12 || distance < segment.Start || distance > segment.Start + segment.Length;
            if (!level) return segment.HeightAt;
            var height = segment.At(distance).Height;
            return at => (height, 0, 0);
        }

        /// <summary>
        /// Stations at segment ends and along transitions, so that points up to <paramref name="reach"/> from the track centre deviate less than
        /// <paramref name="tolerance"/>.
        /// </summary>
        public IEnumerable<double> Stations(double tolerance, double reach)
        {
            // No shape has a second derivative above 8, so a chord over 1/n of a transition deviates less than change / n².
            foreach (var segment in _segments)
            {
                var count = (int)Math.Max(1, Math.Min(1000, Math.Ceiling(Math.Sqrt((segment.HeightChange + reach * segment.TiltChange) / tolerance))));
                for (int i = 0; i <= count; i++) yield return segment.Start + segment.Length * i / count;
            }
        }
    }
}
