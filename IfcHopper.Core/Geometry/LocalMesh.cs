using System;
using System.Collections.Generic;
using System.Linq;

namespace IfcHopper.Core.Geometry
{
    internal sealed class LocalMesh
    {
        public readonly List<double[]> Vertices = new List<double[]>();
        public readonly List<int[]> Faces = new List<int[]>();
        public bool Closed;

        public int AddPoint(double[] point)
        {
            Vertices.Add(point);
            return Vertices.Count - 1;
        }

        public List<int> AddLoop(IEnumerable<double[]> points) =>
            points.Select(p => { Vertices.Add(p); return Vertices.Count - 1; }).ToList();

        /// <summary>Adds a polygon; polygons with holes are triangulated.</summary>
        public void AddFace(IReadOnlyList<int> outer, IReadOnlyList<List<int>> holes = null)
        {
            if (outer.Count < 3) return;
            if (holes == null || holes.Count == 0)
            {
                Faces.Add(outer.ToArray());
                return;
            }
            var all = outer.Concat(holes.SelectMany(h => h)).ToList();
            var triangles = Triangulator.Triangulate(outer.Select(i => Vertices[i]).ToList(),
                holes.Select(h => (IReadOnlyList<double[]>)h.Select(i => Vertices[i]).ToList()).ToList());
            Faces.AddRange(triangles.Select(t => t.Select(i => all[i]).ToArray()));
        }
    }
}
