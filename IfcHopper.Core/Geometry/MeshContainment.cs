using System;
using System.Collections.Generic;
using System.Linq;
using IfcHopper.Core.Model;

namespace IfcHopper.Core.Geometry
{
    /// <summary>Point and mesh containment in closed meshes, e.g. to tell an element its openings remove entirely from a failed boolean.</summary>
    public static class MeshContainment
    {
        /// <summary>
        /// True when <paramref name="body"/> lies inside the union of the closed meshes in <paramref name="containers"/>: every point of each body
        /// edge, and each face centroid, is inside one of them or within <paramref name="tolerance"/> of its boundary.
        /// </summary>
        /// <param name="body">Mesh to test, in the same frame and unit as the containers.</param>
        /// <param name="containers">Candidate containers. Open meshes are ignored, as they enclose nothing.</param>
        /// <param name="tolerance">Distance (same unit as the meshes) within which a point on a container boundary counts as inside; zero or more.</param>
        /// <returns>False when no container is closed.</returns>
        /// <remarks>
        /// Edges are exact: each is split where it crosses a container boundary and every piece is tested, so a gap between containers
        /// (e.g. a mullion between two window openings) that reaches a body edge is found. Faces are tested only at their centroid, so an
        /// uncovered patch inside a face that touches none of its edges, or a cavity enclosed by the containers inside the body, is missed.
        /// Inside is decided by the generalized winding number, which does not depend on face orientation.
        /// </remarks>
        /// <exception cref="ArgumentNullException">A mesh or the container list is null.</exception>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="tolerance"/> is negative or not a number.</exception>
        public static bool IsInside(MeshGeometry body, IEnumerable<MeshGeometry> containers, double tolerance)
        {
            if (body == null) throw new ArgumentNullException(nameof(body));
            if (containers == null) throw new ArgumentNullException(nameof(containers));
            if (!(tolerance >= 0)) throw new ArgumentOutOfRangeException(nameof(tolerance), tolerance, "Tolerance must be zero or more.");

            var closed = containers.Select(c => c ?? throw new ArgumentNullException(nameof(containers), "Container mesh is null."))
                .Where(c => c.IsClosed).Select(Triangles).ToList();
            if (closed.Count == 0) return false;
            var boundary = closed.SelectMany(t => t).ToList();
            return SamplePoints(body, boundary).All(p => closed.Any(triangles => IsInside(p, triangles, tolerance)));
        }

        private static bool IsInside(double[] point, List<double[][]> triangles, double tolerance)
        {
            if (triangles.Any(t => DistanceToTriangle(point, t[0], t[1], t[2]) <= tolerance)) return true;
            // Winding number of a closed mesh: ±1 inside, 0 outside; ±0.5 splits them away from the boundary.
            var winding = triangles.Sum(t => SolidAngle(point, t[0], t[1], t[2])) / (4 * Math.PI);
            return Math.Abs(winding) > 0.5;
        }

        // Vertices, face centroids and the midpoint of every piece of every edge between its crossings with the container boundary:
        // within a piece no container boundary is crossed, so the whole piece is inside the union exactly when its midpoint is.
        private static IEnumerable<double[]> SamplePoints(MeshGeometry mesh, List<double[][]> boundary)
        {
            foreach (var v in mesh.Vertices) yield return v;
            foreach (var face in mesh.Faces)
            {
                var centroid = new double[3];
                for (int i = 0; i < face.Length; i++)
                {
                    double[] a = mesh.Vertices[face[i]], b = mesh.Vertices[face[(i + 1) % face.Length]];
                    var cuts = boundary.Select(t => Crossing(a, b, t[0], t[1], t[2])).Where(c => c > 0 && c < 1).Append(0.0).Append(1.0).OrderBy(c => c).ToList();
                    for (int k = 1; k < cuts.Count; k++) yield return Lerp(a, b, (cuts[k - 1] + cuts[k]) / 2);
                    for (int k = 0; k < 3; k++) centroid[k] += a[k] / face.Length;
                }
                yield return centroid;
            }
        }

        // Parameter along segment ab where it crosses triangle pqr (Möller and Trumbore, 1997), or NaN when it does not or lies in its plane.
        private static double Crossing(double[] a, double[] b, double[] p, double[] q, double[] r)
        {
            double[] d = Sub(b, a), e1 = Sub(q, p), e2 = Sub(r, p), h = Cross(d, e2);
            var det = Dot(e1, h);
            if (Math.Abs(det) <= 1e-12 * Length(d) * Length(e1) * Length(e2)) return double.NaN;
            var s = Sub(a, p);
            var u = Dot(s, h) / det;
            if (u < 0 || u > 1) return double.NaN;
            var qv = Cross(s, e1);
            var v = Dot(d, qv) / det;
            if (v < 0 || u + v > 1) return double.NaN;
            return Dot(e2, qv) / det;
        }

        private static List<double[][]> Triangles(MeshGeometry mesh)
        {
            var triangles = new List<double[][]>();
            foreach (var face in mesh.Faces)
            {
                var points = face.Select(i => mesh.Vertices[i]).ToList();
                if (points.Count == 3) triangles.Add(points.ToArray());
                else foreach (var t in Triangulator.Triangulate(points)) triangles.Add(new[] { points[t[0]], points[t[1]], points[t[2]] });
            }
            return triangles;
        }

        // Signed solid angle of triangle abc seen from p (Van Oosterom and Strackee, IEEE Trans. Biomed. Eng. 30(2), 1983).
        private static double SolidAngle(double[] p, double[] a, double[] b, double[] c)
        {
            double[] u = Sub(a, p), v = Sub(b, p), w = Sub(c, p);
            double lu = Length(u), lv = Length(v), lw = Length(w);
            var numerator = Dot(u, Cross(v, w));
            var denominator = lu * lv * lw + Dot(u, v) * lw + Dot(u, w) * lv + Dot(v, w) * lu;
            return 2 * Math.Atan2(numerator, denominator);
        }

        // Closest point on a triangle (Ericson, Real-Time Collision Detection, 5.1.5); degenerate triangles fall back to their edges.
        private static double DistanceToTriangle(double[] p, double[] a, double[] b, double[] c)
        {
            double[] ab = Sub(b, a), ac = Sub(c, a), ap = Sub(p, a);
            double d1 = Dot(ab, ap), d2 = Dot(ac, ap);
            if (d1 <= 0 && d2 <= 0) return Length(ap);
            var bp = Sub(p, b);
            double d3 = Dot(ab, bp), d4 = Dot(ac, bp);
            if (d3 >= 0 && d4 <= d3) return Length(bp);
            var vc = d1 * d4 - d3 * d2;
            if (vc <= 0 && d1 >= 0 && d3 <= 0) return DistanceToSegment(p, a, b);
            var cp = Sub(p, c);
            double d5 = Dot(ab, cp), d6 = Dot(ac, cp);
            if (d6 >= 0 && d5 <= d6) return Length(cp);
            var vb = d5 * d2 - d1 * d6;
            if (vb <= 0 && d2 >= 0 && d6 <= 0) return DistanceToSegment(p, a, c);
            var va = d3 * d6 - d5 * d4;
            if (va <= 0 && d4 - d3 >= 0 && d5 - d6 >= 0) return DistanceToSegment(p, b, c);
            var sum = va + vb + vc;
            if (!(Math.Abs(sum) > 0)) return Math.Min(DistanceToSegment(p, a, b), Math.Min(DistanceToSegment(p, b, c), DistanceToSegment(p, a, c)));
            double v = vb / sum, w = vc / sum;
            return Length(Sub(p, new[] { a[0] + ab[0] * v + ac[0] * w, a[1] + ab[1] * v + ac[1] * w, a[2] + ab[2] * v + ac[2] * w }));
        }

        private static double DistanceToSegment(double[] p, double[] a, double[] b)
        {
            var ab = Sub(b, a);
            var length2 = Dot(ab, ab);
            var t = length2 > 0 ? Math.Max(0, Math.Min(1, Dot(Sub(p, a), ab) / length2)) : 0;
            return Length(Sub(p, new[] { a[0] + ab[0] * t, a[1] + ab[1] * t, a[2] + ab[2] * t }));
        }

        private static double[] Lerp(double[] a, double[] b, double t) => new[] { a[0] + (b[0] - a[0]) * t, a[1] + (b[1] - a[1]) * t, a[2] + (b[2] - a[2]) * t };
        private static double[] Sub(double[] a, double[] b) => new[] { a[0] - b[0], a[1] - b[1], a[2] - b[2] };
        private static double Dot(double[] a, double[] b) => a[0] * b[0] + a[1] * b[1] + a[2] * b[2];
        private static double[] Cross(double[] a, double[] b) => new[] { a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0] };
        private static double Length(double[] a) => Math.Sqrt(Dot(a, a));
    }
}
