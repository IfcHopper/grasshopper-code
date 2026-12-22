using System;
using System.Collections.Generic;
using System.Linq;
using IfcHopper.Core.Geometry;
using static IfcHopper.Core.Geometry.ProfileOutlines;

namespace IfcHopper.Core.Model
{
    /// <summary>
    /// Cross section of a swept solid (IfcProfileDef), in the XY plane of the solid's position. Profiles are immutable, so solids can share them.
    /// </summary>
    /// <remarks>Lengths are in metres in a model. Only IfcHopper.Core defines profile kinds.</remarks>
    public abstract class Profile
    {
        private protected Profile(string name) => Name = string.IsNullOrEmpty(name) ? null : name;

        /// <summary>Profile name (ProfileName), e.g. a steel section designation; null when unnamed.</summary>
        public string Name { get; }

        /// <summary>The area of the profile as closed regions (an outer loop with holes) in the profile's XY plane.</summary>
        internal abstract List<Region> Regions();

        private protected static double Positive(double value, string parameter) =>
            value > 0 && !double.IsInfinity(value) ? value : throw new ArgumentException("Dimensions must be positive and finite.", parameter);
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
    }

    /// <summary>Another profile moved, turned, mirrored or scaled in its plane (IfcDerivedProfileDef).</summary>
    public sealed class DerivedProfile : Profile
    {
        /// <summary>Creates a derived profile.</summary>
        /// <param name="parent">The profile transformed.</param>
        /// <param name="transform">Transform in the XY plane (IfcCartesianTransformationOperator2D); may scale and mirror.</param>
        /// <param name="name">Profile name, or null.</param>
        public DerivedProfile(Profile parent, Affine transform, string name = null) : base(name)
        {
            Parent = parent ?? throw new ArgumentNullException(nameof(parent));
            Operator = transform ?? throw new ArgumentNullException(nameof(transform));
        }

        /// <summary>The profile transformed.</summary>
        public Profile Parent { get; }

        /// <summary>The transform applied to <see cref="Parent"/>.</summary>
        public Affine Operator { get; }

        internal override List<Region> Regions() => Parent.Regions().Select(r => r.Transform(Operator)).ToList();
    }

    /// <summary>Several profiles together, e.g. a double angle (IfcCompositeProfileDef).</summary>
    public sealed class CompositeProfile : Profile
    {
        private readonly Profile[] _profiles;

        /// <summary>Creates a profile of two or more profiles.</summary>
        /// <exception cref="ArgumentException">Fewer than two profiles, or a null one.</exception>
        public CompositeProfile(IEnumerable<Profile> profiles, string name = null) : base(name)
        {
            _profiles = (profiles ?? throw new ArgumentNullException(nameof(profiles))).ToArray();
            if (_profiles.Length < 2 || _profiles.Any(p => p == null)) throw new ArgumentException("A composite profile needs two or more profiles.", nameof(profiles));
        }

        /// <summary>The profiles, in order.</summary>
        public IReadOnlyList<Profile> Profiles => _profiles;

        internal override List<Region> Regions() => _profiles.SelectMany(p => p.Regions()).ToList();
    }

    /// <summary>
    /// Profile of a standard shape given by its dimensions (IfcParameterizedProfileDef), centred on its bounding box in the XY plane of
    /// <see cref="Position"/>.
    /// </summary>
    public abstract class ParameterizedProfile : Profile
    {
        private protected ParameterizedProfile(string name, Affine position) : base(name) => Position = position;

        /// <summary>Position of the shape in the profile plane; null when it is centred on the origin with its axes along X and Y.</summary>
        public Affine Position { get; }

        internal sealed override List<Region> Regions()
        {
            var shape = Shape();
            return new List<Region> { Position == null ? shape : shape.Transform(Position) };
        }

        /// <summary>The shape centred on the origin. Fillet and edge radii are not drawn.</summary>
        private protected abstract Region Shape();
    }

    /// <summary>Rectangle (IfcRectangleProfileDef).</summary>
    public sealed class RectangleProfile : ParameterizedProfile
    {
        /// <summary>Creates a rectangle <paramref name="xDim"/> by <paramref name="yDim"/>.</summary>
        public RectangleProfile(double xDim, double yDim, Affine position = null, string name = null) : base(name, position)
        {
            XDim = Positive(xDim, nameof(xDim));
            YDim = Positive(yDim, nameof(yDim));
        }

        /// <summary>Width along X.</summary>
        public double XDim { get; }

        /// <summary>Depth along Y.</summary>
        public double YDim { get; }

        private protected override Region Shape() => new Region { Outer = Rectangle(XDim / 2, YDim / 2) };
    }

    /// <summary>Hollow rectangle with walls of constant thickness (IfcRectangleHollowProfileDef).</summary>
    public sealed class RectangleHollowProfile : ParameterizedProfile
    {
        /// <summary>Creates a hollow rectangle; the wall must be thinner than half of each side.</summary>
        public RectangleHollowProfile(double xDim, double yDim, double wallThickness, Affine position = null, string name = null) : base(name, position)
        {
            XDim = Positive(xDim, nameof(xDim));
            YDim = Positive(yDim, nameof(yDim));
            WallThickness = Positive(wallThickness, nameof(wallThickness));
            if (2 * wallThickness >= Math.Min(xDim, yDim)) throw new ArgumentException("The wall must be thinner than half of each side.", nameof(wallThickness));
        }

        /// <summary>Outer width along X.</summary>
        public double XDim { get; }

        /// <summary>Outer depth along Y.</summary>
        public double YDim { get; }

        /// <summary>Wall thickness.</summary>
        public double WallThickness { get; }

        private protected override Region Shape()
        {
            double x = XDim / 2, y = YDim / 2, t = WallThickness;
            return new Region { Outer = Rectangle(x, y), Holes = { Rectangle(x - t, y - t) } };
        }
    }

    /// <summary>Circle (IfcCircleProfileDef).</summary>
    public sealed class CircleProfile : ParameterizedProfile
    {
        /// <summary>Creates a circle of <paramref name="radius"/>.</summary>
        public CircleProfile(double radius, Affine position = null, string name = null) : base(name, position) => Radius = Positive(radius, nameof(radius));

        /// <summary>Radius.</summary>
        public double Radius { get; }

        private protected override Region Shape() => new Region { Outer = Ellipse(Radius, Radius) };
    }

    /// <summary>Tube (IfcCircleHollowProfileDef).</summary>
    public sealed class CircleHollowProfile : ParameterizedProfile
    {
        /// <summary>Creates a tube; the wall must be thinner than the radius.</summary>
        public CircleHollowProfile(double radius, double wallThickness, Affine position = null, string name = null) : base(name, position)
        {
            Radius = Positive(radius, nameof(radius));
            WallThickness = Positive(wallThickness, nameof(wallThickness));
            if (wallThickness >= radius) throw new ArgumentException("The wall must be thinner than the radius.", nameof(wallThickness));
        }

        /// <summary>Outer radius.</summary>
        public double Radius { get; }

        /// <summary>Wall thickness.</summary>
        public double WallThickness { get; }

        private protected override Region Shape() =>
            new Region { Outer = Ellipse(Radius, Radius), Holes = { Ellipse(Radius - WallThickness, Radius - WallThickness) } };
    }

    /// <summary>Ellipse (IfcEllipseProfileDef).</summary>
    public sealed class EllipseProfile : ParameterizedProfile
    {
        /// <summary>Creates an ellipse with semi-axes along X and Y.</summary>
        public EllipseProfile(double semiAxis1, double semiAxis2, Affine position = null, string name = null) : base(name, position)
        {
            SemiAxis1 = Positive(semiAxis1, nameof(semiAxis1));
            SemiAxis2 = Positive(semiAxis2, nameof(semiAxis2));
        }

        /// <summary>Semi-axis along X.</summary>
        public double SemiAxis1 { get; }

        /// <summary>Semi-axis along Y.</summary>
        public double SemiAxis2 { get; }

        private protected override Region Shape() => new Region { Outer = Ellipse(SemiAxis1, SemiAxis2) };
    }

    /// <summary>Symmetric I section (IfcIShapeProfileDef): flanges along X, web along Y.</summary>
    public sealed class IShapeProfile : ParameterizedProfile
    {
        /// <summary>Creates an I section.</summary>
        public IShapeProfile(double overallWidth, double overallDepth, double webThickness, double flangeThickness, Affine position = null, string name = null)
            : base(name, position)
        {
            OverallWidth = Positive(overallWidth, nameof(overallWidth));
            OverallDepth = Positive(overallDepth, nameof(overallDepth));
            WebThickness = Positive(webThickness, nameof(webThickness));
            FlangeThickness = Positive(flangeThickness, nameof(flangeThickness));
        }

        /// <summary>Width of the flanges.</summary>
        public double OverallWidth { get; }

        /// <summary>Total depth.</summary>
        public double OverallDepth { get; }

        /// <summary>Thickness of the web.</summary>
        public double WebThickness { get; }

        /// <summary>Thickness of each flange.</summary>
        public double FlangeThickness { get; }

        private protected override Region Shape() => ISection(OverallWidth / 2, OverallDepth / 2, WebThickness / 2, FlangeThickness);
    }

    /// <summary>Angle (IfcLShapeProfileDef).</summary>
    public sealed class LShapeProfile : ParameterizedProfile
    {
        /// <summary>Creates an angle; a null <paramref name="width"/> makes the legs equal.</summary>
        public LShapeProfile(double depth, double? width, double thickness, Affine position = null, string name = null) : base(name, position)
        {
            Depth = Positive(depth, nameof(depth));
            Width = width.HasValue ? Positive(width.Value, nameof(width)) : (double?)null;
            Thickness = Positive(thickness, nameof(thickness));
        }

        /// <summary>Length of the leg along Y.</summary>
        public double Depth { get; }

        /// <summary>Length of the leg along X; null when equal to <see cref="Depth"/>.</summary>
        public double? Width { get; }

        /// <summary>Thickness of both legs.</summary>
        public double Thickness { get; }

        private protected override Region Shape() => Angle(Depth / 2, (Width ?? Depth) / 2, Thickness);
    }

    /// <summary>Tee (IfcTShapeProfileDef): flange along X at +Y, web along Y.</summary>
    public sealed class TShapeProfile : ParameterizedProfile
    {
        /// <summary>Creates a tee.</summary>
        public TShapeProfile(double depth, double flangeWidth, double webThickness, double flangeThickness, Affine position = null, string name = null)
            : base(name, position)
        {
            Depth = Positive(depth, nameof(depth));
            FlangeWidth = Positive(flangeWidth, nameof(flangeWidth));
            WebThickness = Positive(webThickness, nameof(webThickness));
            FlangeThickness = Positive(flangeThickness, nameof(flangeThickness));
        }

        /// <summary>Total depth.</summary>
        public double Depth { get; }

        /// <summary>Width of the flange.</summary>
        public double FlangeWidth { get; }

        /// <summary>Thickness of the web.</summary>
        public double WebThickness { get; }

        /// <summary>Thickness of the flange.</summary>
        public double FlangeThickness { get; }

        private protected override Region Shape() => Tee(Depth / 2, FlangeWidth / 2, WebThickness / 2, FlangeThickness);
    }

    /// <summary>Channel (IfcUShapeProfileDef): web along Y at -X, flanges towards +X.</summary>
    public sealed class UShapeProfile : ParameterizedProfile
    {
        /// <summary>Creates a channel.</summary>
        public UShapeProfile(double depth, double flangeWidth, double webThickness, double flangeThickness, Affine position = null, string name = null)
            : base(name, position)
        {
            Depth = Positive(depth, nameof(depth));
            FlangeWidth = Positive(flangeWidth, nameof(flangeWidth));
            WebThickness = Positive(webThickness, nameof(webThickness));
            FlangeThickness = Positive(flangeThickness, nameof(flangeThickness));
        }

        /// <summary>Total depth.</summary>
        public double Depth { get; }

        /// <summary>Width of the flanges.</summary>
        public double FlangeWidth { get; }

        /// <summary>Thickness of the web.</summary>
        public double WebThickness { get; }

        /// <summary>Thickness of the flanges.</summary>
        public double FlangeThickness { get; }

        private protected override Region Shape() => Channel(Depth / 2, FlangeWidth / 2, WebThickness, FlangeThickness);
    }

    /// <summary>Lipped channel of constant wall thickness (IfcCShapeProfileDef).</summary>
    public sealed class CShapeProfile : ParameterizedProfile
    {
        /// <summary>Creates a lipped channel.</summary>
        public CShapeProfile(double depth, double width, double wallThickness, double girth, Affine position = null, string name = null) : base(name, position)
        {
            Depth = Positive(depth, nameof(depth));
            Width = Positive(width, nameof(width));
            WallThickness = Positive(wallThickness, nameof(wallThickness));
            Girth = Positive(girth, nameof(girth));
        }

        /// <summary>Total depth.</summary>
        public double Depth { get; }

        /// <summary>Total width.</summary>
        public double Width { get; }

        /// <summary>Wall thickness.</summary>
        public double WallThickness { get; }

        /// <summary>Length of the lips.</summary>
        public double Girth { get; }

        private protected override Region Shape() => LippedChannel(Depth / 2, Width / 2, WallThickness, Girth);
    }
}
