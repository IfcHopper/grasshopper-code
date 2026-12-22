using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using IfcHopper.Core.Geometry;
using IfcHopper.Core.Model;
using Xbim.Common;
using Xbim.Ifc4.Interfaces;
using static IfcHopper.Core.Geometry.Vector3;

namespace IfcHopper.Core.Backends.Xbim
{
    internal partial class XbimGeometryReader
    {
        /// <summary>The Core profile of an IFC profile, in file units.</summary>
        /// <remarks>
        /// A closed profile is read as an area even when its ProfileType says CURVE: Core keeps the curve kind for open curves, which bound no
        /// area. Plane angles are converted to radians with the file's angle unit.
        /// </remarks>
        /// <exception cref="NotSupportedException">The profile type or one of its curves is not supported.</exception>
        /// <exception cref="ArgumentException">The profile's values do not make a valid profile.</exception>
        internal Profile ProfileOf(IIfcProfileDef profile)
        {
            // One Core profile per entity, so profiles shared in the file stay shared (written once again) and the end profile of a tapered
            // solid derived from its start profile has that very profile as its parent (IfcTaperedSweptAreaProfiles).
            if (_profiles.TryGetValue(profile, out var known)) return known;
            return _profiles[profile] = NewProfileOf(profile);
        }

        private readonly Dictionary<IIfcProfileDef, Profile> _profiles = new Dictionary<IIfcProfileDef, Profile>();

        private Profile NewProfileOf(IIfcProfileDef profile)
        {
            var name = profile.ProfileName?.ToString();
            switch (profile)
            {
                case IIfcArbitraryProfileDefWithVoids withVoids:
                    return new ArbitraryProfile(ClosedCurve(withVoids.OuterCurve), withVoids.InnerCurves.Select(ClosedCurve).ToList(), name);
                case IIfcArbitraryClosedProfileDef arbitrary:
                    return new ArbitraryProfile(ClosedCurve(arbitrary.OuterCurve), null, name);
                case IIfcCenterLineProfileDef centerLine:
                    return new CenterLineProfile(new CompositeCurve(Segments(centerLine.Curve)), Double(centerLine.Thickness), name);
                case IIfcArbitraryOpenProfileDef open:
                    return new OpenProfile(new CompositeCurve(Segments(open.Curve)), name);
                case IIfcMirroredProfileDef mirrored:
                    // Checked before IfcDerivedProfileDef, its supertype: the mirror is fixed, and its Operator is derived, not stored.
                    return new MirroredProfile(ProfileOf(mirrored.ParentProfile), name, mirrored.Label?.ToString());
                case IIfcDerivedProfileDef derived:
                    return new DerivedProfile(ProfileOf(derived.ParentProfile), Operator(derived.Operator), name, derived.Label?.ToString());
                case IIfcCompositeProfileDef composite:
                    return new CompositeProfile(composite.Profiles.Select(ProfileOf).ToList(), name, composite.Label?.ToString());
                case global::Xbim.Ifc4x3.ProfileResource.IfcOpenCrossProfileDef cross:
                    {
                        var toRadians = profile.Model.ModelFactors.AngleToRadiansConversionFactor;
                        var tags = cross.Tags != null && cross.Tags.Initialized ? cross.Tags.Select(t => t.ToString()).ToList() : null;
                        return new OpenCrossProfile(Convert.ToBoolean(((IExpressValueType)cross.HorizontalWidths).Value), cross.Widths.Select(w => Double(w)).ToList(),
                            cross.Slopes.Select(a => Double(a) * toRadians).ToList(), tags, cross.OffsetPoint == null ? null : Point(cross.OffsetPoint), name);
                    }
                case IIfcParameterizedProfileDef parameterized:
                    return Parameterized(parameterized, parameterized.Position == null ? null : Axis(parameterized.Position), name);
                default:
                    throw Unsupported(profile);
            }
        }

        /// <summary>Parameterized profiles, with their optional radii and slopes.</summary>
        /// <remarks>
        /// Subtypes come before their supertypes: IfcRoundedRectangleProfileDef and IfcRectangleHollowProfileDef extend
        /// IfcRectangleProfileDef, IfcCircleHollowProfileDef extends IfcCircleProfileDef, and in IFC2X3 IfcAsymmetricIShapeProfileDef extends
        /// IfcIShapeProfileDef (xBIM maps its OverallWidth, FlangeThickness and FilletRadius to the bottom flange).
        /// </remarks>
        private static Profile Parameterized(IIfcParameterizedProfileDef profile, Affine position, string name)
        {
            var toRadians = profile.Model.ModelFactors.AngleToRadiansConversionFactor;
            double? Angle(object value) => value == null ? (double?)null : Double(value) * toRadians;
            switch (profile)
            {
                case IIfcRoundedRectangleProfileDef rounded:
                    return new RoundedRectangleProfile(Double(rounded.XDim), Double(rounded.YDim), Double(rounded.RoundingRadius), position, name);
                case IIfcRectangleHollowProfileDef hollow:
                    return new RectangleHollowProfile(Double(hollow.XDim), Double(hollow.YDim), Double(hollow.WallThickness), Optional(hollow.InnerFilletRadius),
                        Optional(hollow.OuterFilletRadius), position, name);
                case IIfcRectangleProfileDef rectangle:
                    return new RectangleProfile(Double(rectangle.XDim), Double(rectangle.YDim), position, name);
                case IIfcCircleHollowProfileDef hollow:
                    return new CircleHollowProfile(Double(hollow.Radius), Double(hollow.WallThickness), position, name);
                case IIfcCircleProfileDef circle:
                    return new CircleProfile(Double(circle.Radius), position, name);
                case IIfcEllipseProfileDef ellipse:
                    return new EllipseProfile(Double(ellipse.SemiAxis1), Double(ellipse.SemiAxis2), position, name);
                case IIfcTrapeziumProfileDef trapezium:
                    return new TrapeziumProfile(Double(trapezium.BottomXDim), Double(trapezium.TopXDim), Double(trapezium.YDim), Double(trapezium.TopXOffset), position, name);
                case IIfcAsymmetricIShapeProfileDef a:
                    return new AsymmetricIShapeProfile(Double(a.BottomFlangeWidth), Double(a.OverallDepth), Double(a.WebThickness), Double(a.BottomFlangeThickness),
                        Double(a.TopFlangeWidth), Optional(a.TopFlangeThickness), Optional(a.BottomFlangeFilletRadius), Optional(a.TopFlangeFilletRadius),
                        Optional(a.BottomFlangeEdgeRadius), Angle(a.BottomFlangeSlope), Optional(a.TopFlangeEdgeRadius), Angle(a.TopFlangeSlope), position, name);
                case IIfcIShapeProfileDef i:
                    return new IShapeProfile(Double(i.OverallWidth), Double(i.OverallDepth), Double(i.WebThickness), Double(i.FlangeThickness), Optional(i.FilletRadius),
                        Optional(i.FlangeEdgeRadius), Angle(i.FlangeSlope), position, name);
                case IIfcLShapeProfileDef l:
                    return new LShapeProfile(Double(l.Depth), Optional(l.Width), Double(l.Thickness), Optional(l.FilletRadius), Optional(l.EdgeRadius),
                        Angle(l.LegSlope), position, name);
                case IIfcTShapeProfileDef t:
                    return new TShapeProfile(Double(t.Depth), Double(t.FlangeWidth), Double(t.WebThickness), Double(t.FlangeThickness), Optional(t.FilletRadius),
                        Optional(t.FlangeEdgeRadius), Optional(t.WebEdgeRadius), Angle(t.WebSlope), Angle(t.FlangeSlope), position, name);
                case IIfcUShapeProfileDef u:
                    return new UShapeProfile(Double(u.Depth), Double(u.FlangeWidth), Double(u.WebThickness), Double(u.FlangeThickness), Optional(u.FilletRadius),
                        Optional(u.EdgeRadius), Angle(u.FlangeSlope), position, name);
                case IIfcCShapeProfileDef c:
                    return new CShapeProfile(Double(c.Depth), Double(c.Width), Double(c.WallThickness), Double(c.Girth), Optional(c.InternalFilletRadius), position, name);
                case IIfcZShapeProfileDef z:
                    return new ZShapeProfile(Double(z.Depth), Double(z.FlangeWidth), Double(z.WebThickness), Double(z.FlangeThickness), Optional(z.FilletRadius),
                        Optional(z.EdgeRadius), position, name);
                case global::Xbim.Ifc2x3.ProfileResource.IfcCraneRailAShapeProfileDef a:
                    return new CraneRailAShapeProfile(Double(a.OverallHeight), Double(a.BaseWidth2), Optional(a.Radius), Double(a.HeadWidth), Double(a.HeadDepth2),
                        Double(a.HeadDepth3), Double(a.WebThickness), Double(a.BaseWidth4), Double(a.BaseDepth1), Double(a.BaseDepth2), Double(a.BaseDepth3), position, name);
                case global::Xbim.Ifc2x3.ProfileResource.IfcCraneRailFShapeProfileDef f:
                    return new CraneRailFShapeProfile(Double(f.OverallHeight), Double(f.HeadWidth), Optional(f.Radius), Double(f.HeadDepth2), Double(f.HeadDepth3),
                        Double(f.WebThickness), Double(f.BaseDepth1), Double(f.BaseDepth2), position, name);
                default:
                    throw Unsupported(profile);
            }
        }

        /// <summary>The value of an optional measure; null when it is not set.</summary>
        private static double? Optional(object value) => value == null ? (double?)null : Double(value);

        /// <summary>A closed boundary curve: a whole circle or ellipse, or a curve of segments.</summary>
        private CompositeCurve ClosedCurve(IIfcCurve curve)
        {
            switch (curve)
            {
                case IIfcCircle circle:
                    return new CompositeCurve(new[] { new ArcSegment(Axis(circle.Position), Double(circle.Radius), Double(circle.Radius), 0, 2 * Math.PI) });
                case IIfcEllipse ellipse:
                    return new CompositeCurve(new[] { new ArcSegment(Axis(ellipse.Position), Double(ellipse.SemiAxis1), Double(ellipse.SemiAxis2), 0, 2 * Math.PI) });
                default:
                    return new CompositeCurve(Segments(curve));
            }
        }

        /// <summary>Segments of a polyline-like curve, from start to end.</summary>
        private List<CurveSegment> Segments(IIfcCurve curve)
        {
            switch (curve)
            {
                case IIfcPolyline polyline:
                    return new List<CurveSegment> { new PolylineSegment(polyline.Points.Select(Point)) };
                case IIfcIndexedPolyCurve indexed:
                    return IndexedPolyCurve(indexed);
                case IIfcCompositeCurve composite:
                    {
                        var segments = new List<CurveSegment>();
                        foreach (var segment in composite.Segments)
                        {
                            if (!(segment is IIfcCompositeCurveSegment part)) throw Unsupported(segment);
                            var parts = Segments(part.ParentCurve);
                            if (!part.SameSense)
                            {
                                parts.Reverse();
                                parts = parts.Select(s => s.Reversed()).ToList();
                            }
                            segments.AddRange(parts);
                        }
                        return segments;
                    }
                case IIfcTrimmedCurve trimmed:
                    return new List<CurveSegment> { TrimmedCurve(trimmed) };
                case IIfcBSplineCurveWithKnots spline:
                    return new List<CurveSegment> { BSpline(spline) };
                default:
                    throw Unsupported(curve);
            }
        }

        /// <summary>
        /// A trimmed line, circle or ellipse from Trim1 to Trim2. Each trim is its Cartesian point or its parameter (plane angle units on
        /// conics), as MasterRepresentation prefers when both are given; Cartesian trims are kept as exact end points.
        /// </summary>
        private static CurveSegment TrimmedCurve(IIfcTrimmedCurve curve)
        {
            var start = Trim(curve.Trim1, curve.MasterRepresentation);
            var end = Trim(curve.Trim2, curve.MasterRepresentation);
            switch (curve.BasisCurve)
            {
                case IIfcLine line:
                    {
                        var direction = Scale(Normalize(Direction(line.Dir.Orientation)), Double(line.Dir.Magnitude));
                        double[] At(double u) => Add(Point(line.Pnt), Scale(direction, u));
                        return new PolylineSegment(new[] { start.Point ?? At(start.Parameter), end.Point ?? At(end.Parameter) });
                    }
                case IIfcConic conic:
                    {
                        double a, b;
                        if (conic is IIfcCircle circle) a = b = Double(circle.Radius);
                        else if (conic is IIfcEllipse ellipse) (a, b) = (Double(ellipse.SemiAxis1), Double(ellipse.SemiAxis2));
                        else throw Unsupported(conic);

                        var position = Axis(conic.Position);
                        var toRadians = curve.Model.ModelFactors.AngleToRadiansConversionFactor;
                        double Angle((double[] Point, double Parameter) trim) => trim.Point == null ? trim.Parameter * toRadians
                            : Math.Atan2(Dot(Subtract(trim.Point, position.Origin), position.Y) / b, Dot(Subtract(trim.Point, position.Origin), position.X) / a);

                        // Counter-clockwise from Trim1 to Trim2 when the sense agrees with the conic, else clockwise; equal trims give the full conic.
                        double t1 = Angle(start), sense = curve.SenseAgreement ? 1 : -1;
                        var sweep = sense * (Angle(end) - t1);
                        while (sweep <= 0) sweep += 2 * Math.PI;
                        while (sweep > 2 * Math.PI) sweep -= 2 * Math.PI;
                        return new ArcSegment(position, a, b, t1, sense * sweep, start.Point, end.Point);
                    }
                default:
                    throw Unsupported(curve.BasisCurve);
            }
        }

        /// <summary>A B-spline with knots (IFC4 and later), with its weights when it is rational; its knots expanded by their multiplicities.</summary>
        private static CurveSegment BSpline(IIfcBSplineCurveWithKnots spline)
        {
            var knots = spline.Knots.Zip(spline.KnotMultiplicities, (k, m) => Enumerable.Repeat(Double(k), Int(m))).SelectMany(k => k);
            var weights = spline is IIfcRationalBSplineCurveWithKnots rational ? rational.WeightsData.Select(w => Double(w)).ToList() : null;
            return new NurbsSegment((int)spline.Degree, spline.ControlPointsList.Select(Point), knots, weights);
        }

        /// <summary>The Cartesian point of a trim (null when the parameter is preferred or missing) and its parameter.</summary>
        private static (double[] Point, double Parameter) Trim(IEnumerable<IIfcTrimmingSelect> trim, IfcTrimmingPreference preference)
        {
            var point = trim.OfType<IIfcCartesianPoint>().FirstOrDefault();
            var parameter = trim.Where(t => !(t is IIfcCartesianPoint)).OfType<IExpressValueType>().Select(t => (double?)Double(t)).FirstOrDefault();
            if (point == null && parameter == null) throw new NotSupportedException("empty trim");
            return (point == null || (preference == IfcTrimmingPreference.PARAMETER && parameter.HasValue) ? null : Point(point), parameter ?? 0);
        }

        private List<CurveSegment> IndexedPolyCurve(IIfcIndexedPolyCurve curve)
        {
            var coordinates = PointsOf(curve, curve.Points);
            if (curve.Segments == null || curve.Segments.Count == 0) return new List<CurveSegment> { new PolylineSegment(coordinates) };

            var segments = new List<CurveSegment>();
            foreach (var segment in curve.Segments)
            {
                var indices = ((IEnumerable)((IExpressValueType)segment).Value).Cast<object>().Select(o => Int(o) - 1).ToList();
                segments.Add(segment.GetType().Name == "IfcArcIndex"
                    ? ArcSegment.Through(coordinates[indices[0]], coordinates[indices[1]], coordinates[indices[2]])
                    : new PolylineSegment(indices.Select(i => coordinates[i])));
            }
            return segments;
        }
    }
}
