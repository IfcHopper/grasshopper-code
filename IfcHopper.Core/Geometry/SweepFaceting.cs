using System;
using System.Collections.Generic;
using System.Linq;
using IfcHopper.Core.Model;
using static IfcHopper.Core.Geometry.ProfileOutlines;
using static IfcHopper.Core.Geometry.Vector3;

namespace IfcHopper.Core.Geometry
{
    /// <summary>
    /// Facets profiles swept along a directrix curve (fixed reference and surface curve sweeps, swept disks): the profile is placed at
    /// stations along the curve, its normal along the tangent, and consecutive sections are joined by bands. At a corner of the curve the
    /// section lies in the plane halving the corner, stretched across it, so the bands on either side meet in a mitre.
    /// </summary>
    internal static class SweepFaceting
    {
        /// <summary>A point of a directrix with its unit tangents arriving and leaving: equal where the curve is smooth, different at a corner.</summary>
        internal readonly struct Station
        {
            public Station(double[] point, double[] arriving, double[] leaving)
            {
                Point = point;
                In = arriving;
                Out = leaving;
            }

            public double[] Point { get; }
            public double[] In { get; }
            public double[] Out { get; }

            /// <summary>The normal of the section: the tangent, or at a corner the direction halving it.</summary>
            public double[] Tangent => Normalize(Add(In, Out));
        }

        /// <summary>Largest corner, as the cosine of the angle between the tangents, beyond which the curve is taken to turn back on itself.</summary>
        internal const double SharpestTurn = -0.99;

        /// <summary>
        /// Stations along <paramref name="curve"/>: the vertices of polylines, arcs divided as <see cref="ArcSegment"/> facets them and
        /// B-splines as <see cref="NurbsSegment"/> does, with exact tangents for arcs and one-sided difference quotients for B-splines (so a
        /// kink inside a B-spline is a corner). Gaps between segments are bridged by straight lines, as <see cref="CompositeCurve"/> draws them.
        /// </summary>
        /// <param name="closed">True when the curve ends where it starts: the last station is then merged into the first.</param>
        internal static List<Station> Stations(CompositeCurve curve, out bool closed)
        {
            var stations = new List<Station>();
            foreach (var segment in curve.Segments)
            {
                var part = SegmentStations(segment);
                if (part.Count == 0) continue;
                if (stations.Count > 0)
                {
                    var last = stations[stations.Count - 1];
                    if (Near(last.Point, part[0].Point))
                    {
                        stations[stations.Count - 1] = new Station(last.Point, last.In, part[0].Out);
                        part.RemoveAt(0);
                    }
                    else
                    {
                        var bridge = Normalize(Subtract(part[0].Point, last.Point));
                        stations[stations.Count - 1] = new Station(last.Point, last.In, bridge);
                        part[0] = new Station(part[0].Point, bridge, part[0].Out);
                    }
                }
                stations.AddRange(part);
            }
            closed = stations.Count > 2 && Near(stations[0].Point, stations[stations.Count - 1].Point);
            if (closed)
            {
                var last = stations[stations.Count - 1];
                stations.RemoveAt(stations.Count - 1);
                stations[0] = new Station(stations[0].Point, last.In, stations[0].Out);
            }
            return stations;
        }

        private static List<Station> SegmentStations(CurveSegment segment)
        {
            switch (segment)
            {
                case PolylineSegment polyline:
                    {
                        var points = new List<double[]>();
                        foreach (var p in polyline.Vertices)
                            if (points.Count == 0 || !Near(points[points.Count - 1], p)) points.Add(p);
                        if (points.Count < 2) return new List<Station>();
                        var directions = points.Zip(points.Skip(1), (a, b) => Normalize(Subtract(b, a))).ToList();
                        return points.Select((p, i) => new Station(p, directions[Math.Max(0, i - 1)], directions[Math.Min(directions.Count - 1, i)])).ToList();
                    }
                case ArcSegment arc:
                    {
                        var points = arc.Points();
                        var n = points.Count - 1;
                        var sense = Math.Sign(arc.Sweep);
                        return points.Select((p, k) =>
                        {
                            var t = arc.StartAngle + arc.Sweep * k / n;
                            var tangent = Normalize(Scale(arc.Position.ApplyVector(new[] { -arc.SemiAxis1 * Math.Sin(t), arc.SemiAxis2 * Math.Cos(t), 0 }), sense));
                            return new Station(p, tangent, tangent);
                        }).ToList();
                    }
                case NurbsSegment nurbs:
                    {
                        var parameters = new List<double> { nurbs.StartParameter };
                        var knots = nurbs.Knots;
                        for (int span = nurbs.Degree; span < nurbs.ControlPoints.Count; span++)
                        {
                            double a = knots[span], b = knots[span + 1];
                            if (!(b > a)) continue;
                            var chords = nurbs.Degree == 1 ? 1 : NurbsSegment.ChordsPerSpan;
                            for (int i = 1; i <= chords; i++) parameters.Add(a + (b - a) * i / chords);
                        }
                        double start = nurbs.StartParameter, end = nurbs.EndParameter, h = (end - start) * 1e-7;
                        var stations = new List<Station>();
                        foreach (var t in parameters)
                        {
                            var p = nurbs.At(t);
                            var arriving = t - h >= start ? Direction(nurbs.At(t - h), p) : null;
                            var leaving = t + h <= end ? Direction(p, nurbs.At(t + h)) : null;
                            arriving = arriving ?? leaving;
                            leaving = leaving ?? arriving;
                            if (arriving == null) continue;
                            if (stations.Count > 0 && Near(stations[stations.Count - 1].Point, p)) continue;
                            stations.Add(new Station(p, arriving, leaving));
                        }
                        return stations.Count < 2 ? new List<Station>() : stations;
                    }
                default:
                    throw new NotSupportedException(segment.GetType().Name);
            }
        }

        /// <summary>The unit direction from <paramref name="a"/> to <paramref name="b"/>, or null when they coincide.</summary>
        private static double[] Direction(double[] a, double[] b)
        {
            var d = Subtract(b, a);
            var length = Math.Sqrt(Dot(d, d));
            return length > 1e-300 ? Scale(d, 1 / length) : null;
        }

        /// <summary>Whether two points coincide, within 1e-9 of their size (and 1e-9 near the origin).</summary>
        internal static bool Near(double[] a, double[] b) =>
            Distance(a, b) <= 1e-9 * (1 + Math.Max(Math.Abs(a[0]), Math.Max(Math.Abs(a[1]), Math.Abs(a[2]))));

        /// <summary>
        /// The X axes a profile swept with no twist gets at each station (swept disks): an axis across the first tangent, then carried along
        /// by the rotation from each tangent to the next. On a closed curve the twist left at the end is spread over the stations, so the
        /// last section joins the first.
        /// </summary>
        internal static List<double[]> TransportedAxes(IReadOnlyList<Station> stations, bool closed)
        {
            var t0 = stations[0].Tangent;
            var helper = Math.Abs(t0[0]) < 0.9 ? new[] { 1.0, 0, 0 } : new[] { 0.0, 1, 0 };
            var axes = new List<double[]> { Normalize(Subtract(helper, Scale(t0, Dot(helper, t0)))) };
            for (int k = 1; k < stations.Count + (closed ? 1 : 0); k++)
            {
                var from = stations[k - 1].Tangent;
                var to = stations[k % stations.Count].Tangent;
                var x = Rotated(axes[k - 1], from, to);
                axes.Add(Normalize(Subtract(x, Scale(to, Dot(x, to)))));
            }
            if (!closed) return axes;
            // The axis carried round once, against the first: the angle about the first tangent spread evenly over the turn.
            var back = axes[axes.Count - 1];
            axes.RemoveAt(axes.Count - 1);
            var twist = Math.Atan2(Dot(Cross(back, axes[0]), t0), Dot(back, axes[0]));
            for (int k = 1; k < axes.Count; k++)
            {
                var t = stations[k].Tangent;
                axes[k] = Rodrigues(axes[k], t, twist * k / axes.Count);
            }
            return axes;
        }

        /// <summary><paramref name="v"/> turned by the rotation that takes unit vector <paramref name="from"/> to <paramref name="to"/> about their common normal.</summary>
        private static double[] Rotated(double[] v, double[] from, double[] to)
        {
            var axis = Cross(from, to);
            var sin = Math.Sqrt(Dot(axis, axis));
            if (sin < 1e-15) return v;
            return Rodrigues(v, Scale(axis, 1 / sin), Math.Atan2(sin, Dot(from, to)));
        }

        /// <summary><paramref name="v"/> turned by <paramref name="angle"/> about unit <paramref name="axis"/> (right-hand rule).</summary>
        private static double[] Rodrigues(double[] v, double[] axis, double angle)
        {
            double c = Math.Cos(angle), s = Math.Sin(angle);
            return Add(Add(Scale(v, c), Scale(Cross(axis, v), s)), Scale(axis, Dot(axis, v) * (1 - c)));
        }

        /// <summary>
        /// Regions and open lines of a profile (its XY plane) swept through the stations, each section placed with its X axis along
        /// <paramref name="xAxes"/> (one per station, across the station's <see cref="Station.Tangent"/>) and its Y axis the tangent × X; then
        /// placed by <paramref name="position"/>. Caps close the ends when <paramref name="capped"/> and the curve is not closed; a closed curve
        /// joins its last section to its first. Faces are not yet turned outwards.
        /// </summary>
        internal static LocalMesh Sweep(List<Region> regions, List<List<double[]>> lines, IReadOnlyList<Station> stations, IReadOnlyList<double[]> xAxes,
            bool closed, bool capped, Affine position)
        {
            var sections = stations.Select((s, k) => Section(s, xAxes[k])).ToList();
            var mesh = new LocalMesh { Closed = lines.Count == 0 && (capped || closed) };
            foreach (var region in regions)
            {
                var loops = new[] { Oriented(region.Outer, true) }.Concat(region.Holes.Select(h => Oriented(h, false))).ToList();
                var rings = sections.Select(place => loops.Select(l => mesh.AddLoop(l.Select(place))).ToList()).ToList();
                if (capped && !closed)
                {
                    mesh.AddFace(rings[rings.Count - 1][0], rings[rings.Count - 1].Skip(1).ToList());
                    mesh.AddFace(Enumerable.Reverse(rings[0][0]).ToList(), rings[0].Skip(1).ToList());
                }
                for (int k = 0; k + 1 < rings.Count || closed && k < rings.Count; k++)
                {
                    var next = rings[(k + 1) % rings.Count];
                    for (int l = 0; l < loops.Count; l++)
                        for (int i = 0, n = loops[l].Count; i < n; i++)
                            mesh.Faces.Add(new[] { rings[k][l][i], rings[k][l][(i + 1) % n], next[l][(i + 1) % n], next[l][i] });
                }
            }
            foreach (var line in lines)
            {
                var rings = sections.Select(place => mesh.AddLoop(line.Select(place))).ToList();
                for (int k = 0; k + 1 < rings.Count || closed && k < rings.Count; k++)
                {
                    var next = rings[(k + 1) % rings.Count];
                    for (int i = 0; i + 1 < line.Count; i++) mesh.Faces.Add(new[] { rings[k][i], rings[k][i + 1], next[i + 1], next[i] });
                }
            }
            for (int i = 0; i < mesh.Vertices.Count; i++) mesh.Vertices[i] = position.Apply(mesh.Vertices[i]);
            return mesh;
        }

        /// <summary>
        /// The map from a profile point (X, Y) to its place in the section at a station: across the tangent, or at a corner in the plane
        /// halving it, stretched across the corner so that it meets the sections on either side.
        /// </summary>
        private static Func<double[], double[]> Section(Station station, double[] x)
        {
            var t = station.Tangent;
            var y = Cross(t, x);
            double[] across = null;
            double stretch = 1;
            if (Dot(station.In, station.Out) < 1 - 1e-14)
            {
                across = Normalize(Subtract(station.Out, station.In));
                stretch = 1 / Dot(station.In, t);
            }
            return q =>
            {
                var v = Add(Scale(x, q[0]), Scale(y, q[1]));
                if (across != null) v = Add(v, Scale(across, Dot(v, across) * (stretch - 1)));
                return Add(station.Point, v);
            };
        }

        /// <summary>The points of a circle of <paramref name="radius"/> about the origin of the XY plane, counterclockwise.</summary>
        internal static List<double[]> Circle(double radius) =>
            Enumerable.Range(0, CircleSegments).Select(i => new[] { radius * Math.Cos(2 * Math.PI * i / CircleSegments), radius * Math.Sin(2 * Math.PI * i / CircleSegments), 0 }).ToList();
    }
}
