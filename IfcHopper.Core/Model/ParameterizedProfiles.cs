using System;
using System.Collections.Generic;
using System.Linq;
using IfcHopper.Core.Geometry;
using static IfcHopper.Core.Geometry.ProfileOutlines;

namespace IfcHopper.Core.Model
{
    /// <summary>
    /// Profile of a standard shape given by its dimensions (IfcParameterizedProfileDef), centred on its bounding box in the XY plane of
    /// <see cref="Position"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The IFC text defines most of these shapes only through figures. Where a figure leaves a choice open (which corners a radius rounds,
    /// where a sloped thickness is measured), the shapes follow IfcOpenShell 0.8, checked against the IFC 4.3 figures; the tests compare
    /// them with IfcOpenShell's output (see tools/ProfileReference). Each class says where its slopes are measured.
    /// </para>
    /// <para>Optional radii and slopes are null when not given; a radius of 0 draws a sharp corner. Slopes are angles in radians.</para>
    /// </remarks>
    public abstract class ParameterizedProfile : Profile
    {
        private List<List<double[]>> _loops;

        private protected ParameterizedProfile(string name, Affine position) : base(name)
        {
            if (position != null && !(ArcSegment.IsRigid(position) && InPlane(position)))
                throw new ArgumentException("The position of a profile must move and turn it in the XY plane only.", nameof(position));
            Position = position;
        }

        /// <summary>Position of the shape in the profile plane; null when it is centred on the origin with its axes along X and Y.</summary>
        public Affine Position { get; }

        private protected static void Require(bool condition, string message, string parameter)
        {
            if (!condition) throw new ArgumentException(message, parameter);
        }

        /// <summary>Draws and checks the outline; each constructor calls it last, so a profile that exists is valid.</summary>
        /// <exception cref="ArgumentException">The dimensions do not make a valid area.</exception>
        private protected void Build()
        {
            var loops = Outline().Select(c => c.LoopPoints()).ToList();
            if (!IsValidRegion(loops))
                throw new ArgumentException($"These dimensions do not make a valid {GetType().Name}: its outline crosses itself or has no area.");
            _loops = loops;
        }

        /// <summary>The exact outline centred on the origin, outer loop first, then holes.</summary>
        internal abstract List<CompositeCurve> Outline();

        /// <inheritdoc />
        /// <remarks>The outline at <see cref="Position"/>, outer loop first; crane rails without their head radius, as drawn.</remarks>
        public sealed override IReadOnlyList<CompositeCurve> Curves() => Position == null ? Outline() : Outline().Select(c => c.Transform(Position)).ToList();

        internal sealed override Profile Scaled(double factor)
        {
            var type = ProfileType.Of(this);
            var values = type.Values(this).Select((v, i) => type.Dimensions[i].Kind == ProfileDimensionKind.Length ? v * factor : v).ToList();
            return type.Create(values, ScaledOrigin(Position, factor), Name);
        }

        internal sealed override List<Region> Regions()
        {
            var region = new Region { Outer = _loops[0].ToList(), Holes = _loops.Skip(1).Select(l => l.ToList()).ToList() };
            return new List<Region> { Position == null ? region : region.Transform(Position) };
        }
    }

    /// <summary>Rectangle (IfcRectangleProfileDef).</summary>
    public sealed class RectangleProfile : ParameterizedProfile
    {
        /// <summary>Creates a rectangle <paramref name="xDim"/> by <paramref name="yDim"/>.</summary>
        public RectangleProfile(double xDim, double yDim, Affine position = null, string name = null) : base(name, position)
        {
            XDim = Positive(xDim, nameof(xDim));
            YDim = Positive(yDim, nameof(yDim));
            Build();
        }

        /// <summary>Width along X.</summary>
        public double XDim { get; }

        /// <summary>Depth along Y.</summary>
        public double YDim { get; }

        internal override List<CompositeCurve> Outline()
        {
            double x = XDim / 2, y = YDim / 2;
            return new List<CompositeCurve> { Polygon(-x, -y, x, -y, x, y, -x, y) };
        }
    }

    /// <summary>Rectangle with all four corners rounded (IfcRoundedRectangleProfileDef).</summary>
    public sealed class RoundedRectangleProfile : ParameterizedProfile
    {
        /// <summary>Creates a rounded rectangle; the radius is at most half of each side.</summary>
        public RoundedRectangleProfile(double xDim, double yDim, double roundingRadius, Affine position = null, string name = null) : base(name, position)
        {
            XDim = Positive(xDim, nameof(xDim));
            YDim = Positive(yDim, nameof(yDim));
            RoundingRadius = Positive(roundingRadius, nameof(roundingRadius));
            Build();
        }

        /// <summary>Width along X.</summary>
        public double XDim { get; }

        /// <summary>Depth along Y.</summary>
        public double YDim { get; }

        /// <summary>Radius of the corners.</summary>
        public double RoundingRadius { get; }

        internal override List<CompositeCurve> Outline()
        {
            double x = XDim / 2, y = YDim / 2, r = RoundingRadius;
            return new List<CompositeCurve> { RoundedLoop(new[] { new Corner(-x, -y, r), new Corner(x, -y, r), new Corner(x, y, r), new Corner(-x, y, r) }) };
        }
    }

    /// <summary>Hollow rectangle with walls of constant thickness (IfcRectangleHollowProfileDef).</summary>
    public sealed class RectangleHollowProfile : ParameterizedProfile
    {
        /// <summary>Creates a hollow rectangle; the wall must be thinner than half of each side.</summary>
        public RectangleHollowProfile(double xDim, double yDim, double wallThickness, double? innerFilletRadius = null, double? outerFilletRadius = null,
            Affine position = null, string name = null) : base(name, position)
        {
            XDim = Positive(xDim, nameof(xDim));
            YDim = Positive(yDim, nameof(yDim));
            WallThickness = Positive(wallThickness, nameof(wallThickness));
            if (2 * wallThickness >= Math.Min(xDim, yDim)) throw new ArgumentException("The wall must be thinner than half of each side.", nameof(wallThickness));
            InnerFilletRadius = OptionalRadius(innerFilletRadius, nameof(innerFilletRadius));
            OuterFilletRadius = OptionalRadius(outerFilletRadius, nameof(outerFilletRadius));
            Build();
        }

        /// <summary>Outer width along X.</summary>
        public double XDim { get; }

        /// <summary>Outer depth along Y.</summary>
        public double YDim { get; }

        /// <summary>Wall thickness.</summary>
        public double WallThickness { get; }

        /// <summary>Radius of the inside corners; null when sharp.</summary>
        public double? InnerFilletRadius { get; }

        /// <summary>Radius of the outside corners; null when sharp.</summary>
        public double? OuterFilletRadius { get; }

        internal override List<CompositeCurve> Outline()
        {
            double x = XDim / 2, y = YDim / 2, t = WallThickness, outer = OuterFilletRadius ?? 0, inner = InnerFilletRadius ?? 0;
            return new List<CompositeCurve>
            {
                RoundedLoop(new[] { new Corner(-x, -y, outer), new Corner(x, -y, outer), new Corner(x, y, outer), new Corner(-x, y, outer) }),
                RoundedLoop(new[] { new Corner(-x + t, -y + t, inner), new Corner(x - t, -y + t, inner), new Corner(x - t, y - t, inner), new Corner(-x + t, y - t, inner) }),
            };
        }
    }

    /// <summary>Circle (IfcCircleProfileDef).</summary>
    public sealed class CircleProfile : ParameterizedProfile
    {
        /// <summary>Creates a circle of <paramref name="radius"/>.</summary>
        public CircleProfile(double radius, Affine position = null, string name = null) : base(name, position)
        {
            Radius = Positive(radius, nameof(radius));
            Build();
        }

        /// <summary>Radius.</summary>
        public double Radius { get; }

        internal override List<CompositeCurve> Outline() => new List<CompositeCurve> { Ellipse(Radius, Radius) };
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
            Build();
        }

        /// <summary>Outer radius.</summary>
        public double Radius { get; }

        /// <summary>Wall thickness.</summary>
        public double WallThickness { get; }

        internal override List<CompositeCurve> Outline() =>
            new List<CompositeCurve> { Ellipse(Radius, Radius), Ellipse(Radius - WallThickness, Radius - WallThickness) };
    }

    /// <summary>Ellipse (IfcEllipseProfileDef).</summary>
    public sealed class EllipseProfile : ParameterizedProfile
    {
        /// <summary>Creates an ellipse with semi-axes along X and Y.</summary>
        public EllipseProfile(double semiAxis1, double semiAxis2, Affine position = null, string name = null) : base(name, position)
        {
            SemiAxis1 = Positive(semiAxis1, nameof(semiAxis1));
            SemiAxis2 = Positive(semiAxis2, nameof(semiAxis2));
            Build();
        }

        /// <summary>Semi-axis along X.</summary>
        public double SemiAxis1 { get; }

        /// <summary>Semi-axis along Y.</summary>
        public double SemiAxis2 { get; }

        internal override List<CompositeCurve> Outline() => new List<CompositeCurve> { Ellipse(SemiAxis1, SemiAxis2) };
    }

    /// <summary>
    /// Trapezium (IfcTrapeziumProfileDef): a bottom side along X and a top side parallel to it, <see cref="YDim"/> above. Deprecated in IFC 4.3.
    /// </summary>
    /// <remarks>
    /// The top side starts <see cref="TopXOffset"/> to the right of the start of the bottom side. The shape is centred on its bounding box,
    /// as IfcOpenShell 0.8 does following the buildingSMART forum (thread 2945), not on the middle of the bottom side.
    /// </remarks>
    public sealed class TrapeziumProfile : ParameterizedProfile
    {
        /// <summary>Creates a trapezium.</summary>
        public TrapeziumProfile(double bottomXDim, double topXDim, double yDim, double topXOffset, Affine position = null, string name = null) : base(name, position)
        {
            BottomXDim = Positive(bottomXDim, nameof(bottomXDim));
            TopXDim = Positive(topXDim, nameof(topXDim));
            YDim = Positive(yDim, nameof(yDim));
            TopXOffset = !double.IsNaN(topXOffset) && !double.IsInfinity(topXOffset) ? topXOffset : throw new ArgumentException("The offset must be finite.", nameof(topXOffset));
            Build();
        }

        /// <summary>Length of the bottom side.</summary>
        public double BottomXDim { get; }

        /// <summary>Length of the top side.</summary>
        public double TopXDim { get; }

        /// <summary>Distance between the sides.</summary>
        public double YDim { get; }

        /// <summary>Distance along X from the start of the bottom side to the start of the top side; may be negative.</summary>
        public double TopXOffset { get; }

        internal override List<CompositeCurve> Outline()
        {
            double y = YDim / 2;
            var left = Math.Min(0, TopXOffset);
            var right = Math.Max(BottomXDim, TopXOffset + TopXDim);
            var shift = -(left + right) / 2;
            return new List<CompositeCurve>
            {
                Polygon(shift, -y, shift + BottomXDim, -y, shift + TopXOffset + TopXDim, y, shift + TopXOffset, y),
            };
        }
    }

    /// <summary>Symmetric I section (IfcIShapeProfileDef): flanges along X, web along Y.</summary>
    /// <remarks>With a flange slope, <see cref="FlangeThickness"/> is measured at the flange tips and the flanges thicken towards the web.</remarks>
    public sealed class IShapeProfile : ParameterizedProfile
    {
        /// <summary>Creates an I section.</summary>
        /// <param name="overallWidth">Width of the flanges.</param>
        /// <param name="overallDepth">Total depth.</param>
        /// <param name="webThickness">Thickness of the web.</param>
        /// <param name="flangeThickness">Thickness of each flange, at its tips.</param>
        /// <param name="filletRadius">Radius between web and flanges, or null.</param>
        /// <param name="flangeEdgeRadius">Radius of the inner edges of the flange tips, or null.</param>
        /// <param name="flangeSlope">Slope of the inner faces of the flanges in radians, or null.</param>
        /// <param name="position">Position in the profile plane, or null.</param>
        /// <param name="name">Profile name, or null.</param>
        public IShapeProfile(double overallWidth, double overallDepth, double webThickness, double flangeThickness, double? filletRadius = null,
            double? flangeEdgeRadius = null, double? flangeSlope = null, Affine position = null, string name = null) : base(name, position)
        {
            OverallWidth = Positive(overallWidth, nameof(overallWidth));
            OverallDepth = Positive(overallDepth, nameof(overallDepth));
            WebThickness = Positive(webThickness, nameof(webThickness));
            FlangeThickness = Positive(flangeThickness, nameof(flangeThickness));
            FilletRadius = OptionalRadius(filletRadius, nameof(filletRadius));
            FlangeEdgeRadius = OptionalRadius(flangeEdgeRadius, nameof(flangeEdgeRadius));
            FlangeSlope = OptionalSlope(flangeSlope, nameof(flangeSlope));
            Require(webThickness < overallWidth, "The web must be narrower than the flanges.", nameof(webThickness));
            Require(2 * flangeThickness < overallDepth, "The flanges must be thinner than half the depth.", nameof(flangeThickness));
            Build();
        }

        /// <summary>Width of the flanges.</summary>
        public double OverallWidth { get; }

        /// <summary>Total depth.</summary>
        public double OverallDepth { get; }

        /// <summary>Thickness of the web.</summary>
        public double WebThickness { get; }

        /// <summary>Thickness of each flange, at its tips.</summary>
        public double FlangeThickness { get; }

        /// <summary>Radius between web and flanges; null when sharp.</summary>
        public double? FilletRadius { get; }

        /// <summary>Radius of the inner edges of the flange tips; null when sharp.</summary>
        public double? FlangeEdgeRadius { get; }

        /// <summary>Slope of the inner faces of the flanges, in radians; null when flat.</summary>
        public double? FlangeSlope { get; }

        internal override List<CompositeCurve> Outline() => new List<CompositeCurve>
        {
            IOutline(OverallWidth / 2, OverallWidth / 2, OverallDepth / 2, WebThickness / 2, FlangeThickness, FlangeThickness,
                FilletRadius ?? 0, FilletRadius ?? 0, FlangeEdgeRadius ?? 0, FlangeEdgeRadius ?? 0, FlangeSlope ?? 0, FlangeSlope ?? 0),
        };

        /// <summary>
        /// An I outline with bottom (b) and top (t) flanges: half widths, half depth, half web, flange thicknesses at the tips, fillet radii,
        /// edge radii and slopes. Following IfcOpenShell, each sloped flange thickens by (half width − half web) · tan(slope) at the web.
        /// </summary>
        internal static CompositeCurve IOutline(double xb, double xt, double y, double w, double tb, double tt, double fb, double ft, double eb, double et,
            double sb, double st)
        {
            double dyb = (xb - w) * Math.Tan(sb), dyt = (xt - w) * Math.Tan(st);
            return RoundedLoop(new[]
            {
                new Corner(-xb, -y), new Corner(xb, -y), new Corner(xb, -y + tb, eb), new Corner(w, -y + tb + dyb, fb),
                new Corner(w, y - tt - dyt, ft), new Corner(xt, y - tt, et), new Corner(xt, y), new Corner(-xt, y),
                new Corner(-xt, y - tt, et), new Corner(-w, y - tt - dyt, ft), new Corner(-w, -y + tb + dyb, fb), new Corner(-xb, -y + tb, eb),
            });
        }
    }

    /// <summary>I section with different flanges (IfcAsymmetricIShapeProfileDef).</summary>
    /// <remarks>
    /// With a flange slope, the flange thickness is measured at the flange tips and the flange thickens towards the web, as in
    /// <see cref="IShapeProfile"/>. In IFC2X3 this type extends IfcIShapeProfileDef, whose width, thickness and fillet are the bottom flange's.
    /// </remarks>
    public sealed class AsymmetricIShapeProfile : ParameterizedProfile
    {
        /// <summary>Creates an asymmetric I section.</summary>
        /// <param name="bottomFlangeWidth">Width of the bottom flange.</param>
        /// <param name="overallDepth">Total depth.</param>
        /// <param name="webThickness">Thickness of the web.</param>
        /// <param name="bottomFlangeThickness">Thickness of the bottom flange.</param>
        /// <param name="topFlangeWidth">Width of the top flange.</param>
        /// <param name="topFlangeThickness">Thickness of the top flange; null for the bottom flange's.</param>
        /// <param name="bottomFlangeFilletRadius">Radius between web and bottom flange, or null.</param>
        /// <param name="topFlangeFilletRadius">Radius between web and top flange, or null.</param>
        /// <param name="bottomFlangeEdgeRadius">Radius of the upper edges of the bottom flange tips, or null.</param>
        /// <param name="bottomFlangeSlope">Slope of the upper faces of the bottom flange in radians, or null.</param>
        /// <param name="topFlangeEdgeRadius">Radius of the lower edges of the top flange tips, or null.</param>
        /// <param name="topFlangeSlope">Slope of the lower faces of the top flange in radians, or null.</param>
        /// <param name="position">Position in the profile plane, or null.</param>
        /// <param name="name">Profile name, or null.</param>
        public AsymmetricIShapeProfile(double bottomFlangeWidth, double overallDepth, double webThickness, double bottomFlangeThickness, double topFlangeWidth,
            double? topFlangeThickness = null, double? bottomFlangeFilletRadius = null, double? topFlangeFilletRadius = null,
            double? bottomFlangeEdgeRadius = null, double? bottomFlangeSlope = null, double? topFlangeEdgeRadius = null, double? topFlangeSlope = null,
            Affine position = null, string name = null) : base(name, position)
        {
            BottomFlangeWidth = Positive(bottomFlangeWidth, nameof(bottomFlangeWidth));
            OverallDepth = Positive(overallDepth, nameof(overallDepth));
            WebThickness = Positive(webThickness, nameof(webThickness));
            BottomFlangeThickness = Positive(bottomFlangeThickness, nameof(bottomFlangeThickness));
            TopFlangeWidth = Positive(topFlangeWidth, nameof(topFlangeWidth));
            TopFlangeThickness = topFlangeThickness.HasValue ? Positive(topFlangeThickness.Value, nameof(topFlangeThickness)) : (double?)null;
            BottomFlangeFilletRadius = OptionalRadius(bottomFlangeFilletRadius, nameof(bottomFlangeFilletRadius));
            TopFlangeFilletRadius = OptionalRadius(topFlangeFilletRadius, nameof(topFlangeFilletRadius));
            BottomFlangeEdgeRadius = OptionalRadius(bottomFlangeEdgeRadius, nameof(bottomFlangeEdgeRadius));
            BottomFlangeSlope = OptionalSlope(bottomFlangeSlope, nameof(bottomFlangeSlope));
            TopFlangeEdgeRadius = OptionalRadius(topFlangeEdgeRadius, nameof(topFlangeEdgeRadius));
            TopFlangeSlope = OptionalSlope(topFlangeSlope, nameof(topFlangeSlope));
            Require(webThickness < Math.Min(bottomFlangeWidth, topFlangeWidth), "The web must be narrower than the flanges.", nameof(webThickness));
            Require(bottomFlangeThickness + (topFlangeThickness ?? bottomFlangeThickness) < overallDepth, "The flanges must be thinner than the depth together.",
                nameof(bottomFlangeThickness));
            Build();
        }

        /// <summary>Width of the bottom flange.</summary>
        public double BottomFlangeWidth { get; }

        /// <summary>Total depth.</summary>
        public double OverallDepth { get; }

        /// <summary>Thickness of the web.</summary>
        public double WebThickness { get; }

        /// <summary>Thickness of the bottom flange.</summary>
        public double BottomFlangeThickness { get; }

        /// <summary>Width of the top flange.</summary>
        public double TopFlangeWidth { get; }

        /// <summary>Thickness of the top flange; null when it equals the bottom flange's.</summary>
        public double? TopFlangeThickness { get; }

        /// <summary>Radius between web and bottom flange; null when sharp.</summary>
        public double? BottomFlangeFilletRadius { get; }

        /// <summary>Radius between web and top flange; null when sharp.</summary>
        public double? TopFlangeFilletRadius { get; }

        /// <summary>Radius of the upper edges of the bottom flange tips; null when sharp.</summary>
        public double? BottomFlangeEdgeRadius { get; }

        /// <summary>Slope of the upper faces of the bottom flange, in radians; null when flat.</summary>
        public double? BottomFlangeSlope { get; }

        /// <summary>Radius of the lower edges of the top flange tips; null when sharp.</summary>
        public double? TopFlangeEdgeRadius { get; }

        /// <summary>Slope of the lower faces of the top flange, in radians; null when flat.</summary>
        public double? TopFlangeSlope { get; }

        internal override List<CompositeCurve> Outline() => new List<CompositeCurve>
        {
            IShapeProfile.IOutline(BottomFlangeWidth / 2, TopFlangeWidth / 2, OverallDepth / 2, WebThickness / 2, BottomFlangeThickness,
                TopFlangeThickness ?? BottomFlangeThickness, BottomFlangeFilletRadius ?? 0, TopFlangeFilletRadius ?? 0, BottomFlangeEdgeRadius ?? 0,
                TopFlangeEdgeRadius ?? 0, BottomFlangeSlope ?? 0, TopFlangeSlope ?? 0),
        };
    }

    /// <summary>Angle (IfcLShapeProfileDef): one leg along Y at −X, one along X at −Y, meeting at the bottom-left corner.</summary>
    /// <remarks>With a leg slope, <see cref="Thickness"/> is measured at the centre of the bounding box and the legs thicken towards the corner.</remarks>
    public sealed class LShapeProfile : ParameterizedProfile
    {
        /// <summary>Creates an angle; a null <paramref name="width"/> makes the legs equal.</summary>
        /// <param name="depth">Length of the leg along Y.</param>
        /// <param name="width">Length of the leg along X, or null for <paramref name="depth"/>.</param>
        /// <param name="thickness">Thickness of both legs.</param>
        /// <param name="filletRadius">Radius of the inside corner, or null.</param>
        /// <param name="edgeRadius">Radius of the inner edges of the leg tips, or null.</param>
        /// <param name="legSlope">Slope of the inner faces of the legs in radians, or null.</param>
        /// <param name="position">Position in the profile plane, or null.</param>
        /// <param name="name">Profile name, or null.</param>
        public LShapeProfile(double depth, double? width, double thickness, double? filletRadius = null, double? edgeRadius = null, double? legSlope = null,
            Affine position = null, string name = null) : base(name, position)
        {
            Depth = Positive(depth, nameof(depth));
            Width = width.HasValue ? Positive(width.Value, nameof(width)) : (double?)null;
            Thickness = Positive(thickness, nameof(thickness));
            FilletRadius = OptionalRadius(filletRadius, nameof(filletRadius));
            EdgeRadius = OptionalRadius(edgeRadius, nameof(edgeRadius));
            LegSlope = OptionalSlope(legSlope, nameof(legSlope));
            if (Math.Abs(Math.Tan(LegSlope ?? 0)) >= 1 - 1e-9) throw new ArgumentException("The legs cannot meet at a slope of 45° or more.", nameof(legSlope));
            Require(thickness < Math.Min(depth, width ?? depth), "The legs must be thinner than they are long.", nameof(thickness));
            Build();
        }

        /// <summary>Length of the leg along Y.</summary>
        public double Depth { get; }

        /// <summary>Length of the leg along X; null when equal to <see cref="Depth"/>.</summary>
        public double? Width { get; }

        /// <summary>Thickness of both legs.</summary>
        public double Thickness { get; }

        /// <summary>Radius of the inside corner; null when sharp.</summary>
        public double? FilletRadius { get; }

        /// <summary>Radius of the inner edges of the leg tips; null when sharp.</summary>
        public double? EdgeRadius { get; }

        /// <summary>Slope of the inner faces of the legs, in radians; null when flat.</summary>
        public double? LegSlope { get; }

        internal override List<CompositeCurve> Outline()
        {
            double x = (Width ?? Depth) / 2, y = Depth / 2, d = Thickness, t = Math.Tan(LegSlope ?? 0), fillet = FilletRadius ?? 0, edge = EdgeRadius ?? 0;
            // Inner faces: Y = −y + d − X·t along X and X = −x + d − Y·t along Y; the inside corner is where they meet.
            var cx = (-x + d + t * (y - d)) / (1 - t * t);
            var cy = -y + d - cx * t;
            return new List<CompositeCurve>
            {
                RoundedLoop(new[]
                {
                    new Corner(-x, -y), new Corner(x, -y), new Corner(x, -y + d - x * t, edge), new Corner(cx, cy, fillet),
                    new Corner(-x + d - y * t, y, edge), new Corner(-x, y),
                }),
            };
        }
    }

    /// <summary>Tee (IfcTShapeProfileDef): flange along X at +Y, web along Y.</summary>
    /// <remarks>
    /// With a flange slope, <see cref="FlangeThickness"/> is measured a quarter of the flange width from each tip, as the IFC figure shows,
    /// and the flange thickens towards the web. IfcOpenShell 0.8 measures it slightly differently (it offsets the slope by the whole web
    /// thickness instead of half), so a sloped flange differs from it by up to (web thickness / 2) · tan(slope). With a web slope,
    /// <see cref="WebThickness"/> is measured at the centre of the bounding box and the web thickens towards the flange.
    /// </remarks>
    public sealed class TShapeProfile : ParameterizedProfile
    {
        /// <summary>Creates a tee.</summary>
        /// <param name="depth">Total depth.</param>
        /// <param name="flangeWidth">Width of the flange.</param>
        /// <param name="webThickness">Thickness of the web.</param>
        /// <param name="flangeThickness">Thickness of the flange.</param>
        /// <param name="filletRadius">Radius between web and flange, or null.</param>
        /// <param name="flangeEdgeRadius">Radius of the lower edges of the flange tips, or null.</param>
        /// <param name="webEdgeRadius">Radius of the edges at the foot of the web, or null.</param>
        /// <param name="webSlope">Slope of the faces of the web in radians, or null.</param>
        /// <param name="flangeSlope">Slope of the lower faces of the flange in radians, or null.</param>
        /// <param name="position">Position in the profile plane, or null.</param>
        /// <param name="name">Profile name, or null.</param>
        public TShapeProfile(double depth, double flangeWidth, double webThickness, double flangeThickness, double? filletRadius = null,
            double? flangeEdgeRadius = null, double? webEdgeRadius = null, double? webSlope = null, double? flangeSlope = null,
            Affine position = null, string name = null) : base(name, position)
        {
            Depth = Positive(depth, nameof(depth));
            FlangeWidth = Positive(flangeWidth, nameof(flangeWidth));
            WebThickness = Positive(webThickness, nameof(webThickness));
            FlangeThickness = Positive(flangeThickness, nameof(flangeThickness));
            FilletRadius = OptionalRadius(filletRadius, nameof(filletRadius));
            FlangeEdgeRadius = OptionalRadius(flangeEdgeRadius, nameof(flangeEdgeRadius));
            WebEdgeRadius = OptionalRadius(webEdgeRadius, nameof(webEdgeRadius));
            WebSlope = OptionalSlope(webSlope, nameof(webSlope));
            FlangeSlope = OptionalSlope(flangeSlope, nameof(flangeSlope));
            if (Math.Abs(Math.Tan(WebSlope ?? 0) * Math.Tan(FlangeSlope ?? 0)) >= 1 - 1e-9) throw new ArgumentException("The web and the flange do not meet at these slopes.", nameof(flangeSlope));
            Require(webThickness < flangeWidth, "The web must be narrower than the flange.", nameof(webThickness));
            Require(flangeThickness < depth, "The flange must be thinner than the depth.", nameof(flangeThickness));
            Build();
        }

        /// <summary>Total depth.</summary>
        public double Depth { get; }

        /// <summary>Width of the flange.</summary>
        public double FlangeWidth { get; }

        /// <summary>Thickness of the web.</summary>
        public double WebThickness { get; }

        /// <summary>Thickness of the flange.</summary>
        public double FlangeThickness { get; }

        /// <summary>Radius between web and flange; null when sharp.</summary>
        public double? FilletRadius { get; }

        /// <summary>Radius of the lower edges of the flange tips; null when sharp.</summary>
        public double? FlangeEdgeRadius { get; }

        /// <summary>Radius of the edges at the foot of the web; null when sharp.</summary>
        public double? WebEdgeRadius { get; }

        /// <summary>Slope of the faces of the web, in radians; null when parallel.</summary>
        public double? WebSlope { get; }

        /// <summary>Slope of the lower faces of the flange, in radians; null when flat.</summary>
        public double? FlangeSlope { get; }

        internal override List<CompositeCurve> Outline()
        {
            double x = FlangeWidth / 2, y = Depth / 2, h = WebThickness / 2, f = FlangeThickness;
            double tw = Math.Tan(WebSlope ?? 0), tf = Math.Tan(FlangeSlope ?? 0);
            double fillet = FilletRadius ?? 0, flangeEdge = FlangeEdgeRadius ?? 0, webEdge = WebEdgeRadius ?? 0;
            // Right web face: X = h + Y·tw. Lower face of the right flange: Y = y − f + (X − x/2)·tf. The fillet corner is where they meet.
            var cx = (h + tw * (y - f - x * tf / 2)) / (1 - tw * tf);
            var cy = y - f + (cx - x / 2) * tf;
            var tipY = y - f + x / 2 * tf;
            var footX = h - y * tw;
            return new List<CompositeCurve>
            {
                RoundedLoop(new[]
                {
                    new Corner(-footX, -y, webEdge), new Corner(footX, -y, webEdge), new Corner(cx, cy, fillet), new Corner(x, tipY, flangeEdge),
                    new Corner(x, y), new Corner(-x, y), new Corner(-x, tipY, flangeEdge), new Corner(-cx, cy, fillet),
                }),
            };
        }
    }

    /// <summary>Channel (IfcUShapeProfileDef): web along Y at −X, flanges towards +X.</summary>
    /// <remarks>
    /// With a flange slope, <see cref="FlangeThickness"/> is measured at the centre of the bounding box, as the IFC figure shows, and the
    /// flanges thicken towards the web.
    /// </remarks>
    public sealed class UShapeProfile : ParameterizedProfile
    {
        /// <summary>Creates a channel.</summary>
        /// <param name="depth">Total depth.</param>
        /// <param name="flangeWidth">Width of the flanges, web included.</param>
        /// <param name="webThickness">Thickness of the web.</param>
        /// <param name="flangeThickness">Thickness of the flanges.</param>
        /// <param name="filletRadius">Radius between web and flanges, or null.</param>
        /// <param name="edgeRadius">Radius of the inner edges of the flange tips, or null.</param>
        /// <param name="flangeSlope">Slope of the inner faces of the flanges in radians, or null.</param>
        /// <param name="position">Position in the profile plane, or null.</param>
        /// <param name="name">Profile name, or null.</param>
        public UShapeProfile(double depth, double flangeWidth, double webThickness, double flangeThickness, double? filletRadius = null,
            double? edgeRadius = null, double? flangeSlope = null, Affine position = null, string name = null) : base(name, position)
        {
            Depth = Positive(depth, nameof(depth));
            FlangeWidth = Positive(flangeWidth, nameof(flangeWidth));
            WebThickness = Positive(webThickness, nameof(webThickness));
            FlangeThickness = Positive(flangeThickness, nameof(flangeThickness));
            FilletRadius = OptionalRadius(filletRadius, nameof(filletRadius));
            EdgeRadius = OptionalRadius(edgeRadius, nameof(edgeRadius));
            FlangeSlope = OptionalSlope(flangeSlope, nameof(flangeSlope));
            Require(webThickness < flangeWidth, "The web must be thinner than the flanges are wide.", nameof(webThickness));
            Require(2 * flangeThickness < depth, "The flanges must be thinner than half the depth.", nameof(flangeThickness));
            Build();
        }

        /// <summary>Total depth.</summary>
        public double Depth { get; }

        /// <summary>Width of the flanges, web included.</summary>
        public double FlangeWidth { get; }

        /// <summary>Thickness of the web.</summary>
        public double WebThickness { get; }

        /// <summary>Thickness of the flanges.</summary>
        public double FlangeThickness { get; }

        /// <summary>Radius between web and flanges; null when sharp.</summary>
        public double? FilletRadius { get; }

        /// <summary>Radius of the inner edges of the flange tips; null when sharp.</summary>
        public double? EdgeRadius { get; }

        /// <summary>Slope of the inner faces of the flanges, in radians; null when flat.</summary>
        public double? FlangeSlope { get; }

        internal override List<CompositeCurve> Outline()
        {
            double x = FlangeWidth / 2, y = Depth / 2, w = WebThickness, f = FlangeThickness, t = Math.Tan(FlangeSlope ?? 0);
            double fillet = FilletRadius ?? 0, edge = EdgeRadius ?? 0;
            // Inner face of the bottom flange: Y = −y + f − X·t, so the flange is f thick at X = 0.
            double tip = -y + f - x * t, root = -y + f + (x - w) * t;
            return new List<CompositeCurve>
            {
                RoundedLoop(new[]
                {
                    new Corner(-x, -y), new Corner(x, -y), new Corner(x, tip, edge), new Corner(-x + w, root, fillet),
                    new Corner(-x + w, -root, fillet), new Corner(x, -tip, edge), new Corner(x, y), new Corner(-x, y),
                }),
            };
        }
    }

    /// <summary>Lipped channel of constant wall thickness (IfcCShapeProfileDef): web along Y at −X, flanges towards +X, lips turned in.</summary>
    /// <remarks>
    /// The internal fillet radius rounds the inside of the four bends; the outside is rounded by that radius plus the wall thickness, so the
    /// wall stays of constant thickness. The lips are not rounded.
    /// </remarks>
    public sealed class CShapeProfile : ParameterizedProfile
    {
        /// <summary>Creates a lipped channel.</summary>
        /// <param name="depth">Total depth.</param>
        /// <param name="width">Total width.</param>
        /// <param name="wallThickness">Wall thickness.</param>
        /// <param name="girth">Length of the lips, wall included.</param>
        /// <param name="internalFilletRadius">Inside radius of the bends, or null.</param>
        /// <param name="position">Position in the profile plane, or null.</param>
        /// <param name="name">Profile name, or null.</param>
        public CShapeProfile(double depth, double width, double wallThickness, double girth, double? internalFilletRadius = null, Affine position = null,
            string name = null) : base(name, position)
        {
            Depth = Positive(depth, nameof(depth));
            Width = Positive(width, nameof(width));
            WallThickness = Positive(wallThickness, nameof(wallThickness));
            Girth = Positive(girth, nameof(girth));
            InternalFilletRadius = OptionalRadius(internalFilletRadius, nameof(internalFilletRadius));
            Require(2 * wallThickness < Math.Min(depth, width), "The wall must be thinner than half the depth and half the width.", nameof(wallThickness));
            Require(girth > wallThickness && 2 * girth < depth, "The lips must be longer than the wall is thick, and shorter than half the depth.", nameof(girth));
            Build();
        }

        /// <summary>Total depth.</summary>
        public double Depth { get; }

        /// <summary>Total width.</summary>
        public double Width { get; }

        /// <summary>Wall thickness.</summary>
        public double WallThickness { get; }

        /// <summary>Length of the lips.</summary>
        public double Girth { get; }

        /// <summary>Inside radius of the bends; null when sharp.</summary>
        public double? InternalFilletRadius { get; }

        internal override List<CompositeCurve> Outline()
        {
            double x = Width / 2, y = Depth / 2, t = WallThickness, g = Girth;
            double inner = InternalFilletRadius ?? 0, outer = InternalFilletRadius.HasValue ? inner + t : 0;
            return new List<CompositeCurve>
            {
                RoundedLoop(new[]
                {
                    new Corner(-x, -y, outer), new Corner(x, -y, outer), new Corner(x, -y + g), new Corner(x - t, -y + g),
                    new Corner(x - t, -y + t, inner), new Corner(-x + t, -y + t, inner), new Corner(-x + t, y - t, inner), new Corner(x - t, y - t, inner),
                    new Corner(x - t, y - g), new Corner(x, y - g), new Corner(x, y, outer), new Corner(-x, y, outer),
                }),
            };
        }
    }

    /// <summary>Z section (IfcZShapeProfileDef): web along Y, top flange towards −X, bottom flange towards +X.</summary>
    /// <remarks>Each flange reaches <see cref="FlangeWidth"/> from the web's centre line, as IfcOpenShell 0.8 draws it.</remarks>
    public sealed class ZShapeProfile : ParameterizedProfile
    {
        /// <summary>Creates a Z section.</summary>
        /// <param name="depth">Total depth.</param>
        /// <param name="flangeWidth">Width of each flange from the web's centre line.</param>
        /// <param name="webThickness">Thickness of the web.</param>
        /// <param name="flangeThickness">Thickness of the flanges.</param>
        /// <param name="filletRadius">Radius between web and flanges, or null.</param>
        /// <param name="edgeRadius">Radius of the inner edges of the flange tips, or null.</param>
        /// <param name="position">Position in the profile plane, or null.</param>
        /// <param name="name">Profile name, or null.</param>
        public ZShapeProfile(double depth, double flangeWidth, double webThickness, double flangeThickness, double? filletRadius = null,
            double? edgeRadius = null, Affine position = null, string name = null) : base(name, position)
        {
            Depth = Positive(depth, nameof(depth));
            FlangeWidth = Positive(flangeWidth, nameof(flangeWidth));
            WebThickness = Positive(webThickness, nameof(webThickness));
            FlangeThickness = Positive(flangeThickness, nameof(flangeThickness));
            FilletRadius = OptionalRadius(filletRadius, nameof(filletRadius));
            EdgeRadius = OptionalRadius(edgeRadius, nameof(edgeRadius));
            Require(webThickness / 2 < flangeWidth, "The flanges must reach beyond the web.", nameof(flangeWidth));
            Require(2 * flangeThickness < depth, "The flanges must be thinner than half the depth.", nameof(flangeThickness));
            Build();
        }

        /// <summary>Total depth.</summary>
        public double Depth { get; }

        /// <summary>Width of each flange from the web's centre line.</summary>
        public double FlangeWidth { get; }

        /// <summary>Thickness of the web.</summary>
        public double WebThickness { get; }

        /// <summary>Thickness of the flanges.</summary>
        public double FlangeThickness { get; }

        /// <summary>Radius between web and flanges; null when sharp.</summary>
        public double? FilletRadius { get; }

        /// <summary>Radius of the inner edges of the flange tips; null when sharp.</summary>
        public double? EdgeRadius { get; }

        internal override List<CompositeCurve> Outline()
        {
            double x = FlangeWidth, y = Depth / 2, w = WebThickness / 2, f = FlangeThickness, fillet = FilletRadius ?? 0, edge = EdgeRadius ?? 0;
            return new List<CompositeCurve>
            {
                RoundedLoop(new[]
                {
                    new Corner(-w, -y), new Corner(x, -y), new Corner(x, -y + f, edge), new Corner(w, -y + f, fillet),
                    new Corner(w, y), new Corner(-x, y), new Corner(-x, y - f, edge), new Corner(-w, y - f, fillet),
                }),
            };
        }
    }

    /// <summary>Crane rail of A shape: head, web and a wide foot (IfcCraneRailAShapeProfileDef, IFC2X3 only).</summary>
    /// <remarks>
    /// Drawn as IfcOpenShell 0.8 draws it: straight edges, without the <see cref="Radius"/> of the head, which is kept for writing. IFC4 and
    /// later have no crane rail profiles; files of those schemas get the outline as an arbitrary profile.
    /// </remarks>
    public sealed class CraneRailAShapeProfile : ParameterizedProfile
    {
        /// <summary>Creates an A-shaped crane rail; the names follow the IFC2X3 figure.</summary>
        public CraneRailAShapeProfile(double overallHeight, double baseWidth2, double? radius, double headWidth, double headDepth2, double headDepth3,
            double webThickness, double baseWidth4, double baseDepth1, double baseDepth2, double baseDepth3, Affine position = null, string name = null)
            : base(name, position)
        {
            OverallHeight = Positive(overallHeight, nameof(overallHeight));
            BaseWidth2 = Positive(baseWidth2, nameof(baseWidth2));
            Radius = radius.HasValue ? Positive(radius.Value, nameof(radius)) : (double?)null;
            HeadWidth = Positive(headWidth, nameof(headWidth));
            HeadDepth2 = Positive(headDepth2, nameof(headDepth2));
            HeadDepth3 = Positive(headDepth3, nameof(headDepth3));
            WebThickness = Positive(webThickness, nameof(webThickness));
            BaseWidth4 = Positive(baseWidth4, nameof(baseWidth4));
            BaseDepth1 = Positive(baseDepth1, nameof(baseDepth1));
            BaseDepth2 = Positive(baseDepth2, nameof(baseDepth2));
            BaseDepth3 = Positive(baseDepth3, nameof(baseDepth3));
            Build();
        }

        /// <summary>Total height.</summary>
        public double OverallHeight { get; }

        /// <summary>Width of the foot.</summary>
        public double BaseWidth2 { get; }

        /// <summary>Radius of the head edges, not drawn; null when not given.</summary>
        public double? Radius { get; }

        /// <summary>Width of the head.</summary>
        public double HeadWidth { get; }

        /// <summary>Depth from the top to where the head meets the web.</summary>
        public double HeadDepth2 { get; }

        /// <summary>Depth of the vertical sides of the head.</summary>
        public double HeadDepth3 { get; }

        /// <summary>Thickness of the web.</summary>
        public double WebThickness { get; }

        /// <summary>Width of the foot where its slope changes.</summary>
        public double BaseWidth4 { get; }

        /// <summary>Height of the vertical sides of the foot.</summary>
        public double BaseDepth1 { get; }

        /// <summary>Height from the bottom to where the foot meets the web.</summary>
        public double BaseDepth2 { get; }

        /// <summary>Height from the bottom to where the slope of the foot changes.</summary>
        public double BaseDepth3 { get; }

        internal override List<CompositeCurve> Outline()
        {
            double y = OverallHeight / 2, head = HeadWidth / 2, web = WebThickness / 2, foot = BaseWidth2 / 2, mid = BaseWidth4 / 2;
            return new List<CompositeCurve>
            {
                Polygon(-head, y, -head, y - HeadDepth3, -web, y - HeadDepth2, -web, -y + BaseDepth2, -mid, -y + BaseDepth3, -foot, -y + BaseDepth1,
                    -foot, -y, foot, -y, foot, -y + BaseDepth1, mid, -y + BaseDepth3, web, -y + BaseDepth2, web, y - HeadDepth2, head, y - HeadDepth3, head, y),
            };
        }
    }

    /// <summary>Crane rail of F shape: head and foot of equal width on a web (IfcCraneRailFShapeProfileDef, IFC2X3 only).</summary>
    /// <remarks>
    /// Drawn from the IFC2X3 figure with straight edges, without the <see cref="Radius"/> of the head, which is kept for writing; IfcOpenShell
    /// 0.8 does not draw this profile. IFC4 and later have no crane rail profiles; files of those schemas get the outline as an arbitrary profile.
    /// </remarks>
    public sealed class CraneRailFShapeProfile : ParameterizedProfile
    {
        /// <summary>Creates an F-shaped crane rail; the names follow the IFC2X3 figure.</summary>
        public CraneRailFShapeProfile(double overallHeight, double headWidth, double? radius, double headDepth2, double headDepth3, double webThickness,
            double baseDepth1, double baseDepth2, Affine position = null, string name = null) : base(name, position)
        {
            OverallHeight = Positive(overallHeight, nameof(overallHeight));
            HeadWidth = Positive(headWidth, nameof(headWidth));
            Radius = radius.HasValue ? Positive(radius.Value, nameof(radius)) : (double?)null;
            HeadDepth2 = Positive(headDepth2, nameof(headDepth2));
            HeadDepth3 = Positive(headDepth3, nameof(headDepth3));
            WebThickness = Positive(webThickness, nameof(webThickness));
            BaseDepth1 = Positive(baseDepth1, nameof(baseDepth1));
            BaseDepth2 = Positive(baseDepth2, nameof(baseDepth2));
            Build();
        }

        /// <summary>Total height.</summary>
        public double OverallHeight { get; }

        /// <summary>Width of the head and of the foot.</summary>
        public double HeadWidth { get; }

        /// <summary>Radius of the head edges, not drawn; null when not given.</summary>
        public double? Radius { get; }

        /// <summary>Depth from the top to where the head meets the web.</summary>
        public double HeadDepth2 { get; }

        /// <summary>Depth of the vertical sides of the head.</summary>
        public double HeadDepth3 { get; }

        /// <summary>Thickness of the web.</summary>
        public double WebThickness { get; }

        /// <summary>Height of the vertical sides of the foot.</summary>
        public double BaseDepth1 { get; }

        /// <summary>Height from the bottom to where the foot meets the web.</summary>
        public double BaseDepth2 { get; }

        internal override List<CompositeCurve> Outline()
        {
            double y = OverallHeight / 2, x = HeadWidth / 2, web = WebThickness / 2;
            return new List<CompositeCurve>
            {
                Polygon(-x, y, -x, y - HeadDepth3, -web, y - HeadDepth2, -web, -y + BaseDepth2, -x, -y + BaseDepth1, -x, -y,
                    x, -y, x, -y + BaseDepth1, web, -y + BaseDepth2, web, y - HeadDepth2, x, y - HeadDepth3, x, y),
            };
        }
    }
}
