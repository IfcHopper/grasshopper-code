using System;
using System.Collections.Generic;
using System.Linq;

namespace IfcHopper.Core.Geometry
{
    /// <summary>
    /// Lateral and vertical offsets by distance along a basis curve, in the unit of the curve: linear between the points, constant before the first
    /// and after the last (IfcOffsetCurveByDistances; see <see cref="Model.AlignmentOffsets"/>).
    /// </summary>
    internal sealed class OffsetProfile
    {
        private readonly double[] _distances, _lateral, _vertical;

        /// <param name="points">Distance, lateral and vertical offset, sorted by distance with distinct distances; at least one.</param>
        /// <param name="straightUp">True when the vertical offsets are straight up; false when they are perpendicular to the basis.</param>
        public OffsetProfile(IReadOnlyList<(double Distance, double Lateral, double Vertical)> points, bool straightUp = false)
        {
            StraightUp = straightUp;
            if (points.Count == 0) throw new ArgumentException("An offset curve needs at least one offset.");
            for (int i = 1; i < points.Count; i++)
                if (!(points[i].Distance > points[i - 1].Distance)) throw new ArgumentException("The offsets of an offset curve must be in the order of their distance, one per distance.");
            _distances = points.Select(p => p.Distance).ToArray();
            _lateral = points.Select(p => p.Lateral).ToArray();
            _vertical = points.Select(p => p.Vertical).ToArray();
        }

        /// <summary>True when the vertical offsets are straight up; false when they are perpendicular to the basis, as in IFC.</summary>
        public bool StraightUp { get; }

        /// <summary>The distances of the points, where the slopes of the offsets can change.</summary>
        public IReadOnlyList<double> Distances => _distances;

        /// <summary>The same lateral offsets without vertical ones.</summary>
        public OffsetProfile LateralOnly => new OffsetProfile(_distances.Select((d, i) => (d, _lateral[i], 0.0)).ToList());

        /// <summary>Largest lateral offset to either side.</summary>
        public double MaxLateral => _lateral.Max(Math.Abs);

        /// <summary>Offsets at a distance, and their rate of change with the distance (0 outside the points).</summary>
        public (double Lateral, double Vertical, double LateralSlope, double VerticalSlope) At(double s)
        {
            var last = _distances.Length - 1;
            if (s <= _distances[0]) return (_lateral[0], _vertical[0], 0, 0);
            if (s >= _distances[last]) return (_lateral[last], _vertical[last], 0, 0);
            var i = Array.BinarySearch(_distances, s);
            if (i < 0) i = ~i;
            var a = Math.Max(0, i - 1);
            var b = a + 1;
            double length = _distances[b] - _distances[a], f = (s - _distances[a]) / length;
            double lateralSlope = (_lateral[b] - _lateral[a]) / length, verticalSlope = (_vertical[b] - _vertical[a]) / length;
            return (_lateral[a] + f * (_lateral[b] - _lateral[a]), _vertical[a] + f * (_vertical[b] - _vertical[a]), lateralSlope, verticalSlope);
        }
    }
}
