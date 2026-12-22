using System;
using System.Collections.Generic;
using System.Linq;
using IfcHopper.Core.Geometry;
using static IfcHopper.Core.Geometry.Vector3;

namespace IfcHopper.Core.Model
{
    /// <summary>
    /// A profile swept along a directrix curve (IfcDirectrixCurveSweptAreaSolid in IFC 4.3; IfcFixedReferenceSweptAreaSolid and
    /// IfcSurfaceCurveSweptAreaSolid in IFC4): the profile's origin follows the directrix, its normal along the tangent; the subclasses say
    /// where its X axis points. The whole directrix is swept (IFC's StartParam and EndParam are not used).
    /// </summary>
    /// <remarks>
    /// The directrix and the values of the subclasses are in the coordinates of <see cref="SweptAreaSolid.Position"/>. At a corner of the
    /// directrix the profile is mitred: its section lies in the plane halving the corner. Uncapped, the ends are left open; IFC has no surface
    /// for such a sweep, so it is written as an open faceted mesh.
    /// </remarks>
    public abstract class DirectrixSweptAreaSolid : SweptAreaSolid
    {
        private protected DirectrixSweptAreaSolid(Profile sweptArea, Affine position, CompositeCurve directrix, Colour colour, bool capped)
            : base(sweptArea, position, colour, capped)
        {
            Directrix = directrix ?? throw new ArgumentNullException(nameof(directrix));
            Stations = SweepFaceting.Stations(directrix, out var closed);
            IsClosed = closed;
            if (Stations.Count < 2) throw new ArgumentException("The directrix has no length.", nameof(directrix));
            if (Stations.Any(s => Dot(s.In, s.Out) < SweepFaceting.SharpestTurn))
                throw new ArgumentException("The directrix turns back on itself: a profile cannot be swept round such a corner.", nameof(directrix));
        }

        private protected DirectrixSweptAreaSolid(DirectrixSweptAreaSolid source, Affine transform, Colour colour) : base(source, transform, colour)
        {
            Directrix = source.Directrix;
            Stations = source.Stations;
            IsClosed = source.IsClosed;
        }

        /// <summary>The curve the profile's origin follows, in the coordinates of <see cref="SweptAreaSolid.Position"/>.</summary>
        public CompositeCurve Directrix { get; }

        /// <summary>Whether the directrix ends where it starts: the sweep is then a ring, without ends.</summary>
        public bool IsClosed { get; }

        private protected IReadOnlyList<SweepFaceting.Station> Stations { get; }

        /// <summary>The X axis of the profile at a point of the directrix where the profile's normal is <paramref name="tangent"/>: a unit vector across it.</summary>
        private protected abstract double[] XAxisAt(double[] point, double[] tangent);

        internal override LocalMesh FacetLocal() =>
            SweepFaceting.Sweep(SweptArea.Regions(), SweptArea.Lines(), Stations, Stations.Select(s => XAxisAt(s.Point, s.Tangent)).ToList(), IsClosed, Capped, Position);

        /// <summary>The X axis of the profile at the start of the directrix, in the coordinates of <see cref="SweptAreaSolid.Position"/>.</summary>
        public double[] StartXAxis => XAxisAt(Stations[0].Point, StartTangent);

        /// <summary>
        /// The X axis of the profile at a point of the directrix where its normal is <paramref name="tangent"/>: a unit vector across the
        /// tangent; the Y axis is the tangent × X. Point and tangent in the coordinates of <see cref="SweptAreaSolid.Position"/>, metres.
        /// </summary>
        /// <exception cref="ArgumentException">A vector does not have 3 finite coordinates, or the tangent has no length.</exception>
        public double[] ProfileXAxis(double[] point, double[] tangent)
        {
            var p = CheckedVector(point, nameof(point));
            var t = CheckedVector(tangent, nameof(tangent));
            if (!(Dot(t, t) > 0)) throw new ArgumentException("The tangent has no length.", nameof(tangent));
            return XAxisAt(p, Normalize(t));
        }

        /// <summary>The unit tangent at the start of the directrix (the direction it leaves the start in), in the coordinates of <see cref="SweptAreaSolid.Position"/>.</summary>
        public double[] StartTangent => (double[])Stations[0].Out.Clone();

        /// <summary>The directrix's stations, for checks in the constructors of the subclasses.</summary>
        private protected IEnumerable<(double[] Point, double[] Tangent)> Samples() => Stations.Select(s => (s.Point, s.Tangent));

        /// <summary>The point, tangent and profile X axis at each station of the directrix, in the coordinates of <see cref="SweptAreaSolid.Position"/>.</summary>
        internal IEnumerable<(double[] Point, double[] Tangent, double[] XAxis)> Frames() => Stations.Select(s => (s.Point, s.Tangent, XAxisAt(s.Point, s.Tangent)));
    }

    /// <summary>
    /// A profile swept along a directrix with its X axis towards a fixed direction (IfcFixedReferenceSweptAreaSolid, IFC4 and later): at
    /// each point the X axis is <see cref="FixedReference"/> projected across the tangent.
    /// </summary>
    public sealed class FixedReferenceSweptAreaSolid : DirectrixSweptAreaSolid
    {
        private readonly double[] _reference;

        /// <summary>Creates a fixed reference sweep.</summary>
        /// <param name="sweptArea">The profile, in its XY plane; an area, or with <paramref name="capped"/> false also an open curve.</param>
        /// <param name="position">Placement of the directrix and reference: rigid (unit, perpendicular axes, not mirrored).</param>
        /// <param name="directrix">The curve the profile's origin follows, in the coordinates of <paramref name="position"/>, metres.</param>
        /// <param name="fixedReference">The direction the profile's X axis points towards, in the coordinates of <paramref name="position"/>; normalised.</param>
        /// <param name="colour">Surface colour, or null.</param>
        /// <param name="capped">False to leave the ends open (a surface, written as an open faceted mesh).</param>
        /// <exception cref="ArgumentException">
        /// A value is out of range: the directrix has no length or turns back on itself, or the reference is parallel to the directrix somewhere.
        /// </exception>
        public FixedReferenceSweptAreaSolid(Profile sweptArea, Affine position, CompositeCurve directrix, double[] fixedReference, Colour colour = null, bool capped = true)
            : base(sweptArea, position, directrix, colour, capped)
        {
            var reference = CheckedVector(fixedReference, nameof(fixedReference));
            var length = Math.Sqrt(Dot(reference, reference));
            if (!(length > 0)) throw new ArgumentException("The fixed reference must not be a zero vector.", nameof(fixedReference));
            _reference = Scale(reference, 1 / length);
            // The X axis is the reference projected across the tangent: undefined where they are parallel.
            if (Samples().Any(s => Across(_reference, s.Tangent) < 1e-6))
                throw new ArgumentException("The fixed reference must not be parallel to the directrix anywhere along it.", nameof(fixedReference));
        }

        private FixedReferenceSweptAreaSolid(FixedReferenceSweptAreaSolid source, Affine transform, Colour colour) : base(source, transform, colour) =>
            _reference = source._reference;

        /// <summary>A copy of the unit fixed reference, in the coordinates of <see cref="SweptAreaSolid.Position"/>.</summary>
        public double[] FixedReference => (double[])_reference.Clone();

        private static double Across(double[] v, double[] t)
        {
            var c = Cross(v, t);
            return Math.Sqrt(Dot(c, c));
        }

        private protected override double[] XAxisAt(double[] point, double[] tangent) => Normalize(Subtract(_reference, Scale(tangent, Dot(_reference, tangent))));

        internal override BodyItem Scaled(double factor) =>
            new FixedReferenceSweptAreaSolid(SweptArea.Scaled(factor), ScaledPosition(Position, factor), Directrix.Transform(Affine.Scaling(factor)), _reference, Colour, Capped) { Source = Source };

        private protected override BodyItem Recoloured(Colour colour) => new FixedReferenceSweptAreaSolid(this, Affine.Identity, colour) { Source = Source };

        private protected override SweptAreaSolid Recapped(bool capped) => new FixedReferenceSweptAreaSolid(SweptArea, Position, Directrix, _reference, Colour, capped);

        private protected override BodyItem Transformed(Affine transform) =>
            ArcSegment.IsRigid(transform) ? new FixedReferenceSweptAreaSolid(this, transform, Colour) : (BodyItem)ToMesh().Transform(transform);
    }

    /// <summary>
    /// A profile swept along a directrix that lies on a reference surface (IfcSurfaceCurveSweptAreaSolid): at each point the profile's X
    /// axis is the surface normal. Reference surfaces are planes, cylinders, spheres and tori (IFC2X3 has only planes).
    /// </summary>
    public sealed class SurfaceCurveSweptAreaSolid : DirectrixSweptAreaSolid
    {
        /// <summary>How far the directrix may lie from the reference surface, in metres (0.1 mm), besides a relative 1e-9 of its size.</summary>
        public const double SurfaceTolerance = 1e-4;

        /// <summary>Creates a surface curve sweep.</summary>
        /// <param name="sweptArea">The profile, in its XY plane; an area, or with <paramref name="capped"/> false also an open curve.</param>
        /// <param name="position">Placement of the directrix and surface: rigid (unit, perpendicular axes, not mirrored).</param>
        /// <param name="directrix">The curve the profile's origin follows, on <paramref name="referenceSurface"/>, in the coordinates of <paramref name="position"/>, metres.</param>
        /// <param name="referenceSurface">The surface whose normal gives the profile's X axis, in the coordinates of <paramref name="position"/>.</param>
        /// <param name="colour">Surface colour, or null.</param>
        /// <param name="capped">False to leave the ends open (a surface, written as an open faceted mesh).</param>
        /// <exception cref="ArgumentException">
        /// A value is out of range: the directrix has no length, turns back on itself, or leaves the surface (by more than
        /// <see cref="SurfaceTolerance"/>), or runs along the surface normal.
        /// </exception>
        public SurfaceCurveSweptAreaSolid(Profile sweptArea, Affine position, CompositeCurve directrix, ElementarySurface referenceSurface, Colour colour = null, bool capped = true)
            : base(sweptArea, position, directrix, colour, capped)
        {
            ReferenceSurface = referenceSurface ?? throw new ArgumentNullException(nameof(referenceSurface));
            var size = Samples().Max(s => Math.Max(Math.Abs(s.Point[0]), Math.Max(Math.Abs(s.Point[1]), Math.Abs(s.Point[2]))));
            if (Samples().Any(s => Distance(referenceSurface, s.Point) > SurfaceTolerance + 1e-9 * size))
                throw new ArgumentException("The directrix must lie on the reference surface.", nameof(directrix));
            if (Samples().Any(s => Math.Abs(Dot(referenceSurface.NormalAt(s.Point), s.Tangent)) > 1 - 1e-6))
                throw new ArgumentException("The directrix must not run along the surface normal.", nameof(directrix));
        }

        private SurfaceCurveSweptAreaSolid(SurfaceCurveSweptAreaSolid source, Affine transform, Colour colour) : base(source, transform, colour) =>
            ReferenceSurface = source.ReferenceSurface;

        /// <summary>The surface the directrix lies on, in the coordinates of <see cref="SweptAreaSolid.Position"/>.</summary>
        public ElementarySurface ReferenceSurface { get; }

        /// <summary>The distance of a point from an elementary surface.</summary>
        internal static double Distance(ElementarySurface surface, double[] point)
        {
            var d = Subtract(point, surface.Position.Origin);
            var z = surface.Position.Z;
            var along = Dot(d, z);
            var radial = Math.Sqrt(Math.Max(0, Dot(d, d) - along * along));
            switch (surface.Kind)
            {
                case ElementarySurfaceKind.Plane: return Math.Abs(along);
                case ElementarySurfaceKind.Cylinder: return Math.Abs(radial - surface.Radius);
                case ElementarySurfaceKind.Sphere: return Math.Abs(Math.Sqrt(Dot(d, d)) - surface.Radius);
                default:
                    var tube = radial - surface.Radius;
                    return Math.Abs(Math.Sqrt(tube * tube + along * along) - surface.MinorRadius);
            }
        }

        private protected override double[] XAxisAt(double[] point, double[] tangent)
        {
            // The normal is across the tangent of a curve on the surface; at a mitre, or for a curve a little off the surface, it is projected.
            var n = ReferenceSurface.NormalAt(point);
            return Normalize(Subtract(n, Scale(tangent, Dot(n, tangent))));
        }

        internal override BodyItem Scaled(double factor) =>
            new SurfaceCurveSweptAreaSolid(SweptArea.Scaled(factor), ScaledPosition(Position, factor), Directrix.Transform(Affine.Scaling(factor)),
                (ElementarySurface)ReferenceSurface.Transform(Affine.Scaling(factor), factor), Colour, Capped) { Source = Source };

        private protected override BodyItem Recoloured(Colour colour) => new SurfaceCurveSweptAreaSolid(this, Affine.Identity, colour) { Source = Source };

        private protected override SweptAreaSolid Recapped(bool capped) => new SurfaceCurveSweptAreaSolid(SweptArea, Position, Directrix, ReferenceSurface, Colour, capped);

        private protected override BodyItem Transformed(Affine transform) =>
            ArcSegment.IsRigid(transform) ? new SurfaceCurveSweptAreaSolid(this, transform, Colour) : (BodyItem)ToMesh().Transform(transform);
    }
}
