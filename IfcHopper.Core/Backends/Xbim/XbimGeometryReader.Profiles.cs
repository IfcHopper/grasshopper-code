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
        /// <exception cref="NotSupportedException">The profile type or one of its curves is not supported.</exception>
        internal Profile ProfileOf(IIfcProfileDef profile)
        {
            var name = profile.ProfileName?.ToString();
            switch (profile)
            {
                case IIfcArbitraryProfileDefWithVoids withVoids:
                    return new ArbitraryProfile(ClosedCurve(withVoids.OuterCurve), withVoids.InnerCurves.Select(ClosedCurve).ToList(), name);
                case IIfcArbitraryClosedProfileDef arbitrary:
                    return new ArbitraryProfile(ClosedCurve(arbitrary.OuterCurve), null, name);
                case IIfcDerivedProfileDef derived:
                    return new DerivedProfile(ProfileOf(derived.ParentProfile), Operator(derived.Operator), name);
                case IIfcCompositeProfileDef composite:
                    return new CompositeProfile(composite.Profiles.Select(ProfileOf).ToList(), name);
                case IIfcParameterizedProfileDef parameterized:
                    return Parameterized(parameterized, parameterized.Position == null ? null : Axis(parameterized.Position), name);
                default:
                    throw Unsupported(profile);
            }
        }

        /// <summary>Parameterized profiles. Fillet and edge radii are not read yet.</summary>
        private static Profile Parameterized(IIfcParameterizedProfileDef profile, Affine position, string name)
        {
            switch (profile)
            {
                case IIfcRectangleHollowProfileDef hollow:
                    return new RectangleHollowProfile(Double(hollow.XDim), Double(hollow.YDim), Double(hollow.WallThickness), position, name);
                case IIfcRectangleProfileDef rectangle:
                    return new RectangleProfile(Double(rectangle.XDim), Double(rectangle.YDim), position, name);
                case IIfcCircleHollowProfileDef hollow:
                    return new CircleHollowProfile(Double(hollow.Radius), Double(hollow.WallThickness), position, name);
                case IIfcCircleProfileDef circle:
                    return new CircleProfile(Double(circle.Radius), position, name);
                case IIfcEllipseProfileDef ellipse:
                    return new EllipseProfile(Double(ellipse.SemiAxis1), Double(ellipse.SemiAxis2), position, name);
                case IIfcIShapeProfileDef i:
                    return new IShapeProfile(Double(i.OverallWidth), Double(i.OverallDepth), Double(i.WebThickness), Double(i.FlangeThickness), position, name);
                case IIfcLShapeProfileDef l:
                    return new LShapeProfile(Double(l.Depth), l.Width.HasValue ? Double(l.Width.Value) : (double?)null, Double(l.Thickness), position, name);
                case IIfcTShapeProfileDef t:
                    return new TShapeProfile(Double(t.Depth), Double(t.FlangeWidth), Double(t.WebThickness), Double(t.FlangeThickness), position, name);
                case IIfcUShapeProfileDef u:
                    return new UShapeProfile(Double(u.Depth), Double(u.FlangeWidth), Double(u.WebThickness), Double(u.FlangeThickness), position, name);
                case IIfcCShapeProfileDef c:
                    return new CShapeProfile(Double(c.Depth), Double(c.Width), Double(c.WallThickness), Double(c.Girth), position, name);
                default:
                    throw Unsupported(profile);
            }
        }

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
