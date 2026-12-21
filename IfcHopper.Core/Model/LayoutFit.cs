using System;
using System.Collections.Generic;
using System.Linq;
using IfcHopper.Core.Geometry;

namespace IfcHopper.Core.Model
{
    /// <summary>A point of a curve in plan at a distance along it, with its direction and curvature. Metres and radians.</summary>
    public readonly struct CurveSample
    {
        public double Distance { get; }
        public double X { get; }
        public double Y { get; }

        /// <summary>Direction of the tangent, counter-clockwise from X.</summary>
        public double Direction { get; }

        /// <summary>Curvature, positive turning left.</summary>
        public double Curvature { get; }

        public CurveSample(double distance, double x, double y, double direction, double curvature)
        {
            Distance = distance;
            X = x;
            Y = y;
            Direction = direction;
            Curvature = curvature;
        }
    }

    /// <summary>A horizontal layout fitted to a curve, and how far the curve is from it.</summary>
    public sealed class LayoutFitResult
    {
        public HorizontalLayout Layout { get; }

        /// <summary>Largest distance in metres from a sample of the curve to the layout.</summary>
        public double Deviation { get; }

        /// <summary>Distance along the curve in metres where the deviation is largest.</summary>
        public double DeviationAt { get; }

        internal LayoutFitResult(HorizontalLayout layout, double deviation, double deviationAt)
        {
            Layout = layout;
            Deviation = deviation;
            DeviationAt = deviationAt;
        }
    }

    /// <summary>
    /// Fits lines, circular arcs and transitions to a freeform curve in plan, as a designer would set out a line that was sketched.
    /// </summary>
    /// <remarks>
    /// The curvature of such a layout is constant on lines and arcs and follows the shape of the transition type between them. The fit first
    /// simplifies the curvature diagram of the curve (Douglas-Peucker) into flat parts, which become lines and arcs, and sloped parts, which become
    /// transitions; where two transitions meet, the curvature between them is free. Gauss-Newton with damping (Levenberg-Marquardt) then adjusts the
    /// lengths and curvatures so that the points of the layout at the distances of the samples are as close as possible to them. The layout starts at
    /// the start of the curve, in its direction. When the result is not within the tolerance, the diagram is simplified less and the fit repeated.
    /// </remarks>
    public static class LayoutFit
    {
        /// <summary>Transition types the fit can use: those whose curvature follows a shape between the radii at their ends.</summary>
        public static IReadOnlyList<string> TransitionTypes { get; } = Array.AsReadOnly(new[] { "CLOTHOID", "BLOSSCURVE", "COSINECURVE", "SINECURVE", "HELMERTCURVE" });

        private enum Kind { Line, Arc, Node, Transition }

        /// <summary>A part of the layout. Nodes have no length: they give the curvature where two transitions meet, or where one starts or ends the layout.</summary>
        private sealed class Element
        {
            public Kind Kind;
            public double Length, Curvature;
        }

        /// <summary>Fits a layout to the samples of a curve.</summary>
        /// <param name="samples">Samples along the curve, sorted by distance from 0, with at least 3 of them.</param>
        /// <param name="tolerance">Largest deviation wanted, in metres.</param>
        /// <param name="transitionType">One of <see cref="TransitionTypes"/>.</param>
        /// <param name="minLength">Shortest line, arc or transition in metres; 0 for 0.5 % of the length of the curve.</param>
        /// <exception cref="ArgumentException">Too few samples, a value that is not finite, or an unknown transition type.</exception>
        public static LayoutFitResult Horizontal(IReadOnlyList<CurveSample> samples, double tolerance, string transitionType = "CLOTHOID", double minLength = 0)
        {
            if (samples == null || samples.Count < 3) throw new ArgumentException("The curve needs at least 3 samples.");
            if (!(tolerance > 0) || double.IsInfinity(tolerance)) throw new ArgumentException("The tolerance must be larger than 0.");
            var type = (transitionType ?? "CLOTHOID").Trim().ToUpperInvariant();
            if (!TransitionTypes.Contains(type)) throw new ArgumentException($"Transition '{transitionType}' cannot be fitted; use one of {string.Join(", ", TransitionTypes)}.");
            if (samples.Any(s => new[] { s.Distance, s.X, s.Y, s.Direction, s.Curvature }.Any(v => double.IsNaN(v) || double.IsInfinity(v))))
                throw new ArgumentException("The samples of the curve must be finite.");
            for (int i = 1; i < samples.Count; i++)
                if (!(samples[i].Distance > samples[i - 1].Distance)) throw new ArgumentException("The samples must be in the order of their distance.");

            var shape = TransitionShape.Of(type);
            var length = samples[samples.Count - 1].Distance - samples[0].Distance;
            var shortest = minLength > 0 ? minLength : length * 0.005;
            var curvature = Smooth(samples);
            var range = curvature.Max() - curvature.Min();

            LayoutFitResult best = null;
            // From a coarse diagram to a fine one: the first fit within the tolerance has the fewest parts.
            var flatness = Math.Max(range / 4, 1e-9);
            for (int attempt = 0; attempt < 12; attempt++, flatness /= 2)
                // One transition between lines and arcs first, as designed lines have; then transitions split where the diagram bends, for sketches.
                foreach (var split in new[] { false, true })
                {
                    var elements = Segment(samples, curvature, flatness, shortest, split);
                    Adjust(samples, elements, shape, shortest);
                    var result = Result(samples, elements, type);
                    if (result == null) continue;
                    if (best == null || result.Deviation < best.Deviation) best = result;
                    if (result.Deviation <= tolerance) return result;
                }
            return best ?? throw new ArgumentException("No layout could be fitted to the curve.");
        }

        /// <summary>The curvature averaged over a few samples, to remove the noise of freeform curves.</summary>
        private static double[] Smooth(IReadOnlyList<CurveSample> samples)
        {
            var window = Math.Max(1, samples.Count / 200);
            var result = new double[samples.Count];
            for (int i = 0; i < samples.Count; i++)
            {
                int from = Math.Max(0, i - window), to = Math.Min(samples.Count - 1, i + window);
                double sum = 0;
                for (int k = from; k <= to; k++) sum += samples[k].Curvature;
                result[i] = sum / (to - from + 1);
            }
            return result;
        }

        /// <summary>The parts from the simplified curvature diagram: flat parts are lines or arcs, others transitions.</summary>
        /// <param name="split">True to split the transitions where the simplified diagram bends, with a free curvature there.</param>
        private static List<Element> Segment(IReadOnlyList<CurveSample> samples, double[] curvature, double flatness, double shortest, bool split)
        {
            // Douglas-Peucker on (distance, curvature), with the curvature as the measure of the deviation.
            var keep = new bool[samples.Count];
            keep[0] = keep[samples.Count - 1] = true;
            var pending = new Stack<(int, int)>();
            pending.Push((0, samples.Count - 1));
            while (pending.Count > 0)
            {
                var (a, b) = pending.Pop();
                double worst = 0;
                var at = -1;
                for (int i = a + 1; i < b; i++)
                {
                    var f = (samples[i].Distance - samples[a].Distance) / (samples[b].Distance - samples[a].Distance);
                    var deviation = Math.Abs(curvature[i] - (curvature[a] + f * (curvature[b] - curvature[a])));
                    if (deviation > worst) (worst, at) = (deviation, i);
                }
                if (at < 0 || worst <= flatness) continue;
                keep[at] = true;
                pending.Push((a, at));
                pending.Push((at, b));
            }
            var vertices = Enumerable.Range(0, samples.Count).Where(i => keep[i]).ToList();

            // Flat runs of the diagram long enough to be lines or arcs, as ranges of sample indices with their mean curvature.
            var plateaus = new List<(int From, int To, double Curvature)>();
            for (int v = 1; v < vertices.Count; v++)
            {
                int a = vertices[v - 1], b = vertices[v];
                if (Math.Abs(curvature[b] - curvature[a]) > flatness) continue;
                if (plateaus.Count > 0 && plateaus[plateaus.Count - 1].To == a && Math.Abs(plateaus[plateaus.Count - 1].Curvature - curvature[b]) <= flatness)
                    plateaus[plateaus.Count - 1] = (plateaus[plateaus.Count - 1].From, b, 0);
                else plateaus.Add((a, b, 0));
            }
            double Mean(int a, int b)
            {
                double sum = 0;
                for (int i = a; i <= b; i++) sum += curvature[i];
                return sum / (b - a + 1);
            }
            plateaus = plateaus.Where(r => samples[r.To].Distance - samples[r.From].Distance >= shortest).Select(r => (r.From, r.To, Mean(r.From, r.To))).ToList();
            // Noise can split one arc: runs with the same curvature and only a short gap between them are one.
            for (int i = 1; i < plateaus.Count; i++)
            {
                var (before, run) = (plateaus[i - 1], plateaus[i]);
                if (Math.Abs(before.Curvature - run.Curvature) > flatness || samples[run.From].Distance - samples[before.To].Distance >= shortest) continue;
                plateaus[i - 1] = (before.From, run.To, Mean(before.From, run.To));
                plateaus.RemoveAt(i--);
            }

            // Between two flat runs, one transition; between curves that turn opposite ways, two that meet where the curvature is 0.
            var elements = new List<Element>();
            void Transition(int a, int b, double before, double after)
            {
                if (samples[b].Distance - samples[a].Distance <= 0) return;
                if (elements.Count == 0 || elements[elements.Count - 1].Kind == Kind.Transition) elements.Add(new Element { Kind = Kind.Node, Curvature = before });
                if (split)
                {
                    // At the bends of the diagram between a and b that are far enough apart, with the curvature there.
                    var bends = vertices.Where(v => v > a && v < b).ToList();
                    var from = a;
                    foreach (var bend in bends.Append(b))
                    {
                        if (bend != b && (samples[bend].Distance - samples[from].Distance < shortest || samples[b].Distance - samples[bend].Distance < shortest)) continue;
                        elements.Add(new Element { Kind = Kind.Transition, Length = samples[bend].Distance - samples[from].Distance });
                        if (bend != b) elements.Add(new Element { Kind = Kind.Node, Curvature = curvature[bend] });
                        from = bend;
                    }
                    return;
                }
                var zero = before * after < 0 ? Enumerable.Range(a, b - a).FirstOrDefault(i => Math.Sign(curvature[i + 1]) != Math.Sign(curvature[i]) && Math.Sign(curvature[i + 1]) != Math.Sign(before)) : 0;
                if (zero > a && zero < b)
                {
                    elements.Add(new Element { Kind = Kind.Transition, Length = samples[zero].Distance - samples[a].Distance });
                    elements.Add(new Element { Kind = Kind.Node, Curvature = 0 });
                    elements.Add(new Element { Kind = Kind.Transition, Length = samples[b].Distance - samples[zero].Distance });
                }
                else elements.Add(new Element { Kind = Kind.Transition, Length = samples[b].Distance - samples[a].Distance });
            }
            var last = samples.Count - 1;
            var position = 0;
            var previous = curvature[0];
            foreach (var (from, to, mean) in plateaus)
            {
                Transition(position, from, previous, mean);
                var flat = Math.Abs(mean) <= flatness / 2;
                elements.Add(new Element { Kind = flat ? Kind.Line : Kind.Arc, Length = samples[to].Distance - samples[from].Distance, Curvature = flat ? 0 : mean });
                (position, previous) = (to, flat ? 0 : mean);
            }
            Transition(position, last, previous, curvature[last]);
            if (elements[elements.Count - 1].Kind == Kind.Transition) elements.Add(new Element { Kind = Kind.Node, Curvature = curvature[last] });
            return elements;
        }

        private static double Interpolated(IReadOnlyList<CurveSample> samples, double[] curvature, double distance)
        {
            var i = 0;
            while (i + 1 < samples.Count && samples[i + 1].Distance - samples[0].Distance < distance) i++;
            return curvature[i];
        }

        /// <summary>Gauss-Newton with damping on the lengths and the free curvatures.</summary>
        private static void Adjust(IReadOnlyList<CurveSample> samples, List<Element> elements, TransitionShape shape, double shortest)
        {
            // Parameters: the length of every line, arc and transition, and the curvature of every arc and node.
            var lengths = elements.Where(e => e.Kind != Kind.Node).ToList();
            var curved = elements.Where(e => e.Kind == Kind.Arc || e.Kind == Kind.Node).ToList();
            int count = lengths.Count + curved.Count;
            var total = samples[samples.Count - 1].Distance - samples[0].Distance;
            // Lengths and curvatures differ by orders of magnitude: scale them to comparable steps.
            var curvatureScale = 1 / Math.Max(total, 1);

            double[] Get() => lengths.Select(e => e.Length).Concat(curved.Select(e => e.Curvature / curvatureScale)).ToArray();
            void Set(double[] p)
            {
                for (int i = 0; i < lengths.Count; i++) lengths[i].Length = Math.Max(p[i], shortest / 10);
                for (int i = 0; i < curved.Count; i++) curved[i].Curvature = p[lengths.Count + i] * curvatureScale;
            }
            double[] Residuals(double[] p)
            {
                Set(p);
                var points = Evaluate(samples, elements, shape);
                var result = new double[2 * samples.Count + 1];
                for (int i = 0; i < samples.Count; i++)
                {
                    result[2 * i] = points[i].X - samples[i].X;
                    result[2 * i + 1] = points[i].Y - samples[i].Y;
                }
                // The layout is as long as the curve.
                result[result.Length - 1] = lengths.Sum(e => e.Length) - total;
                return result;
            }
            double Cost(double[] r) => r.Sum(v => v * v);

            var parameters = Get();
            var residuals = Residuals(parameters);
            var cost = Cost(residuals);
            var damping = 1e-3;
            var converged = false;
            for (int iteration = 0; iteration < 40 && !converged; iteration++)
            {
                // Jacobian by forward differences.
                var jacobian = new double[residuals.Length, count];
                for (int k = 0; k < count; k++)
                {
                    var step = 1e-6 * Math.Max(1, Math.Abs(parameters[k]));
                    var moved = (double[])parameters.Clone();
                    moved[k] += step;
                    var r = Residuals(moved);
                    for (int i = 0; i < r.Length; i++) jacobian[i, k] = (r[i] - residuals[i]) / step;
                }
                Residuals(parameters);

                var improved = false;
                for (int tries = 0; tries < 8 && !improved; tries++)
                {
                    var delta = Solve(jacobian, residuals, damping);
                    if (delta == null) { damping *= 10; continue; }
                    var candidate = parameters.Select((v, k) => v - delta[k]).ToArray();
                    for (int i = 0; i < lengths.Count; i++) candidate[i] = Math.Max(candidate[i], shortest / 10);
                    var r = Residuals(candidate);
                    var c = Cost(r);
                    if (c < cost)
                    {
                        var gain = (cost - c) / Math.Max(cost, 1e-30);
                        (parameters, residuals, cost) = (candidate, r, c);
                        damping = Math.Max(damping / 3, 1e-9);
                        improved = true;
                        converged = gain < 1e-10;
                    }
                    else damping *= 10;
                }
                if (!improved) break;
            }
            Set(parameters);
        }

        /// <summary>Solves (JᵀJ + λ·diag(JᵀJ))·δ = Jᵀr; null when it is singular.</summary>
        private static double[] Solve(double[,] jacobian, double[] residuals, double damping)
        {
            int rows = residuals.Length, n = jacobian.GetLength(1);
            var a = new double[n, n + 1];
            for (int j = 0; j < n; j++)
            {
                for (int k = j; k < n; k++)
                {
                    double sum = 0;
                    for (int i = 0; i < rows; i++) sum += jacobian[i, j] * jacobian[i, k];
                    a[j, k] = a[k, j] = sum;
                }
                double rhs = 0;
                for (int i = 0; i < rows; i++) rhs += jacobian[i, j] * residuals[i];
                a[j, n] = rhs;
            }
            for (int j = 0; j < n; j++) a[j, j] += damping * Math.Max(a[j, j], 1e-12);
            // Gaussian elimination with partial pivoting.
            for (int col = 0; col < n; col++)
            {
                var pivot = col;
                for (int r = col + 1; r < n; r++) if (Math.Abs(a[r, col]) > Math.Abs(a[pivot, col])) pivot = r;
                if (Math.Abs(a[pivot, col]) < 1e-300) return null;
                if (pivot != col) for (int c = col; c <= n; c++) (a[col, c], a[pivot, c]) = (a[pivot, c], a[col, c]);
                for (int r = col + 1; r < n; r++)
                {
                    var f = a[r, col] / a[col, col];
                    for (int c = col; c <= n; c++) a[r, c] -= f * a[col, c];
                }
            }
            var x = new double[n];
            for (int r = n - 1; r >= 0; r--)
            {
                var sum = a[r, n];
                for (int c = r + 1; c < n; c++) sum -= a[r, c] * x[c];
                x[r] = sum / a[r, r];
            }
            return x.Any(v => double.IsNaN(v) || double.IsInfinity(v)) ? null : x;
        }

        /// <summary>The curvature at the start and end of each element: transitions take those of their neighbours.</summary>
        private static (double Start, double End) Ends(List<Element> elements, int i)
        {
            var e = elements[i];
            if (e.Kind != Kind.Transition) return (e.Curvature, e.Curvature);
            return (elements[i - 1].Curvature, elements[i + 1].Curvature);
        }

        /// <summary>Points of the layout at the distances of the samples; beyond its end it continues along the end tangent.</summary>
        private static (double X, double Y)[] Evaluate(IReadOnlyList<CurveSample> samples, List<Element> elements, TransitionShape shape)
        {
            var result = new (double X, double Y)[samples.Count];
            double x = samples[0].X, y = samples[0].Y, heading = samples[0].Direction, start = samples[0].Distance;
            var index = 0;
            var maxStep = (samples[samples.Count - 1].Distance - start) / 4000;
            for (int e = 0; e < elements.Count && index < samples.Count; e++)
            {
                var element = elements[e];
                if (element.Kind == Kind.Node) continue;
                var (k0, k1) = Ends(elements, e);
                double length = element.Length, h0 = heading;
                double Heading(double u) => element.Kind == Kind.Transition
                    ? h0 + k0 * u + (k1 - k0) * length * shape.Integral(u / length)
                    : h0 + k0 * u;
                var last = e == elements.FindLastIndex(el => el.Kind != Kind.Node);
                double u0 = 0;
                while (index < samples.Count && (last || samples[index].Distance - start <= length))
                {
                    var u1 = samples[index].Distance - start;
                    // Beyond the end: along the end tangent.
                    var inside = Math.Min(u1, length);
                    (x, y) = Integrate(Heading, x, y, u0, inside, maxStep);
                    u0 = inside;
                    var beyond = u1 - inside;
                    result[index++] = (x + beyond * Math.Cos(Heading(length)), y + beyond * Math.Sin(Heading(length)));
                }
                (x, y) = Integrate(Heading, x, y, u0, length, maxStep);
                heading = Heading(length);
                start += length;
            }
            return result;
        }

        /// <summary>Position after moving from u0 to u1 along the heading, by Simpson's rule.</summary>
        private static (double, double) Integrate(Func<double, double> heading, double x, double y, double u0, double u1, double maxStep)
        {
            if (u1 <= u0) return (x, y);
            var n = Math.Max(2, 2 * (int)Math.Ceiling((u1 - u0) / maxStep / 2));
            double h = (u1 - u0) / n, sx = 0, sy = 0;
            for (int k = 0; k <= n; k++)
            {
                var w = k == 0 || k == n ? 1 : k % 2 == 1 ? 4 : 2;
                var angle = heading(u0 + k * h);
                sx += w * Math.Cos(angle);
                sy += w * Math.Sin(angle);
            }
            return (x + sx * h / 3, y + sy * h / 3);
        }

        /// <summary>The layout of the elements and its largest distance to the samples; null when it cannot be written.</summary>
        private static LayoutFitResult Result(IReadOnlyList<CurveSample> samples, List<Element> elements, string type)
        {
            const double straight = 1e-9;
            double Radius(double curvature) => Math.Abs(curvature) < straight ? 0 : 1 / curvature;
            var segments = new List<(string, double, double, double)>();
            for (int i = 0; i < elements.Count; i++)
            {
                var e = elements[i];
                if (e.Kind == Kind.Node || e.Length <= 0) continue;
                var (k0, k1) = Ends(elements, i);
                if (e.Kind == Kind.Transition && Math.Abs(Radius(k0) - Radius(k1)) > 1e-9)
                    segments.Add((type, e.Length, Radius(k0), Radius(k1)));
                else if (Math.Abs(k0) < straight) segments.Add(("LINE", e.Length, 0, 0));
                else segments.Add(("CIRCULARARC", e.Length, Radius(k0), Radius(k0)));
            }
            // Lines after lines, and arcs after arcs of the same radius, are one segment.
            for (int i = 1; i < segments.Count; i++)
            {
                var (type0, length0, start0, end0) = segments[i - 1];
                var (type1, length1, start1, end1) = segments[i];
                if (type0 != type1 || type0 != "LINE" && type0 != "CIRCULARARC" || Math.Abs(start0 - start1) > 1e-6 * Math.Max(1, Math.Abs(start0))) continue;
                segments[i - 1] = (type0, length0 + length1, start0, end0);
                segments.RemoveAt(i--);
            }
            HorizontalLayout layout;
            try { layout = HorizontalLayout.Create(samples[0].X, samples[0].Y, samples[0].Direction, segments); }
            catch (ArgumentException) { return null; }

            var path = new AlignmentPath(LayoutCurves.Build(layout, null), 1, Placement.World);
            double worst = 0, worstAt = 0;
            foreach (var sample in samples)
            {
                // The nearest point of the layout by Newton steps along its tangent, from the same distance along; its ends are the nearest beyond them.
                double Clamp(double v) => Math.Max(0, Math.Min(path.Length, v));
                var t = Clamp(sample.Distance - samples[0].Distance);
                for (int k = 0; k < 8; k++)
                {
                    var frame = path.PlacementAt(t);
                    var next = Clamp(t + (sample.X - frame.Origin[0]) * frame.XAxis[0] + (sample.Y - frame.Origin[1]) * frame.XAxis[1]);
                    if (Math.Abs(next - t) < 1e-9) break;
                    t = next;
                }
                var nearest = path.PlacementAt(t).Origin;
                var distance = Math.Sqrt((sample.X - nearest[0]) * (sample.X - nearest[0]) + (sample.Y - nearest[1]) * (sample.Y - nearest[1]));
                if (distance > worst) (worst, worstAt) = (distance, sample.Distance);
            }
            return new LayoutFitResult(layout, worst, worstAt);
        }
    }
}
