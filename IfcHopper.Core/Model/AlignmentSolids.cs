using System;
using System.Collections.Generic;
using System.Linq;
using IfcHopper.Core.Geometry;

namespace IfcHopper.Core.Model
{
    /// <summary>
    /// Base of the solids along the line of an alignment: <see cref="SectionedSolidHorizontal"/> and <see cref="AlignmentSweptAreaSolid"/>. Their
    /// sections lie across the tangent of the line in 3D (or, for <see cref="VerticalSections"/>, in vertical planes across its horizontal
    /// tangent), the profile's X axis to the left and its Y axis up, tilted with the cant when <see cref="FollowsCant"/> is set; distances are
    /// measured along the horizontal curve, as for <see cref="LinearPlacement"/>.
    /// </summary>
    /// <remarks>
    /// Like linear placements, they refer to the alignment by its GlobalId, which must be in the model they are written with. They are in
    /// world coordinates, metres. IFC4X3 places the curve of the alignment in the coordinates of the element, so they are written as such only for
    /// an element placed where its alignment is; otherwise, and in IFC4 and IFC2X3, which have no alignments, they are written faceted with a
    /// warning. Moving one by anything but the identity gives its mesh, since it would leave the alignment.
    /// </remarks>
    public abstract class AlignmentSolid : BodyItem
    {
        /// <summary>Largest distance in metres between the faceted and the true line.</summary>
        private const double ChordTolerance = 0.005;

        private readonly Lazy<Alignment> _alignment;

        private protected AlignmentSolid(Alignment alignment, bool followCant, bool capped, Colour colour, bool verticalSections = false) : base(colour)
        {
            if (alignment == null) throw new ArgumentNullException(nameof(alignment));
            var path = alignment.Path ?? throw new ArgumentException(
                $"Alignment '{alignment.Name}' has no line to sweep along. {string.Join(" ", alignment.PathWarnings)}", nameof(alignment));
            if (path.IsOffset) throw new ArgumentException($"Alignment '{alignment.Name}' is an offset alignment: sweep along the alignment it follows instead.", nameof(alignment));
            // IfcSectionedSolid.DirectrixIs3D; a derived reference sweep follows the line in 3D too.
            if (alignment.Vertical == null) throw new ArgumentException($"Alignment '{alignment.Name}' has no vertical layout: IFC sweeps solids along the line in 3D.", nameof(alignment));
            AlignmentId = alignment.GlobalId;
            _alignment = new Lazy<Alignment>(() => alignment);
            FollowsCant = followCant && path.HasCant;
            Capped = capped;
            VerticalSections = verticalSections;
        }

        /// <summary>For the reader: the alignment is loaded on first access.</summary>
        private protected AlignmentSolid(string alignmentId, Func<Alignment> alignment, bool followCant, bool capped, Colour colour, bool verticalSections = false) : base(colour)
        {
            AlignmentId = alignmentId;
            _alignment = new Lazy<Alignment>(alignment ?? throw new ArgumentNullException(nameof(alignment)));
            FollowsCant = followCant;
            Capped = capped;
            VerticalSections = verticalSections;
        }

        /// <summary>GlobalId of the alignment, by which it is found in the model on write.</summary>
        public string AlignmentId { get; }

        /// <summary>The alignment.</summary>
        /// <remarks>Loaded on first access for solids read from a file.</remarks>
        public Alignment Alignment => _alignment.Value;

        /// <summary>
        /// True when the sections follow the line with cant: raised with the track centre and tilted (the IfcSegmentedReferenceCurve); false for
        /// the line without cant (the IfcGradientCurve). Always false for alignments without cant.
        /// </summary>
        public bool FollowsCant { get; }

        /// <summary>True (the default) for a solid; false leaves the ends open, a surface, written as an open faceted mesh (IFC has no such surfaces).</summary>
        public bool Capped { get; }

        /// <summary>
        /// False (the default): the sections lie across the tangent of the line in 3D, tilted back by the gradient, as IFC 4.3 places them on
        /// positions without axes and along a derived reference sweep. True: they lie in vertical planes across the horizontal tangent, written
        /// with explicit axes on each position; only sectioned solids have it.
        /// </summary>
        public bool VerticalSections { get; }

        /// <summary>The distances along, and lateral and vertical offsets, of the sections, and their regions, for faceting.</summary>
        private protected abstract (IReadOnlyList<(double Distance, double Lateral, double Vertical)> Positions, IReadOnlyList<List<ProfileOutlines.Region>> Sections) Faceting();

        private protected override MeshGeometry Facet()
        {
            var path = Alignment?.Path ?? throw new InvalidOperationException($"The line of alignment '{Alignment?.Name}' cannot be evaluated.");
            var (positions, sections) = Faceting();
            return SolidFaceting.ToMesh(path.Sectioned(positions, sections, FollowsCant, Capped, ChordTolerance, !VerticalSections), Colour);
        }

        /// <summary>The same solid on another object of the alignment, e.g. a moved copy of it.</summary>
        internal abstract AlignmentSolid On(Func<Alignment> alignment);

        /// <summary>Scaling would leave the alignment: the scaled mesh.</summary>
        internal override BodyItem Scaled(double factor) => factor == 1 ? this : ToMesh().Scaled(factor);

        /// <summary>A transform other than the identity would leave the alignment: the moved mesh.</summary>
        private protected override BodyItem Transformed(Affine transform) => IsIdentity(transform) ? this : ToMesh().Transform(transform);

        private static bool IsIdentity(Affine t) =>
            new[] { (t.Origin, Affine.Identity.Origin), (t.X, Affine.Identity.X), (t.Y, Affine.Identity.Y), (t.Z, Affine.Identity.Z) }
                .All(p => Vector3.Distance(p.Item1, p.Item2) <= 1e-12);

        /// <summary>Checks that a distance lies on the line of the alignment.</summary>
        private protected static double OnLine(Alignment alignment, double distance, string parameter)
        {
            var length = alignment.Path.Length;
            if (double.IsNaN(distance) || distance < -1e-9 || distance > length + 1e-9)
                throw new ArgumentException($"Distances along must lie on the line of alignment '{alignment.Name}', from 0 to {length:0.###} m.", parameter);
            return distance;
        }

        private protected static double Finite(double value, string parameter) =>
            double.IsNaN(value) || double.IsInfinity(value) ? throw new ArgumentException("Offsets must be finite.", parameter) : value;

        private protected static Profile Area(Profile profile, string parameter)
        {
            if (profile == null) throw new ArgumentNullException(parameter);
            // IfcSweptAreaSolid.SweptAreaType and, for sectioned solids, a solid needs areas too.
            if (profile.IsCurve) throw new ArgumentException("The profiles of a solid along an alignment must be areas, not curves.", parameter);
            return profile;
        }
    }

    /// <summary>A cross section of a <see cref="SectionedSolidHorizontal"/> and its position along the alignment, in metres. Immutable.</summary>
    public sealed class AlignmentCrossSection
    {
        /// <summary>Creates a cross section.</summary>
        /// <param name="profile">The section, an area; its X axis points to the left of the line, its Y axis up.</param>
        /// <param name="distanceAlong">Distance along the horizontal curve of the alignment.</param>
        /// <param name="offsetLateral">Horizontal offset of the profile's origin, positive to the left.</param>
        /// <param name="offsetVertical">Offset of the profile's origin perpendicular to the line in its vertical plane, positive upwards.</param>
        /// <exception cref="ArgumentNullException"><paramref name="profile"/> is null.</exception>
        /// <exception cref="ArgumentException">A value is not finite.</exception>
        public AlignmentCrossSection(Profile profile, double distanceAlong, double offsetLateral = 0, double offsetVertical = 0)
        {
            Profile = profile ?? throw new ArgumentNullException(nameof(profile));
            foreach (var value in new[] { distanceAlong, offsetLateral, offsetVertical })
                if (double.IsNaN(value) || double.IsInfinity(value)) throw new ArgumentException("Distance and offsets must be finite.");
            DistanceAlong = distanceAlong;
            OffsetLateral = offsetLateral;
            OffsetVertical = offsetVertical;
        }

        /// <summary>The section.</summary>
        public Profile Profile { get; }

        /// <summary>Distance along the horizontal curve of the alignment.</summary>
        public double DistanceAlong { get; }

        /// <summary>Horizontal offset, positive to the left.</summary>
        public double OffsetLateral { get; }

        /// <summary>Offset perpendicular to the line in its vertical plane, positive upwards.</summary>
        public double OffsetVertical { get; }
    }

    /// <summary>
    /// Cross sections along an alignment, interpolated linearly point by point between consecutive sections (IfcSectionedSolidHorizontal, IFC4X3).
    /// </summary>
    public sealed class SectionedSolidHorizontal : AlignmentSolid
    {
        /// <summary>Creates a sectioned solid.</summary>
        /// <param name="alignment">The alignment, with a vertical layout; not an offset alignment.</param>
        /// <param name="crossSections">At least two sections at increasing distances along, on the line; profiles of one class, with the same number of loops and points.</param>
        /// <param name="followCant">See <see cref="AlignmentSolid.FollowsCant"/>.</param>
        /// <param name="colour">Surface colour, or null.</param>
        /// <param name="capped">See <see cref="AlignmentSolid.Capped"/>.</param>
        /// <param name="verticalSections">See <see cref="AlignmentSolid.VerticalSections"/>.</param>
        /// <exception cref="ArgumentNullException">The alignment, the sections or a profile is null.</exception>
        /// <exception cref="ArgumentException">The alignment has no line in 3D, or the sections break a rule above.</exception>
        public SectionedSolidHorizontal(Alignment alignment, IEnumerable<AlignmentCrossSection> crossSections, bool followCant = false, Colour colour = null, bool capped = true,
            bool verticalSections = false)
            : base(alignment, followCant, capped, colour, verticalSections)
        {
            CrossSections = (crossSections ?? throw new ArgumentNullException(nameof(crossSections))).ToList();
            Check(alignment);
        }

        private SectionedSolidHorizontal(string alignmentId, Func<Alignment> alignment, IReadOnlyList<AlignmentCrossSection> crossSections, bool followCant, bool capped, Colour colour,
            bool verticalSections)
            : base(alignmentId, alignment, followCant, capped, colour, verticalSections)
        {
            CrossSections = crossSections;
        }

        /// <summary>For the reader: the alignment is loaded on first access; the sections are checked as for the public constructor, but on the line only when it is loaded.</summary>
        internal static SectionedSolidHorizontal Read(string alignmentId, Func<Alignment> alignment, IReadOnlyList<AlignmentCrossSection> crossSections, bool followCant, Colour colour,
            bool verticalSections = false)
        {
            var solid = new SectionedSolidHorizontal(alignmentId, alignment, crossSections, followCant, true, colour, verticalSections);
            solid.Check(null);
            return solid;
        }

        /// <summary>The sections, in order along the line.</summary>
        public IReadOnlyList<AlignmentCrossSection> CrossSections { get; }

        private void Check(Alignment alignment)
        {
            if (CrossSections.Count < 2) throw new ArgumentException("A sectioned solid needs at least two cross sections.", "crossSections");
            if (CrossSections.Any(c => c == null)) throw new ArgumentNullException("crossSections", "A cross section is null.");
            for (int i = 0; i < CrossSections.Count; i++)
            {
                Area(CrossSections[i].Profile, "crossSections");
                if (alignment != null) OnLine(alignment, CrossSections[i].DistanceAlong, "crossSections");
                if (i > 0 && !(CrossSections[i].DistanceAlong > CrossSections[i - 1].DistanceAlong))
                    throw new ArgumentException("The cross sections must be at increasing distances along the alignment.", "crossSections");
            }
            // IfcSectionedSolid.SectionsSameType and ConsistentProfileTypes; Core interpolates point by point, so the loops must match as well.
            if (CrossSections.Any(c => c.Profile.GetType() != CrossSections[0].Profile.GetType()))
                throw new ArgumentException("The cross sections must be profiles of one type.", "crossSections");
            var first = CrossSections[0].Profile.Regions();
            if (CrossSections.Any(c => !SolidFaceting.SameStructure(c.Profile.Regions(), first)))
                throw new ArgumentException("The cross sections must have the same number of loops and points, so that they can be interpolated: use profiles of one type with the same rounded corners.", "crossSections");
        }

        private protected override (IReadOnlyList<(double Distance, double Lateral, double Vertical)> Positions, IReadOnlyList<List<ProfileOutlines.Region>> Sections) Faceting() =>
            (CrossSections.Select(c => (c.DistanceAlong, c.OffsetLateral, c.OffsetVertical)).ToList(), CrossSections.Select(c => c.Profile.Regions()).ToList());

        /// <summary>The same sections, ends open or closed.</summary>
        public SectionedSolidHorizontal WithCapped(bool capped) =>
            capped == Capped ? this : new SectionedSolidHorizontal(AlignmentId, () => Alignment, CrossSections, FollowsCant, capped, Colour, VerticalSections) { Source = Source };

        internal override AlignmentSolid On(Func<Alignment> alignment) =>
            new SectionedSolidHorizontal(AlignmentId, alignment, CrossSections, FollowsCant, Capped, Colour, VerticalSections) { Source = Source };

        private protected override BodyItem Recoloured(Colour colour) =>
            new SectionedSolidHorizontal(AlignmentId, () => Alignment, CrossSections, FollowsCant, Capped, colour, VerticalSections) { Source = Source };
    }

    /// <summary>
    /// A profile swept along the line of an alignment, between two distances along (IfcDirectrixDerivedReferenceSweptAreaSolid, IFC4X3): the same
    /// as a <see cref="SectionedSolidHorizontal"/> with that profile at both ends. The profile lies across the tangent of the line in 3D, as for
    /// every swept area solid along a directrix.
    /// </summary>
    public sealed class AlignmentSweptAreaSolid : AlignmentSolid
    {
        /// <summary>Creates a sweep along an alignment.</summary>
        /// <param name="profile">The swept area; its X axis points to the left of the line, its Y axis up.</param>
        /// <param name="alignment">The alignment, with a vertical layout; not an offset alignment.</param>
        /// <param name="startDistance">Distance along where the sweep starts; null for the start of the line.</param>
        /// <param name="endDistance">Distance along where it ends, after the start; null for the end of the line.</param>
        /// <param name="followCant">See <see cref="AlignmentSolid.FollowsCant"/>.</param>
        /// <param name="colour">Surface colour, or null.</param>
        /// <param name="capped">See <see cref="AlignmentSolid.Capped"/>.</param>
        /// <exception cref="ArgumentNullException">The profile or the alignment is null.</exception>
        /// <exception cref="ArgumentException">The profile is a curve, the alignment has no line in 3D, or the distances are not on the line in order.</exception>
        public AlignmentSweptAreaSolid(Profile profile, Alignment alignment, double? startDistance = null, double? endDistance = null, bool followCant = false,
            Colour colour = null, bool capped = true)
            : base(alignment, followCant, capped, colour)
        {
            SweptArea = Area(profile, nameof(profile));
            StartDistance = startDistance is double start ? OnLine(alignment, start, nameof(startDistance)) : (double?)null;
            EndDistance = endDistance is double end ? OnLine(alignment, end, nameof(endDistance)) : (double?)null;
            if (!((EndDistance ?? alignment.Path.Length) > (StartDistance ?? 0)))
                throw new ArgumentException("The end of the sweep must lie after its start.", nameof(endDistance));
        }

        private AlignmentSweptAreaSolid(Profile profile, string alignmentId, Func<Alignment> alignment, double? start, double? end, bool followCant, bool capped, Colour colour)
            : base(alignmentId, alignment, followCant, capped, colour)
        {
            SweptArea = profile;
            StartDistance = start;
            EndDistance = end;
        }

        /// <summary>For the reader: the alignment is loaded on first access.</summary>
        internal static AlignmentSweptAreaSolid Read(Profile profile, string alignmentId, Func<Alignment> alignment, double? start, double? end, bool followCant, Colour colour)
        {
            if (start is double s && end is double e && !(e > s)) throw new ArgumentException("The end of the sweep must lie after its start.");
            return new AlignmentSweptAreaSolid(Area(profile, nameof(profile)), alignmentId, alignment, start, end, followCant, true, colour);
        }

        /// <summary>The swept area.</summary>
        public Profile SweptArea { get; }

        /// <summary>Distance along where the sweep starts; null for the start of the line.</summary>
        public double? StartDistance { get; }

        /// <summary>Distance along where the sweep ends; null for the end of the line.</summary>
        public double? EndDistance { get; }

        private protected override (IReadOnlyList<(double Distance, double Lateral, double Vertical)> Positions, IReadOnlyList<List<ProfileOutlines.Region>> Sections) Faceting()
        {
            var regions = SweptArea.Regions();
            var end = EndDistance ?? Alignment.Path.Length;
            return (new[] { (StartDistance ?? 0, 0.0, 0.0), (end, 0.0, 0.0) }, new[] { regions, regions });
        }

        /// <summary>The same sweep, ends open or closed.</summary>
        public AlignmentSweptAreaSolid WithCapped(bool capped) =>
            capped == Capped ? this : new AlignmentSweptAreaSolid(SweptArea, AlignmentId, () => Alignment, StartDistance, EndDistance, FollowsCant, capped, Colour) { Source = Source };

        internal override AlignmentSolid On(Func<Alignment> alignment) =>
            new AlignmentSweptAreaSolid(SweptArea, AlignmentId, alignment, StartDistance, EndDistance, FollowsCant, Capped, Colour) { Source = Source };

        private protected override BodyItem Recoloured(Colour colour) =>
            new AlignmentSweptAreaSolid(SweptArea, AlignmentId, () => Alignment, StartDistance, EndDistance, FollowsCant, Capped, colour) { Source = Source };
    }
}
