using System;
using System.Collections.Generic;
using System.Linq;
using IfcHopper.Core.Geometry;
using static IfcHopper.Core.Geometry.Vector3;

namespace IfcHopper.Core.Model
{
    /// <summary>
    /// A boundary representation with exact surfaces (IfcAdvancedBrep, or an IfcShellBasedSurfaceModel of IfcAdvancedFaces when open): faces of
    /// B-spline or elementary surfaces, bounded by loops of edges whose 3D curves join shared vertices. What a Rhino Brep becomes in a body.
    /// </summary>
    /// <remarks>
    /// <para>Lengths are in metres. The faces of a closed shell point out of the material: out of the solid for the first shell, into its
    /// voids for the others. Each loop runs counterclockwise seen from the side the face points to; the first loop of a face is its outer
    /// bound.</para>
    /// <para>IfcHopper.Core cannot facet trimmed surfaces: <see cref="BodyItem.ToMesh"/> uses <see cref="Mesher"/>, which the Grasshopper plugin
    /// sets to Rhino's meshing. Without it, faceting throws, and the reader lists advanced Breps as skipped instead of reading them.</para>
    /// </remarks>
    public sealed class BrepGeometry : BodyItem
    {
        private readonly double[][] _vertices;

        /// <summary>
        /// Facets a Brep into a mesh in the same coordinates (closed when the Brep is a solid); set by the host (the plugin uses Rhino), null in
        /// Core alone. Returns null when it fails.
        /// </summary>
        public static Func<BrepGeometry, MeshGeometry> Mesher { get; set; }

        /// <summary>Creates a Brep from copies of the given values.</summary>
        /// <param name="vertices">Vertex points, 3 coordinates each.</param>
        /// <param name="edges">Edges between those vertices.</param>
        /// <param name="faces">Faces bounded by loops of those edges.</param>
        /// <param name="shells">The shells: each a set of faces, closed or open. A Brep whose shells are all closed is a solid, the first shell
        /// its outside and the others voids. At least one shell; every face in exactly one shell.</param>
        /// <param name="colour">Surface colour, or null.</param>
        /// <exception cref="ArgumentException">A count or index is out of range, a loop does not join up, or a face is in no shell or in two.</exception>
        public BrepGeometry(IEnumerable<double[]> vertices, IEnumerable<BrepEdge> edges, IEnumerable<BrepFace> faces, IEnumerable<BrepShell> shells,
            Colour colour = null) : base(colour)
        {
            _vertices = (vertices ?? throw new ArgumentNullException(nameof(vertices))).Select(v => CheckedPoint(v, nameof(vertices))).ToArray();
            Edges = (edges ?? throw new ArgumentNullException(nameof(edges))).ToList().AsReadOnly();
            Faces = (faces ?? throw new ArgumentNullException(nameof(faces))).ToList().AsReadOnly();
            Shells = (shells ?? throw new ArgumentNullException(nameof(shells))).ToList().AsReadOnly();
            Check();
        }

        /// <summary>A copy with other geometry or colour that remembers the item it was moved from, so hosts can move their own Brep instead of rebuilding it.</summary>
        private BrepGeometry(BrepGeometry source, Colour colour, Affine transform, double[][] vertices, IReadOnlyList<BrepEdge> edges,
            IReadOnlyList<BrepFace> faces) : base(colour, source, transform)
        {
            _vertices = vertices;
            Edges = edges;
            Faces = faces;
            Shells = source.Shells;
            Original = source.Original ?? source;
            FromOriginal = source.Original == null ? transform : transform.Compose(source.FromOriginal);
        }

        /// <summary>Copies of the vertex points.</summary>
        public IReadOnlyList<double[]> Vertices => _vertices.Select(v => (double[])v.Clone()).ToList();

        /// <summary>The edges.</summary>
        public IReadOnlyList<BrepEdge> Edges { get; }

        /// <summary>The faces.</summary>
        public IReadOnlyList<BrepFace> Faces { get; }

        /// <summary>The shells; the first is the outside of a solid.</summary>
        public IReadOnlyList<BrepShell> Shells { get; }

        /// <summary>True when every shell is closed: the Brep encloses a volume (IfcAdvancedBrep); else it is a surface model.</summary>
        public bool IsSolid => Shells.All(s => s.IsClosed);

        /// <summary>
        /// The item this one was moved, scaled or recoloured from, the first of a chain of copies; null when this item was created directly.
        /// Hosts that keep their own Brep of <see cref="Original"/> move it by <see cref="FromOriginal"/> instead of rebuilding it.
        /// </summary>
        public BrepGeometry Original { get; }

        /// <summary>The transform from <see cref="Original"/> to this item; null when <see cref="Original"/> is null.</summary>
        public Affine FromOriginal { get; }

        /// <summary>The same Brep as a new item: no <see cref="Original"/>, its own faceting.</summary>
        internal BrepGeometry Detached() => new BrepGeometry(_vertices, Edges, Faces, Shells, Colour) { Source = Source };

        /// <summary>The smallest and largest coordinates of the vertices: the box of the corners, not of the curved faces.</summary>
        internal (double[] Min, double[] Max) VertexBox()
        {
            var min = new[] { double.MaxValue, double.MaxValue, double.MaxValue };
            var max = new[] { double.MinValue, double.MinValue, double.MinValue };
            foreach (var v in _vertices)
                for (int i = 0; i < 3; i++)
                {
                    min[i] = Math.Min(min[i], v[i]);
                    max[i] = Math.Max(max[i], v[i]);
                }
            return (min, max);
        }

        private protected override MeshGeometry Facet()
        {
            var mesher = Mesher ?? throw new InvalidOperationException("Advanced Breps are faceted by the host (Rhino); IfcHopper.Core alone cannot facet them.");
            return (mesher(this) ?? throw new InvalidOperationException("The Brep could not be faceted.")).WithColour(Colour);
        }

        private protected override BodyItem Recoloured(Colour colour) =>
            new BrepGeometry(this, colour, Affine.Identity, _vertices, Edges, Faces) { Source = Source };

        internal override BodyItem Scaled(double factor) => Transformed(Affine.Scaling(factor));

        /// <summary>
        /// The Brep moved by <paramref name="transform"/>. Any affine transform maps B-splines and planes exactly; cylinders, spheres and tori
        /// stay exact under similarities (mirrored ones included) and are faceted under other transforms. A mirror reverses the loops, and
        /// the sense of B-spline faces, so faces still point out of the material.
        /// </summary>
        private protected override BodyItem Transformed(Affine transform)
        {
            var similarity = SimilarityScale(transform);
            if (similarity == null && Faces.Any(f => f.Surface is ElementarySurface e && e.Kind != ElementarySurfaceKind.Plane))
                return ToMesh().Transform(transform);
            var mirrored = transform.IsMirrored;
            var vertices = _vertices.Select(transform.Apply).ToArray();
            var edges = Edges.Select(e => new BrepEdge(e.Start, e.End, (NurbsSegment)e.Curve.Transform(transform), e.SameSense)).ToList().AsReadOnly();
            var faces = Faces.Select(f =>
            {
                var surface = f.Surface.Transform(transform, similarity);
                var sense = mirrored && f.Surface is NurbsSurface ? !f.SameSense : f.SameSense;
                var loops = mirrored ? f.Loops.Select(Reversed) : f.Loops;
                return new BrepFace(surface, loops, sense);
            }).ToList().AsReadOnly();
            return new BrepGeometry(this, Colour, transform, vertices, edges, faces) { Source = Source };
        }

        private static IEnumerable<BrepOrientedEdge> Reversed(IReadOnlyList<BrepOrientedEdge> loop) =>
            loop.Reverse().Select(e => new BrepOrientedEdge(e.Edge, !e.Forward));

        /// <summary>The scale of a similarity (rotation, mirror and a positive uniform scale); null for other transforms.</summary>
        internal static double? SimilarityScale(Affine t)
        {
            double[] x = t.X, y = t.Y, z = t.Z;
            var s2 = Dot(x, x);
            const double tolerance = 1e-9;
            if (!(s2 > 0)) return null;
            return Math.Abs(Dot(y, y) - s2) <= tolerance * s2 && Math.Abs(Dot(z, z) - s2) <= tolerance * s2 && Math.Abs(Dot(x, y)) <= tolerance * s2
                && Math.Abs(Dot(y, z)) <= tolerance * s2 && Math.Abs(Dot(z, x)) <= tolerance * s2 ? Math.Sqrt(s2) : (double?)null;
        }

        private void Check()
        {
            if (Faces.Count == 0) throw new ArgumentException("A Brep needs at least one face.", "faces");
            if (Shells.Count == 0) throw new ArgumentException("A Brep needs at least one shell.", "shells");
            foreach (var edge in Edges)
            {
                if (edge == null) throw new ArgumentException("Edges cannot be null.", "edges");
                if (edge.Start < 0 || edge.Start >= _vertices.Length || edge.End < 0 || edge.End >= _vertices.Length)
                    throw new ArgumentException("An edge refers to a vertex out of range.", "edges");
            }
            foreach (var face in Faces)
            {
                if (face == null) throw new ArgumentException("Faces cannot be null.", "faces");
                foreach (var loop in face.Loops)
                {
                    if (loop.Any(e => e.Edge < 0 || e.Edge >= Edges.Count)) throw new ArgumentException("A loop refers to an edge out of range.", "faces");
                    // Each edge ends where the next one starts, the last where the first starts.
                    for (int i = 0; i < loop.Count; i++)
                    {
                        if (End(loop[i]) != Start(loop[(i + 1) % loop.Count]))
                            throw new ArgumentException("The edges of a loop must join, each ending at the vertex where the next starts.", "faces");
                    }
                }
            }
            var used = new int[Faces.Count];
            foreach (var shell in Shells)
            {
                if (shell == null) throw new ArgumentException("Shells cannot be null.", "shells");
                foreach (var f in shell.Faces)
                {
                    if (f < 0 || f >= Faces.Count) throw new ArgumentException("A shell refers to a face out of range.", "shells");
                    used[f]++;
                }
            }
            if (used.Any(u => u != 1)) throw new ArgumentException("Every face must be in exactly one shell.", "shells");
        }

        private int Start(BrepOrientedEdge e) => e.Forward ? Edges[e.Edge].Start : Edges[e.Edge].End;
        private int End(BrepOrientedEdge e) => e.Forward ? Edges[e.Edge].End : Edges[e.Edge].Start;

        internal static double[] CheckedPoint(double[] point, string parameter) =>
            point != null && point.Length == 3 && point.All(c => !double.IsNaN(c) && !double.IsInfinity(c))
                ? (double[])point.Clone()
                : throw new ArgumentException("Points need 3 finite coordinates.", parameter);
    }

    /// <summary>An edge of a <see cref="BrepGeometry"/> (IfcEdgeCurve): a curve between two vertices.</summary>
    public sealed class BrepEdge
    {
        /// <summary>Creates an edge.</summary>
        /// <param name="start">Index of the start vertex.</param>
        /// <param name="end">Index of the end vertex; the start vertex for a closed edge (a whole circle).</param>
        /// <param name="curve">The 3D curve through both vertices. It may run beyond them (a whole circle for an arc): the vertices trim it.</param>
        /// <param name="sameSense">True when the curve runs from the start vertex to the end vertex, false when it runs the other way.</param>
        public BrepEdge(int start, int end, NurbsSegment curve, bool sameSense = true)
        {
            Start = start;
            End = end;
            Curve = curve ?? throw new ArgumentNullException(nameof(curve));
            SameSense = sameSense;
        }

        /// <summary>Index of the start vertex.</summary>
        public int Start { get; }

        /// <summary>Index of the end vertex.</summary>
        public int End { get; }

        /// <summary>The 3D curve; the vertices trim it.</summary>
        public NurbsSegment Curve { get; }

        /// <summary>True when <see cref="Curve"/> runs from the start vertex to the end vertex.</summary>
        public bool SameSense { get; }
    }

    /// <summary>An edge in a loop (IfcOrientedEdge): forward from its start vertex to its end vertex, or backward.</summary>
    public sealed class BrepOrientedEdge
    {
        /// <summary>Creates an oriented edge.</summary>
        public BrepOrientedEdge(int edge, bool forward)
        {
            Edge = edge;
            Forward = forward;
        }

        /// <summary>Index of the edge.</summary>
        public int Edge { get; }

        /// <summary>True when the loop runs along the edge from its start vertex to its end vertex.</summary>
        public bool Forward { get; }
    }

    /// <summary>A face of a <see cref="BrepGeometry"/> (IfcAdvancedFace): the part of a surface inside its outer loop and outside its other loops.</summary>
    public sealed class BrepFace
    {
        /// <summary>Creates a face.</summary>
        /// <param name="surface">The surface the face lies on.</param>
        /// <param name="loops">The loops of edges that bound the face, the outer one first; each counterclockwise seen from the side the face
        /// points to. At least one, each with at least one edge.</param>
        /// <param name="sameSense">True when the face points the way the surface normal does, false when it points the other way.</param>
        public BrepFace(BrepSurface surface, IEnumerable<IEnumerable<BrepOrientedEdge>> loops, bool sameSense = true)
        {
            Surface = surface ?? throw new ArgumentNullException(nameof(surface));
            Loops = (loops ?? throw new ArgumentNullException(nameof(loops)))
                .Select(l => (IReadOnlyList<BrepOrientedEdge>)(l ?? throw new ArgumentException("Loops cannot be null.", nameof(loops))).ToList().AsReadOnly())
                .ToList().AsReadOnly();
            if (Loops.Count == 0) throw new ArgumentException("A face needs at least one loop.", nameof(loops));
            if (Loops.Any(l => l.Count == 0 || l.Any(e => e == null))) throw new ArgumentException("Loops need at least one edge, and no empty ones.", nameof(loops));
            SameSense = sameSense;
        }

        /// <summary>The surface.</summary>
        public BrepSurface Surface { get; }

        /// <summary>The loops, the outer one first.</summary>
        public IReadOnlyList<IReadOnlyList<BrepOrientedEdge>> Loops { get; }

        /// <summary>True when the face points the way the surface normal does.</summary>
        public bool SameSense { get; }
    }

    /// <summary>A shell of a <see cref="BrepGeometry"/>: faces joined at their edges (IfcClosedShell or IfcOpenShell).</summary>
    public sealed class BrepShell
    {
        /// <summary>Creates a shell of the faces at <paramref name="faces"/> (indices into the Brep's faces).</summary>
        public BrepShell(IEnumerable<int> faces, bool isClosed)
        {
            Faces = (faces ?? throw new ArgumentNullException(nameof(faces))).ToList().AsReadOnly();
            if (Faces.Count == 0) throw new ArgumentException("A shell needs at least one face.", nameof(faces));
            IsClosed = isClosed;
        }

        /// <summary>Indices of the faces.</summary>
        public IReadOnlyList<int> Faces { get; }

        /// <summary>True when the shell encloses a volume.</summary>
        public bool IsClosed { get; }
    }

    /// <summary>The surface of a Brep face: a B-spline (<see cref="NurbsSurface"/>) or an elementary surface (<see cref="ElementarySurface"/>).</summary>
    public abstract class BrepSurface
    {
        private protected BrepSurface() { }

        /// <summary>
        /// The surface moved by <paramref name="transform"/>; <paramref name="similarity"/> is its scale when it is a similarity, else null
        /// (then only B-splines and planes can be moved). The surface normal follows the moved points for elementary surfaces, and the moved
        /// parameters for B-splines (so a mirror turns it over).
        /// </summary>
        internal abstract BrepSurface Transform(Affine transform, double? similarity);
    }

    /// <summary>
    /// A B-spline surface (IfcBSplineSurfaceWithKnots, IfcRationalBSplineSurfaceWithKnots): control points in rows along U, each row along V.
    /// Knot vectors are complete, as for <see cref="NurbsSegment"/>.
    /// </summary>
    public sealed class NurbsSurface : BrepSurface
    {
        private readonly double[][][] _points;
        private readonly double[][] _weights;
        private readonly double[] _knotsU, _knotsV;

        /// <summary>Creates a B-spline surface from copies of the given values.</summary>
        /// <param name="degreeU">Degree along U, 1 or more.</param>
        /// <param name="degreeV">Degree along V, 1 or more.</param>
        /// <param name="controlPoints">Rows of control points: one row per U index, each with one point per V index; at least degree + 1 each way.</param>
        /// <param name="knotsU">Complete knot vector along U: rows + degreeU + 1 values, not decreasing.</param>
        /// <param name="knotsV">Complete knot vector along V: points per row + degreeV + 1 values, not decreasing.</param>
        /// <param name="weights">Weights in the same rows, all positive; null for a non-rational surface.</param>
        /// <exception cref="ArgumentException">A value is out of range or the counts do not match.</exception>
        public NurbsSurface(int degreeU, int degreeV, IEnumerable<IEnumerable<double[]>> controlPoints, IEnumerable<double> knotsU, IEnumerable<double> knotsV,
            IEnumerable<IEnumerable<double>> weights = null)
        {
            if (degreeU < 1 || degreeV < 1) throw new ArgumentException("Degrees must be 1 or more.", nameof(degreeU));
            DegreeU = degreeU;
            DegreeV = degreeV;
            _points = (controlPoints ?? throw new ArgumentNullException(nameof(controlPoints)))
                .Select(row => row.Select(p => BrepGeometry.CheckedPoint(p, nameof(controlPoints))).ToArray()).ToArray();
            if (_points.Length < degreeU + 1 || _points.Any(r => r.Length != _points[0].Length) || _points[0].Length < degreeV + 1)
                throw new ArgumentException("Give at least degree + 1 control points each way, every row as long.", nameof(controlPoints));
            _knotsU = CheckedKnots(knotsU, _points.Length, degreeU, nameof(knotsU));
            _knotsV = CheckedKnots(knotsV, _points[0].Length, degreeV, nameof(knotsV));
            if (weights != null)
            {
                _weights = weights.Select(r => r.ToArray()).ToArray();
                if (_weights.Length != _points.Length || _weights.Any(r => r.Length != _points[0].Length || r.Any(w => !(w > 0) || double.IsInfinity(w))))
                    throw new ArgumentException("Give one positive, finite weight per control point.", nameof(weights));
                if (_weights.All(r => r.All(w => w == 1))) _weights = null;
            }
        }

        private NurbsSurface(NurbsSurface source, double[][][] points)
        {
            DegreeU = source.DegreeU;
            DegreeV = source.DegreeV;
            _points = points;
            _weights = source._weights;
            _knotsU = source._knotsU;
            _knotsV = source._knotsV;
        }

        private static double[] CheckedKnots(IEnumerable<double> knots, int count, int degree, string parameter)
        {
            var k = (knots ?? throw new ArgumentNullException(parameter)).ToArray();
            if (k.Length != count + degree + 1) throw new ArgumentException("Give control points + degree + 1 knots.", parameter);
            if (k.Any(x => double.IsNaN(x) || double.IsInfinity(x)) || k.Zip(k.Skip(1), (a, b) => b < a).Any(d => d))
                throw new ArgumentException("Knots must be finite and not decrease.", parameter);
            if (!(k[count] > k[degree])) throw new ArgumentException("The knots leave the surface no extent.", parameter);
            return k;
        }

        /// <summary>Degree along U.</summary>
        public int DegreeU { get; }

        /// <summary>Degree along V.</summary>
        public int DegreeV { get; }

        /// <summary>Number of control points along U (rows).</summary>
        public int CountU => _points.Length;

        /// <summary>Number of control points along V (points per row).</summary>
        public int CountV => _points[0].Length;

        /// <summary>A copy of the control point at (<paramref name="u"/>, <paramref name="v"/>).</summary>
        public double[] ControlPoint(int u, int v) => (double[])_points[u][v].Clone();

        /// <summary>The weight at (<paramref name="u"/>, <paramref name="v"/>); 1 when the surface is not rational.</summary>
        public double Weight(int u, int v) => _weights?[u][v] ?? 1;

        /// <summary>True when some weight is not 1.</summary>
        public bool IsRational => _weights != null;

        /// <summary>The complete knot vector along U.</summary>
        public IReadOnlyList<double> KnotsU => _knotsU;

        /// <summary>The complete knot vector along V.</summary>
        public IReadOnlyList<double> KnotsV => _knotsV;

        internal override BrepSurface Transform(Affine transform, double? similarity) =>
            new NurbsSurface(this, _points.Select(r => r.Select(transform.Apply).ToArray()).ToArray());
    }

    /// <summary>The kinds of <see cref="ElementarySurface"/>.</summary>
    public enum ElementarySurfaceKind
    {
        /// <summary>IfcPlane: the XY plane of the position; its normal is the position's Z axis.</summary>
        Plane,

        /// <summary>IfcCylindricalSurface: around the position's Z axis; its normal points away from the axis.</summary>
        Cylinder,

        /// <summary>IfcSphericalSurface: around the position's origin; its normal points outwards.</summary>
        Sphere,

        /// <summary>IfcToroidalSurface: a tube of the minor radius around the circle of the major radius in the position's XY plane; its normal points out of the tube.</summary>
        Torus,
    }

    /// <summary>An unbounded plane, cylinder, sphere or torus (IfcElementarySurface); the face's loops bound it.</summary>
    public sealed class ElementarySurface : BrepSurface
    {
        /// <summary>Creates an elementary surface.</summary>
        /// <param name="kind">The kind.</param>
        /// <param name="position">Origin and axes; the axes are made orthonormal and right-handed (Z kept, then X).</param>
        /// <param name="radius">Radius of a cylinder or sphere, major radius of a torus; ignored for a plane.</param>
        /// <param name="minorRadius">Minor radius of a torus, smaller than the major one; ignored otherwise.</param>
        /// <exception cref="ArgumentException">A radius is not positive or the axes are parallel.</exception>
        public ElementarySurface(ElementarySurfaceKind kind, Affine position, double radius = 0, double minorRadius = 0)
        {
            Kind = kind;
            Position = Orthonormal(position ?? throw new ArgumentNullException(nameof(position)));
            if (kind != ElementarySurfaceKind.Plane && !(radius > 0 && !double.IsInfinity(radius))) throw new ArgumentException("The radius must be positive.", nameof(radius));
            if (kind == ElementarySurfaceKind.Torus && !(minorRadius > 0 && minorRadius < radius))
                throw new ArgumentException("The minor radius of a torus must be positive and smaller than the major radius.", nameof(minorRadius));
            Radius = kind == ElementarySurfaceKind.Plane ? 0 : radius;
            MinorRadius = kind == ElementarySurfaceKind.Torus ? minorRadius : 0;
        }

        /// <summary>The kind.</summary>
        public ElementarySurfaceKind Kind { get; }

        /// <summary>Origin and orthonormal, right-handed axes.</summary>
        public Affine Position { get; }

        /// <summary>Radius of a cylinder or sphere, major radius of a torus; 0 for a plane.</summary>
        public double Radius { get; }

        /// <summary>Minor radius of a torus; 0 otherwise.</summary>
        public double MinorRadius { get; }

        /// <summary>The surface normal at <paramref name="point"/> (on or near the surface): unit length, as the kind defines it.</summary>
        public double[] NormalAt(double[] point)
        {
            var o = Position.Origin;
            var z = Position.Z;
            switch (Kind)
            {
                case ElementarySurfaceKind.Plane: return z;
                case ElementarySurfaceKind.Sphere: return Normalize(Subtract(point, o));
                case ElementarySurfaceKind.Cylinder:
                    {
                        var d = Subtract(point, o);
                        return Normalize(Subtract(d, Scale(z, Dot(d, z))));
                    }
                default:
                    {
                        var d = Subtract(point, o);
                        var radial = Normalize(Subtract(d, Scale(z, Dot(d, z))));
                        var centre = Add(o, Scale(radial, Radius));
                        return Normalize(Subtract(point, centre));
                    }
            }
        }

        internal override BrepSurface Transform(Affine transform, double? similarity)
        {
            var origin = transform.Apply(Position.Origin);
            var x = Normalize(transform.ApplyVector(Position.X));
            if (Kind == ElementarySurfaceKind.Plane)
            {
                // The normal of the moved plane: the cross product of the moved axes, turned back over when the transform mirrors.
                var n = Normalize(Cross(transform.ApplyVector(Position.X), transform.ApplyVector(Position.Y)));
                if (transform.IsMirrored) n = Scale(n, -1);
                return new ElementarySurface(Kind, new Affine(origin, x, Cross(n, x), n));
            }
            var s = similarity ?? throw new InvalidOperationException("Only similarities keep cylinders, spheres and tori exact.");
            var z = Normalize(transform.ApplyVector(Position.Z));
            return new ElementarySurface(Kind, new Affine(origin, x, Cross(z, x), z), Radius * s, MinorRadius * s);
        }

        private static Affine Orthonormal(Affine a)
        {
            var z = a.Z;
            if (!(Dot(z, z) > 0)) throw new ArgumentException("The Z axis has no length.", "position");
            z = Normalize(z);
            var x = Subtract(a.X, Scale(z, Dot(a.X, z)));
            if (!(Math.Sqrt(Dot(x, x)) > 1e-12)) throw new ArgumentException("The X axis is parallel to the Z axis.", "position");
            x = Normalize(x);
            return new Affine(a.Origin, x, Cross(z, x), z);
        }
    }
}
