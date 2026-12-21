using System;
using System.Collections.Generic;
using System.Linq;

namespace IfcHopper.Core.Model
{
    /// <summary>The side of the line a width or superelevation event applies to (PEnum_SideType).</summary>
    public enum EventSide
    {
        /// <summary>The same value on both sides.</summary>
        Both,
        Left,
        Right,
    }

    /// <summary>How a width changes from the previous width event to this one (PEnum_TransitionWidthType).</summary>
    public enum WidthTransition
    {
        /// <summary>Linearly with the distance along.</summary>
        Linear,

        /// <summary>
        /// The previous width holds up to this event, where it changes (CONST). IFC only names the value; this reading of it is IfcHopper's.
        /// </summary>
        Constant,
    }

    /// <summary>A width event (IfcReferent WIDTHEVENT, Pset_Width), in metres.</summary>
    public readonly struct WidthEvent
    {
        public EventSide Side { get; }

        /// <summary>Width from the line on the side; with <see cref="EventSide.Both"/>, on each side.</summary>
        public double Width { get; }

        public WidthTransition Transition { get; }

        public WidthEvent(EventSide side, double width, WidthTransition transition)
        {
            Side = side;
            Width = width;
            Transition = transition;
        }
    }

    /// <summary>A superelevation event (IfcReferent SUPERELEVATIONEVENT, Pset_Superelevation).</summary>
    public readonly struct SuperelevationEvent
    {
        public EventSide Side { get; }

        /// <summary>Cross slope as a ratio: the rise per unit of width away from the line, e.g. -0.025 for a fall of 2.5 % towards the edge.</summary>
        /// <remarks>IFC gives the slope as a ratio without saying which way is positive; IfcHopper takes positive as rising away from the line.</remarks>
        public double Slope { get; }

        public SuperelevationEvent(EventSide side, double slope)
        {
            Side = side;
            Slope = slope;
        }
    }

    public partial class Referent
    {
        /// <summary>Predefined type of a width event.</summary>
        public const string WidthEventType = "WIDTHEVENT";

        /// <summary>Predefined type of a superelevation event.</summary>
        public const string SuperelevationEventType = "SUPERELEVATIONEVENT";

        internal const string WidthSet = "Pset_Width", SuperelevationSet = "Pset_Superelevation";

        /// <summary>The width of a width event (Pset_Width with NominalWidth); null for other referents.</summary>
        /// <remarks>Without Side the width applies to both sides; without TransitionWidth it changes linearly. Loads the property sets.</remarks>
        public WidthEvent? Width
        {
            get
            {
                var set = Set(WidthSet);
                if (!(set?["NominalWidth"]?.Value is double width)) return null;
                var transition = Enumerated(set, "TransitionWidth") == "CONST" ? WidthTransition.Constant : WidthTransition.Linear;
                return new WidthEvent(SideOf(set), width, transition);
            }
        }

        /// <summary>The cross slope of a superelevation event (Pset_Superelevation with Superelevation); null for other referents.</summary>
        /// <remarks>Without Side the slope applies to both sides. Loads the property sets.</remarks>
        public SuperelevationEvent? Superelevation
        {
            get
            {
                var set = Set(SuperelevationSet);
                return set?["Superelevation"]?.Value is double slope ? new SuperelevationEvent(SideOf(set), slope) : (SuperelevationEvent?)null;
            }
        }

        /// <summary>A width event at a distance along an alignment, in metres.</summary>
        /// <exception cref="ArgumentException">The distance is not finite, or the width is not finite and at least 0.</exception>
        public static Referent NewWidthEvent(string name, double distanceAlong, EventSide side, double width, WidthTransition transition = WidthTransition.Linear)
        {
            if (!(width >= 0) || double.IsInfinity(width)) throw new ArgumentException("A width must be a finite number of at least 0.");
            var referent = new Referent(name, distanceAlong);
            referent.SetType(WidthEventType);
            var set = new PropertySet(WidthSet);
            set.Add("Side", side.ToString().ToUpperInvariant());
            set.Add("TransitionWidth", transition == WidthTransition.Constant ? "CONST" : "LINEAR");
            set.Add("NominalWidth", width);
            referent.MergePropertySets(new[] { set });
            return referent;
        }

        /// <summary>A superelevation event at a distance along an alignment in metres, with a cross slope as a ratio (see <see cref="SuperelevationEvent.Slope"/>).</summary>
        /// <exception cref="ArgumentException">The distance or the slope is not finite.</exception>
        public static Referent NewSuperelevationEvent(string name, double distanceAlong, EventSide side, double slope)
        {
            if (double.IsNaN(slope) || double.IsInfinity(slope)) throw new ArgumentException("A superelevation must be a finite number.");
            var referent = new Referent(name, distanceAlong);
            referent.SetType(SuperelevationEventType);
            var set = new PropertySet(SuperelevationSet);
            set.Add("Side", side.ToString().ToUpperInvariant());
            set.Add("Superelevation", slope);
            set.Add("TransitionSuperelevation", "LINEAR");
            referent.MergePropertySets(new[] { set });
            return referent;
        }

        private PropertySet Set(string name) => PropertySets.OfType<PropertySet>().FirstOrDefault(s => s.Name == name);

        private static string Enumerated(PropertySet set, string property) =>
            (set[property]?.Value as System.Collections.IEnumerable)?.Cast<object>().FirstOrDefault()?.ToString()?.ToUpperInvariant() ?? (set[property]?.Value as string)?.ToUpperInvariant();

        private static EventSide SideOf(PropertySet set)
        {
            switch (Enumerated(set, "Side"))
            {
                case "LEFT": return EventSide.Left;
                case "RIGHT": return EventSide.Right;
                default: return EventSide.Both;
            }
        }
    }

    /// <summary>The edges of a road from its width and superelevation events, as offsets for offset alignments.</summary>
    public static class RoadEdges
    {
        /// <summary>Distance in metres over which a width changes at a CONST width event: an offset curve cannot jump.</summary>
        public const double Step = 0.001;

        /// <summary>
        /// The offsets of the left and right edge: the width on the side, and the width times the cross slope in height. Widths change as their
        /// events say, cross slopes linearly; both stay the same before the first and after the last event. Null for a side without width events.
        /// </summary>
        /// <param name="referents">Referents with a distance along; others than width and superelevation events are left out.</param>
        /// <param name="tolerance">Largest difference in metres between the heights of the edges and their linear offsets between points.</param>
        /// <exception cref="ArgumentException">Two width or two superelevation events for one side are at the same distance.</exception>
        public static (AlignmentOffsets Left, AlignmentOffsets Right) Of(IEnumerable<Referent> referents, double tolerance = 0.001)
        {
            var events = referents.Where(r => r?.DistanceAlong != null).ToList();
            return (Side(events, EventSide.Left, tolerance), Side(events, EventSide.Right, tolerance));
        }

        private static AlignmentOffsets Side(List<Referent> events, EventSide side, double tolerance)
        {
            bool Applies(EventSide s) => s == side || s == EventSide.Both;
            var widths = events.Where(r => r.Width is WidthEvent w && Applies(w.Side)).Select(r => (Distance: r.DistanceAlong.Value, Event: r.Width.Value, r.Name))
                .OrderBy(e => e.Distance).ToList();
            if (widths.Count == 0) return null;
            var slopes = events.Where(r => r.Superelevation is SuperelevationEvent s && Applies(s.Side)).Select(r => (Distance: r.DistanceAlong.Value, r.Superelevation.Value.Slope, r.Name))
                .OrderBy(e => e.Distance).ToList();
            Distinct(widths.Select(w => (w.Distance, w.Name)), "width", side);
            Distinct(slopes.Select(s => (s.Distance, s.Name)), "superelevation", side);

            double Slope(double d)
            {
                if (slopes.Count == 0) return 0;
                if (d <= slopes[0].Distance) return slopes[0].Slope;
                var i = slopes.FindIndex(s => s.Distance >= d);
                if (i < 0) return slopes[slopes.Count - 1].Slope;
                var (a, b) = (slopes[i - 1], slopes[i]);
                return a.Slope + (d - a.Distance) / (b.Distance - a.Distance) * (b.Slope - a.Slope);
            }

            // The width just after d, and just before it, where a CONST event changes it.
            double Width(double d, bool before)
            {
                if (d < widths[0].Distance || d == widths[0].Distance && before) return widths[0].Event.Width;
                var i = widths.FindIndex(w => before ? w.Distance >= d : w.Distance > d);
                if (i < 0) return widths[widths.Count - 1].Event.Width;
                var (a, b) = (widths[i - 1], widths[i]);
                return b.Event.Transition == WidthTransition.Constant ? a.Event.Width : a.Event.Width + (d - a.Distance) / (b.Distance - a.Distance) * (b.Event.Width - a.Event.Width);
            }

            var sign = side == EventSide.Left ? 1 : -1;
            var points = new List<OffsetPoint>();
            void Add(double d, bool before) { var w = Width(d, before); points.Add(new OffsetPoint(d, sign * w, w * Slope(d))); }

            var breaks = widths.Select(w => w.Distance).Concat(slopes.Select(s => s.Distance)).Distinct().OrderBy(d => d).ToList();
            for (int i = 0; i < breaks.Count; i++)
            {
                var d = breaks[i];
                // At a CONST event after the first the width changes: the old one up to just before it.
                if (d > widths[0].Distance && widths.Any(w => w.Distance == d && w.Event.Transition == WidthTransition.Constant))
                {
                    var previous = i == 0 ? double.NegativeInfinity : breaks[i - 1];
                    var step = Math.Min(Step, (d - previous) / 2);
                    Add(d - step, true);
                }
                Add(d, false);
                if (i + 1 == breaks.Count) break;

                // Width times slope is quadratic between the breaks: its chord deviates by up to |Δw·Δs| / 4, so split it where that is too much.
                var next = breaks[i + 1];
                var change = Math.Abs((Width(next, true) - Width(d, false)) * (Slope(next) - Slope(d)));
                var parts = (int)Math.Ceiling(Math.Sqrt(change / (4 * tolerance)));
                for (int k = 1; k < parts; k++) Add(d + (next - d) * k / parts, false);
            }
            // Width times cross slope is a height difference: straight up, whatever the gradient.
            return new AlignmentOffsets(points, VerticalOffsetDirection.StraightUp);
        }

        private static void Distinct(IEnumerable<(double Distance, string Name)> events, string kind, EventSide side)
        {
            var twice = events.GroupBy(e => e.Distance).FirstOrDefault(g => g.Count() > 1);
            if (twice != null)
                throw new ArgumentException(FormattableString.Invariant(
                    $"{string.Join(" and ", twice.Select(e => $"'{e.Name}'"))} are {kind} events for the {side.ToString().ToLowerInvariant()} side at the same distance, {twice.Key:0.###} m. Give one per distance."));
        }
    }
}
