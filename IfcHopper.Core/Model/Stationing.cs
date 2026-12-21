using System;
using System.Collections.Generic;
using System.Linq;

namespace IfcHopper.Core.Model
{
    /// <summary>
    /// Station values along an alignment, given by its referents with a distance and a station (Pset_Stationing). Stations grow with the
    /// distance along the horizontal curve from each such referent on, so they can start at any value and jump. Immutable; lengths in metres.
    /// </summary>
    public sealed class Stationing
    {
        /// <summary>Difference in metres below which two distances or stations are the same.</summary>
        private const double Tolerance = 1e-6;

        /// <summary>Most values that <see cref="Multiples"/> lists, so a tiny interval on a long line cannot exhaust memory.</summary>
        public const int MaximumMultiples = 100000;

        private readonly (double Distance, double Station)[] _breakpoints;

        /// <summary>Referents that set the station, in the order of their distance: each one's station applies from its distance on.</summary>
        public IReadOnlyList<(double Distance, double Station)> Breakpoints => _breakpoints;

        /// <param name="breakpoints">Distance and station of each referent that sets the station. At the same distance the last one applies.</param>
        /// <exception cref="ArgumentException">A value is not finite.</exception>
        public Stationing(IEnumerable<(double Distance, double Station)> breakpoints)
        {
            var list = (breakpoints ?? throw new ArgumentNullException(nameof(breakpoints))).ToList();
            if (list.Any(b => !IsFinite(b.Distance) || !IsFinite(b.Station))) throw new ArgumentException("Distances and stations must be finite numbers.");
            // A stable sort keeps the given order at equal distances, so the last one given wins there.
            var sorted = list.Select((b, i) => (b, i)).OrderBy(p => p.b.Distance).ThenBy(p => p.i).Select(p => p.b).ToList();
            var kept = new List<(double, double)>();
            foreach (var b in sorted)
            {
                if (kept.Count > 0 && Math.Abs(kept[kept.Count - 1].Item1 - b.Distance) <= Tolerance) kept[kept.Count - 1] = b;
                else kept.Add(b);
            }
            _breakpoints = kept.ToArray();
        }

        /// <summary>
        /// Stationing of the <see cref="Alignment.Referents"/> that have both a distance and a station; the station is the distance when there
        /// are none. Loads the referents and their property sets.
        /// </summary>
        public static Stationing Of(Alignment alignment) =>
            new Stationing((alignment ?? throw new ArgumentNullException(nameof(alignment))).Referents
                .Where(r => r.DistanceAlong.HasValue && r.Station.HasValue).Select(r => (r.DistanceAlong.Value, r.Station.Value)));

        /// <summary>
        /// Station at a distance along the horizontal curve. At the distance of a jump it is the value after the jump; before the first
        /// referent it counts back from that one's station.
        /// </summary>
        public double StationAt(double distance)
        {
            if (_breakpoints.Length == 0) return distance;
            var index = Piece(distance);
            var (start, station) = _breakpoints[Math.Max(index, 0)];
            return station + distance - start;
        }

        /// <summary>
        /// The distances along the horizontal curve at which the station has a value, in order. There can be none, where a jump skips the value,
        /// or several, where a jump goes back and stations repeat. At the distance of a jump the value after it counts, as in <see cref="StationAt"/>.
        /// </summary>
        /// <exception cref="ArgumentException">The station is not finite.</exception>
        public IReadOnlyList<double> DistancesOf(double station)
        {
            if (!IsFinite(station)) throw new ArgumentException("The station must be a finite number.");
            if (_breakpoints.Length == 0) return new[] { station };
            var result = new List<double>();
            for (int i = 0; i < _breakpoints.Length; i++)
            {
                // Piece i runs from its breakpoint to the next one; the first also before it, the last also beyond it.
                var (start, value) = _breakpoints[i];
                var distance = start + station - value;
                if (i > 0 && distance < start - Tolerance) continue;
                if (i + 1 < _breakpoints.Length && distance > _breakpoints[i + 1].Distance - Tolerance) continue;
                result.Add(i > 0 ? Math.Max(distance, start) : distance);
            }
            return result;
        }

        /// <summary>The stations where it jumps: distance, value before and value after.</summary>
        public IEnumerable<(double Distance, double Before, double After)> Jumps()
        {
            for (int i = 1; i < _breakpoints.Length; i++)
            {
                var (distance, after) = _breakpoints[i];
                var before = _breakpoints[i - 1].Station + distance - _breakpoints[i - 1].Distance;
                if (Math.Abs(after - before) > Tolerance) yield return (distance, before, after);
            }
        }

        /// <summary>
        /// The distances in [<paramref name="from"/>, <paramref name="to"/>] at which the station is a whole multiple of
        /// <paramref name="interval"/>, in order, with that station. A multiple reached exactly at a jump counts only after it.
        /// </summary>
        /// <exception cref="ArgumentException">The interval is not finite and positive, the range is not finite, or there are more than <see cref="MaximumMultiples"/>.</exception>
        public IReadOnlyList<(double Distance, double Station)> Multiples(double interval, double from, double to)
        {
            if (!(interval > 0) || double.IsInfinity(interval)) throw new ArgumentException("The interval must be a finite number larger than 0.");
            if (!IsFinite(from) || !IsFinite(to)) throw new ArgumentException("The range must be finite.");
            var result = new List<(double, double)>();
            if (to < from) return result;

            // Pieces of constant offset between station and distance, split at the jumps inside the range.
            var bounds = new List<double> { from };
            bounds.AddRange(_breakpoints.Select(b => b.Distance).Where(d => d > from + Tolerance && d < to - Tolerance));
            bounds.Add(to);
            for (int i = 0; i + 1 < bounds.Count; i++)
            {
                double start = bounds[i], end = bounds[i + 1], first = StationAt(start), last = first + end - start;
                var isLast = i + 2 == bounds.Count;
                // A relative margin keeps multiples that rounding put just outside the piece.
                var margin = Tolerance / interval;
                var lowest = Math.Ceiling(first / interval - margin);
                var highest = Math.Floor(last / interval + margin);
                if (highest - lowest + result.Count >= MaximumMultiples)
                    throw new ArgumentException($"The interval is too small: it gives more than {MaximumMultiples} stations.");
                for (var k = lowest; k <= highest; k++)
                {
                    var station = k * interval;
                    var distance = start + station - first;
                    // The end of a piece other than the last belongs to the next one, where the station has jumped.
                    if (!isLast && distance >= end - Tolerance) break;
                    result.Add((Math.Min(Math.Max(distance, start), end), station));
                }
            }
            return result;
        }

        /// <summary>
        /// A round step for about <paramref name="count"/> parts of <paramref name="span"/>: 1, 2 or 5 times a power of ten. Unit free.
        /// </summary>
        /// <exception cref="ArgumentException">The span is not finite and positive, or the count is smaller than 1.</exception>
        public static double RoundStep(double span, int count)
        {
            if (!(span > 0) || double.IsInfinity(span)) throw new ArgumentException("The span must be a finite number larger than 0.");
            if (count < 1) throw new ArgumentException("The count must be at least 1.");
            var raw = span / count;
            var power = Math.Pow(10, Math.Floor(Math.Log10(raw)));
            var fraction = raw / power;
            // Thresholds are the geometric means of the neighbouring steps, so the nearest one on a log scale is taken.
            return power * (fraction < Math.Sqrt(2) ? 1 : fraction < Math.Sqrt(10) ? 2 : fraction < Math.Sqrt(50) ? 5 : 10);
        }

        /// <summary>Index of the breakpoint whose station applies at a distance; -1 before the first.</summary>
        private int Piece(double distance)
        {
            int lo = 0, hi = _breakpoints.Length - 1, found = -1;
            while (lo <= hi)
            {
                var mid = (lo + hi) / 2;
                if (_breakpoints[mid].Distance <= distance + Tolerance)
                {
                    found = mid;
                    lo = mid + 1;
                }
                else hi = mid - 1;
            }
            return found;
        }

        private static bool IsFinite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);
    }
}
