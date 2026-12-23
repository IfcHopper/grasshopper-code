using System;
using System.Collections.Generic;
using System.Linq;
using IfcHopper.Core.Geometry;
using IfcHopper.Core.Model;
using Xbim.Ifc4.Interfaces;
using Region = IfcHopper.Core.Geometry.ProfileOutlines.Region;

namespace IfcHopper.Core.Backends.Xbim
{
    /// <summary>IfcSectionedSpine (IFC2X and later): cross sections placed along a composite curve, read as a closed Brep.</summary>
    internal partial class XbimGeometryReader
    {
        /// <summary>
        /// An IfcSectionedSpine as a closed Brep in file units, or null when the item is not one.
        /// </summary>
        /// <remarks>
        /// IFC places each cross section by its IfcAxis2Placement3D, the profile in the XY plane, one at the start of each segment of the spine and
        /// the last at its end, and leaves the shape between them undefined. It is read as xBIM's geometry engine builds it, the industry practice
        /// IfcHopper follows (IfcOpenShell 0.9 does not draw the entity): each segment of the spine is swept from the section at its start to the
        /// one at its end, the sections carried along the spine without twist, their turn and offset from the spine blended (slerp, a smooth
        /// blend of rotations) and their points interpolated linearly by length along the segment. Corners inside a segment are mitred. The side
        /// faces are B-splines of degree 1 between consecutive profile points, through the sections at the stations of the spine, so arcs of the
        /// profiles are faceted; the ends are planar caps.
        /// </remarks>
        /// <exception cref="NotSupportedException">There is no host to facet Breps, or the spine, sections or positions do not match (other
        /// counts of segments and sections, profiles that are curves or of other structures).</exception>
        private BrepGeometry SectionedSpine(IIfcRepresentationItem item)
        {
            if (!(item is IIfcSectionedSpine spine)) return null;
            if (BrepGeometry.Mesher == null) throw Unsupported(item);
            if (spine.SpineCurve == null) throw new NotSupportedException("no spine curve");

            var segments = spine.SpineCurve.Segments.ToList();
            var profiles = spine.CrossSections.Select(ProfileOf).ToList();
            var placements = spine.CrossSectionPositions.Select(p => Axis(p)).ToList();
            if (profiles.Count < 2 || profiles.Count != placements.Count) throw new NotSupportedException("cross sections and positions do not match");
            if (segments.Count != profiles.Count - 1) throw new NotSupportedException("a spine whose segments do not run from one cross section to the next");
            if (profiles.Any(p => p.IsCurve)) throw new NotSupportedException("cross sections that are curves");
            var sections = profiles.Select(p => Oriented(p.Regions())).ToList();
            if (sections.Any(s => !SolidFaceting.SameStructure(s, sections[0]))) throw new NotSupportedException("cross sections with different point counts");

            List<SweepFaceting.Station> Stations(IIfcCompositeCurveSegment segment)
            {
                var curve = ClosedCurve(segment.ParentCurve);
                if (!segment.SameSense) curve = new CompositeCurve(curve.Segments.Reverse().Select(s => s.Reversed()));
                var stations = SweepFaceting.Stations(curve, out _);
                return stations.Count < 2 ? throw new NotSupportedException("a spine segment of no length") : stations;
            }
            if (segments.Any(s => !(s is IIfcCompositeCurveSegment))) throw new NotSupportedException("spine segments that are not composite curve segments");

            // The loops of every section as rows of 2D points: outer loops counterclockwise and holes clockwise as seen along the spine, so the
            // side faces point out of the solid; sections facing back along the spine have their loops turned round for that.
            var backwards = Vector3.Dot(placements[0].Z, Stations((IIfcCompositeCurveSegment)segments[0])[0].Out) < 0;
            var loops = sections.Select(s => s.SelectMany(r => new[] { r.Outer }.Concat(r.Holes))
                .Select(l => backwards ? Enumerable.Reverse(l).ToList() : l).ToList()).ToList();
            var rings = loops[0].Select(_ => new List<List<double[]>>()).ToList(); // [loop][station][point]

            for (int k = 0; k < segments.Count; k++)
            {
                var stations = Stations((IIfcCompositeCurveSegment)segments[k]);
                var xAxes = SweepFaceting.TransportedAxes(stations, false);
                {
                    // Where the sections turn between the ends, enough stations that the blended sections stay within the chord tolerance.
                    var (a, _) = Against(stations, xAxes, 0, placements[k]);
                    var (b, _) = Against(stations, xAxes, stations.Count - 1, placements[k + 1]);
                    var reach = loops[k].Concat(loops[k + 1]).SelectMany(l => l).Max(p => Math.Sqrt(p[0] * p[0] + p[1] * p[1]))
                        + Math.Max(Vector3.Distance(placements[k].Origin, stations[0].Point), Vector3.Distance(placements[k + 1].Origin, stations[stations.Count - 1].Point));
                    var tolerance = ChordTolerance / _toMetres;
                    var step = reach > tolerance ? 2 * Math.Acos(1 - tolerance / reach) : Math.PI;
                    var parts = (int)Math.Min(256, Math.Ceiling(a.AngleTo(b) / step));
                    if (parts > stations.Count - 1)
                    {
                        stations = Densified(stations, (int)Math.Ceiling((double)parts / (stations.Count - 1)));
                        xAxes = SweepFaceting.TransportedAxes(stations, false);
                    }
                }

                // Lengths along the segment, for the blend.
                var along = new List<double> { 0 };
                for (int j = 1; j < stations.Count; j++) along.Add(along[j - 1] + Vector3.Distance(stations[j - 1].Point, stations[j].Point));
                var total = along[along.Count - 1];

                (double[] X, double[] Y, double[] N) Frame(int j) => SpineFrame(stations, xAxes, j);
                var (startTurn, startOffset) = Against(stations, xAxes, 0, placements[k]);
                var (endTurn, endOffset) = Against(stations, xAxes, stations.Count - 1, placements[k + 1]);

                // A section at the end of one segment starts the next: it is added once.
                for (int j = k == 0 ? 0 : 1; j < stations.Count; j++)
                {
                    var t = total > 0 ? along[j] / total : 0;
                    var f = Frame(j);
                    var turn = Turn.Blend(startTurn, endTurn, t);
                    var offset = new[] { 0, 1, 2 }.Select(c => startOffset[c] + t * (endOffset[c] - startOffset[c])).ToArray();
                    // Mitre corners inside the segment: along the incoming direction onto the plane that halves the corner. The sections at
                    // the ends are where they are placed.
                    var corner = j > 0 && j < stations.Count - 1 && Vector3.Distance(stations[j].In, stations[j].Out) > 1e-12;
                    var tangent = stations[j].Tangent;
                    for (int l = 0; l < rings.Count; l++)
                    {
                        List<double[]> from = loops[k][l], to = loops[k + 1][l];
                        rings[l].Add(from.Select((p, i) =>
                        {
                            var local = Vector3.Add(offset, turn.Apply(new[] { p[0] + t * (to[i][0] - p[0]), p[1] + t * (to[i][1] - p[1]), 0 }));
                            var w = Vector3.Add(stations[j].Point, Vector3.Add(Vector3.Add(Vector3.Scale(f.X, local[0]), Vector3.Scale(f.Y, local[1])), Vector3.Scale(f.N, local[2])));
                            if (!corner) return w;
                            var across = Vector3.Dot(Vector3.Subtract(w, stations[j].Point), tangent);
                            return Vector3.Subtract(w, Vector3.Scale(f.N, across / Vector3.Dot(f.N, tangent)));
                        }).ToList());
                    }
                }
            }
            return Tube(rings, placements[0], placements[placements.Count - 1], sections[0], backwards);
        }

        /// <summary>The section frame at a station of a spine: the transported X axis made square to the incoming direction (the outgoing one at the start).</summary>
        private static (double[] X, double[] Y, double[] N) SpineFrame(IReadOnlyList<SweepFaceting.Station> stations, IReadOnlyList<double[]> xAxes, int j)
        {
            var n = j == 0 ? stations[0].Out : stations[j].In;
            var x = Vector3.Normalize(Vector3.Subtract(xAxes[j], Vector3.Scale(n, Vector3.Dot(xAxes[j], n))));
            return (x, Vector3.Cross(n, x), n);
        }

        /// <summary>How a placed section is turned and moved against the spine frame at station <paramref name="j"/>.</summary>
        private static (Turn Turn, double[] Offset) Against(IReadOnlyList<SweepFaceting.Station> stations, IReadOnlyList<double[]> xAxes, int j, Affine placement)
        {
            var f = SpineFrame(stations, xAxes, j);
            double[] Relative(double[] v) => new[] { Vector3.Dot(v, f.X), Vector3.Dot(v, f.Y), Vector3.Dot(v, f.N) };
            return (Turn.FromAxes(Relative(placement.X), Relative(placement.Y), Relative(placement.Z)), Relative(Vector3.Subtract(placement.Origin, stations[j].Point)));
        }

        /// <summary>The stations with each interval split into <paramref name="parts"/> equal chords.</summary>
        private static List<SweepFaceting.Station> Densified(IReadOnlyList<SweepFaceting.Station> stations, int parts)
        {
            var result = new List<SweepFaceting.Station> { stations[0] };
            for (int j = 1; j < stations.Count; j++)
            {
                var (a, b) = (stations[j - 1], stations[j]);
                var chord = a.Out;
                for (int i = 1; i < parts; i++)
                {
                    var t = (double)i / parts;
                    result.Add(new SweepFaceting.Station(Vector3.Add(a.Point, Vector3.Scale(Vector3.Subtract(b.Point, a.Point), t)), chord, chord));
                }
                result.Add(b);
            }
            return result;
        }

        /// <summary>Regions with outer loops counterclockwise and holes clockwise, so that interpolated loops face the same way.</summary>
        private static List<Region> Oriented(List<Region> regions)
        {
            double Area(List<double[]> loop) =>
                Enumerable.Range(0, loop.Count).Sum(i => loop[i][0] * loop[(i + 1) % loop.Count][1] - loop[(i + 1) % loop.Count][0] * loop[i][1]) / 2;
            return regions.Select(r => new Region
            {
                Outer = Area(r.Outer) < 0 ? Enumerable.Reverse(r.Outer).ToList() : r.Outer,
                Holes = r.Holes.Select(h => Area(h) > 0 ? Enumerable.Reverse(h).ToList() : h).ToList(),
            }).ToList();
        }

        /// <summary>
        /// A closed Brep from loops swept through stations (<paramref name="rings"/>[loop][station][point]): a B-spline strip of degree 1 between
        /// each two consecutive points of a loop, and planar caps at the first and last section, in the planes of their placements, facing out
        /// of the solid (the placements face back along the spine when <paramref name="backwards"/>).
        /// </summary>
        private static BrepGeometry Tube(List<List<List<double[]>>> rings, Affine first, Affine last, List<Region> regions, bool backwards)
        {
            var vertices = new List<double[]>();
            var edges = new List<BrepEdge>();
            var faces = new List<BrepFace>();
            List<double> Knots(int count)
            {
                var knots = new List<double> { 0 };
                knots.AddRange(Enumerable.Range(0, count).Select(i => (double)i));
                knots.Add(count - 1);
                return knots;
            }

            // Per loop: the edges across the first and last section, and the edges along the spine, by point.
            var startEdges = new List<List<int>>();
            var endEdges = new List<List<int>>();
            for (int l = 0; l < rings.Count; l++)
            {
                var stations = rings[l];
                int n = stations[0].Count, m = stations.Count;
                var startVertex = Enumerable.Range(0, n).Select(i => { vertices.Add(stations[0][i]); return vertices.Count - 1; }).ToList();
                var endVertex = Enumerable.Range(0, n).Select(i => { vertices.Add(stations[m - 1][i]); return vertices.Count - 1; }).ToList();
                var along = Enumerable.Range(0, n).Select(i =>
                {
                    edges.Add(new BrepEdge(startVertex[i], endVertex[i], Polyline(stations.Select(s => s[i]).ToList())));
                    return edges.Count - 1;
                }).ToList();
                var across = new List<int>();
                var acrossEnd = new List<int>();
                for (int i = 0; i < n; i++)
                {
                    var next = (i + 1) % n;
                    edges.Add(new BrepEdge(startVertex[i], startVertex[next], Polyline(new[] { stations[0][i], stations[0][next] })));
                    across.Add(edges.Count - 1);
                    edges.Add(new BrepEdge(endVertex[i], endVertex[next], Polyline(new[] { stations[m - 1][i], stations[m - 1][next] })));
                    acrossEnd.Add(edges.Count - 1);
                    // U from point i to the next, V along the spine: the normal points out of the solid for counterclockwise outer loops.
                    var surface = new NurbsSurface(1, 1, new[] { stations.Select(s => s[i]).ToList(), stations.Select(s => s[next]).ToList() }, Knots(2), Knots(m));
                    faces.Add(new BrepFace(surface, new[] { new[]
                    {
                        new BrepOrientedEdge(across[i], true), new BrepOrientedEdge(along[next], true),
                        new BrepOrientedEdge(acrossEnd[i], false), new BrepOrientedEdge(along[i], false),
                    } }));
                }
                startEdges.Add(across);
                endEdges.Add(acrossEnd);
            }

            // Caps, one per region: the start faces back along the spine, its loops run the other way.
            var loop = 0;
            foreach (var region in regions)
            {
                var count = 1 + region.Holes.Count;
                var own = Enumerable.Range(loop, count).ToList();
                loop += count;
                Affine Flipped(Affine a) => new Affine(a.Origin, a.X, Vector3.Scale(a.Y, -1), Vector3.Scale(a.Z, -1));
                faces.Add(new BrepFace(new ElementarySurface(ElementarySurfaceKind.Plane, backwards ? first : Flipped(first)),
                    own.Select(l => Enumerable.Reverse(startEdges[l]).Select(e => new BrepOrientedEdge(e, false)).ToList())));
                faces.Add(new BrepFace(new ElementarySurface(ElementarySurfaceKind.Plane, backwards ? Flipped(last) : last),
                    own.Select(l => endEdges[l].Select(e => new BrepOrientedEdge(e, true)).ToList())));
            }
            return new BrepGeometry(vertices, edges, faces, new[] { new BrepShell(Enumerable.Range(0, faces.Count), true) });
        }
    }
}
