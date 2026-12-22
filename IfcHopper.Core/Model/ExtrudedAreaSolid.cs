using System;
using System.Linq;
using IfcHopper.Core.Geometry;
using static IfcHopper.Core.Geometry.Vector3;

namespace IfcHopper.Core.Model
{
    /// <summary>A profile swept into a solid (IfcSweptAreaSolid): the base of extruded and revolved solids.</summary>
    /// <remarks>
    /// In a body, lengths are in metres and <see cref="Position"/> is in the coordinates of the body (world for elements and openings, type
    /// coordinates for element types). Solids are immutable; see <see cref="BodyItem"/>.
    /// </remarks>
    public abstract class SweptAreaSolid : BodyItem
    {
        private protected SweptAreaSolid(Profile sweptArea, Affine position, Colour colour) : base(colour)
        {
            SweptArea = CheckedArea(sweptArea, nameof(sweptArea));
            Position = CheckedPosition(position);
        }

        /// <summary>A moved copy that facets by moving <paramref name="source"/>'s mesh.</summary>
        private protected SweptAreaSolid(SweptAreaSolid source, Affine transform, Colour colour) : base(colour, source, transform)
        {
            SweptArea = source.SweptArea;
            Position = transform.Compose(source.Position);
        }

        /// <summary>The profile, in the XY plane of <see cref="Position"/>.</summary>
        public Profile SweptArea { get; }

        /// <summary>Placement of the profile plane: rigid (unit, perpendicular axes, not mirrored).</summary>
        public Affine Position { get; }

        private protected static Profile CheckedArea(Profile profile, string parameter)
        {
            if (profile == null) throw new ArgumentNullException(parameter);
            // IFC 4.3 IfcSweptAreaSolid.SweptAreaType: the swept area is of ProfileType AREA.
            if (profile.IsCurve) throw new ArgumentException("A solid sweeps an area profile, not a curve.", parameter);
            return profile;
        }

        private static Affine CheckedPosition(Affine position)
        {
            if (position == null) throw new ArgumentNullException(nameof(position));
            if (!ArcSegment.IsRigid(position)) throw new ArgumentException("The position needs unit, perpendicular axes and must not mirror.", nameof(position));
            return position;
        }

        /// <summary>
        /// IFC 4.3 IfcTaperedSweptAreaProfiles: the end profile of a tapered solid is a derived profile of the start profile itself, or, for a
        /// parameterised start profile, another profile of the same type. Faceting also needs both outlines to have the same points.
        /// </summary>
        private protected static Profile CheckedEndArea(Profile start, Profile end)
        {
            CheckedArea(end, "endSweptArea");
            var valid = end is DerivedProfile derived ? ReferenceEquals(derived.Parent, start)
                : start is ParameterizedProfile && start.GetType() == end.GetType();
            if (!valid)
                throw new ArgumentException("The end profile must be a derived profile of the start profile, or a parameterised profile of the same type.", "endSweptArea");
            if (!TaperedFaceting.SameStructure(start.Regions(), end.Regions()))
                throw new ArgumentException("The start and end profiles must round the same corners, so their outlines match point for point.", "endSweptArea");
            return end;
        }

        /// <summary>Faces in the coordinates of the body, not yet turned outwards.</summary>
        internal abstract LocalMesh FacetLocal();

        private protected override MeshGeometry Facet() => SolidFaceting.ToMesh(FacetLocal(), Colour);



        /// <summary>A placement with its origin scaled (a length) and its axes kept.</summary>
        private protected static Affine ScaledPosition(Affine position, double factor) =>
            new Affine(Scale(position.Origin, factor), position.X, position.Y, position.Z);

        private protected static double[] CheckedVector(double[] vector, string parameter)
        {
            if (vector == null || vector.Length != 3 || vector.Any(c => double.IsNaN(c) || double.IsInfinity(c)))
                throw new ArgumentException("Vectors need 3 finite coordinates.", parameter);
            return (double[])vector.Clone();
        }
    }

    /// <summary>A profile swept along a straight direction (IfcExtrudedAreaSolid).</summary>
    public class ExtrudedAreaSolid : SweptAreaSolid
    {
        private readonly double[] _direction;

        /// <summary>Creates an extrusion.</summary>
        /// <param name="sweptArea">The profile, in the XY plane of <paramref name="position"/>; an area, not a curve.</param>
        /// <param name="position">Placement of the profile plane: rigid (unit, perpendicular axes, not mirrored).</param>
        /// <param name="direction">Extrusion direction in the coordinates of <paramref name="position"/>; not parallel to the profile plane. Normalised.</param>
        /// <param name="depth">Length of the extrusion along <paramref name="direction"/>; positive.</param>
        /// <param name="colour">Surface colour, or null.</param>
        /// <exception cref="ArgumentException">A value is out of range.</exception>
        public ExtrudedAreaSolid(Profile sweptArea, Affine position, double[] direction, double depth, Colour colour = null) : base(sweptArea, position, colour)
        {
            direction = CheckedVector(direction, nameof(direction));
            var length = Math.Sqrt(Dot(direction, direction));
            // IFC 4.3 IfcExtrudedAreaSolid.ValidExtrusionDirection: the direction is not in the profile plane.
            if (!(length > 0) || Math.Abs(direction[2]) / length < 1e-12)
                throw new ArgumentException("The direction must not be parallel to the profile plane.", nameof(direction));
            _direction = Scale(direction, 1 / length);
            Depth = depth > 0 && !double.IsInfinity(depth) ? depth : throw new ArgumentException("The depth must be positive and finite.", nameof(depth));
        }

        private protected ExtrudedAreaSolid(ExtrudedAreaSolid source, Affine transform, Colour colour) : base(source, transform, colour)
        {
            _direction = source._direction;
            Depth = source.Depth;
        }

        /// <summary>A copy of the unit extrusion direction, in the coordinates of <see cref="Position"/>.</summary>
        public double[] Direction => (double[])_direction.Clone();

        /// <summary>Length along <see cref="Direction"/>.</summary>
        public double Depth { get; }

        internal override LocalMesh FacetLocal() => SolidFaceting.Extrusion(SweptArea.Regions(), _direction, Depth, Position);

        internal override BodyItem Scaled(double factor) =>
            new ExtrudedAreaSolid(SweptArea.Scaled(factor), ScaledPosition(Position, factor), _direction, Depth * factor, Colour) { Source = Source };


        private protected override BodyItem Recoloured(Colour colour) => new ExtrudedAreaSolid(SweptArea, Position, _direction, Depth, colour) { Source = Source };

        private protected override BodyItem Transformed(Affine transform) =>
            ArcSegment.IsRigid(transform) ? new ExtrudedAreaSolid(this, transform, Colour) : (BodyItem)ToMesh().Transform(transform);

    }

    /// <summary>
    /// An extrusion whose profile changes from <see cref="SweptAreaSolid.SweptArea"/> at the start to <see cref="EndSweptArea"/> at the end
    /// (IfcExtrudedAreaSolidTapered, IFC4 and later): corresponding points of the two outlines are joined by straight lines.
    /// </summary>
    public sealed class ExtrudedAreaSolidTapered : ExtrudedAreaSolid
    {
        /// <summary>Creates a tapered extrusion.</summary>
        /// <param name="sweptArea">The start profile.</param>
        /// <param name="endSweptArea">
        /// The end profile, in the same plane coordinates, at the end of the extrusion: a <see cref="DerivedProfile"/> whose
        /// <see cref="DerivedProfile.Parent"/> is <paramref name="sweptArea"/> itself, or a parameterised profile of the same type as
        /// <paramref name="sweptArea"/> (IFC 4.3 IfcTaperedSweptAreaProfiles). Both outlines must have the same points, so the same corners rounded.
        /// </param>
        /// <param name="position">Placement of the profile plane.</param>
        /// <param name="direction">Extrusion direction in the coordinates of <paramref name="position"/>; not parallel to the profile plane.</param>
        /// <param name="depth">Length of the extrusion along <paramref name="direction"/>; positive.</param>
        /// <param name="colour">Surface colour, or null.</param>
        /// <exception cref="ArgumentException">A value is out of range or the profiles do not match.</exception>
        public ExtrudedAreaSolidTapered(Profile sweptArea, Profile endSweptArea, Affine position, double[] direction, double depth, Colour colour = null)
            : base(sweptArea, position, direction, depth, colour)
        {
            EndSweptArea = CheckedEndArea(sweptArea, endSweptArea);
        }

        private ExtrudedAreaSolidTapered(ExtrudedAreaSolidTapered source, Affine transform) : base(source, transform, source.Colour) =>
            EndSweptArea = source.EndSweptArea;

        /// <summary>The profile at the end of the extrusion.</summary>
        public Profile EndSweptArea { get; }

        internal override LocalMesh FacetLocal() =>
            TaperedFaceting.Extrusion(SweptArea.Regions(), EndSweptArea.Regions(), Scale(Direction, Depth), Position);

        internal override BodyItem Scaled(double factor)
        {
            var start = SweptArea.Scaled(factor);
            var end = EndSweptArea is DerivedProfile derived ? new DerivedProfile(start, ScaledPosition(derived.Operator, factor), derived.Name, derived.Label) : EndSweptArea.Scaled(factor);
            return new ExtrudedAreaSolidTapered(start, end, ScaledPosition(Position, factor), Direction, Depth * factor, Colour) { Source = Source };
        }


        private protected override BodyItem Recoloured(Colour colour) =>
            new ExtrudedAreaSolidTapered(SweptArea, EndSweptArea, Position, Direction, Depth, colour) { Source = Source };

        private protected override BodyItem Transformed(Affine transform) =>
            ArcSegment.IsRigid(transform) ? new ExtrudedAreaSolidTapered(this, transform) : (BodyItem)ToMesh().Transform(transform);
    }

    /// <summary>A profile revolved about an axis in its plane (IfcRevolvedAreaSolid).</summary>
    public class RevolvedAreaSolid : SweptAreaSolid
    {
        private readonly double[] _axisOrigin, _axisDirection;

        /// <summary>Creates a revolution.</summary>
        /// <param name="sweptArea">The profile, in the XY plane of <paramref name="position"/>; an area, not a curve.</param>
        /// <param name="position">Placement of the profile plane: rigid (unit, perpendicular axes, not mirrored).</param>
        /// <param name="axisOrigin">A point of the axis in the coordinates of <paramref name="position"/>, in the profile plane (Z = 0).</param>
        /// <param name="axisDirection">Direction of the axis, in the profile plane (Z = 0); normalised.</param>
        /// <param name="angle">Angle of revolution in radians, counterclockwise about the axis direction: above 0, at most 2π.</param>
        /// <param name="colour">Surface colour, or null.</param>
        /// <exception cref="ArgumentException">A value is out of range, or the profile crosses the axis.</exception>
        public RevolvedAreaSolid(Profile sweptArea, Affine position, double[] axisOrigin, double[] axisDirection, double angle, Colour colour = null)
            : base(sweptArea, position, colour)
        {
            _axisOrigin = CheckedVector(axisOrigin, nameof(axisOrigin));
            var direction = CheckedVector(axisDirection, nameof(axisDirection));
            var length = Math.Sqrt(Dot(direction, direction));
            // IFC 4.3 IfcRevolvedAreaSolid.AxisStartInXY and AxisDirectionInXY: the axis lies in the profile plane.
            if (Math.Abs(_axisOrigin[2]) > 1e-12 * (1 + Math.Abs(_axisOrigin[0]) + Math.Abs(_axisOrigin[1])))
                throw new ArgumentException("The axis must start in the profile plane (Z = 0).", nameof(axisOrigin));
            if (!(length > 0) || Math.Abs(direction[2]) / length > 1e-12) throw new ArgumentException("The axis must lie in the profile plane (Z = 0).", nameof(axisDirection));
            _axisOrigin[2] = 0;
            _axisDirection = new[] { direction[0] / length, direction[1] / length, 0 };
            Angle = angle > 0 && angle <= 2 * Math.PI + 1e-12 ? Math.Min(angle, 2 * Math.PI)
                : throw new ArgumentException("The angle must be above 0 and at most a full turn (2π).", nameof(angle));
            // IFC 4.3 IfcRevolvedAreaSolid (informal): the axis does not cross the profile.
            if (!OneSide(SweptArea.Regions())) throw new ArgumentException("The profile must lie on one side of the axis.", nameof(axisOrigin));
        }

        private protected RevolvedAreaSolid(RevolvedAreaSolid source, Affine transform, Colour colour) : base(source, transform, colour)
        {
            _axisOrigin = source._axisOrigin;
            _axisDirection = source._axisDirection;
            Angle = source.Angle;
        }

        /// <summary>A copy of the axis start point, in the coordinates of <see cref="SweptAreaSolid.Position"/> (Z = 0).</summary>
        public double[] AxisOrigin => (double[])_axisOrigin.Clone();

        /// <summary>A copy of the unit axis direction, in the coordinates of <see cref="SweptAreaSolid.Position"/> (Z = 0).</summary>
        public double[] AxisDirection => (double[])_axisDirection.Clone();

        /// <summary>Angle of revolution, in radians, counterclockwise about <see cref="AxisDirection"/>.</summary>
        public double Angle { get; }

        private protected bool OneSide(System.Collections.Generic.List<ProfileOutlines.Region> regions)
        {
            var points = regions.SelectMany(r => r.Outer).ToList();
            var sides = points.Select(Side).ToList();
            var size = points.Max(p => Math.Abs(Side(p))) + 1e-300;
            return sides.All(s => s >= -1e-9 * size) || sides.All(s => s <= 1e-9 * size);
        }

        /// <summary>Signed distance of a point from the axis in the profile plane (left of the direction positive).</summary>
        private protected double Side(double[] p) => _axisDirection[0] * (p[1] - _axisOrigin[1]) - _axisDirection[1] * (p[0] - _axisOrigin[0]);

        internal override LocalMesh FacetLocal() => TaperedFaceting.Revolution(SweptArea.Regions(), null, _axisOrigin, _axisDirection, Angle, Position);

        internal override BodyItem Scaled(double factor) =>
            new RevolvedAreaSolid(SweptArea.Scaled(factor), ScaledPosition(Position, factor), Scale(_axisOrigin, factor), _axisDirection, Angle, Colour) { Source = Source };


        private protected override BodyItem Recoloured(Colour colour) => new RevolvedAreaSolid(SweptArea, Position, _axisOrigin, _axisDirection, Angle, colour) { Source = Source };

        private protected override BodyItem Transformed(Affine transform) =>
            ArcSegment.IsRigid(transform) ? new RevolvedAreaSolid(this, transform, Colour) : (BodyItem)ToMesh().Transform(transform);
    }

    /// <summary>
    /// A revolution whose profile changes from <see cref="SweptAreaSolid.SweptArea"/> at the start to <see cref="EndSweptArea"/> at the end
    /// angle (IfcRevolvedAreaSolidTapered, IFC4 and later): corresponding points move linearly with the angle.
    /// </summary>
    public sealed class RevolvedAreaSolidTapered : RevolvedAreaSolid
    {
        /// <summary>Creates a tapered revolution.</summary>
        /// <param name="sweptArea">The start profile.</param>
        /// <param name="endSweptArea">The end profile, as for <see cref="ExtrudedAreaSolidTapered"/>; it lies on the same side of the axis.</param>
        /// <param name="position">Placement of the profile plane.</param>
        /// <param name="axisOrigin">A point of the axis in the profile plane.</param>
        /// <param name="axisDirection">Direction of the axis, in the profile plane.</param>
        /// <param name="angle">Angle of revolution in radians: above 0, at most 2π.</param>
        /// <param name="colour">Surface colour, or null.</param>
        /// <exception cref="ArgumentException">A value is out of range or the profiles do not match.</exception>
        public RevolvedAreaSolidTapered(Profile sweptArea, Profile endSweptArea, Affine position, double[] axisOrigin, double[] axisDirection, double angle, Colour colour = null)
            : base(sweptArea, position, axisOrigin, axisDirection, angle, colour)
        {
            EndSweptArea = CheckedEndArea(sweptArea, endSweptArea);
            if (!OneSide(SweptArea.Regions().Concat(EndSweptArea.Regions()).ToList()))
                throw new ArgumentException("Both profiles must lie on the same side of the axis.", nameof(endSweptArea));
        }

        private RevolvedAreaSolidTapered(RevolvedAreaSolidTapered source, Affine transform) : base(source, transform, source.Colour) =>
            EndSweptArea = source.EndSweptArea;

        /// <summary>The profile at the end angle.</summary>
        public Profile EndSweptArea { get; }

        internal override LocalMesh FacetLocal() =>
            TaperedFaceting.Revolution(SweptArea.Regions(), EndSweptArea.Regions(), AxisOrigin, AxisDirection, Angle, Position);

        internal override BodyItem Scaled(double factor)
        {
            var start = SweptArea.Scaled(factor);
            var end = EndSweptArea is DerivedProfile derived
                ? new DerivedProfile(start, ScaledPosition(derived.Operator, factor), derived.Name, derived.Label) : EndSweptArea.Scaled(factor);
            return new RevolvedAreaSolidTapered(start, end, ScaledPosition(Position, factor), Scale(AxisOrigin, factor), AxisDirection, Angle, Colour) { Source = Source };
        }


        private protected override BodyItem Recoloured(Colour colour) =>
            new RevolvedAreaSolidTapered(SweptArea, EndSweptArea, Position, AxisOrigin, AxisDirection, Angle, colour) { Source = Source };

        private protected override BodyItem Transformed(Affine transform) =>
            ArcSegment.IsRigid(transform) ? new RevolvedAreaSolidTapered(this, transform) : (BodyItem)ToMesh().Transform(transform);
    }
}
