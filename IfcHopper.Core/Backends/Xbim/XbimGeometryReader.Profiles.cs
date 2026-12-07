using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using IfcHopper.Core.Geometry;
using IfcHopper.Core.Model;
using Xbim.Common;
using Xbim.Ifc.Extensions;
using Xbim.Ifc4.Interfaces;
using static IfcHopper.Core.Geometry.Vector3;
using static IfcHopper.Core.Geometry.ProfileOutlines;

namespace IfcHopper.Core.Backends.Xbim
{
    internal partial class XbimGeometryReader
    {

        /// <summary>Profile as closed regions in the XY plane of the profile coordinate system.</summary>
        private IEnumerable<Region> Profile(IIfcProfileDef profile)
        {
            switch (profile)
            {
                case IIfcArbitraryProfileDefWithVoids withVoids:
                    return new[] { new Region { Outer = Curve(withVoids.OuterCurve), Holes = withVoids.InnerCurves.Select(Curve).ToList() } };
                case IIfcArbitraryClosedProfileDef arbitrary:
                    return new[] { new Region { Outer = Curve(arbitrary.OuterCurve) } };
                case IIfcDerivedProfileDef derived:
                    var transform = Operator(derived.Operator);
                    return Profile(derived.ParentProfile).Select(r => r.Transform(transform)).ToList();
                case IIfcCompositeProfileDef composite:
                    return composite.Profiles.SelectMany(Profile).ToList();
                case IIfcParameterizedProfileDef parameterized:
                    var region = Parameterized(parameterized);
                    return new[] { parameterized.Position == null ? region : region.Transform(Axis(parameterized.Position)) };
                default:
                    throw Unsupported(profile);
            }
        }

        /// <summary>Parameterized profiles centred on their bounding box. Fillet and edge radii are ignored.</summary>
        private static Region Parameterized(IIfcParameterizedProfileDef profile)
        {
            switch (profile)
            {
                case IIfcRectangleHollowProfileDef hollow:
                    {
                        double x = Double(hollow.XDim) / 2, y = Double(hollow.YDim) / 2, t = Double(hollow.WallThickness);
                        return new Region { Outer = Rectangle(x, y), Holes = { Rectangle(x - t, y - t) } };
                    }
                case IIfcRectangleProfileDef rectangle:
                    return new Region { Outer = Rectangle(Double(rectangle.XDim) / 2, Double(rectangle.YDim) / 2) };
                case IIfcCircleHollowProfileDef hollow:
                    {
                        var r = Double(hollow.Radius);
                        return new Region { Outer = Ellipse(r, r), Holes = { Ellipse(r - Double(hollow.WallThickness), r - Double(hollow.WallThickness)) } };
                    }
                case IIfcCircleProfileDef circle:
                    return new Region { Outer = Ellipse(Double(circle.Radius), Double(circle.Radius)) };
                case IIfcEllipseProfileDef ellipse:
                    return new Region { Outer = Ellipse(Double(ellipse.SemiAxis1), Double(ellipse.SemiAxis2)) };
                case IIfcIShapeProfileDef i:
                    {
                        double b = Double(i.OverallWidth) / 2, h = Double(i.OverallDepth) / 2, w = Double(i.WebThickness) / 2, f = Double(i.FlangeThickness);
                        return ISection(b, h, w, f);
                    }
                case IIfcLShapeProfileDef l:
                    {
                        double d = Double(l.Depth) / 2, b = l.Width.HasValue ? Double(l.Width.Value) / 2 : d, t = Double(l.Thickness);
                        return Angle(d, b, t);
                    }
                case IIfcTShapeProfileDef t:
                    {
                        double d = Double(t.Depth) / 2, b = Double(t.FlangeWidth) / 2, w = Double(t.WebThickness) / 2, f = Double(t.FlangeThickness);
                        return Tee(d, b, w, f);
                    }
                case IIfcUShapeProfileDef u:
                    {
                        double d = Double(u.Depth) / 2, b = Double(u.FlangeWidth) / 2, w = Double(u.WebThickness), f = Double(u.FlangeThickness);
                        return Channel(d, b, w, f);
                    }
                case IIfcCShapeProfileDef c:
                    {
                        double d = Double(c.Depth) / 2, b = Double(c.Width) / 2, t = Double(c.WallThickness), g = Double(c.Girth);
                        return LippedChannel(d, b, t, g);
                    }
                default:
                    throw Unsupported(profile);
            }
        }

        /// <summary>Closed curve as a polygon, without the closing point.</summary>
        private List<double[]> Curve(IIfcCurve curve)
        {
            List<double[]> points;
            switch (curve)
            {
                case IIfcCircle circle:
                    return Ellipse(Double(circle.Radius), Double(circle.Radius)).Select(Axis(circle.Position).Apply).ToList();
                case IIfcEllipse ellipse:
                    return Ellipse(Double(ellipse.SemiAxis1), Double(ellipse.SemiAxis2)).Select(Axis(ellipse.Position).Apply).ToList();
                default:
                    points = OpenCurve(curve);
                    break;
            }
            if (points.Count > 1 && Same(points[0], points[points.Count - 1])) points.RemoveAt(points.Count - 1);
            return points;
        }

        /// <summary>Points of a polyline-like curve, from start to end.</summary>
        private List<double[]> OpenCurve(IIfcCurve curve)
        {
            switch (curve)
            {
                case IIfcPolyline polyline:
                    return polyline.Points.Select(Point).ToList();
                case IIfcIndexedPolyCurve indexed:
                    return IndexedPolyCurve(indexed);
                case IIfcCompositeCurve composite:
                    {
                        var points = new List<double[]>();
                        foreach (var segment in composite.Segments)
                        {
                            if (!(segment is IIfcCompositeCurveSegment part)) throw Unsupported(segment);
                            var segmentPoints = OpenCurve(part.ParentCurve);
                            if (!part.SameSense) segmentPoints.Reverse();
                            Append(points, segmentPoints);
                        }
                        return points;
                    }
                case IIfcTrimmedCurve trimmed:
                    return TrimmedCurve(trimmed);
                default:
                    throw Unsupported(curve);
            }
        }

        /// <summary>
        /// Points of a trimmed line, circle or ellipse from Trim1 to Trim2. Each trim is its Cartesian point or its parameter
        /// (plane angle units on conics), as MasterRepresentation prefers when both are given; Cartesian trims are kept as exact end points.
        /// </summary>
        private static List<double[]> TrimmedCurve(IIfcTrimmedCurve curve)
        {
            var start = Trim(curve.Trim1, curve.MasterRepresentation);
            var end = Trim(curve.Trim2, curve.MasterRepresentation);
            switch (curve.BasisCurve)
            {
                case IIfcLine line:
                    {
                        var direction = Scale(Normalize(Direction(line.Dir.Orientation)), Double(line.Dir.Magnitude));
                        double[] At(double u) => Add(Point(line.Pnt), Scale(direction, u));
                        return new List<double[]> { start.Point ?? At(start.Parameter), end.Point ?? At(end.Parameter) };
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

                        var segments = Math.Max(2, (int)Math.Ceiling(sweep / (2 * Math.PI / CircleSegments)));
                        var points = Enumerable.Range(0, segments + 1).Select(i => t1 + sense * sweep * i / segments)
                            .Select(t => position.Apply(new[] { a * Math.Cos(t), b * Math.Sin(t), 0.0 })).ToList();
                        if (start.Point != null) points[0] = start.Point;
                        if (end.Point != null) points[segments] = end.Point;
                        return points;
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

        private static List<double[]> IndexedPolyCurve(IIfcIndexedPolyCurve curve)
        {
            var coordinates = curve.Points is IIfcCartesianPointList3D list3D
                ? list3D.CoordList.Select(Coordinates).ToList()
                : ((IIfcCartesianPointList2D)curve.Points).CoordList.Select(Coordinates).ToList();
            if (curve.Segments == null || curve.Segments.Count == 0) return coordinates;

            var points = new List<double[]>();
            foreach (var segment in curve.Segments)
            {
                var indices = ((IEnumerable)((IExpressValueType)segment).Value).Cast<object>().Select(o => Int(o) - 1).ToList();
                var segmentPoints = segment.GetType().Name == "IfcArcIndex"
                    ? Arc(coordinates[indices[0]], coordinates[indices[1]], coordinates[indices[2]])
                    : indices.Select(i => coordinates[i]).ToList();
                Append(points, segmentPoints);
            }
            return points;
        }
    }
}
