using System;
using System.Collections.Generic;
using System.Linq;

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
    }

    /// <summary>IfcAlignmentHorizontalSegment.</summary>
    public sealed class HorizontalSegment : AlignmentLayoutSegment
    {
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
    }

    /// <summary>IfcAlignmentVerticalSegment.</summary>
    public sealed class VerticalSegment : AlignmentLayoutSegment
    {
        public double StartHeight { get; }

        /// <summary>Gradient at the start as a ratio: 0.01 rises 1 m in 100 m.</summary>
        public double StartGradient { get; }

        /// <summary>Gradient at the end as a ratio.</summary>
        public double EndGradient { get; }

        /// <summary>Radius of an arc or parabola as given in the file, null when missing: usually positive in sags and negative on crests, but some files omit the sign.</summary>
        public double? Radius { get; }

        public VerticalSegment(string type, double startDistance, double length, double startHeight, double startGradient, double endGradient, double? radius)
            : base(type, startDistance, length)
        {
            StartHeight = startHeight;
            StartGradient = startGradient;
            EndGradient = endGradient;
            Radius = radius;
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
    }

    /// <summary>IfcAlignmentCantSegment: heights of each rail above the vertical layout.</summary>
    public sealed class CantSegment : AlignmentLayoutSegment
    {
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
