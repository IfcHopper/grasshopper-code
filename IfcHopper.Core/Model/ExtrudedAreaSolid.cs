using System;
using System.Linq;
using IfcHopper.Core.Geometry;
using static IfcHopper.Core.Geometry.Vector3;

namespace IfcHopper.Core.Model
{
    /// <summary>A profile swept along a straight direction (IfcExtrudedAreaSolid).</summary>
    /// <remarks>
    /// In a body, lengths are in metres and <see cref="Position"/> is in the coordinates of the body (world for elements). Writing
    /// extrusions comes in a later step of 1.2; until then they are written faceted, like every item that is not a mesh.
    /// </remarks>
    public sealed class ExtrudedAreaSolid : BodyItem
    {
        private readonly double[] _direction;

        /// <summary>Creates an extrusion.</summary>
        /// <param name="sweptArea">The profile, in the XY plane of <paramref name="position"/>; an area, not a curve.</param>
        /// <param name="position">Placement of the profile plane: rigid (unit, perpendicular axes, not mirrored).</param>
        /// <param name="direction">Extrusion direction in the coordinates of <paramref name="position"/>; not parallel to the profile plane. Normalised.</param>
        /// <param name="depth">Length of the extrusion along <paramref name="direction"/>; positive.</param>
        /// <param name="colour">Surface colour, or null.</param>
        /// <exception cref="ArgumentException">A value is out of range.</exception>
        public ExtrudedAreaSolid(Profile sweptArea, Affine position, double[] direction, double depth, Colour colour = null) : base(colour)
        {
            SweptArea = sweptArea ?? throw new ArgumentNullException(nameof(sweptArea));
            // IFC 4.3 IfcSweptAreaSolid.SweptAreaType: the swept area is of ProfileType AREA.
            if (sweptArea.IsCurve) throw new ArgumentException("A solid sweeps an area profile, not a curve.", nameof(sweptArea));
            Position = position ?? throw new ArgumentNullException(nameof(position));
            if (!ArcSegment.IsRigid(position)) throw new ArgumentException("The position needs unit, perpendicular axes and must not mirror.", nameof(position));
            if (direction == null || direction.Length != 3 || direction.Any(c => double.IsNaN(c) || double.IsInfinity(c)))
                throw new ArgumentException("The direction needs 3 finite coordinates.", nameof(direction));
            var length = Math.Sqrt(Dot(direction, direction));
            // IFC 4.3 IfcExtrudedAreaSolid.ValidExtrusionDirection: the direction is not in the profile plane.
            if (!(length > 0) || Math.Abs(direction[2]) / length < 1e-12)
                throw new ArgumentException("The direction must not be parallel to the profile plane.", nameof(direction));
            _direction = Scale(direction, 1 / length);
            Depth = depth > 0 && !double.IsInfinity(depth) ? depth : throw new ArgumentException("The depth must be positive and finite.", nameof(depth));
        }

        /// <summary>The profile.</summary>
        public Profile SweptArea { get; }

        /// <summary>Placement of the profile plane.</summary>
        public Affine Position { get; }

        /// <summary>A copy of the unit extrusion direction, in the coordinates of <see cref="Position"/>.</summary>
        public double[] Direction => (double[])_direction.Clone();

        /// <summary>Length along <see cref="Direction"/>.</summary>
        public double Depth { get; }

        /// <summary>Faces in the coordinates of the body, not yet turned outwards.</summary>
        internal LocalMesh FacetLocal() => SolidFaceting.Extrusion(SweptArea.Regions(), _direction, Depth, Position);

        private protected override MeshGeometry Facet() => SolidFaceting.ToMesh(FacetLocal(), Colour);

        private protected override BodyItem Recoloured(Colour colour) => new ExtrudedAreaSolid(SweptArea, Position, _direction, Depth, colour);

        private protected override BodyItem Transformed(Affine transform) =>
            ArcSegment.IsRigid(transform) ? new ExtrudedAreaSolid(SweptArea, transform.Compose(Position), _direction, Depth, Colour) : (BodyItem)ToMesh().Transform(transform);
    }
}
