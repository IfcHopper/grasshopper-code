using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using IfcHopper.Core.Geometry;

namespace IfcHopper.Core.Model
{
    /// <summary>What a dimension of a parameterised profile measures.</summary>
    public enum ProfileDimensionKind
    {
        /// <summary>A length, in metres in Core.</summary>
        Length,
        /// <summary>A slope angle, in radians.</summary>
        Angle,
    }

    /// <summary>One dimension of a <see cref="ProfileType"/>, named after its IFC attribute.</summary>
    public sealed class ProfileDimension
    {
        internal ProfileDimension(string name, ProfileDimensionKind kind, bool optional, string description)
        {
            Name = name;
            Kind = kind;
            IsOptional = optional;
            Description = description;
        }

        /// <summary>The IFC attribute name, e.g. OverallWidth.</summary>
        public string Name { get; }

        /// <summary>The name with spaces between its words, e.g. Overall Width.</summary>
        public string DisplayName => Regex.Replace(Name, "(?<=[a-z])(?=[A-Z])", " ");

        /// <summary>The capitals and digits of the name, e.g. OW or SA1.</summary>
        public string Nickname => new string(Name.Where(c => char.IsUpper(c) || char.IsDigit(c)).ToArray());

        /// <summary>Length or slope angle.</summary>
        public ProfileDimensionKind Kind { get; }

        /// <summary>True when the attribute is optional in IFC; such a dimension may be null.</summary>
        public bool IsOptional { get; }

        /// <summary>What the dimension measures, for tooltips.</summary>
        public string Description { get; }
    }

    /// <summary>
    /// A kind of parameterised profile with its dimensions in IFC attribute order: creates profiles from values and gives the values of
    /// a profile, so components and scripts handle every type the same way.
    /// </summary>
    /// <remarks>Values are lengths in metres and slope angles in radians, as in the profiles; null for an optional dimension not given.</remarks>
    public sealed class ProfileType
    {
        private readonly Func<double?[], Affine, string, ParameterizedProfile> _create;
        private readonly Func<ParameterizedProfile, double?[]> _values;

        private ProfileType(string name, string ifcClass, Type profileClass, string description, ProfileDimension[] dimensions,
            Func<double?[], Affine, string, ParameterizedProfile> create, Func<ParameterizedProfile, double?[]> values)
        {
            Name = name;
            IfcClass = ifcClass;
            ProfileClass = profileClass;
            Description = description;
            Dimensions = dimensions;
            _create = create;
            _values = values;
        }

        /// <summary>Short name, e.g. I or Rectangle Hollow.</summary>
        public string Name { get; }

        /// <summary>The IFC entity, e.g. IfcIShapeProfileDef.</summary>
        public string IfcClass { get; }

        /// <summary>The Core class of its profiles.</summary>
        public Type ProfileClass { get; }

        /// <summary>One sentence on the shape.</summary>
        public string Description { get; }

        /// <summary>The dimensions, in IFC attribute order.</summary>
        public IReadOnlyList<ProfileDimension> Dimensions { get; }

        /// <summary>True for the crane rail profiles, which only IFC2X3 has (later schemas get their outline).</summary>
        public bool OnlyIfc2x3 => IfcClass.StartsWith("IfcCraneRail", StringComparison.Ordinal);

        /// <summary>Creates a profile of this type.</summary>
        /// <param name="values">One value per dimension, in <see cref="Dimensions"/> order; null for an optional dimension not given.</param>
        /// <param name="position">Position in the profile plane, or null for the origin.</param>
        /// <param name="name">Profile name, or null.</param>
        /// <exception cref="ArgumentException">A count does not match, a required value is missing, or the values make no valid shape.</exception>
        public ParameterizedProfile Create(IReadOnlyList<double?> values, Affine position = null, string name = null)
        {
            if (values == null) throw new ArgumentNullException(nameof(values));
            if (values.Count != Dimensions.Count) throw new ArgumentException($"{Name} profiles need {Dimensions.Count} values.", nameof(values));
            for (int i = 0; i < values.Count; i++)
                if (values[i] == null && !Dimensions[i].IsOptional) throw new ArgumentException($"{Dimensions[i].DisplayName} is required.", nameof(values));
            return _create(values.ToArray(), position, name);
        }

        /// <summary>The values of <paramref name="profile"/>, in <see cref="Dimensions"/> order.</summary>
        /// <exception cref="ArgumentException">The profile is not of this type.</exception>
        public IReadOnlyList<double?> Values(ParameterizedProfile profile)
        {
            if (profile == null) throw new ArgumentNullException(nameof(profile));
            if (profile.GetType() != ProfileClass) throw new ArgumentException($"The profile is not a {Name} profile.", nameof(profile));
            return _values(profile);
        }

        /// <summary>All types, in toolbar order.</summary>
        public static IReadOnlyList<ProfileType> All { get; } = CreateAll();

        /// <summary>The type of <paramref name="profile"/>.</summary>
        public static ProfileType Of(ParameterizedProfile profile) => All.First(t => t.ProfileClass == profile.GetType());

        /// <summary>The type with this name or IFC entity name (ignoring case), or null.</summary>
        public static ProfileType Find(string name) =>
            All.FirstOrDefault(t => string.Equals(t.Name, name?.Trim(), StringComparison.OrdinalIgnoreCase) || string.Equals(t.IfcClass, name?.Trim(), StringComparison.OrdinalIgnoreCase));

        private static ProfileDimension L(string name, string description) => new ProfileDimension(name, ProfileDimensionKind.Length, false, description);
        private static ProfileDimension OL(string name, string description) => new ProfileDimension(name, ProfileDimensionKind.Length, true, description);
        private static ProfileDimension OA(string name, string description) => new ProfileDimension(name, ProfileDimensionKind.Angle, true, description);

        private const string Fillet = "Radius of the inside corners between web and flanges; empty or 0 for sharp corners.";
        private const string Edge = "Radius of the outer edges of the flanges; empty or 0 for sharp edges.";

        private static IReadOnlyList<ProfileType> CreateAll()
        {
            ProfileType T<TP>(string name, string ifcClass, string description, ProfileDimension[] dimensions, Func<double?[], Affine, string, TP> create,
                Func<TP, double?[]> values) where TP : ParameterizedProfile =>
                new ProfileType(name, ifcClass, typeof(TP), description, dimensions, create, p => values((TP)p));

            return new[]
            {
                T("Rectangle", "IfcRectangleProfileDef", "A rectangle centred on the origin.",
                    new[] { L("XDim", "Width along X."), L("YDim", "Height along Y.") },
                    (v, p, n) => new RectangleProfile(v[0].Value, v[1].Value, p, n), x => new double?[] { x.XDim, x.YDim }),
                T("Rounded Rectangle", "IfcRoundedRectangleProfileDef", "A rectangle with rounded corners.",
                    new[] { L("XDim", "Width along X."), L("YDim", "Height along Y."), L("RoundingRadius", "Radius of the four corners.") },
                    (v, p, n) => new RoundedRectangleProfile(v[0].Value, v[1].Value, v[2].Value, p, n), x => new double?[] { x.XDim, x.YDim, x.RoundingRadius }),
                T("Rectangle Hollow", "IfcRectangleHollowProfileDef", "A rectangular tube.",
                    new[] { L("XDim", "Outer width along X."), L("YDim", "Outer height along Y."), L("WallThickness", "Thickness of the walls."),
                        OL("InnerFilletRadius", "Radius of the inner corners."), OL("OuterFilletRadius", "Radius of the outer corners.") },
                    (v, p, n) => new RectangleHollowProfile(v[0].Value, v[1].Value, v[2].Value, v[3], v[4], p, n),
                    x => new[] { x.XDim, x.YDim, x.WallThickness, x.InnerFilletRadius, x.OuterFilletRadius }),
                T("Circle", "IfcCircleProfileDef", "A circle centred on the origin.",
                    new[] { L("Radius", "Radius.") },
                    (v, p, n) => new CircleProfile(v[0].Value, p, n), x => new double?[] { x.Radius }),
                T("Circle Hollow", "IfcCircleHollowProfileDef", "A round tube.",
                    new[] { L("Radius", "Outer radius."), L("WallThickness", "Thickness of the wall.") },
                    (v, p, n) => new CircleHollowProfile(v[0].Value, v[1].Value, p, n), x => new double?[] { x.Radius, x.WallThickness }),
                T("Ellipse", "IfcEllipseProfileDef", "An ellipse centred on the origin.",
                    new[] { L("SemiAxis1", "Semi-axis along X."), L("SemiAxis2", "Semi-axis along Y.") },
                    (v, p, n) => new EllipseProfile(v[0].Value, v[1].Value, p, n), x => new double?[] { x.SemiAxis1, x.SemiAxis2 }),
                T("Trapezium", "IfcTrapeziumProfileDef", "A trapezium with sides parallel to X, centred on its bounding box (deprecated in IFC 4.3).",
                    new[] { L("BottomXDim", "Length of the bottom side."), L("TopXDim", "Length of the top side."), L("YDim", "Height."),
                        new ProfileDimension("TopXOffset", ProfileDimensionKind.Length, false, "Offset of the start of the top side from the start of the bottom side, along X; may be negative.") },
                    (v, p, n) => new TrapeziumProfile(v[0].Value, v[1].Value, v[2].Value, v[3].Value, p, n), x => new double?[] { x.BottomXDim, x.TopXDim, x.YDim, x.TopXOffset }),
                T("I", "IfcIShapeProfileDef", "A symmetric I or H section.",
                    new[] { L("OverallWidth", "Width of the flanges."), L("OverallDepth", "Total depth."), L("WebThickness", "Thickness of the web."),
                        L("FlangeThickness", "Thickness of the flanges, at their tips when sloped."), OL("FilletRadius", Fillet), OL("FlangeEdgeRadius", Edge),
                        OA("FlangeSlope", "Slope of the inner faces of the flanges, in radians; thicker towards the web.") },
                    (v, p, n) => new IShapeProfile(v[0].Value, v[1].Value, v[2].Value, v[3].Value, v[4], v[5], v[6], p, n),
                    x => new[] { x.OverallWidth, x.OverallDepth, x.WebThickness, x.FlangeThickness, x.FilletRadius, x.FlangeEdgeRadius, x.FlangeSlope }),
                T("Asymmetric I", "IfcAsymmetricIShapeProfileDef", "An I section with different top and bottom flanges.",
                    new[] { L("BottomFlangeWidth", "Width of the bottom flange."), L("OverallDepth", "Total depth."), L("WebThickness", "Thickness of the web."),
                        L("BottomFlangeThickness", "Thickness of the bottom flange."), OL("BottomFlangeFilletRadius", Fillet), L("TopFlangeWidth", "Width of the top flange."),
                        OL("TopFlangeThickness", "Thickness of the top flange; empty for that of the bottom flange."), OL("TopFlangeFilletRadius", Fillet),
                        OL("BottomFlangeEdgeRadius", Edge), OA("BottomFlangeSlope", "Slope of the bottom flange, in radians."),
                        OL("TopFlangeEdgeRadius", Edge), OA("TopFlangeSlope", "Slope of the top flange, in radians.") },
                    (v, p, n) => new AsymmetricIShapeProfile(v[0].Value, v[1].Value, v[2].Value, v[3].Value, v[5].Value, v[6], v[4], v[7], v[8], v[9], v[10], v[11], p, n),
                    x => new[] { x.BottomFlangeWidth, x.OverallDepth, x.WebThickness, x.BottomFlangeThickness, x.BottomFlangeFilletRadius, x.TopFlangeWidth,
                        x.TopFlangeThickness, x.TopFlangeFilletRadius, x.BottomFlangeEdgeRadius, x.BottomFlangeSlope, x.TopFlangeEdgeRadius, x.TopFlangeSlope }),
                T("L", "IfcLShapeProfileDef", "An angle.",
                    new[] { L("Depth", "Length of the leg along Y."), OL("Width", "Length of the leg along X; empty for an equal angle."), L("Thickness", "Thickness of the legs."),
                        OL("FilletRadius", "Radius of the inside corner."), OL("EdgeRadius", "Radius of the leg tips."), OA("LegSlope", "Slope of the inner faces of the legs, in radians.") },
                    (v, p, n) => new LShapeProfile(v[0].Value, v[1], v[2].Value, v[3], v[4], v[5], p, n),
                    x => new[] { x.Depth, x.Width, x.Thickness, x.FilletRadius, x.EdgeRadius, x.LegSlope }),
                T("T", "IfcTShapeProfileDef", "A tee.",
                    new[] { L("Depth", "Total depth."), L("FlangeWidth", "Width of the flange."), L("WebThickness", "Thickness of the web, halfway down."),
                        L("FlangeThickness", "Thickness of the flange, a quarter of its width from the tips when sloped."), OL("FilletRadius", Fillet),
                        OL("FlangeEdgeRadius", Edge), OL("WebEdgeRadius", "Radius of the web tip edges."), OA("WebSlope", "Slope of the web faces, in radians."),
                        OA("FlangeSlope", "Slope of the inner faces of the flange, in radians.") },
                    (v, p, n) => new TShapeProfile(v[0].Value, v[1].Value, v[2].Value, v[3].Value, v[4], v[5], v[6], v[7], v[8], p, n),
                    x => new[] { x.Depth, x.FlangeWidth, x.WebThickness, x.FlangeThickness, x.FilletRadius, x.FlangeEdgeRadius, x.WebEdgeRadius, x.WebSlope, x.FlangeSlope }),
                T("U", "IfcUShapeProfileDef", "A channel open towards +X.",
                    new[] { L("Depth", "Total depth."), L("FlangeWidth", "Width of the flanges."), L("WebThickness", "Thickness of the web."),
                        L("FlangeThickness", "Thickness of the flanges, at the middle of their width when sloped."), OL("FilletRadius", Fillet), OL("EdgeRadius", Edge),
                        OA("FlangeSlope", "Slope of the inner faces of the flanges, in radians.") },
                    (v, p, n) => new UShapeProfile(v[0].Value, v[1].Value, v[2].Value, v[3].Value, v[4], v[5], v[6], p, n),
                    x => new[] { x.Depth, x.FlangeWidth, x.WebThickness, x.FlangeThickness, x.FilletRadius, x.EdgeRadius, x.FlangeSlope }),
                T("C", "IfcCShapeProfileDef", "A cold-formed lipped channel.",
                    new[] { L("Depth", "Total depth."), L("Width", "Width of the flanges."), L("WallThickness", "Thickness of the wall."), L("Girth", "Length of the lips."),
                        OL("InternalFilletRadius", "Radius of the inside of the bends.") },
                    (v, p, n) => new CShapeProfile(v[0].Value, v[1].Value, v[2].Value, v[3].Value, v[4], p, n),
                    x => new[] { x.Depth, x.Width, x.WallThickness, x.Girth, x.InternalFilletRadius }),
                T("Z", "IfcZShapeProfileDef", "A Z section.",
                    new[] { L("Depth", "Total depth."), L("FlangeWidth", "Width of each flange from the centre of the web."), L("WebThickness", "Thickness of the web."),
                        L("FlangeThickness", "Thickness of the flanges."), OL("FilletRadius", Fillet), OL("EdgeRadius", Edge) },
                    (v, p, n) => new ZShapeProfile(v[0].Value, v[1].Value, v[2].Value, v[3].Value, v[4], v[5], p, n),
                    x => new[] { x.Depth, x.FlangeWidth, x.WebThickness, x.FlangeThickness, x.FilletRadius, x.EdgeRadius }),
                T("Crane Rail A", "IfcCraneRailAShapeProfileDef", "An A-shaped crane rail (IFC2X3 only; later schemas get its outline).",
                    new[] { L("OverallHeight", "Total height."), L("BaseWidth2", "Width of the foot."), OL("Radius", "Radius of the head edges (kept, not drawn)."),
                        L("HeadWidth", "Width of the head."), L("HeadDepth2", "Depth from the top to where the head meets the web."), L("HeadDepth3", "Depth of the sides of the head."),
                        L("WebThickness", "Thickness of the web."), L("BaseWidth4", "Width of the foot where its slope changes."), L("BaseDepth1", "Height of the sides of the foot."),
                        L("BaseDepth2", "Height from the bottom to where the foot meets the web."), L("BaseDepth3", "Height from the bottom to where the slope of the foot changes.") },
                    (v, p, n) => new CraneRailAShapeProfile(v[0].Value, v[1].Value, v[2], v[3].Value, v[4].Value, v[5].Value, v[6].Value, v[7].Value, v[8].Value, v[9].Value, v[10].Value, p, n),
                    x => new[] { x.OverallHeight, x.BaseWidth2, x.Radius, x.HeadWidth, x.HeadDepth2, x.HeadDepth3, x.WebThickness, x.BaseWidth4, x.BaseDepth1, x.BaseDepth2, x.BaseDepth3 }),
                T("Crane Rail F", "IfcCraneRailFShapeProfileDef", "An F-shaped crane rail (IFC2X3 only; later schemas get its outline).",
                    new[] { L("OverallHeight", "Total height."), L("HeadWidth", "Width of the head and the foot."), OL("Radius", "Radius of the head edges (kept, not drawn)."),
                        L("HeadDepth2", "Depth from the top to where the head meets the web."), L("HeadDepth3", "Depth of the sides of the head."), L("WebThickness", "Thickness of the web."),
                        L("BaseDepth1", "Height of the sides of the foot."), L("BaseDepth2", "Height from the bottom to where the foot meets the web.") },
                    (v, p, n) => new CraneRailFShapeProfile(v[0].Value, v[1].Value, v[2], v[3].Value, v[4].Value, v[5].Value, v[6].Value, v[7].Value, p, n),
                    x => new[] { x.OverallHeight, x.HeadWidth, x.Radius, x.HeadDepth2, x.HeadDepth3, x.WebThickness, x.BaseDepth1, x.BaseDepth2 }),
            };
        }
    }
}
