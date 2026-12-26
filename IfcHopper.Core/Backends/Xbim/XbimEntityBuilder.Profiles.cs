using System;
using System.Collections.Generic;
using System.Linq;
using IfcHopper.Core.Geometry;
using IfcHopper.Core.IO;
using IfcHopper.Core.Model;
using Xbim.Ifc4.Interfaces;
using Xbim.Ifc4.MeasureResource;
using static IfcHopper.Core.Geometry.Vector3;

namespace IfcHopper.Core.Backends.Xbim
{
    /// <remarks>
    /// Profiles are written in the file's length and angle units, in the XY plane of the solid that uses them. What a schema lacks is written
    /// as the nearest profile that keeps the shape, with a warning (see docs/PARAMETRIC_GEOMETRY.md, "Profiles (step 2)"):
    /// <list type="bullet">
    /// <item>IFC2X3: mirrored profiles as derived profiles with a mirror operator; I-shape profiles with edge radii or slopes as arbitrary
    /// profiles of their outline; radii of 0, which its positive length measures cannot hold, left unset (the same sharp corner).</item>
    /// <item>IFC4 and later: crane rail profiles as arbitrary profiles of their outline.</item>
    /// <item>Before IFC 4.3: open cross profiles as open polylines.</item>
    /// <item>Every schema: derived profiles that shear as faceted arbitrary profiles; composite profiles nested in composite profiles flattened.</item>
    /// </list>
    /// </remarks>
    internal sealed partial class XbimEntityBuilder
    {
        /// <summary>Profiles written by this builder; profiles are immutable and compared by reference, so solids sharing a profile share its entity.</summary>
        private readonly Dictionary<Profile, IIfcProfileDef> _profiles = new Dictionary<Profile, IIfcProfileDef>();

        /// <summary>The entity of <paramref name="profile"/>, written once per profile and shared after that.</summary>
        /// <exception cref="ArgumentException">A curve of the profile does not lie in its XY plane.</exception>
        internal IIfcProfileDef NewProfile(Profile profile)
        {
            if (profile == null) throw new ArgumentNullException(nameof(profile));
            var cache = _asCurve ? _curveProfiles : _profiles;
            if (!cache.TryGetValue(profile, out var entity)) cache[profile] = entity = WriteProfile(profile);
            return entity;
        }

        /// <summary>Profiles written as curves (ProfileType CURVE) for IFC surfaces, kept apart from the areas solids share.</summary>
        private readonly Dictionary<Profile, IIfcProfileDef> _curveProfiles = new Dictionary<Profile, IIfcProfileDef>();

        /// <summary>Whether profiles are being written as curves, nested profiles included (IfcDerivedProfileDef and IfcCompositeProfileDef keep the type of their parts).</summary>
        private bool _asCurve;

        /// <summary>
        /// The profile written with ProfileType CURVE, as the swept curve of an IFC surface (IFC 4.3 IfcSweptSurface.SweptCurveType). Check
        /// <see cref="CurveWritable"/> first.
        /// </summary>
        internal IIfcProfileDef NewCurveProfile(Profile profile)
        {
            var outer = _asCurve;
            _asCurve = true;
            try { return NewProfile(profile); }
            finally { _asCurve = outer; }
        }

        /// <summary>
        /// Whether a profile can be written as a curve: an arbitrary profile with holes cannot (IfcArbitraryProfileDefWithVoids requires AREA),
        /// nor anything made of one, nor a shearing derived profile, written as a faceted arbitrary profile that may have holes.
        /// </summary>
        internal static bool CurveWritable(Profile profile)
        {
            switch (profile)
            {
                case ArbitraryProfile arbitrary: return arbitrary.Holes.Count == 0;
                case MirroredProfile mirrored: return CurveWritable(mirrored.Parent);
                case DerivedProfile derived: return !IsShear(derived.Operator) && CurveWritable(derived.Parent);
                case CompositeProfile composite: return composite.Profiles.All(CurveWritable);
                default: return true;
            }
        }

        /// <summary>AREA, or CURVE while writing a profile as a curve.</summary>
        private IfcProfileTypeEnum AreaType => _asCurve ? IfcProfileTypeEnum.CURVE : IfcProfileTypeEnum.AREA;

        private IIfcProfileDef WriteProfile(Profile profile)
        {
            switch (profile)
            {
                case ArbitraryProfile arbitrary:
                    return NewArbitraryProfile(arbitrary.Outer, arbitrary.Holes, arbitrary.Name);
                case CenterLineProfile centre:
                    return New<IIfcCenterLineProfileDef>(p =>
                    {
                        SetProfile(p, centre);
                        p.Curve = NewCurve(centre.Curve, false);
                        p.Thickness = new IfcPositiveLengthMeasure(centre.Thickness * _fromMetres);
                    });
                case OpenProfile open:
                    return NewOpenProfile(open.Curve, open.Name);
                case OpenCrossProfile cross:
                    return NewOpenCrossProfile(cross);
                case MirroredProfile mirrored:
                    if (_schema != IfcSchema.Ifc2x3)
                        return New<IIfcMirroredProfileDef>(p =>
                        {
                            // The Operator of IfcMirroredProfileDef is derived (a mirror about the Y axis), not stored.
                            SetProfile(p, mirrored);
                            p.ParentProfile = NewProfile(mirrored.Parent);
                            if (mirrored.Label != null) p.Label = mirrored.Label;
                        });
                    Warn($"Mirrored profiles are written as derived profiles with a mirror operator ({SchemaName} has no IfcMirroredProfileDef).");
                    return NewDerivedProfile(mirrored, mirrored.Parent, MirroredProfile.Mirror, mirrored.Label);
                case DerivedProfile derived:
                    if (IsShear(derived.Operator))
                    {
                        Warn("Derived profiles that shear their parent are written as faceted arbitrary profiles (IFC profile operators cannot shear).");
                        return WriteProfile(Faceted(derived));
                    }
                    return NewDerivedProfile(derived, derived.Parent, derived.Operator, derived.Label);
                case CompositeProfile composite:
                    return NewCompositeProfile(composite);
                case CraneRailAShapeProfile _:
                case CraneRailFShapeProfile _:
                    if (_schema == IfcSchema.Ifc2x3) return NewCraneRail((ParameterizedProfile)profile);
                    Warn($"Crane rail profiles are written as arbitrary profiles of their outline, without their dimensions and head radius ({SchemaName} has no crane rail profiles).");
                    return WriteProfile(OutlineProfile((ParameterizedProfile)profile));
                case ParameterizedProfile parameterized:
                    return NewParameterizedProfile(parameterized);
                default:
                    throw new NotSupportedException($"{profile.GetType().Name} cannot be written to IFC.");
            }
        }

        /// <summary>Profile type (AREA or CURVE, as IfcDerivedProfileDef and IfcCompositeProfileDef require it to match their parts) and name.</summary>
        private void SetProfile(IIfcProfileDef entity, Profile source)
        {
            entity.ProfileType = source.IsCurve ? IfcProfileTypeEnum.CURVE : AreaType;
            if (source.Name != null) entity.ProfileName = source.Name;
        }

        private IIfcProfileDef NewArbitraryProfile(CompositeCurve outer, IReadOnlyList<CompositeCurve> holes, string name)
        {
            if (holes.Count == 0)
                return New<IIfcArbitraryClosedProfileDef>(p =>
                {
                    p.ProfileType = AreaType;
                    if (name != null) p.ProfileName = name;
                    p.OuterCurve = NewClosedCurve(outer);
                });
            return New<IIfcArbitraryProfileDefWithVoids>(p =>
            {
                p.ProfileType = IfcProfileTypeEnum.AREA;
                if (name != null) p.ProfileName = name;
                p.OuterCurve = NewClosedCurve(outer);
                p.InnerCurves.AddRange(holes.Select(NewClosedCurve));
            });
        }

        private IIfcProfileDef NewOpenProfile(CompositeCurve curve, string name) =>
            New<IIfcArbitraryOpenProfileDef>(p =>
            {
                p.ProfileType = IfcProfileTypeEnum.CURVE;
                if (name != null) p.ProfileName = name;
                p.Curve = NewCurve(curve, false);
            });

        private IIfcProfileDef NewOpenCrossProfile(OpenCrossProfile cross)
        {
            if (_schema == IfcSchema.Ifc4x3)
                return _ifc.Instances.New<global::Xbim.Ifc4x3.ProfileResource.IfcOpenCrossProfileDef>(p =>
                {
                    p.ProfileType = global::Xbim.Ifc4x3.ProfileResource.IfcProfileTypeEnum.CURVE;
                    if (cross.Name != null) p.ProfileName = cross.Name;
                    p.HorizontalWidths = cross.HorizontalWidths;
                    p.Widths.AddRange(cross.Widths.Select(w => new global::Xbim.Ifc4x3.MeasureResource.IfcNonNegativeLengthMeasure(w * _fromMetres)));
                    p.Slopes.AddRange(cross.Slopes.Select(s => new global::Xbim.Ifc4x3.MeasureResource.IfcPlaneAngleMeasure(s / _units.Angle.ToSi)));
                    if (cross.Tags != null) p.Tags.AddRange(cross.Tags.Select(t => new global::Xbim.Ifc4x3.MeasureResource.IfcLabel(t)));
                    var offset = cross.OffsetPoint;
                    if (offset != null) p.OffsetPoint = (global::Xbim.Ifc4x3.GeometryResource.IfcCartesianPoint)NewPoint2D(offset);
                });

            Warn($"Open cross profiles are written as open polylines through their points, without their widths, slopes and tags ({SchemaName} has no IfcOpenCrossProfileDef).");
            var points = new List<double[]>();
            foreach (var point in cross.Lines().Single())
                if (points.Count == 0 || !Same(points[points.Count - 1], point)) points.Add(point);
            if (points.Count < 2) throw new ArgumentException("An open cross profile whose widths are all 0 has no line to write.");
            return NewOpenProfile(new CompositeCurve(new[] { new PolylineSegment(points) }), cross.Name);
        }

        private IIfcProfileDef NewDerivedProfile(Profile source, Profile parent, Affine transform, string label) =>
            New<IIfcDerivedProfileDef>(p =>
            {
                SetProfile(p, source);
                p.ParentProfile = NewProfile(parent);
                p.Operator = NewOperator(transform);
                if (label != null) p.Label = label;
            });

        /// <summary>Whether a profile operator's axes are not perpendicular, which no IfcCartesianTransformationOperator2D can express.</summary>
        private static bool IsShear(Affine transform)
        {
            double[] x = transform.X, y = transform.Y;
            return Math.Abs(Dot(x, y)) > 1e-9 * Math.Sqrt(Dot(x, x) * Dot(y, y));
        }

        /// <summary>
        /// The operator of a transform in the XY plane without shear. Axis1 and Axis2 are written only when they differ from the defaults
        /// (+X, and Axis1 turned a quarter counterclockwise), so a mirror writes Axis2 (IfcBaseAxis turns the second axis to its side);
        /// unequal scales along the axes need the non-uniform operator.
        /// </summary>
        private IIfcCartesianTransformationOperator2D NewOperator(Affine transform)
        {
            double[] x = transform.X, y = transform.Y;
            double sx = Math.Sqrt(Dot(x, x)), sy = Math.Sqrt(Dot(y, y));
            double[] ux = { x[0] / sx, x[1] / sx }, uy = { y[0] / sy, y[1] / sy };
            var uniform = Math.Abs(sx - sy) <= 1e-12 * Math.Max(sx, sy);
            var op = uniform ? New<IIfcCartesianTransformationOperator2D>("IfcCartesianTransformationOperator2D")
                : New<IIfcCartesianTransformationOperator2DnonUniform>();
            if (Math.Abs(ux[0] - 1) > 1e-12 || Math.Abs(ux[1]) > 1e-12) op.Axis1 = NewDirection(ux);
            if (Math.Abs(uy[0] + ux[1]) > 1e-12 || Math.Abs(uy[1] - ux[0]) > 1e-12) op.Axis2 = NewDirection(uy);
            op.LocalOrigin = NewPoint2D(transform.Origin);
            if (Math.Abs(sx - 1) > 1e-12) op.Scale = sx;
            if (!uniform) ((IIfcCartesianTransformationOperator2DnonUniform)op).Scale2 = sy;
            return op;
        }

        /// <summary>
        /// A composite of the profiles of <paramref name="composite"/>, with nested composites flattened (IfcCompositeProfileDef.NoRecursion).
        /// Its Profiles are a SET, so a profile given twice is written twice.
        /// </summary>
        private IIfcProfileDef NewCompositeProfile(CompositeProfile composite)
        {
            var parts = new List<Profile>();
            void Flatten(CompositeProfile c)
            {
                foreach (var part in c.Profiles)
                    if (part is CompositeProfile inner) Flatten(inner);
                    else parts.Add(part);
            }
            Flatten(composite);
            if (composite.Profiles.Any(p => p is CompositeProfile))
                Warn("Composite profiles inside composite profiles are written as one composite profile, without the inner labels (IFC does not nest composite profiles).");

            var written = new List<IIfcProfileDef>();
            foreach (var part in parts)
            {
                var entity = NewProfile(part);
                written.Add(written.Contains(entity) ? WriteProfile(part) : entity);
            }
            return New<IIfcCompositeProfileDef>(p =>
            {
                SetProfile(p, composite);
                p.Profiles.AddRange(written);
                if (composite.Label != null) p.Label = composite.Label;
            });
        }

        /// <summary>An arbitrary profile of the exact outline of a parameterised profile, at its position; for types a schema lacks.</summary>
        private static Profile OutlineProfile(ParameterizedProfile profile)
        {
            var loops = profile.Outline();
            if (profile.Position != null) loops = loops.Select(l => l.Transform(profile.Position)).ToList();
            return new ArbitraryProfile(loops[0], loops.Skip(1), profile.Name);
        }

        /// <summary>The profile as polygons (areas) or polylines (curves), for transforms IFC cannot express.</summary>
        private static Profile Faceted(Profile profile)
        {
            CompositeCurve Loop(List<double[]> points) => new CompositeCurve(new[] { new PolylineSegment(points.Concat(new[] { points[0] })) });
            var parts = profile.IsCurve
                ? profile.Lines().Select(l => (Profile)new OpenProfile(new CompositeCurve(new[] { new PolylineSegment(l) }), profile.Name)).ToList()
                : profile.Regions().Select(r => (Profile)new ArbitraryProfile(Loop(r.Outer), r.Holes.Select(Loop), profile.Name)).ToList();
            return parts.Count == 1 ? parts[0] : new CompositeProfile(parts, profile.Name);
        }

        private IIfcProfileDef NewParameterizedProfile(ParameterizedProfile profile)
        {
            switch (profile)
            {
                case RoundedRectangleProfile r:
                    return Parameterized<IIfcRoundedRectangleProfileDef>(r, p =>
                    {
                        p.XDim = Length(r.XDim);
                        p.YDim = Length(r.YDim);
                        p.RoundingRadius = Length(r.RoundingRadius);
                    });
                case RectangleHollowProfile h:
                    return Parameterized<IIfcRectangleHollowProfileDef>(h, p =>
                    {
                        p.XDim = Length(h.XDim);
                        p.YDim = Length(h.YDim);
                        p.WallThickness = Length(h.WallThickness);
                        p.InnerFilletRadius = Radius(h.InnerFilletRadius);
                        p.OuterFilletRadius = Radius(h.OuterFilletRadius);
                    });
                case RectangleProfile r:
                    return Parameterized<IIfcRectangleProfileDef>(r, p =>
                    {
                        p.XDim = Length(r.XDim);
                        p.YDim = Length(r.YDim);
                    });
                case CircleHollowProfile h:
                    return Parameterized<IIfcCircleHollowProfileDef>(h, p =>
                    {
                        p.Radius = Length(h.Radius);
                        p.WallThickness = Length(h.WallThickness);
                    });
                case CircleProfile c:
                    return Parameterized<IIfcCircleProfileDef>(c, p => p.Radius = Length(c.Radius));
                case EllipseProfile e:
                    return Parameterized<IIfcEllipseProfileDef>(e, p =>
                    {
                        p.SemiAxis1 = Length(e.SemiAxis1);
                        p.SemiAxis2 = Length(e.SemiAxis2);
                    });
                case TrapeziumProfile t:
                    return Parameterized<IIfcTrapeziumProfileDef>(t, p =>
                    {
                        p.BottomXDim = Length(t.BottomXDim);
                        p.TopXDim = Length(t.TopXDim);
                        p.YDim = Length(t.YDim);
                        p.TopXOffset = new IfcLengthMeasure(t.TopXOffset * _fromMetres);
                    });
                case IShapeProfile i:
                    if (_schema == IfcSchema.Ifc2x3 && (i.FlangeEdgeRadius > 0 || i.FlangeSlope.GetValueOrDefault() != 0)) return IShapeOutline(i);
                    return Parameterized<IIfcIShapeProfileDef>(i, p =>
                    {
                        p.OverallWidth = Length(i.OverallWidth);
                        p.OverallDepth = Length(i.OverallDepth);
                        p.WebThickness = Length(i.WebThickness);
                        p.FlangeThickness = Length(i.FlangeThickness);
                        p.FilletRadius = Radius(i.FilletRadius);
                        if (_schema == IfcSchema.Ifc2x3) return;
                        p.FlangeEdgeRadius = Radius(i.FlangeEdgeRadius);
                        p.FlangeSlope = Angle(i.FlangeSlope);
                    });
                case AsymmetricIShapeProfile a:
                    if (_schema == IfcSchema.Ifc2x3 && (a.BottomFlangeEdgeRadius > 0 || a.TopFlangeEdgeRadius > 0
                        || a.BottomFlangeSlope.GetValueOrDefault() != 0 || a.TopFlangeSlope.GetValueOrDefault() != 0))
                        return IShapeOutline(a);
                    return Parameterized<IIfcAsymmetricIShapeProfileDef>(a, p =>
                    {
                        // In IFC2X3 xBIM maps the bottom flange to the attributes inherited from IfcIShapeProfileDef.
                        p.BottomFlangeWidth = Length(a.BottomFlangeWidth);
                        p.OverallDepth = Length(a.OverallDepth);
                        p.WebThickness = Length(a.WebThickness);
                        p.BottomFlangeThickness = Length(a.BottomFlangeThickness);
                        p.BottomFlangeFilletRadius = Radius(a.BottomFlangeFilletRadius);
                        p.TopFlangeWidth = Length(a.TopFlangeWidth);
                        if (a.TopFlangeThickness != null) p.TopFlangeThickness = Length(a.TopFlangeThickness.Value);
                        p.TopFlangeFilletRadius = Radius(a.TopFlangeFilletRadius);
                        if (_schema == IfcSchema.Ifc2x3) return;
                        p.BottomFlangeEdgeRadius = Radius(a.BottomFlangeEdgeRadius);
                        p.BottomFlangeSlope = Angle(a.BottomFlangeSlope);
                        p.TopFlangeEdgeRadius = Radius(a.TopFlangeEdgeRadius);
                        p.TopFlangeSlope = Angle(a.TopFlangeSlope);
                    });
                case LShapeProfile l:
                    return Parameterized<IIfcLShapeProfileDef>(l, p =>
                    {
                        p.Depth = Length(l.Depth);
                        if (l.Width != null) p.Width = Length(l.Width.Value);
                        p.Thickness = Length(l.Thickness);
                        p.FilletRadius = Radius(l.FilletRadius);
                        p.EdgeRadius = Radius(l.EdgeRadius);
                        p.LegSlope = Angle(l.LegSlope);
                    });
                case TShapeProfile t:
                    return Parameterized<IIfcTShapeProfileDef>(t, p =>
                    {
                        p.Depth = Length(t.Depth);
                        p.FlangeWidth = Length(t.FlangeWidth);
                        p.WebThickness = Length(t.WebThickness);
                        p.FlangeThickness = Length(t.FlangeThickness);
                        p.FilletRadius = Radius(t.FilletRadius);
                        p.FlangeEdgeRadius = Radius(t.FlangeEdgeRadius);
                        p.WebEdgeRadius = Radius(t.WebEdgeRadius);
                        p.WebSlope = Angle(t.WebSlope);
                        p.FlangeSlope = Angle(t.FlangeSlope);
                    });
                case UShapeProfile u:
                    return Parameterized<IIfcUShapeProfileDef>(u, p =>
                    {
                        p.Depth = Length(u.Depth);
                        p.FlangeWidth = Length(u.FlangeWidth);
                        p.WebThickness = Length(u.WebThickness);
                        p.FlangeThickness = Length(u.FlangeThickness);
                        p.FilletRadius = Radius(u.FilletRadius);
                        p.EdgeRadius = Radius(u.EdgeRadius);
                        p.FlangeSlope = Angle(u.FlangeSlope);
                    });
                case CShapeProfile c:
                    return Parameterized<IIfcCShapeProfileDef>(c, p =>
                    {
                        p.Depth = Length(c.Depth);
                        p.Width = Length(c.Width);
                        p.WallThickness = Length(c.WallThickness);
                        p.Girth = Length(c.Girth);
                        p.InternalFilletRadius = Radius(c.InternalFilletRadius);
                    });
                case ZShapeProfile z:
                    return Parameterized<IIfcZShapeProfileDef>(z, p =>
                    {
                        p.Depth = Length(z.Depth);
                        p.FlangeWidth = Length(z.FlangeWidth);
                        p.WebThickness = Length(z.WebThickness);
                        p.FlangeThickness = Length(z.FlangeThickness);
                        p.FilletRadius = Radius(z.FilletRadius);
                        p.EdgeRadius = Radius(z.EdgeRadius);
                    });
                default:
                    throw new NotSupportedException($"{profile.GetType().Name} cannot be written to IFC.");
            }
        }

        private IIfcProfileDef IShapeOutline(ParameterizedProfile profile)
        {
            Warn("I-shape profiles with flange edge radii or slopes are written as arbitrary profiles of their outline, without their dimensions (IFC2X3 I-shape profiles have neither).");
            return WriteProfile(OutlineProfile(profile));
        }

        /// <summary>A parameterised profile with its type, name and position; IFC2X3 requires the position, later schemas leave it out at the origin.</summary>
        private T Parameterized<T>(ParameterizedProfile profile, Action<T> init) where T : class, IIfcParameterizedProfileDef =>
            New<T>(p =>
            {
                SetProfile(p, profile);
                var position = profile.Position ?? (_schema == IfcSchema.Ifc2x3 ? Affine.Identity : null);
                if (position != null) p.Position = NewAxis2D(position.Origin, position.X);
                init(p);
            });

        private IfcPositiveLengthMeasure Length(double metres) => new IfcPositiveLengthMeasure(metres * _fromMetres);

        /// <summary>An optional radius; in IFC2X3, whose radii are positive length measures, a radius of 0 (a sharp corner) is left unset.</summary>
        private IfcNonNegativeLengthMeasure? Radius(double? metres) =>
            metres == null || (metres == 0 && _schema == IfcSchema.Ifc2x3) ? (IfcNonNegativeLengthMeasure?)null : new IfcNonNegativeLengthMeasure(metres.Value * _fromMetres);

        private IfcPlaneAngleMeasure? Angle(double? radians) => radians == null ? (IfcPlaneAngleMeasure?)null : new IfcPlaneAngleMeasure(radians.Value / _units.Angle.ToSi);

        private IIfcProfileDef NewCraneRail(ParameterizedProfile profile)
        {
            // IFC2X3 only: these classes have no IFC4 interface, so they are written with their IFC2X3 classes and measures.
            global::Xbim.Ifc2x3.MeasureResource.IfcPositiveLengthMeasure L(double metres) => new global::Xbim.Ifc2x3.MeasureResource.IfcPositiveLengthMeasure(metres * _fromMetres);
            global::Xbim.Ifc2x3.MeasureResource.IfcPositiveLengthMeasure? R(double? metres) => metres == null ? (global::Xbim.Ifc2x3.MeasureResource.IfcPositiveLengthMeasure?)null : L(metres.Value);
            var position = (global::Xbim.Ifc2x3.GeometryResource.IfcAxis2Placement2D)NewAxis2D((profile.Position ?? Affine.Identity).Origin, (profile.Position ?? Affine.Identity).X);
            var name = profile.Name == null ? (global::Xbim.Ifc2x3.MeasureResource.IfcLabel?)null : new global::Xbim.Ifc2x3.MeasureResource.IfcLabel(profile.Name);
            const global::Xbim.Ifc2x3.ProfileResource.IfcProfileTypeEnum area = global::Xbim.Ifc2x3.ProfileResource.IfcProfileTypeEnum.AREA;
            switch (profile)
            {
                case CraneRailAShapeProfile a:
                    return _ifc.Instances.New<global::Xbim.Ifc2x3.ProfileResource.IfcCraneRailAShapeProfileDef>(p =>
                    {
                        p.ProfileType = area;
                        p.ProfileName = name;
                        p.Position = position;
                        p.OverallHeight = L(a.OverallHeight);
                        p.BaseWidth2 = L(a.BaseWidth2);
                        p.Radius = R(a.Radius);
                        p.HeadWidth = L(a.HeadWidth);
                        p.HeadDepth2 = L(a.HeadDepth2);
                        p.HeadDepth3 = L(a.HeadDepth3);
                        p.WebThickness = L(a.WebThickness);
                        p.BaseWidth4 = L(a.BaseWidth4);
                        p.BaseDepth1 = L(a.BaseDepth1);
                        p.BaseDepth2 = L(a.BaseDepth2);
                        p.BaseDepth3 = L(a.BaseDepth3);
                    });
                case CraneRailFShapeProfile f:
                    return _ifc.Instances.New<global::Xbim.Ifc2x3.ProfileResource.IfcCraneRailFShapeProfileDef>(p =>
                    {
                        p.ProfileType = area;
                        p.ProfileName = name;
                        p.Position = position;
                        p.OverallHeight = L(f.OverallHeight);
                        p.HeadWidth = L(f.HeadWidth);
                        p.Radius = R(f.Radius);
                        p.HeadDepth2 = L(f.HeadDepth2);
                        p.HeadDepth3 = L(f.HeadDepth3);
                        p.WebThickness = L(f.WebThickness);
                        p.BaseDepth1 = L(f.BaseDepth1);
                        p.BaseDepth2 = L(f.BaseDepth2);
                    });
                default:
                    throw new NotSupportedException($"{profile.GetType().Name} is not a crane rail profile.");
            }
        }

        private IIfcAxis2Placement2D NewAxis2D(double[] origin, double[] x) =>
            New<IIfcAxis2Placement2D>(a =>
            {
                a.Location = NewPoint2D(origin);
                if (Math.Abs(x[0] - 1) > 1e-12 || Math.Abs(x[1]) > 1e-12) a.RefDirection = NewDirection(new[] { x[0], x[1] });
            });

        /// <summary>A 2D point from the X and Y of a point in metres.</summary>
        private IIfcCartesianPoint NewPoint2D(double[] point) => NewPoint(new[] { point[0] * _fromMetres, point[1] * _fromMetres });

        // ---- Curves ----

        /// <summary>
        /// A closed boundary: a whole circle or ellipse as an IfcCircle or IfcEllipse, as the reader takes it back; any other curve closed
        /// by a straight line when it does not end where it starts.
        /// </summary>
        private IIfcCurve NewClosedCurve(CompositeCurve curve)
        {
            if (curve.Segments.Count == 1 && curve.Segments[0] is ArcSegment arc && Math.Abs(Math.Abs(arc.Sweep) - 2 * Math.PI) < 1e-12)
            {
                CheckInPlane(arc);
                var flat = Flat(arc);
                return NewConic(arc, flat.Origin, flat.X);
            }
            return NewCurve(curve, true);
        }

        /// <summary>
        /// A curve in the XY plane, in the file's units: an IfcIndexedPolyCurve of line and arc indices (IFC4 and later) when it has only
        /// lines and circular arcs; else an IfcPolyline when it has only lines, or an IfcCompositeCurve of polylines, trimmed circles and
        /// ellipses and B-splines (IFC2X3 has no indexed poly curves; IfcArcIndex takes only circular arcs). IFC2X3 has no B-splines with
        /// knots either, so there they are faceted into polylines, with a warning. Gaps between segments are bridged by straight lines, as
        /// <see cref="CompositeCurve"/> draws them.
        /// </summary>
        /// <param name="close">Close the curve with a straight line when it does not end where it starts.</param>
        /// <param name="indexed">False where the schema does not take an IfcIndexedPolyCurve: an IfcCompositeCurve is written instead.</param>
        /// <exception cref="ArgumentException">The curve does not lie in the XY plane.</exception>
        private IIfcBoundedCurve NewCurve(CompositeCurve curve, bool close, bool indexed = true)
        {
            var pieces = Pieces(curve, close);
            if (_schema == IfcSchema.Ifc2x3 && pieces.Any(p => p is NurbsSegment))
            {
                Warn("NURBS profile curves are written as polylines through their faceted points (IFC2X3 has no B-spline curves with knots).");
                pieces = pieces.Select(p => p is NurbsSegment nurbs ? new PolylineSegment(nurbs.Points()) : p).ToList();
            }
            var nurbsCurves = pieces.Any(p => p is NurbsSegment);
            var closed = Same(pieces[0].StartPoint, pieces[pieces.Count - 1].EndPoint);
            var arcs = pieces.OfType<ArcSegment>().ToList();
            if (indexed && _schema != IfcSchema.Ifc2x3 && !nurbsCurves && arcs.All(IsCircle)) return NewIndexedPolyCurve(pieces);
            if (arcs.Count == 0 && !nurbsCurves) return NewPolyline(pieces.SelectMany(p => ((PolylineSegment)p).Vertices).ToList());
            return NewCompositeCurve(pieces, closed);
        }

        /// <summary>The segments to write: gaps and the closing bridged by lines, arcs over a half turn split in two (so that three points or two trims define each).</summary>
        private static List<CurveSegment> Pieces(CompositeCurve curve, bool close)
        {
            var pieces = new List<CurveSegment>();
            double[] end = null;
            foreach (var segment in curve.Segments)
            {
                CheckInPlane(segment);
                var start = segment.StartPoint;
                if (end != null && !Same(start, end)) pieces.Add(new PolylineSegment(new[] { end, start }));
                if (segment is ArcSegment arc && Math.Abs(arc.Sweep) > Math.PI + 1e-9)
                {
                    var half = arc.Sweep / 2;
                    var middle = arc.At(arc.StartAngle + half);
                    pieces.Add(new ArcSegment(arc.Position, arc.SemiAxis1, arc.SemiAxis2, arc.StartAngle, half, start, middle));
                    pieces.Add(new ArcSegment(arc.Position, arc.SemiAxis1, arc.SemiAxis2, arc.StartAngle + half, half, middle, arc.EndPoint));
                }
                else pieces.Add(segment);
                end = segment.EndPoint;
            }
            var first = pieces[0].StartPoint;
            if (close && !Same(first, end)) pieces.Add(new PolylineSegment(new[] { end, first }));
            return pieces;
        }

        private static void CheckInPlane(CurveSegment segment)
        {
            bool InPlane(IEnumerable<double[]> points) => points.All(p => Math.Abs(p[2]) < 1e-9);
            var inPlane = segment is ArcSegment arc ? Math.Abs(arc.Position.Origin[2]) < 1e-9 && Math.Abs(Math.Abs(arc.Position.Z[2]) - 1) < 1e-9
                : segment is NurbsSegment nurbs ? InPlane(nurbs.ControlPoints)
                : InPlane(((PolylineSegment)segment).Vertices);
            if (!inPlane) throw new ArgumentException("Profile curves must lie in the XY plane of the profile.");
        }

        private static bool IsCircle(ArcSegment arc) => Math.Abs(arc.SemiAxis1 - arc.SemiAxis2) <= 1e-12 * arc.SemiAxis1;

        /// <summary>
        /// The arc's centre, X axis, start angle and sweep in a frame whose Z is +Z, as an IfcAxis2Placement2D needs: an arc whose frame
        /// faces −Z runs the other way round, so its angles change sign.
        /// </summary>
        private static (double[] Origin, double[] X, double Start, double Sweep) Flat(ArcSegment arc) =>
            arc.Position.Z[2] > 0 ? (arc.Position.Origin, arc.Position.X, arc.StartAngle, arc.Sweep)
                : (arc.Position.Origin, arc.Position.X, -arc.StartAngle, -arc.Sweep);

        private IIfcConic NewConic(ArcSegment arc, double[] origin, double[] x)
        {
            var position = NewAxis2D(origin, x);
            if (IsCircle(arc))
                return New<IIfcCircle>(c =>
                {
                    c.Position = position;
                    c.Radius = Length(arc.SemiAxis1);
                });
            return New<IIfcEllipse>(e =>
            {
                e.Position = position;
                e.SemiAxis1 = Length(arc.SemiAxis1);
                e.SemiAxis2 = Length(arc.SemiAxis2);
            });
        }

        private IIfcPolyline NewPolyline(List<double[]> vertices)
        {
            // Consecutive segments repeat their joint, written once; a closed polyline ends on its first point entity.
            var kept = new List<double[]>();
            foreach (var vertex in vertices)
                if (kept.Count == 0 || !Same(kept[kept.Count - 1], vertex)) kept.Add(vertex);
            var closed = kept.Count > 2 && Same(kept[0], kept[kept.Count - 1]);
            var points = kept.Take(closed ? kept.Count - 1 : kept.Count).Select(NewPoint2D).ToList();
            if (closed) points.Add(points[0]);
            return New<IIfcPolyline>(p => p.Points.AddRange(points));
        }

        /// <summary>
        /// SelfIntersect of a curve that may cross itself: unknown (.U.). IFC2X3 needs it set too, but xBIM writes an unknown LOGICAL there as
        /// $, which IFC2X3 refuses: there it is false.
        /// </summary>
        private IfcLogical UnknownSelfIntersect => _schema == IfcSchema.Ifc2x3 ? new IfcLogical(false) : new IfcLogical((bool?)null);

        private IIfcCompositeCurve NewCompositeCurve(List<CurveSegment> pieces, bool closed)
        {
            var parents = new List<IIfcBoundedCurve>();
            for (int i = 0; i < pieces.Count; i++)
            {
                if (pieces[i] is ArcSegment arc)
                {
                    parents.Add(NewTrimmedArc(arc));
                    continue;
                }
                if (pieces[i] is NurbsSegment nurbs)
                {
                    parents.Add(NewBSpline(nurbs));
                    continue;
                }
                var run = new List<double[]>();
                for (; i < pieces.Count && pieces[i] is PolylineSegment line; i++) run.AddRange(line.Vertices);
                i--;
                parents.Add(NewPolyline(run));
            }

            // IfcCompositeCurve: a closed curve has no discontinuous segment, an open one exactly one, its last.
            return New<IIfcCompositeCurve>(c =>
            {
                // Core checks that area outlines do not cross themselves; open curves are not checked, so their crossing is unknown.
                c.SelfIntersect = closed ? new IfcLogical(false) : UnknownSelfIntersect;
                c.Segments.AddRange(parents.Select((parent, i) => New<IIfcCompositeCurveSegment>(s =>
                {
                    s.Transition = closed || i < parents.Count - 1 ? IfcTransitionCode.CONTINUOUS : IfcTransitionCode.DISCONTINUOUS;
                    s.SameSense = true;
                    s.ParentCurve = parent;
                })));
            });
        }

        /// <summary>
        /// A B-spline with its knots (IFC4 and later): distinct knots with their multiplicities, as IfcConstraintsParamBSpline asks; rational
        /// curves with their weights. Its form and knot type are left UNSPECIFIED, and whether it crosses itself unknown.
        /// </summary>
        private IIfcBSplineCurveWithKnots NewBSpline(NurbsSegment nurbs)
        {
            var knots = new List<double>();
            var multiplicities = new List<int>();
            var range = nurbs.Knots[nurbs.Knots.Count - 1] - nurbs.Knots[0];
            foreach (var knot in nurbs.Knots)
            {
                if (knots.Count > 0 && knot - knots[knots.Count - 1] <= 1e-12 * range) multiplicities[multiplicities.Count - 1]++;
                else
                {
                    knots.Add(knot);
                    multiplicities.Add(1);
                }
            }
            var curve = nurbs.IsRational ? New<IIfcRationalBSplineCurveWithKnots>() : New<IIfcBSplineCurveWithKnots>();
            curve.Degree = nurbs.Degree;
            curve.ControlPointsList.AddRange(nurbs.ControlPoints.Select(NewPoint2D));
            curve.CurveForm = IfcBSplineCurveForm.UNSPECIFIED;
            curve.ClosedCurve = Same(nurbs.StartPoint, nurbs.EndPoint);
            curve.SelfIntersect = new IfcLogical((bool?)null);
            curve.KnotMultiplicities.AddRange(multiplicities.Select(m => new IfcInteger(m)));
            curve.Knots.AddRange(knots.Select(k => new IfcParameterValue(k)));
            curve.KnotSpec = IfcKnotType.UNSPECIFIED;
            if (curve is IIfcRationalBSplineCurveWithKnots rational) rational.WeightsData.AddRange(nurbs.Weights.Select(w => new IfcReal(w)));
            return curve;
        }

        /// <summary>
        /// An arc as a trimmed circle or ellipse: each trim is its Cartesian point and its angle in the file's plane angle unit, the point
        /// preferred; it runs counterclockwise from Trim1 to Trim2 when the sense agrees, else clockwise.
        /// </summary>
        private IIfcTrimmedCurve NewTrimmedArc(ArcSegment arc)
        {
            var flat = Flat(arc);
            var conic = NewConic(arc, flat.Origin, flat.X);
            return New<IIfcTrimmedCurve>(t =>
            {
                t.BasisCurve = conic;
                t.Trim1.Add(NewPoint2D(arc.StartPoint));
                t.Trim1.Add(new IfcParameterValue(flat.Start / _units.Angle.ToSi));
                t.Trim2.Add(NewPoint2D(arc.EndPoint));
                t.Trim2.Add(new IfcParameterValue((flat.Start + flat.Sweep) / _units.Angle.ToSi));
                t.SenseAgreement = flat.Sweep > 0;
                t.MasterRepresentation = IfcTrimmingPreference.CARTESIAN;
            });
        }

        /// <summary>
        /// An IfcIndexedPolyCurve of IfcLineIndex and IfcArcIndex segments over one point list, 2D or with <paramref name="threeD"/> 3D (IFC4 and later). Each segment starts at
        /// the index the previous one ended on (IfcConsecutiveSegments), and a closed curve ends on index 1. Each arc gives its start, its
        /// middle and its end.
        /// </summary>
        private IIfcIndexedPolyCurve NewIndexedPolyCurve(List<CurveSegment> pieces, bool threeD = false)
        {
            var points = new List<double[]>();
            var segments = new List<(bool Arc, List<int> Indices)>();
            int Add(double[] point)
            {
                points.Add(point);
                return points.Count;
            }

            var current = Add(pieces[0].StartPoint);
            // The index of a point the curve reaches: the current one again, the first (closing the curve), or a new one.
            int Reach(double[] point) => Same(points[current - 1], point) ? current : Same(points[0], point) ? 1 : Add(point);

            foreach (var piece in pieces)
            {
                if (piece is ArcSegment arc)
                {
                    var middle = Add(arc.At(arc.StartAngle + arc.Sweep / 2));
                    var end = Reach(arc.EndPoint);
                    segments.Add((true, new List<int> { current, middle, end }));
                    current = end;
                    continue;
                }
                var line = segments.Count > 0 && !segments[segments.Count - 1].Arc ? segments[segments.Count - 1].Indices : null;
                if (line == null) segments.Add((false, line = new List<int> { current }));
                foreach (var vertex in ((PolylineSegment)piece).Vertices.Skip(1))
                {
                    var next = Reach(vertex);
                    if (next != current) line.Add(current = next);
                }
            }
            segments.RemoveAll(s => !s.Arc && s.Indices.Count < 2);

            IIfcCartesianPointList list;
            if (threeD)
            {
                var list3D = New<IIfcCartesianPointList3D>();
                for (int i = 0; i < points.Count; i++) list3D.CoordList.GetAt(i).AddRange(points[i].Select(v => new IfcLengthMeasure(v * _fromMetres)));
                list = list3D;
            }
            else
            {
                var list2D = New<IIfcCartesianPointList2D>();
                for (int i = 0; i < points.Count; i++)
                    list2D.CoordList.GetAt(i).AddRange(new[] { points[i][0], points[i][1] }.Select(v => new IfcLengthMeasure(v * _fromMetres)));
                list = list2D;
            }

            var curve = New<IIfcIndexedPolyCurve>(c => c.Points = list);
            // The segment index types differ between the IFC4 and IFC4X3 classes, so each schema's own are added.
            if (curve is global::Xbim.Ifc4x3.GeometryResource.IfcIndexedPolyCurve curve4x3)
            {
                foreach (var (arc, indices) in segments)
                {
                    var values = indices.Select(i => new global::Xbim.Ifc4x3.MeasureResource.IfcPositiveInteger(i)).ToList();
                    curve4x3.Segments.Add(arc ? (global::Xbim.Ifc4x3.GeometryResource.IfcSegmentIndexSelect)new global::Xbim.Ifc4x3.GeometryResource.IfcArcIndex(values)
                        : new global::Xbim.Ifc4x3.GeometryResource.IfcLineIndex(values));
                }
            }
            else
            {
                var curve4 = (global::Xbim.Ifc4.GeometryResource.IfcIndexedPolyCurve)curve;
                foreach (var (arc, indices) in segments)
                {
                    var values = indices.Select(i => new IfcPositiveInteger(i)).ToList();
                    curve4.Segments.Add(arc ? (global::Xbim.Ifc4.GeometryResource.IfcSegmentIndexSelect)new global::Xbim.Ifc4.GeometryResource.IfcArcIndex(values)
                        : new global::Xbim.Ifc4.GeometryResource.IfcLineIndex(values));
                }
            }
            return curve;
        }
    }
}
