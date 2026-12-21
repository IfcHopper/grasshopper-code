using System;

namespace IfcHopper.Core.Model
{
    /// <summary>
    /// Position of a <see cref="Placement"/> along an alignment (IfcLinearPlacement), in metres. Immutable; the world placement that results
    /// from it is the placement holding it (<see cref="Placement.Linear"/>).
    /// </summary>
    public sealed class LinearPlacement
    {
        private const double LengthTolerance = 1e-6;

        private readonly Lazy<Alignment> _alignment;

        /// <summary>GlobalId of the alignment, by which it is found in the file on write.</summary>
        public string AlignmentId { get; }

        /// <remarks>Loaded on first access for placements read from a file.</remarks>
        public Alignment Alignment => _alignment.Value;

        /// <summary>Distance along the horizontal curve; not the station value, which can start elsewhere and jump.</summary>
        public double DistanceAlong { get; }

        /// <summary>Horizontal offset, positive to the left.</summary>
        public double OffsetLateral { get; }

        /// <summary>Vertical offset, positive upwards, in <see cref="VerticalDirection"/>.</summary>
        public double OffsetVertical { get; }

        /// <summary>The direction of <see cref="OffsetVertical"/>: perpendicular to the line, or straight up.</summary>
        public VerticalOffsetDirection VerticalDirection { get; }

        /// <summary>
        /// Orientation in the frame of the alignment (X along the horizontal tangent, Y left, Z up); its origin is not used. Null when the
        /// object has the orientation of that frame.
        /// </summary>
        public Placement Axes { get; }

        /// <summary>
        /// True when the object refers to the line with cant: its frame is raised with the track centre and tilted. False for alignments
        /// without cant, and for objects that stay upright at the height of the vertical layout.
        /// </summary>
        public bool FollowsCant { get; }

        internal LinearPlacement(string alignmentId, Func<Alignment> alignment, double distanceAlong, double offsetLateral, double offsetVertical,
            Placement axes, bool followsCant, VerticalOffsetDirection verticalDirection = VerticalOffsetDirection.Perpendicular)
        {
            AlignmentId = alignmentId;
            _alignment = new Lazy<Alignment>(alignment);
            DistanceAlong = distanceAlong;
            OffsetLateral = offsetLateral;
            OffsetVertical = offsetVertical;
            Axes = axes == null || axes.HasDefaultAxes ? null : axes;
            FollowsCant = followsCant;
            VerticalDirection = verticalDirection;
        }

        /// <summary>World placement at a distance along an alignment, linked to it. All lengths are in metres.</summary>
        /// <param name="distanceAlong">Distance on the horizontal curve. Beyond the ends the line continues along its end tangents.</param>
        /// <param name="offsetLateral">Horizontal offset to the left.</param>
        /// <param name="offsetVertical">Vertical offset upwards, in <paramref name="verticalDirection"/>.</param>
        /// <param name="axes">Orientation in the frame of the alignment, see <see cref="Axes"/>; null to take over that frame.</param>
        /// <param name="followCant">See <see cref="FollowsCant"/>; no effect on an alignment without cant.</param>
        /// <param name="verticalDirection">See <see cref="VerticalDirection"/>.</param>
        /// <exception cref="ArgumentException">A length is not finite.</exception>
        /// <exception cref="InvalidOperationException">The line of the alignment cannot be evaluated.</exception>
        public static Placement Place(Alignment alignment, double distanceAlong, double offsetLateral = 0, double offsetVertical = 0,
            Placement axes = null, bool followCant = false, VerticalOffsetDirection verticalDirection = VerticalOffsetDirection.Perpendicular)
        {
            if (alignment == null) throw new ArgumentNullException(nameof(alignment));
            foreach (var value in new[] { distanceAlong, offsetLateral, offsetVertical })
                if (double.IsNaN(value) || double.IsInfinity(value)) throw new ArgumentException("Distance and offsets must be finite.");
            var path = alignment.Path ??
                throw new InvalidOperationException($"Alignment '{alignment.Name}' has no line to place objects on. {string.Join(" ", alignment.PathWarnings)}");

            var linear = new LinearPlacement(alignment.GlobalId, () => alignment, distanceAlong, offsetLateral, offsetVertical, axes, followCant && path.HasCant, verticalDirection);
            var frame = path.PlacementAt(distanceAlong, offsetLateral, offsetVertical, linear.FollowsCant, verticalDirection);
            return (linear.Axes == null ? frame : frame.Compose(new Placement(new double[3], axes.XAxis, axes.ZAxis))).WithLinear(linear);
        }

        /// <summary>The same position along another object of the alignment, e.g. a moved copy.</summary>
        internal LinearPlacement On(Func<Alignment> alignment) => new LinearPlacement(AlignmentId, alignment, DistanceAlong, OffsetLateral, OffsetVertical, Axes, FollowsCant, VerticalDirection);

        /// <summary>True when both give the same position along the same alignment, within a micrometre.</summary>
        internal bool Matches(LinearPlacement other) =>
            other != null && AlignmentId == other.AlignmentId && FollowsCant == other.FollowsCant &&
            (VerticalDirection == other.VerticalDirection || OffsetVertical == 0 && other.OffsetVertical == 0) &&
            Math.Abs(DistanceAlong - other.DistanceAlong) <= LengthTolerance && Math.Abs(OffsetLateral - other.OffsetLateral) <= LengthTolerance &&
            Math.Abs(OffsetVertical - other.OffsetVertical) <= LengthTolerance && SameAxes(Axes ?? Placement.World, other.Axes ?? Placement.World);

        private static bool SameAxes(Placement a, Placement b) => new Placement(new double[3], a.XAxis, a.ZAxis).RelativeTo(new Placement(new double[3], b.XAxis, b.ZAxis)).HasDefaultAxes;
    }
}
