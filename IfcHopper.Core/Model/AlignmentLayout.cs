using System;
using System.Collections.Generic;
using System.Linq;
using IfcHopper.Core.Geometry;

namespace IfcHopper.Core.Model
{
    /// <summary>
    /// Design parameters of one layout of an alignment: ordered segments along the horizontal curve. Immutable. Lengths are in metres.
    /// The zero-length segment that closes each layout in IFC carries no design data and is not listed.
    /// </summary>
    public abstract class AlignmentLayout
    {
        /// <summary>"Horizontal", "Vertical" or "Cant".</summary>
        public abstract string Kind { get; }

        /// <summary>The segments in order; the same objects as the typed lists of the derived classes.</summary>
        public abstract IReadOnlyList<AlignmentLayoutSegment> AllSegments { get; }

        /// <summary>Length covered along the horizontal curve.</summary>
        public double Length => AllSegments.Sum(s => s.Length);

        /// <summary>True when both have the same segments within a micrometre (or the same angle and gradient at that distance); null is a layout without segments.</summary>
        internal static bool Same(AlignmentLayout a, AlignmentLayout b)
        {
            const double tolerance = 1e-6;
            var first = a?.AllSegments ?? Array.Empty<AlignmentLayoutSegment>();
            var second = b?.AllSegments ?? Array.Empty<AlignmentLayoutSegment>();
            if (first.Count != second.Count) return false;
            if (first.Count == 0) return true;
            if (a is CantLayout cant && b is CantLayout other && Math.Abs(cant.RailHeadDistance - other.RailHeadDistance) > tolerance) return false;
            return first.Zip(second, (s, t) => s.Type == t.Type && Math.Abs(s.StartDistance - t.StartDistance) <= tolerance && Math.Abs(s.Length - t.Length) <= tolerance &&
                s.Values.Zip(t.Values, (u, v) => Math.Abs(u.Value - v.Value) * u.Arm(s) <= tolerance).All(same => same)).All(same => same);
        }

        /// <summary>The IFC name of a segment type that can be created, ignoring case.</summary>
        private protected static string CheckType(string type, IReadOnlyList<string> creatable) =>
            creatable.FirstOrDefault(t => t.Equals(type?.Trim(), StringComparison.OrdinalIgnoreCase)) ??
            throw new ArgumentException($"'{type}' is not a segment type that can be created. Use one of: {string.Join(", ", creatable)}.");

        private protected static void CheckFinite(params double[] values)
        {
            if (values.Any(v => double.IsNaN(v) || double.IsInfinity(v))) throw new ArgumentException("All values must be finite numbers.");
        }

        private protected static void CheckLength(double length)
        {
            CheckFinite(length);
            if (!(length > 0)) throw new ArgumentException("The length must be larger than 0.");
        }

        /// <summary>Creates segments in order; errors name the segment by its position counted from 0, as in Grasshopper.</summary>
        private protected static List<TSegment> Chain<TItem, TSegment>(IEnumerable<TItem> items, Func<TItem, TSegment> create)
        {
            var segments = new List<TSegment>();
            foreach (var item in items ?? throw new ArgumentNullException(nameof(items)))
            {
                try { segments.Add(create(item)); }
                catch (ArgumentException error) { throw new ArgumentException($"Segment {segments.Count}: {error.Message}", error); }
            }
            return segments.Count > 0 ? segments : throw new ArgumentException("A layout needs at least one segment.");
        }
    }

    /// <summary>A segment of an alignment layout.</summary>
    public abstract class AlignmentLayoutSegment
    {
        /// <summary>IFC predefined type, e.g. "CLOTHOID", "PARABOLICARC" or "LINEARTRANSITION".</summary>
        public string Type { get; }

        /// <summary>Distance along the horizontal curve at which the segment starts.</summary>
        public double StartDistance { get; }

        /// <summary>Length along the horizontal curve.</summary>
        public double Length { get; }

        /// <summary>Values besides the type and distances, to compare segments. Angles and gradients act at the length of the segment.</summary>
        internal abstract IEnumerable<SegmentValue> Values { get; }

        internal readonly struct SegmentValue
        {
            private readonly bool _isAngle;
            public double Value { get; }

            public SegmentValue(double value, bool isAngle = false)
            {
                Value = value;
                _isAngle = isAngle;
            }

            public double Arm(AlignmentLayoutSegment segment) => _isAngle ? segment.Length : 1;
        }

        private protected AlignmentLayoutSegment(string type, double startDistance, double length)
        {
            if (!(length > 0) || double.IsInfinity(length)) throw new ArgumentOutOfRangeException(nameof(length), "Segment length must be finite and positive.");
            Type = type ?? throw new ArgumentNullException(nameof(type));
            StartDistance = startDistance;
            Length = length;
        }
    }

    /// <summary>IfcAlignmentHorizontal: the alignment in plan, in the coordinate system of the alignment.</summary>
    public sealed class HorizontalLayout : AlignmentLayout
    {
        public override string Kind => "Horizontal";
        public override IReadOnlyList<AlignmentLayoutSegment> AllSegments => Segments;
        public IReadOnlyList<HorizontalSegment> Segments { get; }

        public HorizontalLayout(IEnumerable<HorizontalSegment> segments) => Segments = segments.ToList().AsReadOnly();

        /// <summary>Segment types that can be created: all horizontal segment types of IFC 4.3.</summary>
        public static IReadOnlyList<string> CreatableTypes { get; } =
            Array.AsReadOnly(new[] { "LINE", "CIRCULARARC", "CLOTHOID", "CUBIC", "HELMERTCURVE", "BLOSSCURVE", "COSINECURVE", "SINECURVE", "VIENNESEBEND" });

        /// <summary>Layout of segments that each start at the end point and in the end direction of the one before.</summary>
        /// <remarks>Viennese bends need a gravity centre line height: use the other overload for them.</remarks>
        /// <exception cref="ArgumentException">A segment has values that do not fit its type; the message names it.</exception>
        public static HorizontalLayout Create(double startX, double startY, double startDirection,
            IEnumerable<(string Type, double Length, double StartRadius, double EndRadius)> segments) =>
            Create(startX, startY, startDirection, (segments ?? throw new ArgumentNullException(nameof(segments))).Select(s => (s.Type, s.Length, s.StartRadius, s.EndRadius, (double?)null)));

        /// <summary>Layout of segments that each start at the end point and in the end direction of the one before.</summary>
        /// <remarks>
        /// A Viennese bend also turns by the change of the cant over it, which is not known here: the segments after it are placed as if the cant
        /// did not change, and <see cref="WithCant"/> places them again. The Alignment component does so.
        /// </remarks>
        /// <param name="startDirection">Direction in radians, counter-clockwise from X.</param>
        /// <param name="segments">
        /// Type (<see cref="CreatableTypes"/>), length, radius at the start and end (positive turning left, negative turning right, 0 when straight),
        /// and for Viennese bends the height of the gravity centre line above the track; other types ignore it.
        /// </param>
        /// <exception cref="ArgumentException">A segment has values that do not fit its type; the message names it.</exception>
        public static HorizontalLayout Create(double startX, double startY, double startDirection,
            IEnumerable<(string Type, double Length, double StartRadius, double EndRadius, double? GravityHeight)> segments)
        {
            CheckFinite(startX, startY, startDirection);
            double x = startX, y = startY, direction = startDirection, distance = 0;
            return new HorizontalLayout(Chain(segments, s =>
            {
                var type = CheckType(s.Type, CreatableTypes);
                CheckLength(s.Length);
                CheckFinite(s.StartRadius, s.EndRadius);
                if (type == "LINE")
                {
                    if (s.StartRadius != 0 || s.EndRadius != 0) throw new ArgumentException("A line has radius 0 at the start and end.");
                }
                else if (type == "CIRCULARARC")
                {
                    if (s.StartRadius == 0 || s.EndRadius != s.StartRadius) throw new ArgumentException("A circular arc needs the same radius, other than 0, at the start and end.");
                }
                else if (s.StartRadius == s.EndRadius) throw new ArgumentException($"A transition ({type}) needs different radii at the start and end.");
                double? gravity = null;
                if (type == "VIENNESEBEND")
                {
                    gravity = s.GravityHeight ?? throw new ArgumentException("A Viennese bend needs the height of the gravity centre line above the track.");
                    CheckFinite(gravity.Value);
                    if (!(gravity > 0)) throw new ArgumentException("The height of the gravity centre line must be larger than 0.");
                }

                var segment = new HorizontalSegment(type, distance, s.Length, x, y, direction, s.StartRadius, s.EndRadius, gravity);
                var end = LayoutCurves.Horizontal(segment, null, withoutCant: true).At(s.Length);
                x = end.Point[0];
                y = end.Point[1];
                direction = Math.IEEERemainder(end.Angle, 2 * Math.PI);
                distance += s.Length;
                return segment;
            }));
        }

        /// <summary>
        /// The same segments, with those from the first Viennese bend on placed again where the one before ends, now that the cant is known: a
        /// Viennese bend also turns by the change of the cant over it. This layout when it has no Viennese bend.
        /// </summary>
        /// <param name="cant">The cant of the alignment; null or empty when it has none.</param>
        /// <exception cref="ArgumentException">The cant cannot be evaluated, or a Viennese bend needs a gravity centre line height it does not have.</exception>
        public HorizontalLayout WithCant(CantLayout cant)
        {
            var first = Segments.ToList().FindIndex(s => s.Type == "VIENNESEBEND");
            if (first < 0) return this;
            var cantCurve = LayoutCurves.CantOf(cant);
            var segments = Segments.Take(first + 1).ToList();
            for (int i = first + 1; i <= Segments.Count; i++)
            {
                var before = segments[i - 1];
                var end = LayoutCurves.Horizontal(before, cantCurve, withoutCant: cantCurve == null).At(before.Length);
                if (i == Segments.Count) break;
                var s = Segments[i];
                segments.Add(new HorizontalSegment(s.Type, s.StartDistance, s.Length, end.Point[0], end.Point[1], Math.IEEERemainder(end.Angle, 2 * Math.PI),
                    s.StartRadius, s.EndRadius, s.GravityCenterLineHeight));
            }
            return new HorizontalLayout(segments) { PlanCant = cant };
        }

        /// <summary>
        /// The cant that turns the Viennese bends of this layout, set by <see cref="WithCant"/>. A child alignment shares the horizontal curve of its
        /// parent, bends included, but has a cant of its own: its plan is evaluated with this one.
        /// </summary>
        internal CantLayout PlanCant { get; private set; }

        /// <summary>The same segments, where they are, with the cant that turns their Viennese bends; for a layout read from a file.</summary>
        internal HorizontalLayout TurnedBy(CantLayout cant) => PlanCant != null || cant == null ? this : new HorizontalLayout(Segments) { PlanCant = cant };
    }

    /// <summary>IfcAlignmentHorizontalSegment.</summary>
    public sealed class HorizontalSegment : AlignmentLayoutSegment
    {
        internal override IEnumerable<SegmentValue> Values => new[]
        {
            new SegmentValue(StartX), new SegmentValue(StartY), new SegmentValue(Math.IEEERemainder(StartDirection, 2 * Math.PI), true),
            new SegmentValue(StartRadius), new SegmentValue(EndRadius), new SegmentValue(GravityCenterLineHeight ?? 0),
        };

        public double StartX { get; }
        public double StartY { get; }

        /// <summary>Tangent direction at the start in radians, counter-clockwise from X.</summary>
        public double StartDirection { get; }

        /// <summary>Radius at the start: positive turning left, negative turning right, 0 when straight.</summary>
        public double StartRadius { get; }

        /// <summary>Radius at the end: positive turning left, negative turning right, 0 when straight.</summary>
        public double EndRadius { get; }

        /// <summary>Height of the vehicle's gravity centre line above the track, used by the Viennese bend; null when not given.</summary>
        public double? GravityCenterLineHeight { get; }

        public HorizontalSegment(string type, double startDistance, double length, double startX, double startY, double startDirection,
            double startRadius, double endRadius, double? gravityCenterLineHeight = null)
            : base(type, startDistance, length)
        {
            StartX = startX;
            StartY = startY;
            StartDirection = startDirection;
            StartRadius = startRadius;
            EndRadius = endRadius;
            GravityCenterLineHeight = gravityCenterLineHeight;
        }
    }

    /// <summary>IfcAlignmentVertical: heights by distance along the horizontal curve.</summary>
    public sealed class VerticalLayout : AlignmentLayout
    {
        public override string Kind => "Vertical";
        public override IReadOnlyList<AlignmentLayoutSegment> AllSegments => Segments;
        public IReadOnlyList<VerticalSegment> Segments { get; }

        public VerticalLayout(IEnumerable<VerticalSegment> segments) => Segments = segments.ToList().AsReadOnly();

        /// <summary>Segment types that can be created: all vertical segment types of IFC 4.3.</summary>
        public static IReadOnlyList<string> CreatableTypes { get; } = Array.AsReadOnly(new[] { "CONSTANTGRADIENT", "CIRCULARARC", "PARABOLICARC", "CLOTHOID" });

        /// <summary>Layout of segments that each start at the end distance and height of the one before. Radii follow from the gradients.</summary>
        /// <remarks>Vertical clothoids need their radii: use the other overload for them.</remarks>
        /// <exception cref="ArgumentException">A segment has values that do not fit its type; the message names it.</exception>
        public static VerticalLayout Create(double startDistance, double startHeight,
            IEnumerable<(string Type, double Length, double StartGradient, double EndGradient)> segments) =>
            Create(startDistance, startHeight, (segments ?? throw new ArgumentNullException(nameof(segments))).Select(s => (s.Type, s.Length, s.StartGradient, s.EndGradient, 0.0, 0.0)));

        /// <summary>Layout of segments that each start at the end distance and height of the one before.</summary>
        /// <param name="startDistance">Distance along the horizontal curve at which the layout starts.</param>
        /// <param name="segments">
        /// Type (<see cref="CreatableTypes"/>), length along the horizontal curve, gradient at the start and end as ratios, and for clothoids the
        /// radius at the start and end (positive in sags, negative on crests, 0 where straight). The radii of arcs and parabolas follow from the
        /// gradients; the end gradient of a clothoid follows from its radii and is not used.
        /// </param>
        /// <exception cref="ArgumentException">A segment has values that do not fit its type; the message names it.</exception>
        public static VerticalLayout Create(double startDistance, double startHeight,
            IEnumerable<(string Type, double Length, double StartGradient, double EndGradient, double StartRadius, double EndRadius)> segments)
        {
            CheckFinite(startDistance, startHeight);
            double distance = startDistance, height = startHeight;
            return new VerticalLayout(Chain(segments, s =>
            {
                var type = CheckType(s.Type, CreatableTypes);
                CheckLength(s.Length);
                CheckFinite(s.StartGradient, s.EndGradient, s.StartRadius, s.EndRadius);
                double? radius = null;
                if (type == "CLOTHOID")
                {
                    if (s.StartRadius == s.EndRadius) throw new ArgumentException("A vertical clothoid needs different radii at the start and end.");
                    var clothoid = new VerticalSegment(type, distance, s.Length, height, s.StartGradient, s.StartGradient, null, (s.StartRadius, s.EndRadius));
                    var curve = LayoutCurves.Vertical(clothoid);
                    var end = curve.At(curve.Length);
                    if (Math.Abs(end.Angle) >= Math.PI / 2 - 1e-9) throw new ArgumentException("The radii of the vertical clothoid are too small for its length.");
                    var endGradient = Math.Tan(end.Angle);
                    distance += s.Length;
                    height = end.Point[1];
                    return new VerticalSegment(type, clothoid.StartDistance, s.Length, clothoid.StartHeight, s.StartGradient, endGradient, null, (s.StartRadius, s.EndRadius));
                }
                if (type == "CONSTANTGRADIENT")
                {
                    if (s.StartGradient != s.EndGradient) throw new ArgumentException("A constant gradient has the same gradient at the start and end.");
                }
                else
                {
                    if (s.StartGradient == s.EndGradient) throw new ArgumentException($"A vertical curve ({type}) needs different gradients at the start and end.");
                    radius = s.Length / (Measure(type, s.EndGradient) - Measure(type, s.StartGradient));
                }

                var segment = new VerticalSegment(type, distance, s.Length, height, s.StartGradient, s.EndGradient, radius);
                // An arc rises by R·(cos θ0 - cos θ1); for the others the mean gradient is exact.
                height += type == "CIRCULARARC"
                    ? radius.Value * (Math.Cos(Math.Atan(s.StartGradient)) - Math.Cos(Math.Atan(s.EndGradient)))
                    : s.Length * (s.StartGradient + s.EndGradient) / 2;
                distance += s.Length;
                return segment;
            }));
        }

        /// <summary>Gradient at the end of a circular or parabolic arc.</summary>
        /// <param name="length">Length along the horizontal curve.</param>
        /// <param name="radius">Radius, of a parabola at its vertex: positive in sags, negative on crests.</param>
        /// <exception cref="ArgumentException">There is no such arc, or the type has no radius.</exception>
        public static double EndGradient(string type, double length, double startGradient, double radius)
        {
            type = CheckType(type, CreatableTypes);
            CheckLength(length);
            CheckFinite(startGradient, radius);
            if (type == "CONSTANTGRADIENT") throw new ArgumentException("A constant gradient has no radius.");
            if (radius == 0) throw new ArgumentException($"A vertical curve ({type}) needs a radius other than 0.");
            var end = Measure(type, startGradient) + length / radius;
            if (type == "PARABOLICARC") return end;
            return Math.Abs(end) < 1 ? Math.Tan(Math.Asin(end)) : throw new ArgumentException("The radius of the arc is too small for its length.");
        }

        /// <summary>The measure of a gradient that changes by 1/R per length: its sine on an arc, the gradient itself on a parabola.</summary>
        private static double Measure(string type, double gradient) => type == "CIRCULARARC" ? Math.Sin(Math.Atan(gradient)) : gradient;
    }

    /// <summary>IfcAlignmentVerticalSegment.</summary>
    public sealed class VerticalSegment : AlignmentLayoutSegment
    {
        /// <remarks>Without the radius, which follows from the gradients and which files give in different ways.</remarks>
        internal override IEnumerable<SegmentValue> Values => new[]
        {
            new SegmentValue(StartHeight), new SegmentValue(StartGradient, true), new SegmentValue(EndGradient, true),
            new SegmentValue(ClothoidRadii?.Start ?? 0), new SegmentValue(ClothoidRadii?.End ?? 0),
        };

        public double StartHeight { get; }

        /// <summary>Gradient at the start as a ratio: 0.01 rises 1 m in 100 m.</summary>
        public double StartGradient { get; }

        /// <summary>Gradient at the end as a ratio.</summary>
        public double EndGradient { get; }

        /// <summary>Radius of an arc or parabola as given in the file, null when missing: usually positive in sags and negative on crests, but some files omit the sign.</summary>
        public double? Radius { get; }

        /// <summary>
        /// Radius at the start and end of a vertical clothoid: positive in sags, negative on crests, 0 where straight. IFC stores no radius for
        /// clothoids (RadiusOfCurvature stays empty): they come from the curve in the file, or from the values a new layout was made with.
        /// Null when not known, and for other types.
        /// </summary>
        public (double Start, double End)? ClothoidRadii { get; }

        public VerticalSegment(string type, double startDistance, double length, double startHeight, double startGradient, double endGradient, double? radius,
            (double Start, double End)? clothoidRadii = null)
            : base(type, startDistance, length)
        {
            StartHeight = startHeight;
            StartGradient = startGradient;
            EndGradient = endGradient;
            Radius = radius;
            ClothoidRadii = clothoidRadii;
        }
    }

    /// <summary>IfcAlignmentCant: raising of the rails by distance along the horizontal curve.</summary>
    public sealed class CantLayout : AlignmentLayout
    {
        public override string Kind => "Cant";
        public override IReadOnlyList<AlignmentLayoutSegment> AllSegments => Segments;
        public IReadOnlyList<CantSegment> Segments { get; }

        /// <summary>Distance between the contact points of the two rails.</summary>
        public double RailHeadDistance { get; }

        public CantLayout(IEnumerable<CantSegment> segments, double railHeadDistance)
        {
            Segments = segments.ToList().AsReadOnly();
            RailHeadDistance = railHeadDistance;
        }

        /// <summary>Segment types that can be created: all cant segment types of IFC 4.3.</summary>
        public static IReadOnlyList<string> CreatableTypes { get; } =
            Array.AsReadOnly(new[] { "CONSTANTCANT", "LINEARTRANSITION", "HELMERTCURVE", "BLOSSCURVE", "COSINECURVE", "SINECURVE", "VIENNESEBEND" });

        /// <summary>Layout of segments that each start at the end distance of the one before.</summary>
        /// <param name="startDistance">Distance along the horizontal curve at which the layout starts.</param>
        /// <param name="railHeadDistance">Distance between the contact points of the two rails.</param>
        /// <param name="segments">Type (<see cref="CreatableTypes"/>), length along the horizontal curve, and raising of the left and right rail at the start and end.</param>
        /// <exception cref="ArgumentException">A segment has values that do not fit its type or the segment before; the message names it.</exception>
        public static CantLayout Create(double startDistance, double railHeadDistance,
            IEnumerable<(string Type, double Length, double StartLeft, double EndLeft, double StartRight, double EndRight)> segments)
        {
            const double jump = 1e-6;
            CheckFinite(startDistance, railHeadDistance);
            if (!(railHeadDistance > 0)) throw new ArgumentException("The rail head distance must be larger than 0.");
            CantSegment previous = null;
            return new CantLayout(Chain(segments, s =>
            {
                var type = CheckType(s.Type, CreatableTypes);
                CheckLength(s.Length);
                CheckFinite(s.StartLeft, s.EndLeft, s.StartRight, s.EndRight);
                if (Math.Abs(s.StartRight - s.StartLeft) >= railHeadDistance || Math.Abs(s.EndRight - s.EndLeft) >= railHeadDistance)
                    throw new ArgumentException("The cant must be smaller than the rail head distance.");
                if (type == "CONSTANTCANT" && (s.StartLeft != s.EndLeft || s.StartRight != s.EndRight))
                    throw new ArgumentException("Constant cant has the same values at the start and end.");
                // The curve in the file gives the end of a segment by the start of the next, so a jump cannot be written.
                if (previous != null && (Math.Abs(s.StartLeft - previous.EndLeft) > jump || Math.Abs(s.StartRight - previous.EndRight) > jump))
                    throw new ArgumentException("The cant at the start differs from that at the end of the segment before.");
                return previous = new CantSegment(type, previous == null ? startDistance : previous.StartDistance + previous.Length,
                    s.Length, s.StartLeft, s.EndLeft, s.StartRight, s.EndRight);
            }), railHeadDistance);
        }
    }

    /// <summary>IfcAlignmentCantSegment: heights of each rail above the vertical layout.</summary>
    public sealed class CantSegment : AlignmentLayoutSegment
    {
        internal override IEnumerable<SegmentValue> Values => new[] { new SegmentValue(StartLeft), new SegmentValue(EndLeft), new SegmentValue(StartRight), new SegmentValue(EndRight) };

        public double StartLeft { get; }
        public double EndLeft { get; }
        public double StartRight { get; }
        public double EndRight { get; }

        public CantSegment(string type, double startDistance, double length, double startLeft, double endLeft, double startRight, double endRight)
            : base(type, startDistance, length)
        {
            StartLeft = startLeft;
            EndLeft = endLeft;
            StartRight = startRight;
            EndRight = endRight;
        }
    }
}
