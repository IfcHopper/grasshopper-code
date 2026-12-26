using System;
using System.Collections.Generic;
using System.Linq;
using IfcHopper.Core.Geometry;

namespace IfcHopper.Core.Model
{
    /// <summary>
    /// Layouts from the way a designer sets out a line: straights between vertices (points of intersection), then a curve at each vertex between
    /// them. The result is the usual list of segments, which is what IFC stores; the vertices are not kept. Lengths are in metres.
    /// </summary>
    public static class LayoutDesign
    {
        /// <summary>Length in metres up to which a straight left between two curves is treated as none, and an overlap as none.</summary>
        private const double LengthTolerance = 1e-6;

        /// <summary>Change of direction or gradient, in radians or as a ratio, below which a vertex has no curve.</summary>
        private const double TurnTolerance = 1e-9;

        /// <summary>Transition types for <see cref="Horizontal"/>: those whose shape depends only on their length and radii.</summary>
        /// <remarks>Viennese bends also turn with the cant and need the height of the gravity centre line; give them by segments.</remarks>
        public static IReadOnlyList<string> HorizontalTransitionTypes { get; } =
            Array.AsReadOnly(HorizontalLayout.CreatableTypes.Where(t => t != "LINE" && t != "CIRCULARARC" && t != "VIENNESEBEND").ToArray());

        /// <summary>Curve types for <see cref="Vertical"/>.</summary>
        public static IReadOnlyList<string> VerticalCurveTypes { get; } = Array.AsReadOnly(new[] { "PARABOLICARC", "CIRCULARARC" });

        /// <summary>
        /// Horizontal layout from vertices in plan and a curve at each vertex between the first and the last: a transition from the straight
        /// before, a circular arc and a transition to the straight after. The line starts at the first vertex and ends at the last.
        /// </summary>
        /// <param name="vertices">Points in plan, in order; at least two, each away from the one before.</param>
        /// <param name="curves">
        /// One per vertex between the first and the last: radius (larger than 0; the side follows from the vertices), lengths of the transitions
        /// in and out (0 for none) and their type (<see cref="HorizontalTransitionTypes"/>). A vertex where the line does not turn has no curve.
        /// </param>
        /// <exception cref="ArgumentException">
        /// A value cannot be used, the line turns back at a vertex, the transitions turn further than the vertex, or the curves of two vertices
        /// need more than the straight between them; the message names the vertex, counted from 0.
        /// </exception>
        public static HorizontalDesign Horizontal(IReadOnlyList<(double X, double Y)> vertices,
            IReadOnlyList<(double Radius, double TransitionIn, double TransitionOut, string TransitionType)> curves)
        {
            if (vertices == null) throw new ArgumentNullException(nameof(vertices));
            if (curves == null) throw new ArgumentNullException(nameof(curves));
            if (vertices.Count < 2) throw new ArgumentException("A layout needs at least two vertices.");
            if (curves.Count != vertices.Count - 2)
                throw new ArgumentException($"There are {curves.Count} curves for {vertices.Count - 2} vertices between the first and the last: give one for each.");
            for (int i = 0; i < vertices.Count; i++)
            {
                if (!Finite(vertices[i].X, vertices[i].Y)) throw new ArgumentException($"Vertex {i}: the coordinates must be finite numbers.");
                if (i > 0 && Math.Sqrt(Square(vertices[i].X - vertices[i - 1].X) + Square(vertices[i].Y - vertices[i - 1].Y)) <= LengthTolerance)
                    throw new ArgumentException($"Vertex {i} is at vertex {i - 1}.");
            }

            var legs = Enumerable.Range(0, vertices.Count - 1).Select(i => (
                Length: Math.Sqrt(Square(vertices[i + 1].X - vertices[i].X) + Square(vertices[i + 1].Y - vertices[i].Y)),
                Direction: Math.Atan2(vertices[i + 1].Y - vertices[i].Y, vertices[i + 1].X - vertices[i].X))).ToList();

            // Each curve on its own, from the straight before (at the origin, along X) to the straight after.
            var shapes = new List<HorizontalCurve>();
            for (int k = 0; k < curves.Count; k++)
            {
                var vertex = k + 1;
                try { shapes.Add(CurveAt(curves[k], Math.IEEERemainder(legs[vertex].Direction - legs[vertex - 1].Direction, 2 * Math.PI))); }
                catch (ArgumentException error) { throw new ArgumentException($"Vertex {vertex}: {error.Message}", error); }
            }

            // The straights are what the legs keep between the curves.
            var parts = new List<(string Type, double Length, double StartRadius, double EndRadius)>();
            var placed = new List<HorizontalCurve>();
            double distance = 0;
            for (int leg = 0; leg < legs.Count; leg++)
            {
                double before = leg > 0 ? shapes[leg - 1].TangentOut : 0, after = leg < shapes.Count ? shapes[leg].TangentIn : 0;
                var straight = legs[leg].Length - before - after;
                if (straight < -LengthTolerance)
                    throw new ArgumentException(leg == 0 || leg == legs.Count - 1
                        ? $"The curve at vertex {(leg == 0 ? 1 : leg)} needs {Text(before + after)} of the straight from vertex {leg} to vertex {leg + 1}, which is {Text(legs[leg].Length)} long: make its radius or transitions smaller."
                        : $"The curves at vertex {leg} and vertex {leg + 1} overlap: they need {Text(before + after)} of the straight between them, which is {Text(legs[leg].Length)} long. Make their radii or transitions smaller.");
                if (straight > LengthTolerance)
                {
                    // Through a vertex where the line does not turn, the straight goes on.
                    if (parts.Count > 0 && parts[parts.Count - 1].Type == "LINE") parts[parts.Count - 1] = ("LINE", parts[parts.Count - 1].Length + straight, 0, 0);
                    else parts.Add(("LINE", straight, 0, 0));
                    distance += straight;
                }
                if (leg < shapes.Count)
                {
                    var shape = shapes[leg];
                    var start = distance;
                    foreach (var part in shape.Parts)
                    {
                        parts.Add(part);
                        distance += part.Length;
                    }
                    placed.Add(shape.At(start, distance));
                }
            }
            if (parts.Count == 0) throw new ArgumentException("The vertices give no line.");

            var layout = HorizontalLayout.Create(vertices[0].X, vertices[0].Y, legs[0].Direction, parts);
            CheckEnd(layout, vertices[vertices.Count - 1], legs.Sum(l => l.Length));
            return new HorizontalDesign(layout, placed);
        }

        /// <summary>
        /// Vertical layout from vertices by distance along the horizontal curve and height, and a vertical curve at each vertex between the first
        /// and the last, its tangents along the gradients before and after. The layout starts at the first vertex and ends at the last.
        /// </summary>
        /// <param name="vertices">Distance along the horizontal curve and height, in order of increasing distance; at least two.</param>
        /// <param name="curves">
        /// One per vertex between the first and the last: radius (0 for none, where the gradient then changes abruptly; otherwise larger than 0,
        /// the side follows from the gradients) and type (<see cref="VerticalCurveTypes"/>). The radius of a parabola is that at its vertex.
        /// </param>
        /// <exception cref="ArgumentException">
        /// A value cannot be used, the distances do not increase, or the curves of two vertices need more than the gradient between them; the
        /// message names the vertex, counted from 0.
        /// </exception>
        public static VerticalDesign Vertical(IReadOnlyList<(double Distance, double Height)> vertices, IReadOnlyList<(double Radius, string Type)> curves) =>
            Vertical(vertices, (curves ?? throw new ArgumentNullException(nameof(curves))).Select(c => (c.Radius, c.Type, 0.0, 0.0)).ToList());

        /// <summary>
        /// Vertical layout from vertices by distance along the horizontal curve and height, and a vertical curve at each vertex between the first
        /// and the last, given by its radius, or for a parabola by its lengths before and after the vertex, measured along the horizontal curve.
        /// Unequal lengths give an unsymmetrical vertical curve: two parabolas meeting below (or above) the vertex, with the gradient
        /// (g1·L1 + g2·L2) / (L1 + L2) there, written as two PARABOLICARC segments.
        /// </summary>
        /// <param name="vertices">Distance along the horizontal curve and height, in order of increasing distance; at least two.</param>
        /// <param name="curves">
        /// One per vertex between the first and the last: radius, type (<see cref="VerticalCurveTypes"/>) and, for a parabola instead of the
        /// radius, its length in and length out (both positive; 0 and 0 to use the radius). A radius of 0 with no lengths is no curve.
        /// </param>
        /// <exception cref="ArgumentException">
        /// A value cannot be used, a curve has both a radius and lengths or lengths that are not a parabola's, the distances do not increase, or
        /// the curves of two vertices need more than the gradient between them; the message names the vertex, counted from 0.
        /// </exception>
        public static VerticalDesign Vertical(IReadOnlyList<(double Distance, double Height)> vertices,
            IReadOnlyList<(double Radius, string Type, double LengthIn, double LengthOut)> curves)
        {
            if (vertices == null) throw new ArgumentNullException(nameof(vertices));
            if (curves == null) throw new ArgumentNullException(nameof(curves));
            if (vertices.Count < 2) throw new ArgumentException("A layout needs at least two vertices.");
            if (curves.Count != vertices.Count - 2)
                throw new ArgumentException($"There are {curves.Count} curves for {vertices.Count - 2} vertices between the first and the last: give one for each.");
            for (int i = 0; i < vertices.Count; i++)
            {
                if (!Finite(vertices[i].Distance, vertices[i].Height)) throw new ArgumentException($"Vertex {i}: the distance and height must be finite numbers.");
                if (i > 0 && !(vertices[i].Distance - vertices[i - 1].Distance > LengthTolerance))
                    throw new ArgumentException($"Vertex {i} is not further along than vertex {i - 1}: the distances must increase.");
            }

            var gradients = Enumerable.Range(0, vertices.Count - 1)
                .Select(i => (vertices[i + 1].Height - vertices[i].Height) / (vertices[i + 1].Distance - vertices[i].Distance)).ToList();

            var shapes = new List<VerticalCurve>();
            for (int k = 0; k < curves.Count; k++)
            {
                var vertex = k + 1;
                try { shapes.Add(VerticalCurveAt(curves[k], gradients[vertex - 1], gradients[vertex], vertices[vertex])); }
                catch (ArgumentException error) { throw new ArgumentException($"Vertex {vertex}: {error.Message}", error); }
            }

            var parts = new List<(string Type, double Length, double StartGradient, double EndGradient)>();
            for (int leg = 0; leg < gradients.Count; leg++)
            {
                var length = vertices[leg + 1].Distance - vertices[leg].Distance;
                double before = leg > 0 ? shapes[leg - 1].TangentOut : 0, after = leg < shapes.Count ? shapes[leg].TangentIn : 0;
                var straight = length - before - after;
                if (straight < -LengthTolerance)
                    throw new ArgumentException(leg == 0 || leg == gradients.Count - 1
                        ? $"The vertical curve at vertex {(leg == 0 ? 1 : leg)} needs {Text(before + after)} along the gradient from vertex {leg} to vertex {leg + 1}, which is {Text(length)} long: make its radius or lengths smaller."
                        : $"The vertical curves at vertex {leg} and vertex {leg + 1} overlap: they need {Text(before + after)} along the gradient between them, which is {Text(length)} long. Make their radii or lengths smaller.");
                if (straight > LengthTolerance)
                {
                    var previous = parts.Count > 0 ? parts[parts.Count - 1] : default;
                    if (previous.Type == "CONSTANTGRADIENT" && Math.Abs(previous.StartGradient - gradients[leg]) <= TurnTolerance)
                        parts[parts.Count - 1] = ("CONSTANTGRADIENT", previous.Length + straight, previous.StartGradient, previous.EndGradient);
                    else parts.Add(("CONSTANTGRADIENT", straight, gradients[leg], gradients[leg]));
                }
                if (leg < shapes.Count && shapes[leg].Length > 0)
                {
                    var shape = shapes[leg];
                    if (shape.IsUnsymmetrical)
                    {
                        parts.Add((shape.Type, shape.TangentIn, gradients[leg], shape.MiddleGradient));
                        parts.Add((shape.Type, shape.TangentOut, shape.MiddleGradient, gradients[leg + 1]));
                    }
                    else parts.Add((shape.Type, shape.Length, gradients[leg], gradients[leg + 1]));
                }
            }
            if (parts.Count == 0) throw new ArgumentException("The vertices give no layout.");

            var layout = VerticalLayout.Create(vertices[0].Distance, vertices[0].Height, parts);
            var last = layout.Segments[layout.Segments.Count - 1];
            var end = LayoutCurves.Vertical(last);
            var height = end.At(end.Length).Point[1];
            var target = vertices[vertices.Count - 1];
            if (Math.Abs(height - target.Height) > 1e-6 * Math.Max(1, target.Distance - vertices[0].Distance))
                throw new InvalidOperationException($"The layout ends at height {Text(height)} instead of {Text(target.Height)}.");
            return new VerticalDesign(layout, shapes);
        }

        private static HorizontalCurve CurveAt((double Radius, double TransitionIn, double TransitionOut, string TransitionType) spec, double deflection)
        {
            if (!Finite(spec.Radius, spec.TransitionIn, spec.TransitionOut)) throw new ArgumentException("The radius and transition lengths must be finite numbers.");
            if (spec.TransitionIn < 0 || spec.TransitionOut < 0) throw new ArgumentException("Transition lengths cannot be negative.");
            if (Math.Abs(deflection) <= TurnTolerance) return HorizontalCurve.None(deflection);
            if (Math.PI - Math.Abs(deflection) <= 1e-6) throw new ArgumentException("The line turns back at this vertex.");
            if (!(spec.Radius > 0)) throw new ArgumentException($"The line turns by {Degrees(deflection)} here: give a radius larger than 0.");
            string type = null;
            if (spec.TransitionIn > 0 || spec.TransitionOut > 0)
                type = HorizontalTransitionTypes.FirstOrDefault(t => t.Equals(spec.TransitionType?.Trim() ?? "CLOTHOID", StringComparison.OrdinalIgnoreCase)) ??
                    throw new ArgumentException($"'{spec.TransitionType}' is not a transition type that can be used here. Use one of: {string.Join(", ", HorizontalTransitionTypes)}.");

            var radius = Math.Sign(deflection) * spec.Radius;
            double turnIn = spec.TransitionIn > 0 ? Turn(type, spec.TransitionIn, 0, radius) : 0, turnOut = spec.TransitionOut > 0 ? Turn(type, spec.TransitionOut, radius, 0) : 0;
            var arc = spec.Radius * (Math.Abs(deflection) - Math.Abs(turnIn) - Math.Abs(turnOut));
            if (arc < -LengthTolerance)
                throw new ArgumentException($"The transitions turn by {Degrees(Math.Abs(turnIn) + Math.Abs(turnOut))}, more than the {Degrees(Math.Abs(deflection))} of the vertex: make them shorter or the radius larger.");

            var parts = new List<(string Type, double Length, double StartRadius, double EndRadius)>();
            if (spec.TransitionIn > 0) parts.Add((type, spec.TransitionIn, 0, radius));
            if (arc > LengthTolerance) parts.Add(("CIRCULARARC", arc, radius, radius));
            if (spec.TransitionOut > 0) parts.Add((type, spec.TransitionOut, radius, 0));
            if (parts.Count == 0) throw new ArgumentException("The curve has no length.");

            // The curve from the origin along X: the vertex is where its end tangent meets the X axis.
            var local = HorizontalLayout.Create(0, 0, 0, parts);
            var last = local.Segments[local.Segments.Count - 1];
            var (point, angle) = LayoutCurves.Horizontal(last, null, withoutCant: true).At(last.Length);
            var vertexX = point[0] - point[1] / Math.Tan(angle);
            var tangentOut = Math.Sqrt(Square(point[0] - vertexX) + Square(point[1]));
            return new HorizontalCurve(deflection, radius, spec.TransitionIn, Math.Max(arc, 0), spec.TransitionOut, type, vertexX, tangentOut, parts);
        }

        /// <summary>Angle by which a transition turns, by evaluating it.</summary>
        private static double Turn(string type, double length, double startRadius, double endRadius)
        {
            var segment = HorizontalLayout.Create(0, 0, 0, new[] { (type, length, startRadius, endRadius) }).Segments[0];
            return LayoutCurves.Horizontal(segment, null, withoutCant: true).At(length).Angle;
        }

        private static VerticalCurve VerticalCurveAt((double Radius, string Type, double LengthIn, double LengthOut) spec, double before, double after,
            (double Distance, double Height) vertex)
        {
            if (!Finite(spec.Radius)) throw new ArgumentException("The radius must be a finite number.");
            if (spec.Radius < 0) throw new ArgumentException("The radius cannot be negative: the side follows from the gradients.");
            var type = VerticalCurveTypes.FirstOrDefault(t => t.Equals(spec.Type?.Trim() ?? "PARABOLICARC", StringComparison.OrdinalIgnoreCase)) ??
                throw new ArgumentException($"'{spec.Type}' is not a vertical curve type that can be used here. Use one of: {string.Join(", ", VerticalCurveTypes)}.");
            if (spec.LengthIn != 0 || spec.LengthOut != 0)
            {
                if (!Finite(spec.LengthIn, spec.LengthOut) || !(spec.LengthIn > 0) || !(spec.LengthOut > 0))
                    throw new ArgumentException("The lengths in and out of a vertical curve must both be positive.");
                if (type != "PARABOLICARC") throw new ArgumentException("Lengths in and out set out a parabola: give a circular arc its radius instead.");
                if (spec.Radius != 0) throw new ArgumentException("Give a parabola either its radius or its lengths in and out, not both.");
                if (Math.Abs(after - before) <= TurnTolerance) return new VerticalCurve(type, 0, before, after, 0, 0, vertex);
                // The radius at the vertex of each parabola: its length over the change of gradient along it.
                var middle = (before * spec.LengthIn + after * spec.LengthOut) / (spec.LengthIn + spec.LengthOut);
                var sign = Math.Sign(after - before);
                return new VerticalCurve(type, sign * spec.LengthIn / Math.Abs(middle - before), before, after, spec.LengthIn, spec.LengthOut, vertex,
                    sign * spec.LengthOut / Math.Abs(after - middle), middle);
            }
            if (spec.Radius == 0 || Math.Abs(after - before) <= TurnTolerance) return new VerticalCurve(type, 0, before, after, 0, 0, vertex);

            double tangentIn, tangentOut;
            if (type == "PARABOLICARC") tangentIn = tangentOut = spec.Radius * Math.Abs(after - before) / 2;
            else
            {
                // Along the slope, each tangent is R·tan(Δθ/2); along the horizontal curve, that times the cosine of its gradient.
                double start = Math.Atan(before), end = Math.Atan(after), tangent = spec.Radius * Math.Tan(Math.Abs(end - start) / 2);
                tangentIn = tangent * Math.Cos(start);
                tangentOut = tangent * Math.Cos(end);
            }
            return new VerticalCurve(type, Math.Sign(after - before) * spec.Radius, before, after, tangentIn, tangentOut, vertex);
        }

        private static void CheckEnd(HorizontalLayout layout, (double X, double Y) target, double span)
        {
            var last = layout.Segments[layout.Segments.Count - 1];
            var (point, _) = LayoutCurves.Horizontal(last, null, withoutCant: true).At(last.Length);
            var miss = Math.Sqrt(Square(point[0] - target.X) + Square(point[1] - target.Y));
            if (miss > 1e-6 * Math.Max(1, span)) throw new InvalidOperationException($"The layout ends {Text(miss)} from the last vertex.");
        }

        private static bool Finite(params double[] values) => values.All(v => !double.IsNaN(v) && !double.IsInfinity(v));

        private static double Square(double value) => value * value;

        private static string Text(double metres) => FormattableString.Invariant($"{metres:0.###} m");

        private static string Degrees(double radians) => FormattableString.Invariant($"{radians * 180 / Math.PI:0.###}°");
    }

    /// <summary>A horizontal layout made from vertices, and the curve at each vertex between the first and the last.</summary>
    public sealed class HorizontalDesign
    {
        public HorizontalLayout Layout { get; }

        /// <summary>One per vertex between the first and the last, in order.</summary>
        public IReadOnlyList<HorizontalCurve> Curves { get; }

        internal HorizontalDesign(HorizontalLayout layout, IEnumerable<HorizontalCurve> curves)
        {
            Layout = layout;
            Curves = curves.ToList().AsReadOnly();
        }
    }

    /// <summary>The curve at a vertex of a horizontal layout. Lengths and distances are in metres.</summary>
    public sealed class HorizontalCurve
    {
        internal IReadOnlyList<(string Type, double Length, double StartRadius, double EndRadius)> Parts { get; }

        /// <summary>Change of direction at the vertex in radians: positive turning left.</summary>
        public double Deflection { get; }

        /// <summary>Radius of the arc: positive turning left, negative turning right; 0 where the line does not turn.</summary>
        public double Radius { get; }

        public double TransitionIn { get; }
        public double ArcLength { get; }
        public double TransitionOut { get; }

        /// <summary>Type of the transitions; null when there are none.</summary>
        public string TransitionType { get; }

        /// <summary>Distance from the start of the curve to the vertex, along the straight before.</summary>
        public double TangentIn { get; }

        /// <summary>Distance from the vertex to the end of the curve, along the straight after.</summary>
        public double TangentOut { get; }

        /// <summary>Distance along the layout at which the curve starts.</summary>
        public double StartDistance { get; }

        /// <summary>Distance along the layout at which the curve ends.</summary>
        public double EndDistance { get; }

        internal HorizontalCurve(double deflection, double radius, double transitionIn, double arcLength, double transitionOut, string transitionType,
            double tangentIn, double tangentOut, IReadOnlyList<(string, double, double, double)> parts, double startDistance = 0, double endDistance = 0)
        {
            Deflection = deflection;
            Radius = radius;
            TransitionIn = transitionIn;
            ArcLength = arcLength;
            TransitionOut = transitionOut;
            TransitionType = transitionType;
            TangentIn = tangentIn;
            TangentOut = tangentOut;
            Parts = parts;
            StartDistance = startDistance;
            EndDistance = endDistance;
        }

        internal static HorizontalCurve None(double deflection) =>
            new HorizontalCurve(deflection, 0, 0, 0, 0, null, 0, 0, Array.Empty<(string, double, double, double)>());

        internal HorizontalCurve At(double start, double end) =>
            new HorizontalCurve(Deflection, Radius, TransitionIn, ArcLength, TransitionOut, TransitionType, TangentIn, TangentOut, Parts, start, end);
    }

    /// <summary>A vertical layout made from vertices, and the vertical curve at each vertex between the first and the last.</summary>
    public sealed class VerticalDesign
    {
        public VerticalLayout Layout { get; }

        /// <summary>One per vertex between the first and the last, in order.</summary>
        public IReadOnlyList<VerticalCurve> Curves { get; }

        internal VerticalDesign(VerticalLayout layout, IEnumerable<VerticalCurve> curves)
        {
            Layout = layout;
            Curves = curves.ToList().AsReadOnly();
        }
    }

    /// <summary>The vertical curve at a vertex of a vertical layout. Lengths and distances are in metres, along the horizontal curve.</summary>
    public sealed class VerticalCurve
    {
        /// <summary>"PARABOLICARC" or "CIRCULARARC".</summary>
        public string Type { get; }

        /// <summary>
        /// Radius, of a parabola at its vertex: positive in sags, negative on crests; 0 where there is no curve. Of the first parabola of an
        /// unsymmetrical curve.
        /// </summary>
        public double Radius { get; }

        /// <summary>Radius of the second parabola of an unsymmetrical curve; otherwise the same as <see cref="Radius"/>.</summary>
        public double RadiusOut { get; }

        /// <summary>
        /// Gradient where the two parabolas of an unsymmetrical curve meet, below or above the vertex: (g1·L1 + g2·L2) / (L1 + L2). For other
        /// curves, the mean of the gradients.
        /// </summary>
        public double MiddleGradient { get; }

        /// <summary>True for a parabolic curve with different lengths in and out: two parabolas.</summary>
        public bool IsUnsymmetrical => Type == "PARABOLICARC" && Length > 0 && Math.Abs(TangentIn - TangentOut) > 1e-9 * Math.Max(1, Length);

        /// <summary>Gradient before the vertex, as a ratio.</summary>
        public double StartGradient { get; }

        /// <summary>Gradient after the vertex, as a ratio.</summary>
        public double EndGradient { get; }

        /// <summary>Length from the start of the curve to the vertex.</summary>
        public double TangentIn { get; }

        /// <summary>Length from the vertex to the end of the curve.</summary>
        public double TangentOut { get; }

        public double Length => TangentIn + TangentOut;

        /// <summary>Distance along the horizontal curve of the vertex.</summary>
        public double VertexDistance { get; }

        /// <summary>Height of the vertex: where the gradients meet.</summary>
        public double VertexHeight { get; }

        public double StartDistance => VertexDistance - TangentIn;
        public double EndDistance => VertexDistance + TangentOut;

        internal VerticalCurve(string type, double radius, double startGradient, double endGradient, double tangentIn, double tangentOut, (double Distance, double Height) vertex,
            double? radiusOut = null, double? middleGradient = null)
        {
            Type = type;
            Radius = radius;
            RadiusOut = radiusOut ?? radius;
            MiddleGradient = middleGradient ?? (startGradient + endGradient) / 2;
            StartGradient = startGradient;
            EndGradient = endGradient;
            TangentIn = tangentIn;
            TangentOut = tangentOut;
            VertexDistance = vertex.Distance;
            VertexHeight = vertex.Height;
        }
    }
}
