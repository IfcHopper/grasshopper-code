using System;
using System.Collections.Generic;
using System.Linq;

namespace IfcHopper.Core.Model
{
    /// <summary>An offset at a distance along the line of a parent alignment, in metres.</summary>
    public readonly struct OffsetPoint
    {
        /// <summary>Distance along the horizontal curve of the parent.</summary>
        public double Distance { get; }

        /// <summary>Horizontal offset, positive to the left.</summary>
        public double Lateral { get; }

        /// <summary>Vertical offset, positive upwards.</summary>
        public double Vertical { get; }

        public OffsetPoint(double distance, double lateral, double vertical = 0)
        {
            Distance = distance;
            Lateral = lateral;
            Vertical = vertical;
        }
    }

    /// <summary>
    /// The offsets of an offset alignment from the line of its parent (IfcOffsetCurveByDistances): at distances along the parent, how far to the
    /// left and up its line is. In metres.
    /// </summary>
    /// <remarks>
    /// Between two points the offsets change linearly with the distance along. IFC 4.3 does not say how they vary; it only says that they keep
    /// their first and last values before and after the points, and that a single point gives a constant offset, which this follows.
    /// The vertical offsets are all measured in <see cref="Direction"/>.
    /// </remarks>
    public sealed class AlignmentOffsets
    {
        /// <summary>Largest difference in metres between offsets or distances that are taken as the same.</summary>
        internal const double Tolerance = 1e-6;

        /// <summary>The points in the order of their distance; at least one.</summary>
        public IReadOnlyList<OffsetPoint> Points { get; }

        /// <summary>The direction of the vertical offsets: perpendicular to the line of the parent, or straight up.</summary>
        public VerticalOffsetDirection Direction { get; }

        /// <param name="points">The offsets, in any order.</param>
        /// <param name="direction">See <see cref="Direction"/>.</param>
        /// <exception cref="ArgumentException">There are no points, a value is not finite, or two points have the same distance.</exception>
        public AlignmentOffsets(IEnumerable<OffsetPoint> points, VerticalOffsetDirection direction = VerticalOffsetDirection.Perpendicular)
        {
            var list = (points ?? throw new ArgumentNullException(nameof(points))).ToList();
            if (list.Count == 0) throw new ArgumentException("An offset alignment needs at least one offset.");
            if (list.Any(p => !Finite(p.Distance) || !Finite(p.Lateral) || !Finite(p.Vertical))) throw new ArgumentException("Offsets and their distances must be finite numbers.");
            list.Sort((a, b) => a.Distance.CompareTo(b.Distance));
            for (int i = 1; i < list.Count; i++)
                if (list[i].Distance - list[i - 1].Distance <= Tolerance)
                    throw new ArgumentException(FormattableString.Invariant($"Two offsets are at the same distance, {list[i].Distance:0.###} m: give one offset per distance."));
            Points = list;
            Direction = direction;
        }

        /// <summary>True when an offset is vertical: only then does <see cref="Direction"/> matter.</summary>
        public bool HasVertical => Points.Any(p => p.Vertical != 0);

        /// <summary>The same offsets all along the parent.</summary>
        public static AlignmentOffsets Constant(double lateral, double vertical = 0, VerticalOffsetDirection direction = VerticalOffsetDirection.Perpendicular) =>
            new AlignmentOffsets(new[] { new OffsetPoint(0, lateral, vertical) }, direction);

        /// <summary>Offsets at a distance along the parent: linear between the points, constant before the first and after the last.</summary>
        public (double Lateral, double Vertical) At(double distance)
        {
            if (distance <= Points[0].Distance) return (Points[0].Lateral, Points[0].Vertical);
            var last = Points[Points.Count - 1];
            if (distance >= last.Distance) return (last.Lateral, last.Vertical);
            var i = 1;
            while (Points[i].Distance < distance) i++;
            OffsetPoint a = Points[i - 1], b = Points[i];
            var f = (distance - a.Distance) / (b.Distance - a.Distance);
            return (a.Lateral + f * (b.Lateral - a.Lateral), a.Vertical + f * (b.Vertical - a.Vertical));
        }

        /// <summary>True when both give the same offsets everywhere, within <see cref="Tolerance"/>, in the same direction where there are vertical ones.</summary>
        public static bool Same(AlignmentOffsets a, AlignmentOffsets b)
        {
            if (a == null || b == null) return a == b;
            if (a.Direction != b.Direction && (a.HasVertical || b.HasVertical)) return false;
            // Points where the offsets do not change their slope can be left out, so compare at the points of both.
            return a.Points.Concat(b.Points).Select(p => p.Distance).All(d =>
            {
                var (al, av) = a.At(d);
                var (bl, bv) = b.At(d);
                return Math.Abs(al - bl) <= Tolerance && Math.Abs(av - bv) <= Tolerance;
            });
        }

        private static bool Finite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);
    }
}
