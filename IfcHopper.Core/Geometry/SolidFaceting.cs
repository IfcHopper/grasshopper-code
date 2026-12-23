using System;
using System.Collections.Generic;
using System.Linq;
using IfcHopper.Core.Model;
using static IfcHopper.Core.Geometry.ProfileOutlines;
using static IfcHopper.Core.Geometry.Vector3;

namespace IfcHopper.Core.Geometry
{
    /// <summary>
    /// Facets solids directly from their parameters, without building a boundary representation first: the cheapest route for previews
    /// of large models (see docs/PARAMETRIC_GEOMETRY.md, Faceting and preview). Results are in the coordinates of the solid.
    /// </summary>
    internal static class SolidFaceting
    {
        /// <summary>A closed local mesh as a body mesh, turned outwards when its faces point inwards.</summary>
        internal static MeshGeometry ToMesh(LocalMesh local, Colour colour)
        {
            var mesh = new MeshGeometry(local.Vertices, local.Faces, local.Closed, colour);
            return mesh.IsClosed && mesh.SignedVolume() < 0 ? mesh.Flip() : mesh;
        }

        /// <summary>
        /// Profile regions and open lines extruded by <paramref name="direction"/> × <paramref name="depth"/>, then placed by
        /// <paramref name="position"/>: caps keep the profile holes (none when not <paramref name="capped"/>, and the mesh is then open), side
        /// faces point outwards; a line gives an open strip.
        /// </summary>
        internal static LocalMesh Extrusion(List<Region> regions, List<List<double[]>> lines, double[] direction, double depth, Affine position, bool capped = true)
        {
            var offset = Scale(direction, depth);
            var mesh = new LocalMesh { Closed = capped && lines.Count == 0 };
            foreach (var region in regions)
            {
                var loops = new[] { Oriented(region.Outer, true) }.Concat(region.Holes.Select(h => Oriented(h, false))).ToList();
                var bottom = loops.Select(l => mesh.AddLoop(l)).ToList();
                var top = loops.Select(l => mesh.AddLoop(l.Select(p => Add(p, offset)))).ToList();

                if (capped)
                {
                    mesh.AddFace(top[0], top.Skip(1).ToList());
                    mesh.AddFace(Enumerable.Reverse(bottom[0]).ToList(), bottom.Skip(1).ToList());
                }
                for (int k = 0; k < loops.Count; k++)
                    for (int i = 0, n = bottom[k].Count; i < n; i++)
                        mesh.Faces.Add(new[] { bottom[k][i], bottom[k][(i + 1) % n], top[k][(i + 1) % n], top[k][i] });
            }

            foreach (var line in lines)
            {
                var bottom = mesh.AddLoop(line);
                var top = mesh.AddLoop(line.Select(p => Add(p, offset)));
                for (int i = 0; i + 1 < bottom.Count; i++)
                    mesh.Faces.Add(new[] { bottom[i], bottom[i + 1], top[i + 1], top[i] });
            }

            if (offset[2] < 0) mesh.Faces.ForEach(Array.Reverse);
            for (int i = 0; i < mesh.Vertices.Count; i++) mesh.Vertices[i] = position.Apply(mesh.Vertices[i]);
            return mesh;
        }

        /// <summary>
        /// Cross sections swept along an alignment curve (IfcSectionedSolidHorizontal): each section lies across the tangent of the curve in 3D,
        /// or with <paramref name="perpendicular"/> false in the vertical plane across the horizontal tangent (section X to the left, Y up, both
        /// tilted by cant), and consecutive sections are interpolated linearly, point by point.
        /// </summary>
        /// <param name="curve">The directrix.</param>
        /// <param name="positions">Distance along, lateral and vertical offset of each section, in the unit of the curve; at least two.</param>
        /// <param name="sections">The regions of each section; all with the same number of regions, holes and points.</param>
        /// <param name="chordTolerance">Largest distance between the sampled and the true directrix, in the unit of the curve.</param>
        /// <param name="capped">False leaves the ends open: an open mesh of the sides only.</param>
        /// <param name="perpendicular">True for sections across the tangent in 3D, false for sections in vertical planes.</param>
        /// <param name="axes">
        /// Null, or the Axis and RefDirection of each position in the frame of the curve (either may be null): the sections are then turned by
        /// them (<see cref="AlignmentCurve.SectionTurn"/>), and between positions by a blend of their turns, and <paramref name="perpendicular"/>
        /// is not used.
        /// </param>
        /// <exception cref="NotSupportedException">The positions and sections do not match.</exception>
        /// <exception cref="ArgumentException">The axes of a position are unusable (<see cref="AlignmentCurve.SectionTurn"/>).</exception>
        internal static LocalMesh Sectioned(AlignmentCurve curve, List<(double Distance, double Lateral, double Vertical)> positions,
            List<List<Region>> sections, double chordTolerance, bool capped = true, bool perpendicular = true,
            IReadOnlyList<(double[] Axis, double[] RefDirection)> axes = null)
        {
            if (positions.Count < 2 || positions.Count != sections.Count) throw new NotSupportedException("cross sections and positions do not match");
            if (axes != null && axes.Count != positions.Count) throw new NotSupportedException("cross sections and axes do not match");
            var turns = axes?.Select((a, i) => curve.SectionTurn(positions[i].Distance, a.Axis, a.RefDirection)).ToList();
            if (sections.Any(s => !SameStructure(s, sections[0]))) throw new NotSupportedException("cross sections with different point counts");

            // Orient every section like the first one, so interpolated loops keep their correspondence.
            var reverse = sections[0].Select(r => (Outer: Area(r.Outer) < 0, Holes: r.Holes.Select(h => Area(h) > 0).ToList())).ToList();
            sections = sections.Select(s => s.Select((r, i) => new Region
            {
                Outer = reverse[i].Outer ? Enumerable.Reverse(r.Outer).ToList() : r.Outer,
                Holes = r.Holes.Select((h, j) => reverse[i].Holes[j] ? Enumerable.Reverse(h).ToList() : h).ToList(),
            }).ToList()).ToList();

            var mesh = new LocalMesh { Closed = capped };
            var rings = new List<List<(List<int> Outer, List<List<int>> Holes)>>();
            var reach = sections.SelectMany(s => s).SelectMany(r => r.Outer).Max(p => Math.Sqrt(p[0] * p[0] + p[1] * p[1]));
            foreach (var s in curve.Stations(positions[0].Distance, positions[positions.Count - 1].Distance, chordTolerance, reach))
            {
                var span = 0;
                while (span < positions.Count - 2 && positions[span + 1].Distance <= s) span++;
                var (a, b) = (positions[span], positions[span + 1]);
                var f = b.Distance > a.Distance ? Math.Max(0, Math.Min(1, (s - a.Distance) / (b.Distance - a.Distance))) : 0;
                double lateral = a.Lateral + f * (b.Lateral - a.Lateral), vertical = a.Vertical + f * (b.Vertical - a.Vertical);
                var frame = turns == null ? curve.SectionFrame(s, lateral, vertical, perpendicular)
                    : curve.SectionFrame(s, lateral, vertical, Turn.Blend(turns[span], turns[span + 1], f));

                List<int> Ring(List<double[]> from, List<double[]> to) =>
                    mesh.AddLoop(from.Select((p, i) => frame.Apply(new[] { 0, p[0] + f * (to[i][0] - p[0]), p[1] + f * (to[i][1] - p[1]) })));
                rings.Add(sections[span].Select((r, i) => (Ring(r.Outer, sections[span + 1][i].Outer),
                    r.Holes.Select((h, j) => Ring(h, sections[span + 1][i].Holes[j])).ToList())).ToList());
            }

            var first = rings[0];
            var last = rings[rings.Count - 1];
            for (int r = 0; r < first.Count && capped; r++)
            {
                mesh.AddFace(Enumerable.Reverse(first[r].Outer).ToList(), first[r].Holes);
                mesh.AddFace(last[r].Outer, last[r].Holes);
            }
            for (int k = 0; k + 1 < rings.Count; k++)
                for (int r = 0; r < rings[k].Count; r++)
                    foreach (var (loop, next) in new[] { (rings[k][r].Outer, rings[k + 1][r].Outer) }.Concat(rings[k][r].Holes.Zip(rings[k + 1][r].Holes, (h, n) => (h, n))))
                        for (int i = 0, n = loop.Count; i < n; i++)
                            mesh.Faces.Add(new[] { loop[i], loop[(i + 1) % n], next[(i + 1) % n], next[i] });
            return mesh;
        }

        /// <summary>True when the regions have the same number of loops, and each loop the same number of points: sections that can be interpolated.</summary>
        internal static bool SameStructure(List<Region> a, List<Region> b) =>
            a.Count == b.Count && a.Zip(b, (x, y) => x.Outer.Count == y.Outer.Count && x.Holes.Count == y.Holes.Count &&
                x.Holes.Zip(y.Holes, (h, k) => h.Count == k.Count).All(same => same)).All(same => same);
    }
}
