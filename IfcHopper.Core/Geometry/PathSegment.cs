using System.Collections.Generic;

namespace IfcHopper.Core.Geometry
{
    /// <summary>Type of curve of a <see cref="PathSegment"/>.</summary>
    public enum PathSegmentKind
    {
        /// <summary>Straight line.</summary>
        Line,

        /// <summary>Circular arc of at most half a turn.</summary>
        Arc,

        /// <summary>Non-rational B-spline.</summary>
        Spline,
    }

    /// <summary>A part of an <see cref="AlignmentPath"/> that is one curve. Coordinates and distances are in metres.</summary>
    public sealed class PathSegment
    {
        /// <summary>Type of curve.</summary>
        public PathSegmentKind Kind { get; }

        /// <summary>Distance along the alignment at the start.</summary>
        public double StartDistance { get; }

        /// <summary>Distance along the alignment at the end; equal to the start for a line that closes a gap in the file.</summary>
        public double EndDistance { get; }

        /// <summary>Line: start and end. Arc: start, a point in between and end. Spline: control points.</summary>
        public IReadOnlyList<double[]> Points { get; }

        /// <summary>Degree of a spline; 0 for lines and arcs.</summary>
        public int Degree { get; }

        /// <summary>
        /// Knots of a spline, which are distances along the alignment: one per control point plus <see cref="Degree"/> - 1, so the end knots are
        /// repeated <see cref="Degree"/> times, as in Rhino. Empty for lines and arcs.
        /// </summary>
        public IReadOnlyList<double> Knots { get; }

        internal PathSegment(PathSegmentKind kind, double startDistance, double endDistance, IReadOnlyList<double[]> points,
            int degree = 0, IReadOnlyList<double> knots = null)
        {
            Kind = kind;
            StartDistance = startDistance;
            EndDistance = endDistance;
            Points = points;
            Degree = degree;
            Knots = knots ?? new double[0];
        }
    }
}
