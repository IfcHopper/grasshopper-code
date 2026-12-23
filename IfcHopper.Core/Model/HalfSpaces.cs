using System;
using System.Collections.Generic;
using System.Linq;
using IfcHopper.Core.Geometry;
using static IfcHopper.Core.Geometry.Vector3;

namespace IfcHopper.Core.Model
{
    /// <summary>
    /// The space on one side of a plane (IfcHalfSpaceSolid on an IfcPlane): what a <see cref="ClippedSolid"/> cuts away from a solid.
    /// </summary>
    /// <remarks>
    /// Lengths are in metres, in the coordinates of the body the half space clips. Half spaces are immutable. By IFC, the half space is
    /// the side the plane's normal (the Z axis of <see cref="Plane"/>) points into when <see cref="AgreementFlag"/> is false, and the side
    /// it points away from when true.
    /// </remarks>
    public class HalfSpace
    {
        /// <summary>Creates a half space.</summary>
        /// <param name="plane">The plane: its origin is a point of the plane, its Z axis the normal; rigid.</param>
        /// <param name="agreementFlag">True when the normal points away from the half space, false when it points into it (IFC's AgreementFlag).</param>
        /// <exception cref="ArgumentException">The plane is not rigid.</exception>
        public HalfSpace(Affine plane, bool agreementFlag)
        {
            Plane = plane ?? throw new ArgumentNullException(nameof(plane));
            if (!ArcSegment.IsRigid(plane)) throw new ArgumentException("The plane must have unit, perpendicular, right-handed axes.", nameof(plane));
            AgreementFlag = agreementFlag;
        }

        /// <summary>The base plane: a point of it as origin, its normal as Z axis.</summary>
        public Affine Plane { get; }

        /// <summary>True when the normal of <see cref="Plane"/> points away from the half space, false when it points into it.</summary>
        public bool AgreementFlag { get; }

        /// <summary>The IFC entity the half space is written as.</summary>
        public virtual string Kind => "IfcHalfSpaceSolid";

        /// <summary>Unit vector from the plane into the half space.</summary>
        internal double[] Inwards => AgreementFlag ? Scale(Plane.Z, -1) : Plane.Z;

        /// <summary>A copy moved by a rigid transform and then scaled about the origin by <paramref name="factor"/>.</summary>
        internal virtual HalfSpace Moved(Affine rigid, double factor) => new HalfSpace(MovedPlane(Plane, rigid, factor), AgreementFlag);

        /// <summary>
        /// A copy moved by <paramref name="transform"/>, a rigid transform that may also scale uniformly (as <see cref="BodyItem.Transform"/>
        /// keeps solids); null for any other transform.
        /// </summary>
        public HalfSpace Transform(Affine transform)
        {
            if (transform == null) throw new ArgumentNullException(nameof(transform));
            var s = transform.UniformScale ?? 1;
            var rigid = new Affine(transform.Origin, Scale(transform.X, 1 / s), Scale(transform.Y, 1 / s), Scale(transform.Z, 1 / s));
            if (transform.UniformScale == null || !ArcSegment.IsRigid(rigid)) return null;
            // A rigid transform after a scale about the origin: the scale first, then the rotation and translation.
            return Moved(Affine.Identity, s).Moved(rigid, 1);
        }

        private protected static Affine MovedPlane(Affine plane, Affine rigid, double factor)
        {
            var scaled = new Affine(Scale(plane.Origin, factor), plane.X, plane.Y, plane.Z);
            return rigid.Compose(scaled);
        }
    }

    /// <summary>
    /// A half space with a box enclosing the result of the clipping (IfcBoxedHalfSpace). The box only helps a viewer's computation: the
    /// result is that of the plain half space.
    /// </summary>
    public sealed class BoxedHalfSpace : HalfSpace
    {
        /// <summary>Creates a boxed half space.</summary>
        /// <param name="plane">The plane: its origin is a point of the plane, its Z axis the normal; rigid.</param>
        /// <param name="agreementFlag">True when the normal points away from the half space, false when it points into it.</param>
        /// <param name="corner">Lowest corner of the enclosure, in the coordinates of the body, metres.</param>
        /// <param name="size">Sizes of the enclosure along X, Y and Z; positive.</param>
        /// <exception cref="ArgumentException">The plane is not rigid, or a size is not positive.</exception>
        public BoxedHalfSpace(Affine plane, bool agreementFlag, double[] corner, double[] size) : base(plane, agreementFlag)
        {
            if (corner == null || corner.Length != 3 || corner.Any(c => double.IsNaN(c) || double.IsInfinity(c)))
                throw new ArgumentException("The corner of the enclosure must be a finite point.", nameof(corner));
            if (size == null || size.Length != 3 || size.Any(v => !(v > 0) || double.IsInfinity(v)))
                throw new ArgumentException("The sizes of the enclosure must be positive and finite.", nameof(size));
            Corner = (double[])corner.Clone();
            Size = (double[])size.Clone();
        }

        /// <summary>Lowest corner of the enclosure (IfcBoundingBox.Corner), in the coordinates of the body.</summary>
        public double[] Corner { get; }

        /// <summary>Sizes of the enclosure along the axes of the body's coordinates (IfcBoundingBox XDim, YDim, ZDim).</summary>
        public double[] Size { get; }

        /// <inheritdoc />
        public override string Kind => "IfcBoxedHalfSpace";

        /// <summary>A rotated enclosure becomes the axis-aligned box around it, which still encloses the result.</summary>
        internal override HalfSpace Moved(Affine rigid, double factor)
        {
            var corners = Enumerable.Range(0, 8).Select(i => rigid.Apply(new[]
            {
                (Corner[0] + ((i & 1) != 0 ? Size[0] : 0)) * factor,
                (Corner[1] + ((i & 2) != 0 ? Size[1] : 0)) * factor,
                (Corner[2] + ((i & 4) != 0 ? Size[2] : 0)) * factor,
            })).ToList();
            var low = Enumerable.Range(0, 3).Select(k => corners.Min(c => c[k])).ToArray();
            var size = Enumerable.Range(0, 3).Select(k => corners.Max(c => c[k]) - low[k]).ToArray();
            return new BoxedHalfSpace(MovedPlane(Plane, rigid, factor), AgreementFlag, low, size);
        }
    }

    /// <summary>
    /// A half space limited to the inside of a prism (IfcPolygonalBoundedHalfSpace): a closed polygon in the XY plane of
    /// <see cref="Position"/>, extended without end along its Z axis. The boundary may also be a closed curve with arcs or B-splines
    /// (<see cref="BoundaryCurve"/>), as IFC allows any bounded curve; <see cref="Boundary"/> is then its faceted polygon.
    /// </summary>
    public sealed class PolygonalBoundedHalfSpace : HalfSpace
    {
        /// <summary>Creates a polygonal bounded half space.</summary>
        /// <param name="plane">The plane: its origin is a point of the plane, its Z axis the normal; rigid, not parallel to the Z axis of <paramref name="position"/>.</param>
        /// <param name="agreementFlag">True when the normal points away from the half space, false when it points into it.</param>
        /// <param name="position">Placement of the polygon; rigid.</param>
        /// <param name="boundary">Vertices of the polygon in the XY plane of <paramref name="position"/> (x, y), metres; at least three, enclosing an area; closed implicitly.</param>
        /// <exception cref="ArgumentException">A value is out of range.</exception>
        public PolygonalBoundedHalfSpace(Affine plane, bool agreementFlag, Affine position, IEnumerable<double[]> boundary) : base(plane, agreementFlag)
        {
            Position = position ?? throw new ArgumentNullException(nameof(position));
            if (!ArcSegment.IsRigid(position)) throw new ArgumentException("The position must have unit, perpendicular, right-handed axes.", nameof(position));
            var points = (boundary ?? throw new ArgumentNullException(nameof(boundary))).Select(p => p == null || p.Length < 2 ? null : new[] { p[0], p[1] }).ToList();
            if (points.Any(p => p == null || double.IsNaN(p[0]) || double.IsNaN(p[1]) || double.IsInfinity(p[0]) || double.IsInfinity(p[1])))
                throw new ArgumentException("The boundary points must be finite 2D points.", nameof(boundary));
            if (points.Count > 1 && Distance(points[0], points[points.Count - 1]) < 1e-12) points.RemoveAt(points.Count - 1);
            if (points.Count < 3 || Math.Abs(Area(points)) < 1e-12)
                throw new ArgumentException("The boundary must have at least three points and enclose an area.", nameof(boundary));
            // IFC 4.3 IfcPolygonalBoundedHalfSpace, informal proposition: the plane's normal is not perpendicular to the position's Z axis.
            if (Math.Abs(Dot(plane.Z, position.Z)) < 1e-9)
                throw new ArgumentException("The plane must not be parallel to the Z axis of the boundary's position.", nameof(plane));
            Boundary = points.AsReadOnly();
        }

        /// <summary>Creates a half space bounded by a closed curve, exact, with <see cref="Boundary"/> its faceted polygon.</summary>
        /// <param name="plane">The plane, as for the polygon.</param>
        /// <param name="agreementFlag">True when the normal points away from the half space, false when it points into it.</param>
        /// <param name="position">Placement of the curve; rigid.</param>
        /// <param name="boundary">A closed curve in the XY plane of <paramref name="position"/> (z 0), metres, enclosing an area.</param>
        /// <exception cref="ArgumentException">A value is out of range, or the curve leaves the XY plane.</exception>
        public PolygonalBoundedHalfSpace(Affine plane, bool agreementFlag, Affine position, CompositeCurve boundary)
            : this(plane, agreementFlag, position, (boundary ?? throw new ArgumentNullException(nameof(boundary))).LoopPoints())
        {
            if (boundary.Points().Any(p => Math.Abs(p[2]) > 1e-9 * (1 + Math.Abs(p[0]) + Math.Abs(p[1]))))
                throw new ArgumentException("The boundary curve must lie in the XY plane of the position.", nameof(boundary));
            // A curve of straight lines only is the polygon itself.
            if (boundary.Segments.Any(s => !(s is PolylineSegment))) BoundaryCurve = boundary;
        }

        /// <summary>The exact boundary when it has arcs or B-splines, in the XY plane of <see cref="Position"/> (metres); null for a polygon.</summary>
        public CompositeCurve BoundaryCurve { get; }

        /// <summary>Placement of the boundary polygon; the prism extends along its Z axis.</summary>
        public Affine Position { get; }

        /// <summary>The polygon's vertices (x, y) in the XY plane of <see cref="Position"/>, not repeating the first.</summary>
        public IReadOnlyList<double[]> Boundary { get; }

        /// <inheritdoc />
        public override string Kind => "IfcPolygonalBoundedHalfSpace";

        internal override HalfSpace Moved(Affine rigid, double factor) => BoundaryCurve != null
            ? new PolygonalBoundedHalfSpace(MovedPlane(Plane, rigid, factor), AgreementFlag, MovedPlane(Position, rigid, factor),
                BoundaryCurve.Transform(new Affine(new[] { 0.0, 0, 0 }, new[] { factor, 0, 0 }, new[] { 0, factor, 0 }, new[] { 0, 0, factor })))
            : new PolygonalBoundedHalfSpace(MovedPlane(Plane, rigid, factor), AgreementFlag, MovedPlane(Position, rigid, factor), Boundary.Select(p => new[] { p[0] * factor, p[1] * factor }));

        /// <summary>
        /// The triangles of the boundary in the coordinates of the body, each as its corners with the unit normals of its sides pointing out
        /// of its prism (square to the Z axis of <see cref="Position"/>).
        /// </summary>
        internal IEnumerable<IReadOnlyList<(double[] Point, double[] Outwards)>> Triangles()
        {
            var outline = Area(Boundary) > 0 ? Boundary.ToList() : Boundary.Reverse().ToList();
            var points = outline.Select(p => Position.Apply(new[] { p[0], p[1], 0 })).ToList();
            foreach (var t in Triangulator.Triangulate(points))
            {
                var corners = t.Select(i => points[i]).ToList();
                // Counter-clockwise about Z: the outward normal of side a→b is (b - a) × Z.
                if (Dot(Cross(Subtract(corners[1], corners[0]), Subtract(corners[2], corners[0])), Position.Z) < 0) corners.Reverse();
                yield return Enumerable.Range(0, 3).Select(k =>
                {
                    var side = Cross(Subtract(corners[(k + 1) % 3], corners[k]), Position.Z);
                    return (corners[k], Scale(side, 1 / Math.Sqrt(Dot(side, side))));
                }).ToList();
            }
        }

        private static double Area(IReadOnlyList<double[]> points) =>
            points.Select((p, i) => p[0] * points[(i + 1) % points.Count][1] - points[(i + 1) % points.Count][0] * p[1]).Sum() / 2;

        private static double Distance(double[] a, double[] b) => Math.Sqrt(a.Zip(b, (x, y) => (x - y) * (x - y)).Sum());
    }
}
