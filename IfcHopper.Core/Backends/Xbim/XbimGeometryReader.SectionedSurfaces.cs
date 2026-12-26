using System;
using System.Collections.Generic;
using System.Linq;
using IfcHopper.Core.Geometry;
using IfcHopper.Core.Model;
using Xbim.Ifc4.Interfaces;
using Xbim.Ifc4x3.GeometryResource;
using Xbim.Ifc4x3.GeometricModelResource;

namespace IfcHopper.Core.Backends.Xbim
{
    /// <summary>IfcSectionedSurface (IFC 4.3): open cross sections swept along a directrix, read as an open Brep.</summary>
    internal partial class XbimGeometryReader
    {
        /// <summary>
        /// An IfcSectionedSurface as an open Brep of one face in file units, or null when the item is not one. Its sections lie as those of
        /// IfcSectionedSolidHorizontal are read (<see cref="SectionedSolid"/>): across the tangent of the directrix in 3D, in vertical planes
        /// when the positions have the axes of vertical sections, or as other axes turn them. Consecutive sections are interpolated linearly, point by point, as IFC 4.3
        /// states for sections without guide curves; the face is a B-spline of degree 1 through the points of the sections at the stations the
        /// solid is faceted at, so it follows the directrix within the chord tolerance.
        /// </summary>
        /// <exception cref="NotSupportedException">There is no host to facet Breps, a section is not a curve, or the sections do not match point
        /// by point (other point counts, or tags in another order: guide curves).</exception>
        private BrepGeometry SectionedSurface(IIfcRepresentationItem item)
        {
            if (!(item is IfcSectionedSurface surface)) return null;
            if (BrepGeometry.Mesher == null) throw Unsupported(item);

            var curve = _alignments.Curve(surface.Directrix);
            var positions = surface.CrossSectionPositions.Select(_alignments.Expression)
                .Select(e => (Distance: e.Distance + e.Longitudinal, e.Lateral, e.Vertical)).ToList();
            var profiles = surface.CrossSections.Select(ProfileOf).ToList();
            if (positions.Count < 2 || positions.Count != profiles.Count) throw new NotSupportedException("cross sections and positions do not match");
            if (profiles.Any(p => !p.IsCurve)) throw new NotSupportedException("cross sections that are not curves");
            var sections = profiles.Select(p => p.Lines()).ToList();
            if (sections.Any(s => s.Count != 1)) throw new NotSupportedException("cross sections of more than one curve");
            var lines = sections.Select(s => s[0]).ToList();
            if (lines[0].Count < 2 || lines.Any(l => l.Count != lines[0].Count)) throw new NotSupportedException("cross sections with different point counts");
            var tags = profiles.Select(p => (p as OpenCrossProfile)?.Tags).Where(t => t != null).ToList();
            if (tags.Any(t => !t.SequenceEqual(tags[0]))) throw new NotSupportedException("cross sections whose tags do not match point by point (guide curves)");
            for (int i = 1; i < positions.Count; i++)
                if (!(positions[i].Distance > positions[i - 1].Distance)) throw new NotSupportedException("cross section positions that do not increase along the directrix");

            // Points shared by consecutive points of every section (widths of 0) are one row of the surface.
            var kept = Enumerable.Range(0, lines[0].Count)
                .Where(i => i == 0 || lines.Any(l => Vector3.Distance(l[i], l[i - 1]) > 1e-12)).ToList();
            if (kept.Count < 2) throw new NotSupportedException("cross sections of no width");

            var verticalSections = VerticalSections(surface.Directrix, surface.CrossSectionPositions);
            var perpendicular = verticalSections != true;
            var axes = verticalSections == null ? SectionAxes(surface.Directrix, surface.CrossSectionPositions) : null;
            var turns = axes?.Select((a, i) => curve.SectionTurn(positions[i].Distance, a.Axis, a.RefDirection)).ToList();
            var reach = lines.SelectMany(l => l).Max(p => Math.Sqrt(p[0] * p[0] + p[1] * p[1]));
            var stations = curve.Stations(positions[0].Distance, positions[positions.Count - 1].Distance, ChordTolerance / _toMetres, reach);
            // Rows along U across the sections, one point per station along V.
            var rows = kept.Select(_ => new List<double[]>()).ToList();
            foreach (var s in stations)
            {
                var span = 0;
                while (span < positions.Count - 2 && positions[span + 1].Distance <= s) span++;
                var (a, b) = (positions[span], positions[span + 1]);
                var f = Math.Max(0, Math.Min(1, (s - a.Distance) / (b.Distance - a.Distance)));
                double lateral = a.Lateral + f * (b.Lateral - a.Lateral), vertical = a.Vertical + f * (b.Vertical - a.Vertical);
                var frame = turns == null ? curve.SectionFrame(s, lateral, vertical, perpendicular)
                    : curve.SectionFrame(s, lateral, vertical, Turn.Blend(turns[span], turns[span + 1], f));
                for (int r = 0; r < kept.Count; r++)
                {
                    double[] p = lines[span][kept[r]], q = lines[span + 1][kept[r]];
                    rows[r].Add(frame.Apply(new[] { 0, p[0] + f * (q[0] - p[0]), p[1] + f * (q[1] - p[1]) }));
                }
            }
            if (rows[0].Count < 2) throw new NotSupportedException("a directrix of no length between the sections");

            List<double> Knots(int count)
            {
                var knots = new List<double> { 0 };
                knots.AddRange(Enumerable.Range(0, count).Select(i => (double)i));
                knots.Add(count - 1);
                return knots;
            }
            var face = new NurbsSurface(1, 1, rows, Knots(rows.Count), Knots(rows[0].Count));

            // The four sides: the first section, the last point of every section, the last section, the first point of every section.
            int nu = rows.Count, nv = rows[0].Count;
            var vertices = new List<double[]> { rows[0][0], rows[nu - 1][0], rows[nu - 1][nv - 1], rows[0][nv - 1] };
            var edges = new List<BrepEdge>
            {
                new BrepEdge(0, 1, Polyline(rows.Select(r => r[0]).ToList())),
                new BrepEdge(1, 2, Polyline(rows[nu - 1])),
                new BrepEdge(3, 2, Polyline(rows.Select(r => r[nv - 1]).ToList())),
                new BrepEdge(0, 3, Polyline(rows[0])),
            };
            var loop = new[] { new BrepOrientedEdge(0, true), new BrepOrientedEdge(1, true), new BrepOrientedEdge(2, false), new BrepOrientedEdge(3, false) };
            return new BrepGeometry(vertices, edges, new[] { new BrepFace(face, new[] { loop }) }, new[] { new BrepShell(new[] { 0 }, false) });
        }
    }
}
