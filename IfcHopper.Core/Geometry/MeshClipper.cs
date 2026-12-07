using System;
using System.Collections.Generic;
using System.Linq;
using static IfcHopper.Core.Geometry.Vector3;

namespace IfcHopper.Core.Geometry
{
    internal static class MeshClipper
    {
        /// <summary>
        /// The part of a mesh behind a plane (signed distance along <paramref name="normal"/> at most zero). Faces across the plane are
        /// triangulated and cut; on closed meshes the cut edges are chained into loops and capped, facing along <paramref name="normal"/>.
        /// </summary>
        internal static LocalMesh Clip(LocalMesh mesh, double[] origin, double[] normal)
        {
            var result = new LocalMesh { Closed = mesh.Closed };
            if (mesh.Vertices.Count == 0) return result;
            var extent = Enumerable.Range(0, 3).Max(k => mesh.Vertices.Max(v => v[k]) - mesh.Vertices.Min(v => v[k]));
            var tolerance = 1e-9 * extent;
            var distance = mesh.Vertices.Select(v => Dot(Subtract(v, origin), normal)).Select(d => Math.Abs(d) <= tolerance ? 0 : d).ToList();

            // Cut edges run from where a face enters the kept side to where it leaves it: the reverse of the kept face's edge, as the cap needs.
            var cuts = new List<(double[] Entry, double[] Exit)>();
            foreach (var face in mesh.Faces)
            {
                if (face.All(i => distance[i] <= 0)) result.Faces.Add(result.AddLoop(face.Select(i => mesh.Vertices[i])).ToArray());
                if (face.All(i => distance[i] <= 0) || face.All(i => distance[i] > 0)) continue;

                var triangles = face.Length == 3 ? new List<int[]> { new[] { 0, 1, 2 } } : Triangulator.Triangulate(face.Select(i => mesh.Vertices[i]).ToList());
                foreach (var t in triangles)
                {
                    var points = new List<double[]>();
                    double[] entry = null, exit = null;
                    for (int k = 0; k < 3; k++)
                    {
                        int a = face[t[k]], b = face[t[(k + 1) % 3]];
                        if (distance[a] <= 0) points.Add(mesh.Vertices[a]);
                        if ((distance[a] <= 0) == (distance[b] <= 0)) continue;
                        var x = distance[a] == 0 ? mesh.Vertices[a] : distance[b] == 0 ? mesh.Vertices[b]
                            : Add(mesh.Vertices[a], Scale(Subtract(mesh.Vertices[b], mesh.Vertices[a]), distance[a] / (distance[a] - distance[b])));
                        points.Add(x);
                        if (distance[a] <= 0) exit = x;
                        else entry = x;
                    }
                    var polygon = points.Where((p, k) => !Same(p, points[(k + 1) % points.Count], tolerance)).ToList();
                    if (polygon.Count >= 3) result.Faces.Add(result.AddLoop(polygon).ToArray());
                    if (entry != null && exit != null && !Same(entry, exit, tolerance)) cuts.Add((entry, exit));
                }
            }

            if (mesh.Closed) Cap(result, cuts, normal, 1e-6 * extent);
            return result;
        }

        /// <summary>Chains cut edges into loops and fills them facing along <paramref name="normal"/>; clockwise loops become holes of the smallest loop around them.</summary>
        private static void Cap(LocalMesh mesh, List<(double[] Entry, double[] Exit)> cuts, double[] normal, double tolerance)
        {
            var loops = new List<List<double[]>>();
            while (cuts.Count > 0)
            {
                var loop = new List<double[]> { cuts[cuts.Count - 1].Entry };
                var end = cuts[cuts.Count - 1].Exit;
                cuts.RemoveAt(cuts.Count - 1);
                while (loop != null && Distance(end, loop[0]) > tolerance)
                {
                    var next = cuts.FindIndex(c => Distance(c.Entry, end) <= tolerance);
                    if (next < 0) loop = null;
                    else
                    {
                        loop.Add(cuts[next].Entry);
                        end = cuts[next].Exit;
                        cuts.RemoveAt(next);
                    }
                }
                if (loop != null && loop.Count >= 3) loops.Add(loop);
            }

            var u = Normalize(Cross(normal, Math.Abs(normal[2]) < 0.9 ? new[] { 0.0, 0, 1 } : new[] { 1.0, 0, 0 }));
            var v = Cross(normal, u);
            var flat = loops.Select(l => l.Select(p => new[] { Dot(p, u), Dot(p, v), 0.0 }).ToList()).ToList();
            var areas = flat.Select(ProfileOutlines.Area).ToList();
            var holes = loops.Select(_ => new List<List<int>>()).ToList();
            for (int j = 0; j < loops.Count; j++)
            {
                if (areas[j] >= 0) continue;
                var owner = -1;
                for (int i = 0; i < loops.Count; i++)
                    if (areas[i] > 0 && (owner < 0 || areas[i] < areas[owner]) && Inside(flat[j][0], flat[i])) owner = i;
                if (owner >= 0) holes[owner].Add(mesh.AddLoop(loops[j]));
            }
            for (int i = 0; i < loops.Count; i++)
                if (areas[i] > 0) mesh.AddFace(mesh.AddLoop(loops[i]), holes[i]);
        }

        /// <summary>Even-odd test of a point against a polygon in the XY plane.</summary>
        private static bool Inside(double[] point, List<double[]> polygon)
        {
            var inside = false;
            for (int i = 0, j = polygon.Count - 1; i < polygon.Count; j = i++)
            {
                double[] a = polygon[i], b = polygon[j];
                if ((a[1] > point[1]) != (b[1] > point[1]) && point[0] < a[0] + (point[1] - a[1]) * (b[0] - a[0]) / (b[1] - a[1])) inside = !inside;
            }
            return inside;
        }
    }
}
