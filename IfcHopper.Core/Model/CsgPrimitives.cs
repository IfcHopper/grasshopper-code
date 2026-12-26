using System;
using System.Collections.Generic;
using System.Linq;
using IfcHopper.Core.Geometry;
using static IfcHopper.Core.Geometry.Vector3;

namespace IfcHopper.Core.Model
{
    /// <summary>
    /// A constructive solid geometry primitive (IfcCsgPrimitive3D): a block, rectangular pyramid, right circular cone, right circular
    /// cylinder or sphere, placed by <see cref="Position"/> and sized by its dimensions.
    /// </summary>
    /// <remarks>
    /// In a body, lengths are in metres and the position is in the coordinates of the body (world for elements and openings, type
    /// coordinates for element types). Primitives are faceted in IfcHopper.Core: curved faces with 24 segments a turn. Solids are immutable;
    /// see <see cref="BodyItem"/>.
    /// </remarks>
    public abstract class CsgPrimitive : BodyItem
    {
        private protected CsgPrimitive(Affine position, Colour colour) : base(colour)
        {
            Position = position ?? throw new ArgumentNullException(nameof(position));
            if (!ArcSegment.IsRigid(position)) throw new ArgumentException("The position must have unit, perpendicular, right-handed axes.", nameof(position));
        }

        /// <summary>The placement of the primitive: its origin and axes, in the coordinates of the body. Its axes are unit, perpendicular and right-handed.</summary>
        public Affine Position { get; }

        /// <summary>The IFC entity the primitive is written as, e.g. IfcBlock.</summary>
        public abstract string Kind { get; }

        /// <summary>The dimensions in IFC order, in metres: block X, Y, Z; pyramid X, Y, height; cone height, bottom radius; cylinder height, radius; sphere radius.</summary>
        public abstract IReadOnlyList<double> Dimensions { get; }

        /// <summary>Faces relative to <see cref="Position"/>.</summary>
        private protected abstract LocalMesh FacetRelative();

        /// <summary>A copy at another position with dimensions multiplied by <paramref name="factor"/>.</summary>
        private protected abstract CsgPrimitive With(Affine position, double factor, Colour colour);

        /// <summary>Faces in the coordinates of the body, not yet turned outwards.</summary>
        internal LocalMesh FacetLocal()
        {
            var relative = FacetRelative();
            var mesh = new LocalMesh { Closed = true };
            foreach (var v in relative.Vertices) mesh.AddPoint(Position.Apply(v));
            mesh.Faces.AddRange(relative.Faces);
            return mesh;
        }

        private protected override MeshGeometry Facet() => SolidFaceting.ToMesh(FacetLocal(), Colour);

        internal override BodyItem Scaled(double factor) =>
            With(new Affine(Scale(Position.Origin, factor), Position.X, Position.Y, Position.Z), factor, Colour).Sourced(Source);

        private protected override BodyItem Recoloured(Colour colour) => With(Position, 1, colour).Sourced(Source);

        private protected override BodyItem Transformed(Affine transform) =>
            ArcSegment.IsRigid(transform) ? With(transform.Compose(Position), 1, Colour).Sourced(Source) : (BodyItem)ToMesh().Transform(transform);

        /// <summary>A positive, finite dimension, or an exception naming it.</summary>
        private protected static double Positive(double value, string name) =>
            value > 0 && !double.IsInfinity(value) ? value : throw new ArgumentException($"The {Words(name)} must be positive and finite.", name);

        private static string Words(string name) =>
            string.Concat(name.Select((c, i) => char.IsUpper(c) && i > 0 ? " " + char.ToLowerInvariant(c) : char.ToLowerInvariant(c).ToString()));

        private CsgPrimitive Sourced(object source)
        {
            Source = source;
            return this;
        }

        /// <summary>A ring of 24 points of a circle of <paramref name="radius"/> at height <paramref name="z"/>, counter-clockwise seen from +Z.</summary>
        private protected static IEnumerable<double[]> Ring(double radius, double z) =>
            Enumerable.Range(0, ProfileOutlines.CircleSegments).Select(i => 2 * Math.PI * i / ProfileOutlines.CircleSegments)
                .Select(a => new[] { radius * Math.Cos(a), radius * Math.Sin(a), z });
    }

    /// <summary>A rectangular box (IfcBlock): from the origin of its position along its positive X, Y and Z axes.</summary>
    public sealed class Block : CsgPrimitive
    {
        /// <summary>Creates a block.</summary>
        /// <param name="position">Placement of the corner of the block, in metres; rigid.</param>
        /// <param name="xLength">Size along the X axis of the position; positive.</param>
        /// <param name="yLength">Size along the Y axis; positive.</param>
        /// <param name="zLength">Size along the Z axis; positive.</param>
        /// <param name="colour">Surface colour, or null.</param>
        /// <exception cref="ArgumentException">A dimension is not positive, or the position is not rigid.</exception>
        public Block(Affine position, double xLength, double yLength, double zLength, Colour colour = null) : base(position, colour)
        {
            XLength = Positive(xLength, nameof(xLength));
            YLength = Positive(yLength, nameof(yLength));
            ZLength = Positive(zLength, nameof(zLength));
        }

        /// <summary>Size along the X axis of the position.</summary>
        public double XLength { get; }

        /// <summary>Size along the Y axis of the position.</summary>
        public double YLength { get; }

        /// <summary>Size along the Z axis of the position.</summary>
        public double ZLength { get; }

        /// <inheritdoc />
        public override string Kind => "IfcBlock";

        /// <inheritdoc />
        public override IReadOnlyList<double> Dimensions => new[] { XLength, YLength, ZLength };

        private protected override LocalMesh FacetRelative()
        {
            var mesh = new LocalMesh { Closed = true };
            var bottom = mesh.AddLoop(new[] { new[] { 0, 0, 0.0 }, new[] { 0, YLength, 0 }, new[] { XLength, YLength, 0 }, new[] { XLength, 0, 0 } });
            var top = mesh.AddLoop(new[] { new[] { 0, 0, ZLength }, new[] { XLength, 0, ZLength }, new[] { XLength, YLength, ZLength }, new[] { 0, YLength, ZLength } });
            mesh.Faces.Add(bottom.ToArray());
            mesh.Faces.Add(top.ToArray());
            // Sides: bottom loop runs clockwise seen from above, the top counter-clockwise; top[k] is above bottom[(4 - k) % 4].
            for (int k = 0; k < 4; k++)
            {
                int a = top[k], b = top[(k + 1) % 4];
                mesh.Faces.Add(new[] { a, bottom[(4 - k) % 4], bottom[(3 - k + 4) % 4], b });
            }
            return mesh;
        }

        private protected override CsgPrimitive With(Affine position, double factor, Colour colour) =>
            new Block(position, XLength * factor, YLength * factor, ZLength * factor, colour);
    }

    /// <summary>
    /// A pyramid on a rectangular base (IfcRectangularPyramid): the base from the origin of its position along its positive X and Y axes,
    /// the apex above the middle of the base at the height along Z.
    /// </summary>
    /// <remarks>
    /// The base starts at the origin, as IfcOpenShell builds it; the IFC 4.3 working draft describes the origin as the centre of the base.
    /// </remarks>
    public sealed class RectangularPyramid : CsgPrimitive
    {
        /// <summary>Creates a pyramid.</summary>
        /// <param name="position">Placement of the corner of the base, in metres; rigid.</param>
        /// <param name="xLength">Size of the base along the X axis of the position; positive.</param>
        /// <param name="yLength">Size of the base along the Y axis; positive.</param>
        /// <param name="height">Height of the apex above the base, along Z; positive.</param>
        /// <param name="colour">Surface colour, or null.</param>
        /// <exception cref="ArgumentException">A dimension is not positive, or the position is not rigid.</exception>
        public RectangularPyramid(Affine position, double xLength, double yLength, double height, Colour colour = null) : base(position, colour)
        {
            XLength = Positive(xLength, nameof(xLength));
            YLength = Positive(yLength, nameof(yLength));
            Height = Positive(height, nameof(height));
        }

        /// <summary>Size of the base along the X axis of the position.</summary>
        public double XLength { get; }

        /// <summary>Size of the base along the Y axis of the position.</summary>
        public double YLength { get; }

        /// <summary>Height of the apex above the base.</summary>
        public double Height { get; }

        /// <inheritdoc />
        public override string Kind => "IfcRectangularPyramid";

        /// <inheritdoc />
        public override IReadOnlyList<double> Dimensions => new[] { XLength, YLength, Height };

        private protected override LocalMesh FacetRelative()
        {
            var mesh = new LocalMesh { Closed = true };
            var b = mesh.AddLoop(new[] { new[] { 0, 0, 0.0 }, new[] { XLength, 0, 0 }, new[] { XLength, YLength, 0 }, new[] { 0, YLength, 0 } });
            var apex = mesh.AddPoint(new[] { XLength / 2, YLength / 2, Height });
            mesh.Faces.Add(new[] { b[3], b[2], b[1], b[0] });
            for (int k = 0; k < 4; k++) mesh.Faces.Add(new[] { b[k], b[(k + 1) % 4], apex });
            return mesh;
        }

        private protected override CsgPrimitive With(Affine position, double factor, Colour colour) =>
            new RectangularPyramid(position, XLength * factor, YLength * factor, Height * factor, colour);
    }

    /// <summary>A right circular cone (IfcRightCircularCone): its base centred on the origin of its position in the XY plane, the apex at the height along Z.</summary>
    public sealed class RightCircularCone : CsgPrimitive
    {
        /// <summary>Creates a cone.</summary>
        /// <param name="position">Placement of the centre of the base, in metres; rigid.</param>
        /// <param name="height">Height of the apex above the base; positive.</param>
        /// <param name="bottomRadius">Radius of the base; positive.</param>
        /// <param name="colour">Surface colour, or null.</param>
        /// <exception cref="ArgumentException">A dimension is not positive, or the position is not rigid.</exception>
        public RightCircularCone(Affine position, double height, double bottomRadius, Colour colour = null) : base(position, colour)
        {
            Height = Positive(height, nameof(height));
            BottomRadius = Positive(bottomRadius, nameof(bottomRadius));
        }

        /// <summary>Height of the apex above the base.</summary>
        public double Height { get; }

        /// <summary>Radius of the base.</summary>
        public double BottomRadius { get; }

        /// <inheritdoc />
        public override string Kind => "IfcRightCircularCone";

        /// <inheritdoc />
        public override IReadOnlyList<double> Dimensions => new[] { Height, BottomRadius };

        private protected override LocalMesh FacetRelative()
        {
            var mesh = new LocalMesh { Closed = true };
            var ring = mesh.AddLoop(Ring(BottomRadius, 0));
            var apex = mesh.AddPoint(new[] { 0, 0, Height });
            mesh.Faces.Add(Enumerable.Reverse(ring).ToArray());
            for (int k = 0; k < ring.Count; k++) mesh.Faces.Add(new[] { ring[k], ring[(k + 1) % ring.Count], apex });
            return mesh;
        }

        private protected override CsgPrimitive With(Affine position, double factor, Colour colour) =>
            new RightCircularCone(position, Height * factor, BottomRadius * factor, colour);
    }

    /// <summary>A right circular cylinder (IfcRightCircularCylinder): its base centred on the origin of its position in the XY plane, its top at the height along Z.</summary>
    public sealed class RightCircularCylinder : CsgPrimitive
    {
        /// <summary>Creates a cylinder.</summary>
        /// <param name="position">Placement of the centre of the base, in metres; rigid.</param>
        /// <param name="height">Distance between the base and the top; positive.</param>
        /// <param name="radius">Radius; positive.</param>
        /// <param name="colour">Surface colour, or null.</param>
        /// <exception cref="ArgumentException">A dimension is not positive, or the position is not rigid.</exception>
        public RightCircularCylinder(Affine position, double height, double radius, Colour colour = null) : base(position, colour)
        {
            Height = Positive(height, nameof(height));
            Radius = Positive(radius, nameof(radius));
        }

        /// <summary>Distance between the base and the top.</summary>
        public double Height { get; }

        /// <summary>Radius of the cylinder.</summary>
        public double Radius { get; }

        /// <inheritdoc />
        public override string Kind => "IfcRightCircularCylinder";

        /// <inheritdoc />
        public override IReadOnlyList<double> Dimensions => new[] { Height, Radius };

        private protected override LocalMesh FacetRelative()
        {
            var mesh = new LocalMesh { Closed = true };
            var bottom = mesh.AddLoop(Ring(Radius, 0));
            var top = mesh.AddLoop(Ring(Radius, Height));
            mesh.Faces.Add(Enumerable.Reverse(bottom).ToArray());
            mesh.Faces.Add(top.ToArray());
            for (int k = 0; k < bottom.Count; k++)
            {
                var next = (k + 1) % bottom.Count;
                mesh.Faces.Add(new[] { bottom[k], bottom[next], top[next], top[k] });
            }
            return mesh;
        }

        private protected override CsgPrimitive With(Affine position, double factor, Colour colour) =>
            new RightCircularCylinder(position, Height * factor, Radius * factor, colour);
    }

    /// <summary>A sphere (IfcSphere) centred on the origin of its position; named so as not to clash with Rhino.Geometry.Sphere in scripts.</summary>
    public sealed class CsgSphere : CsgPrimitive
    {
        /// <summary>Creates a sphere.</summary>
        /// <param name="position">Placement of the centre, in metres; rigid.</param>
        /// <param name="radius">Radius; positive.</param>
        /// <param name="colour">Surface colour, or null.</param>
        /// <exception cref="ArgumentException">The radius is not positive, or the position is not rigid.</exception>
        public CsgSphere(Affine position, double radius, Colour colour = null) : base(position, colour)
        {
            Radius = Positive(radius, nameof(radius));
        }

        /// <summary>Radius of the sphere.</summary>
        public double Radius { get; }

        /// <inheritdoc />
        public override string Kind => "IfcSphere";

        /// <inheritdoc />
        public override IReadOnlyList<double> Dimensions => new[] { Radius };

        private protected override LocalMesh FacetRelative()
        {
            var mesh = new LocalMesh { Closed = true };
            const int rings = ProfileOutlines.CircleSegments / 2;
            var south = mesh.AddPoint(new[] { 0, 0, -Radius });
            var loops = Enumerable.Range(1, rings - 1).Select(i => -Math.PI / 2 + Math.PI * i / rings)
                .Select(lat => mesh.AddLoop(Ring(Radius * Math.Cos(lat), Radius * Math.Sin(lat)))).ToList();
            var north = mesh.AddPoint(new[] { 0, 0, Radius });
            var n = loops[0].Count;
            for (int k = 0; k < n; k++)
            {
                int next = (k + 1) % n;
                mesh.Faces.Add(new[] { south, loops[0][next], loops[0][k] });
                for (int r = 0; r + 1 < loops.Count; r++) mesh.Faces.Add(new[] { loops[r][k], loops[r][next], loops[r + 1][next], loops[r + 1][k] });
                mesh.Faces.Add(new[] { loops[loops.Count - 1][k], loops[loops.Count - 1][next], north });
            }
            return mesh;
        }

        private protected override CsgPrimitive With(Affine position, double factor, Colour colour) => new CsgSphere(position, Radius * factor, colour);
    }
}
