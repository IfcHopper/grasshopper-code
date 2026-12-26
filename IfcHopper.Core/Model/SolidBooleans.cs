using System;
using System.Collections.Generic;
using System.Linq;
using IfcHopper.Core.Geometry;

namespace IfcHopper.Core.Model
{
    /// <summary>The boolean operations of <see cref="BooleanResult"/>; differences are <see cref="CutBody"/> items.</summary>
    public enum BooleanOperation
    {
        /// <summary>Everything in either operand (IfcBooleanOperator UNION).</summary>
        Union,

        /// <summary>What lies in both operands (IfcBooleanOperator INTERSECTION).</summary>
        Intersection,
    }

    /// <summary>The union or intersection of two body items (IfcBooleanResult with UNION or INTERSECTION).</summary>
    /// <remarks>
    /// IfcHopper.Core cannot combine meshes: <see cref="BodyItem.ToMesh"/> uses <see cref="MeshBoolean"/>, which the Grasshopper plugin sets
    /// to Rhino's mesh booleans. Without it a union is the two meshes together, and an intersection the first operand; see <see cref="IsUnresolved"/>.
    /// </remarks>
    public sealed class BooleanResult : BodyItem
    {
        /// <summary>
        /// Unites or intersects two closed meshes in the same coordinates; set by the host (the plugin uses Rhino), null in Core alone.
        /// Returns null when the boolean fails.
        /// </summary>
        public static Func<BooleanOperation, MeshGeometry, MeshGeometry, MeshGeometry> MeshBoolean { get; set; }

        /// <summary>Creates a boolean result.</summary>
        /// <param name="operation">Union or intersection.</param>
        /// <param name="first">The first operand: a solid, mesh, cut body or boolean. Its colour is the colour of the result.</param>
        /// <param name="second">The second operand, in the same coordinates.</param>
        /// <exception cref="ArgumentException">An operation that is not defined.</exception>
        public BooleanResult(BooleanOperation operation, BodyItem first, BodyItem second) : base(first?.Colour)
        {
            if (operation != BooleanOperation.Union && operation != BooleanOperation.Intersection)
                throw new ArgumentException("The operation must be a union or an intersection.", nameof(operation));
            Operation = operation;
            First = first ?? throw new ArgumentNullException(nameof(first));
            Second = second ?? throw new ArgumentNullException(nameof(second));
        }

        /// <summary>Union or intersection.</summary>
        public BooleanOperation Operation { get; }

        /// <summary>The first operand.</summary>
        public BodyItem First { get; }

        /// <summary>The second operand.</summary>
        public BodyItem Second { get; }

        /// <summary>Whether the last faceting could not combine the operands (no host, or a failed boolean), so <see cref="BodyItem.ToMesh"/> is only approximate.</summary>
        public bool IsUnresolved => ToMesh() != null && _unresolved;

        private bool _unresolved;

        private protected override MeshGeometry Facet()
        {
            var a = First.ToMesh();
            var b = Second.ToMesh();
            var result = MeshBoolean?.Invoke(Operation, a, b);
            _unresolved = result == null;
            if (result != null) return result.WithColour(Colour);
            if (Operation == BooleanOperation.Intersection) return a.WithColour(Colour);
            // Two closed shells together draw the union, overlapping inside.
            var offset = a.Vertices.Count;
            return new MeshGeometry(a.Vertices.Concat(b.Vertices), a.Faces.Concat(b.Faces.Select(f => f.Select(i => i + offset).ToArray())), a.IsClosed && b.IsClosed, Colour);
        }

        private protected override BodyItem Recoloured(Colour colour) => new BooleanResult(Operation, First.WithColour(colour), Second) { Source = Source };

        private protected override BodyItem Transformed(Affine transform) =>
            new BooleanResult(Operation, First.Transform(transform), Second.Transform(transform)) { Source = Source };

        internal override BodyItem Scaled(double factor) => new BooleanResult(Operation, First.Scaled(factor), Second.Scaled(factor)) { Source = Source };
    }

    /// <summary>
    /// A body item with half spaces cut away (IfcBooleanClippingResult, or an IfcBooleanResult with DIFFERENCE and a half space): a wall
    /// trimmed under a roof, a beam cut to a mitre.
    /// </summary>
    /// <remarks>
    /// Faceted in IfcHopper.Core by cutting the mesh with planes and capping the cuts, without a host. A polygonal bounded half space is cut
    /// away triangle by triangle of its boundary: the mesh is split into its parts outside the half space or outside a side of the triangle's
    /// prism, which together are the difference. Such a mesh is closed, though its parts meet along inner faces.
    /// </remarks>
    public sealed class ClippedSolid : BodyItem
    {
        /// <summary>Creates a clipped solid.</summary>
        /// <param name="body">The item that is clipped: a solid, a closed mesh, a cut body or a boolean. Its colour is the colour of the result.</param>
        /// <param name="halfSpaces">The half spaces cut away from it, in order, in the same coordinates; at least one.</param>
        /// <exception cref="ArgumentException">No half spaces, or an empty one.</exception>
        public ClippedSolid(BodyItem body, IEnumerable<HalfSpace> halfSpaces) : base(body?.Colour)
        {
            Body = body ?? throw new ArgumentNullException(nameof(body));
            HalfSpaces = (halfSpaces ?? throw new ArgumentNullException(nameof(halfSpaces))).ToList().AsReadOnly();
            if (HalfSpaces.Count == 0) throw new ArgumentException("A clipped solid needs at least one half space.", nameof(halfSpaces));
            if (HalfSpaces.Any(h => h == null)) throw new ArgumentException("A half space cannot be empty.", nameof(halfSpaces));
        }

        /// <summary>The item that is clipped, unclipped.</summary>
        public BodyItem Body { get; }

        /// <summary>The half spaces cut away from <see cref="Body"/>, in order.</summary>
        public IReadOnlyList<HalfSpace> HalfSpaces { get; }

        private protected override MeshGeometry Facet()
        {
            var body = Body.ToMesh();
            var first = new LocalMesh { Closed = body.IsClosed };
            foreach (var v in body.Vertices) first.AddPoint(v);
            first.Faces.AddRange(body.Faces);
            var pieces = new List<LocalMesh> { first };
            foreach (var halfSpace in HalfSpaces)
            {
                // The clipper keeps what lies behind the normal it is given: the side away from the half space.
                pieces = halfSpace is PolygonalBoundedHalfSpace bounded
                    ? bounded.Triangles().Aggregate(pieces, (current, triangle) => current.SelectMany(p => Outside(p, halfSpace, triangle)).ToList())
                    : pieces.Select(p => MeshClipper.Clip(p, halfSpace.Plane.Origin, halfSpace.Inwards)).Where(HasVolume).ToList();
            }
            var mesh = new LocalMesh { Closed = body.IsClosed };
            foreach (var piece in pieces)
            {
                var offset = mesh.Vertices.Count;
                mesh.Vertices.AddRange(piece.Vertices);
                mesh.Faces.AddRange(piece.Faces.Select(f => f.Select(i => i + offset).ToArray()));
            }
            return SolidFaceting.ToMesh(mesh, Colour);
        }

        /// <summary>
        /// The parts of a mesh outside the region of the half space within a triangle's prism: the part outside the half space, then for each
        /// side of the triangle the part inside the half space and the earlier sides but outside this side. Parts without volume are dropped.
        /// </summary>
        private static IEnumerable<LocalMesh> Outside(LocalMesh mesh, HalfSpace halfSpace, IReadOnlyList<(double[] Point, double[] Outwards)> triangle)
        {
            var parts = new List<LocalMesh> { MeshClipper.Clip(mesh, halfSpace.Plane.Origin, halfSpace.Inwards) };
            var rest = MeshClipper.Clip(mesh, halfSpace.Plane.Origin, Vector3.Scale(halfSpace.Inwards, -1));
            foreach (var (point, outwards) in triangle)
            {
                if (!HasVolume(rest)) break;
                parts.Add(MeshClipper.Clip(rest, point, Vector3.Scale(outwards, -1)));
                rest = MeshClipper.Clip(rest, point, outwards);
            }
            return parts.Where(HasVolume);
        }

        /// <summary>Whether a piece encloses some volume (a plane through a face of the mesh leaves that face alone on one side).</summary>
        private static bool HasVolume(LocalMesh mesh) =>
            mesh.Faces.Count > 0 && (!mesh.Closed || Math.Abs(new MeshGeometry(mesh.Vertices, mesh.Faces, true).SignedVolume()) > 1e-12);

        private protected override BodyItem Recoloured(Colour colour) => new ClippedSolid(Body.WithColour(colour), HalfSpaces) { Source = Source };

        private protected override BodyItem Transformed(Affine transform)
        {
            var moved = HalfSpaces.Select(h => h.Transform(transform)).ToList();
            if (moved.Any(h => h == null)) return ToMesh().Transform(transform);
            return new ClippedSolid(Body.Transform(transform), moved) { Source = Source };
        }

        internal override BodyItem Scaled(double factor) =>
            new ClippedSolid(Body.Scaled(factor), HalfSpaces.Select(h => h.Moved(Affine.Identity, factor))) { Source = Source };
    }
}
