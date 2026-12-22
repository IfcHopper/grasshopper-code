using System;
using System.Collections.Generic;
using System.Linq;
using static IfcHopper.Core.Geometry.ProfileOutlines;
using static IfcHopper.Core.Geometry.Vector3;

namespace IfcHopper.Core.Geometry
{
    /// <summary>
    /// Facets tapered extrusions and (tapered) revolutions from their profile regions: start and end outlines are matched point for point,
    /// as the IFC figures join them, and interpolated linearly. Results are in the coordinates of the solid, not yet turned outwards.
    /// </summary>
    internal static class TaperedFaceting
    {
        /// <summary>Whether two lists of regions have the same number of regions, holes and points, so they can be matched point for point.</summary>
        internal static bool SameStructure(List<Region> a, List<Region> b) =>
            a.Count == b.Count && a.Zip(b, (x, y) => x.Outer.Count == y.Outer.Count && x.Holes.Count == y.Holes.Count &&
                x.Holes.Zip(y.Holes, (h, k) => h.Count == k.Count).All(same => same)).All(same => same);

        /// <summary>
        /// Start regions at the profile plane joined to end regions moved by <paramref name="offset"/>, placed by <paramref name="position"/>;
        /// without caps (an open mesh) when not <paramref name="capped"/>.
        /// </summary>
        internal static LocalMesh Extrusion(List<Region> start, List<Region> end, double[] offset, Affine position, bool capped = true)
        {
            var mesh = new LocalMesh { Closed = capped };
            foreach (var (from, to) in Matched(start, end))
            {
                var bottom = from.Select(l => mesh.AddLoop(l)).ToList();
                var top = to.Select(l => mesh.AddLoop(l.Select(p => Add(p, offset)))).ToList();
                if (capped)
                {
                    mesh.AddFace(top[0], top.Skip(1).ToList());
                    mesh.AddFace(Enumerable.Reverse(bottom[0]).ToList(), bottom.Skip(1).ToList());
                }
                for (int k = 0; k < bottom.Count; k++) Band(mesh, bottom[k], top[k]);
            }
            if (offset[2] < 0) mesh.Faces.ForEach(Array.Reverse);
            for (int i = 0; i < mesh.Vertices.Count; i++) mesh.Vertices[i] = position.Apply(mesh.Vertices[i]);
            return mesh;
        }

        /// <summary>
        /// Regions revolved by <paramref name="angle"/> about the axis through <paramref name="origin"/> along <paramref name="direction"/> (in the
        /// profile plane), changing into <paramref name="end"/> (null: the same regions) linearly with the angle; placed by <paramref name="position"/>.
        /// A full turn of the same regions has no caps; without <paramref name="capped"/> no revolution has, and the mesh is open. Open
        /// <paramref name="lines"/> (of a plain revolution) give open bands. Points on the axis are shared by all steps.
        /// </summary>
        internal static LocalMesh Revolution(List<Region> start, List<Region> end, double[] origin, double[] direction, double angle, Affine position,
            bool capped = true, List<List<double[]>> lines = null)
        {
            lines = lines ?? new List<List<double[]>>();
            var steps = Math.Max(1, (int)Math.Ceiling(angle / (2 * Math.PI / CircleSegments) - 1e-9));
            var closed = end == null && angle >= 2 * Math.PI - 1e-12;
            var mesh = new LocalMesh { Closed = lines.Count == 0 && (closed || capped) };
            var size = start.SelectMany(r => r.Outer).Concat(lines.SelectMany(l => l)).Max(p => Math.Abs(p[0] - origin[0]) + Math.Abs(p[1] - origin[1])) + 1e-300;
            var regions = Matched(start, end ?? start).Select(m => (m.From, m.To, Open: false))
                .Concat(lines.Select(l => (From: new List<List<double[]>> { l }, To: new List<List<double[]>> { l }, Open: true)));
            foreach (var (from, to, open) in regions)
            {
                var onAxis = new Dictionary<(int Loop, int Point), int>();
                var rings = new List<List<List<int>>>();
                for (int s = 0; s <= (closed ? steps - 1 : steps); s++)
                {
                    var f = (double)s / steps;
                    var turn = Rotation(origin, direction, f * angle);
                    rings.Add(from.Select((loop, l) => loop.Select((p, i) =>
                    {
                        var q = Lerp(p, to[l][i], f);
                        if (DistanceFromAxis(q, origin, direction) > 1e-9 * size) return mesh.AddPoint(turn(q));
                        if (!onAxis.TryGetValue((l, i), out var shared)) onAxis[(l, i)] = shared = mesh.AddPoint(q);
                        return shared;
                    }).ToList()).ToList());
                }
                if (!closed && capped && !open)
                {
                    mesh.AddFace(Enumerable.Reverse(rings[0][0]).ToList(), rings[0].Skip(1).ToList());
                    mesh.AddFace(rings[rings.Count - 1][0], rings[rings.Count - 1].Skip(1).ToList());
                }
                for (int s = 0; s + 1 < rings.Count || closed && s < rings.Count; s++)
                {
                    var next = rings[(s + 1) % rings.Count];
                    for (int k = 0; k < from.Count; k++) Band(mesh, rings[s][k], next[k], !open);
                }
            }
            for (int i = 0; i < mesh.Vertices.Count; i++) mesh.Vertices[i] = position.Apply(mesh.Vertices[i]);
            return mesh;
        }

        /// <summary>Start and end loops of each region, outer loops counterclockwise and holes clockwise as decided by the start loop.</summary>
        private static IEnumerable<(List<List<double[]>> From, List<List<double[]>> To)> Matched(List<Region> start, List<Region> end)
        {
            for (int r = 0; r < start.Count; r++)
            {
                var from = new[] { start[r].Outer }.Concat(start[r].Holes).ToList();
                var to = new[] { end[r].Outer }.Concat(end[r].Holes).ToList();
                // Reverse a pair together when the start loop runs the wrong way, so points keep their partners.
                for (int k = 0; k < from.Count; k++)
                    if (Area(from[k]) < 0 == (k == 0))
                    {
                        from[k] = Enumerable.Reverse(from[k]).ToList();
                        to[k] = Enumerable.Reverse(to[k]).ToList();
                    }
                yield return (from, to);
            }
        }

        /// <summary>Side faces between two loops (or, not wrapping, two open lines) of the same length: quads, or triangles where two corners coincide (on the axis).</summary>
        private static void Band(LocalMesh mesh, List<int> a, List<int> b, bool wrap = true)
        {
            for (int i = 0, n = a.Count; i < (wrap ? n : n - 1); i++)
            {
                var j = (i + 1) % n;
                // Two triangles: a tapered side need not be planar.
                foreach (var face in new[] { new[] { a[i], a[j], b[j] }, new[] { a[i], b[j], b[i] } })
                    if (face.Distinct().Count() == 3) mesh.Faces.Add(face);
            }
        }

        private static double[] Lerp(double[] a, double[] b, double f) => new[] { a[0] + f * (b[0] - a[0]), a[1] + f * (b[1] - a[1]), a[2] + f * (b[2] - a[2]) };

        private static double DistanceFromAxis(double[] p, double[] origin, double[] direction) =>
            Math.Abs(direction[0] * (p[1] - origin[1]) - direction[1] * (p[0] - origin[0]));

        /// <summary>Rotation by <paramref name="angle"/> about the axis (right-hand rule), as a point map (Rodrigues' formula).</summary>
        private static Func<double[], double[]> Rotation(double[] origin, double[] axis, double angle)
        {
            double c = Math.Cos(angle), s = Math.Sin(angle);
            return p =>
            {
                var v = Subtract(p, origin);
                var rotated = Add(Add(Scale(v, c), Scale(Cross(axis, v), s)), Scale(axis, Dot(axis, v) * (1 - c)));
                return Add(origin, rotated);
            };
        }
    }
}
