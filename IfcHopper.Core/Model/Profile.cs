using System;
using System.Collections.Generic;
using System.Linq;
using IfcHopper.Core.Geometry;
using static IfcHopper.Core.Geometry.ProfileOutlines;

namespace IfcHopper.Core.Model
{
    /// <summary>
    /// Cross section of a swept solid or surface (IfcProfileDef), in the XY plane of the item's position. Profiles are immutable, so items
    /// can share them.
    /// </summary>
    /// <remarks>
    /// Lengths are in metres in a model, angles in radians. Only IfcHopper.Core defines profile kinds. A profile is either an area
    /// (ProfileType AREA), swept into solids, or a curve (ProfileType CURVE, <see cref="IsCurve"/>), swept into surfaces.
    /// </remarks>
    public abstract class Profile
    {
        private protected Profile(string name) => Name = string.IsNullOrEmpty(name) ? null : name;

        /// <summary>Profile name (ProfileName), e.g. a steel section designation; null when unnamed.</summary>
        public string Name { get; }

        /// <summary>True when the profile is a curve (ProfileType CURVE) that bounds no area; false when it is an area.</summary>
        public virtual bool IsCurve => false;

        /// <summary>
        /// The exact curves of the profile in its XY plane: the outer boundary and the holes of each area (closed curves), or the lines of a
        /// curve profile. Centre line profiles give the boundary of their area, made of straight lines.
        /// </summary>
        public abstract IReadOnlyList<CompositeCurve> Curves();

        /// <summary>The area of the profile as closed regions (an outer loop with holes) in the profile's XY plane; empty for a curve.</summary>
        internal abstract List<Region> Regions();

        /// <summary>The same profile with every length multiplied by <paramref name="factor"/> (positive), e.g. to convert units; angles are kept.</summary>
        internal abstract Profile Scaled(double factor);

        private protected static Affine ScaledOrigin(Affine transform, double factor) =>
            transform == null ? null : new Affine(Vector3.Scale(transform.Origin, factor), transform.X, transform.Y, transform.Z);

        /// <summary>The open polylines of a curve profile in its XY plane; empty for an area.</summary>
        internal virtual List<List<double[]>> Lines() => new List<List<double[]>>();

        private protected static double Positive(double value, string parameter) =>
            value > 0 && !double.IsInfinity(value) ? value : throw new ArgumentException("Dimensions must be positive and finite.", parameter);

        private protected static double? OptionalRadius(double? value, string parameter) =>
            value == null || (value >= 0 && !double.IsInfinity(value.Value)) ? value
                : throw new ArgumentException("Radii must be 0 or more and finite.", parameter);

        /// <summary>A slope angle in radians, less than a right angle either way.</summary>
        private protected static double? OptionalSlope(double? value, string parameter) =>
            value == null || Math.Abs(value.Value) < Math.PI / 2 ? value
                : throw new ArgumentException("Slopes must be angles in radians between -π/2 and π/2.", parameter);

        /// <summary>Whether <paramref name="transform"/> keeps the XY plane in place, as profile positions and operators must.</summary>
        private protected static bool InPlane(Affine transform) =>
            Math.Abs(transform.Origin[2]) < 1e-9 && Math.Abs(transform.X[2]) < 1e-9 && Math.Abs(transform.Y[2]) < 1e-9;
    }

    /// <summary>Area bounded by a closed outer curve, with optional closed inner curves as holes (IfcArbitraryClosedProfileDef, IfcArbitraryProfileDefWithVoids).</summary>
    public sealed class ArbitraryProfile : Profile
    {
        private readonly CompositeCurve[] _holes;

        /// <summary>Creates a profile from closed curves in the XY plane.</summary>
        /// <exception cref="ArgumentNullException"><paramref name="outer"/> or a hole is null.</exception>
        public ArbitraryProfile(CompositeCurve outer, IEnumerable<CompositeCurve> holes = null, string name = null) : base(name)
        {
            Outer = outer ?? throw new ArgumentNullException(nameof(outer));
            _holes = (holes ?? Enumerable.Empty<CompositeCurve>()).Select(h => h ?? throw new ArgumentNullException(nameof(holes))).ToArray();
        }

        /// <summary>The outer boundary.</summary>
        public CompositeCurve Outer { get; }

        /// <summary>The holes; empty when there are none.</summary>
        public IReadOnlyList<CompositeCurve> Holes => _holes;

        internal override List<Region> Regions() =>
            new List<Region> { new Region { Outer = Outer.LoopPoints(), Holes = _holes.Select(h => h.LoopPoints()).ToList() } };

        /// <inheritdoc />
        public override IReadOnlyList<CompositeCurve> Curves() => new[] { Outer }.Concat(_holes).ToList();

        internal override Profile Scaled(double factor) =>
            new ArbitraryProfile(Outer.Transform(Affine.Scaling(factor)), _holes.Select(h => h.Transform(Affine.Scaling(factor))), Name);

        /// <summary>
        /// True when the curves bound an area: no curve crosses itself or another, and the holes lie inside the outer curve (checked on the
        /// faceted curves). Profiles read from files are not refused when false, so that slightly invalid outlines still show.
        /// </summary>
        public bool IsValidArea
        {
            get
            {
                var region = Regions()[0];
                return IsValidRegion(new[] { region.Outer }.Concat(region.Holes).ToList());
            }
        }
    }

    /// <summary>An open curve (IfcArbitraryOpenProfileDef), swept into a surface.</summary>
    public sealed class OpenProfile : Profile
    {
        /// <summary>Creates a curve profile from a curve in the XY plane.</summary>
        public OpenProfile(CompositeCurve curve, string name = null) : base(name) => Curve = curve ?? throw new ArgumentNullException(nameof(curve));

        /// <summary>The curve.</summary>
        public CompositeCurve Curve { get; }

        /// <inheritdoc />
        public override bool IsCurve => true;

        internal override List<Region> Regions() => new List<Region>();

        internal override List<List<double[]>> Lines() => new List<List<double[]>> { Curve.Points() };

        internal override Profile Scaled(double factor) => new OpenProfile(Curve.Transform(Affine.Scaling(factor)), Name);

        /// <inheritdoc />
        public override IReadOnlyList<CompositeCurve> Curves() => new[] { Curve };
    }

    /// <summary>
    /// Area of constant thickness along a centre line (IfcCenterLineProfileDef), e.g. a cold-formed section. The sides are offset with mitred
    /// joins and the ends are cut square; a closed centre line gives a ring.
    /// </summary>
    /// <remarks>
    /// IFC does not say how the sides join at corners; mitred joins keep the thickness constant along straight parts, as the definition asks.
    /// IfcOpenShell 0.8 draws no geometry for this profile, so there is no reference to compare with.
    /// </remarks>
    public sealed class CenterLineProfile : Profile
    {
        private readonly List<List<double[]>> _loops;

        /// <summary>Creates a profile of <paramref name="thickness"/> about a curve in the XY plane.</summary>
        /// <exception cref="ArgumentException">The thickness is not positive, or the area would cross itself.</exception>
        public CenterLineProfile(CompositeCurve curve, double thickness, string name = null) : base(name)
        {
            Curve = curve ?? throw new ArgumentNullException(nameof(curve));
            Thickness = Positive(thickness, nameof(thickness));
            _loops = Thickened(curve.Points(), thickness / 2);
            if (!IsValidRegion(_loops)) throw new ArgumentException("The thickness is too large for the bends of the centre line: the area crosses itself.", nameof(thickness));
        }

        /// <summary>The centre line.</summary>
        public CompositeCurve Curve { get; }

        /// <summary>Thickness across the centre line.</summary>
        public double Thickness { get; }

        internal override List<Region> Regions() =>
            new List<Region> { new Region { Outer = _loops[0].ToList(), Holes = _loops.Skip(1).Select(l => l.ToList()).ToList() } };

        internal override Profile Scaled(double factor) => new CenterLineProfile(Curve.Transform(Affine.Scaling(factor)), Thickness * factor, Name);

        /// <inheritdoc />
        public override IReadOnlyList<CompositeCurve> Curves() =>
            _loops.Select(l => new CompositeCurve(new[] { new PolylineSegment(l.Concat(new[] { l[0] })) })).ToList();
    }

    /// <summary>
    /// Open cross section of widths and slopes (IfcOpenCrossProfileDef, IFC 4.3), e.g. a road surface across its alignment; a curve profile.
    /// </summary>
    /// <remarks>
    /// The points follow IfcOpenShell 0.8, as the IFC text leaves the direction to a figure: from <see cref="OffsetPoint"/>, each width steps
    /// at the angle of its slope, counterclockwise from +X in the profile plane (clockwise in the figure, whose X axis points left). With
    /// <see cref="HorizontalWidths"/>, each width is measured across X, towards −X, and its rise is width · tan(π − slope).
    /// </remarks>
    public sealed class OpenCrossProfile : Profile
    {
        private readonly double[] _widths, _slopes;
        private readonly string[] _tags;
        private readonly double[] _offset;

        /// <summary>Creates an open cross profile.</summary>
        /// <param name="horizontalWidths">True when widths are measured horizontally, false when along their slopes.</param>
        /// <param name="widths">One width per segment, 0 or more.</param>
        /// <param name="slopes">One angle per segment, in radians.</param>
        /// <param name="tags">Null, or one tag per point: one more than the widths.</param>
        /// <param name="offsetPoint">Start point (X, Y) in the profile plane; null for the origin.</param>
        /// <param name="name">Profile name, or null.</param>
        /// <exception cref="ArgumentException">No widths, counts that do not match, or values out of range.</exception>
        public OpenCrossProfile(bool horizontalWidths, IEnumerable<double> widths, IEnumerable<double> slopes, IEnumerable<string> tags = null,
            double[] offsetPoint = null, string name = null) : base(name)
        {
            HorizontalWidths = horizontalWidths;
            _widths = (widths ?? throw new ArgumentNullException(nameof(widths))).ToArray();
            _slopes = (slopes ?? throw new ArgumentNullException(nameof(slopes))).ToArray();
            _tags = tags?.ToArray();
            if (_widths.Length == 0 || _widths.Length != _slopes.Length) throw new ArgumentException("Give one slope for each width, and at least one.", nameof(slopes));
            if (_widths.Any(w => !(w >= 0) || double.IsInfinity(w))) throw new ArgumentException("Widths must be 0 or more and finite.", nameof(widths));
            if (_slopes.Any(s => double.IsNaN(s) || double.IsInfinity(s) || (horizontalWidths && Math.Abs(Math.Cos(s)) < 1e-9)))
                throw new ArgumentException("Slopes must be finite, and not vertical when widths are horizontal.", nameof(slopes));
            if (_tags != null && _tags.Length != _widths.Length + 1) throw new ArgumentException("Give one tag for each point: one more than the widths.", nameof(tags));
            if (offsetPoint != null && (offsetPoint.Length < 2 || offsetPoint.Take(2).Any(c => double.IsNaN(c) || double.IsInfinity(c))))
                throw new ArgumentException("The offset point needs finite X and Y.", nameof(offsetPoint));
            _offset = offsetPoint == null ? null : new[] { offsetPoint[0], offsetPoint[1] };
        }

        /// <summary>True when widths are measured horizontally, false when along their slopes.</summary>
        public bool HorizontalWidths { get; }

        /// <summary>Widths of the segments.</summary>
        public IReadOnlyList<double> Widths => _widths;

        /// <summary>Slope angles of the segments, in radians.</summary>
        public IReadOnlyList<double> Slopes => _slopes;

        /// <summary>Tags of the points, one more than the widths; null when there are none.</summary>
        public IReadOnlyList<string> Tags => _tags;

        /// <summary>A copy of the start point (X, Y); null when the profile starts at the origin.</summary>
        public double[] OffsetPoint => (double[])_offset?.Clone();

        /// <inheritdoc />
        public override bool IsCurve => true;

        internal override List<Region> Regions() => new List<Region>();

        internal override Profile Scaled(double factor) =>
            new OpenCrossProfile(HorizontalWidths, _widths.Select(w => w * factor), _slopes, _tags, _offset?.Select(c => c * factor).ToArray(), Name);

        /// <inheritdoc />
        /// <remarks>Empty when all widths are 0.</remarks>
        public override IReadOnlyList<CompositeCurve> Curves()
        {
            var points = new List<double[]>();
            foreach (var point in Lines()[0])
                if (points.Count == 0 || Vector3.Distance(points[points.Count - 1], point) > 1e-12) points.Add(point);
            return points.Count < 2 ? new CompositeCurve[0] : new[] { new CompositeCurve(new[] { new PolylineSegment(points) }) };
        }

        internal override List<List<double[]>> Lines()
        {
            double x = _offset?[0] ?? 0, y = _offset?[1] ?? 0;
            var points = new List<double[]> { new[] { x, y, 0.0 } };
            for (int i = 0; i < _widths.Length; i++)
            {
                double width = _widths[i], slope = _slopes[i];
                if (HorizontalWidths)
                {
                    x -= width;
                    y += width * Math.Tan(Math.PI - slope);
                }
                else
                {
                    x += width * Math.Cos(slope);
                    y += width * Math.Sin(slope);
                }
                points.Add(new[] { x, y, 0.0 });
            }
            return new List<List<double[]>> { points };
        }
    }

    /// <summary>Another profile moved, turned, mirrored or scaled in its plane (IfcDerivedProfileDef).</summary>
    public sealed class DerivedProfile : Profile
    {
        /// <summary>Creates a derived profile.</summary>
        /// <param name="parent">The profile transformed.</param>
        /// <param name="transform">Transform in the XY plane (IfcCartesianTransformationOperator2D); may scale and mirror.</param>
        /// <param name="name">Profile name, or null.</param>
        /// <param name="label">Label of the derived profile (Label), or null.</param>
        /// <exception cref="ArgumentException">The transform moves points out of the XY plane.</exception>
        public DerivedProfile(Profile parent, Affine transform, string name = null, string label = null) : base(name)
        {
            Parent = parent ?? throw new ArgumentNullException(nameof(parent));
            Operator = transform ?? throw new ArgumentNullException(nameof(transform));
            if (!InPlane(transform)) throw new ArgumentException("A profile operator must keep the XY plane in place.", nameof(transform));
            Label = string.IsNullOrEmpty(label) ? null : label;
        }

        /// <summary>The profile transformed.</summary>
        public Profile Parent { get; }

        /// <summary>The transform applied to <see cref="Parent"/>.</summary>
        public Affine Operator { get; }

        /// <summary>Label of the derived profile; null when there is none.</summary>
        public string Label { get; }

        /// <inheritdoc />
        public override bool IsCurve => Parent.IsCurve;

        internal override List<Region> Regions() => Parent.Regions().Select(r => r.Transform(Operator)).ToList();

        // Scaling commutes with the operator's linear part, so only its origin scales.
        internal override Profile Scaled(double factor) => new DerivedProfile(Parent.Scaled(factor), ScaledOrigin(Operator, factor), Name, Label);

        /// <inheritdoc />
        public override IReadOnlyList<CompositeCurve> Curves() => Parent.Curves().Select(c => c.Transform(Operator)).ToList();

        internal override List<List<double[]>> Lines() => Parent.Lines().Select(l => l.Select(Operator.Apply).ToList()).ToList();
    }

    /// <summary>Another profile mirrored about its Y axis (IfcMirroredProfileDef, IFC4 and later; IFC2X3 writes it as a derived profile).</summary>
    public sealed class MirroredProfile : Profile
    {
        /// <summary>The mirror about the Y axis: X becomes −X.</summary>
        public static readonly Affine Mirror = new Affine(new[] { 0.0, 0, 0 }, new[] { -1.0, 0, 0 }, new[] { 0, 1.0, 0 }, new[] { 0, 0, 1.0 });

        /// <summary>Creates a mirrored profile.</summary>
        /// <param name="parent">The profile mirrored.</param>
        /// <param name="name">Profile name, or null.</param>
        /// <param name="label">Label of the derived profile (Label), or null.</param>
        public MirroredProfile(Profile parent, string name = null, string label = null) : base(name)
        {
            Parent = parent ?? throw new ArgumentNullException(nameof(parent));
            Label = string.IsNullOrEmpty(label) ? null : label;
        }

        /// <summary>The profile mirrored.</summary>
        public Profile Parent { get; }

        /// <summary>Label of the derived profile; null when there is none.</summary>
        public string Label { get; }

        /// <inheritdoc />
        public override bool IsCurve => Parent.IsCurve;

        internal override List<Region> Regions() => Parent.Regions().Select(r => r.Transform(Mirror)).ToList();

        internal override Profile Scaled(double factor) => new MirroredProfile(Parent.Scaled(factor), Name, Label);

        /// <inheritdoc />
        public override IReadOnlyList<CompositeCurve> Curves() => Parent.Curves().Select(c => c.Transform(Mirror)).ToList();

        internal override List<List<double[]>> Lines() => Parent.Lines().Select(l => l.Select(Mirror.Apply).ToList()).ToList();
    }

    /// <summary>Several profiles together, e.g. a double angle (IfcCompositeProfileDef).</summary>
    public sealed class CompositeProfile : Profile
    {
        private readonly Profile[] _profiles;

        /// <summary>Creates a profile of two or more profiles, all areas or all curves.</summary>
        /// <exception cref="ArgumentException">Fewer than two profiles, a null one, or areas mixed with curves.</exception>
        public CompositeProfile(IEnumerable<Profile> profiles, string name = null, string label = null) : base(name)
        {
            _profiles = (profiles ?? throw new ArgumentNullException(nameof(profiles))).ToArray();
            if (_profiles.Length < 2 || _profiles.Any(p => p == null)) throw new ArgumentException("A composite profile needs two or more profiles.", nameof(profiles));
            // IfcCompositeProfileDef.InvariantProfileType: all profiles have the profile type of the first.
            if (_profiles.Any(p => p.IsCurve != _profiles[0].IsCurve)) throw new ArgumentException("A composite profile cannot mix areas and curves.", nameof(profiles));
            Label = string.IsNullOrEmpty(label) ? null : label;
        }

        /// <summary>The profiles, in order.</summary>
        public IReadOnlyList<Profile> Profiles => _profiles;

        /// <summary>Label of the composite profile; null when there is none.</summary>
        public string Label { get; }

        /// <inheritdoc />
        public override bool IsCurve => _profiles[0].IsCurve;

        internal override List<Region> Regions() => _profiles.SelectMany(p => p.Regions()).ToList();

        internal override Profile Scaled(double factor) => new CompositeProfile(_profiles.Select(p => p.Scaled(factor)), Name, Label);

        /// <inheritdoc />
        public override IReadOnlyList<CompositeCurve> Curves() => _profiles.SelectMany(p => p.Curves()).ToList();

        internal override List<List<double[]>> Lines() => _profiles.SelectMany(p => p.Lines()).ToList();
    }
}
