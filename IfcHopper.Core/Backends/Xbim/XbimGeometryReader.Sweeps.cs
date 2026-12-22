using System;
using System.IO;
using System.Linq;
using IfcHopper.Core.Geometry;
using IfcHopper.Core.Model;
using Xbim.Ifc4.Interfaces;

namespace IfcHopper.Core.Backends.Xbim
{
    internal partial class XbimGeometryReader
    {
        /// <summary>
        /// The Core value of a sweep along a directrix (fixed reference or surface curve) or a swept disk (plain or polygonal), in file
        /// units and the coordinates of its representation; null for other items.
        /// </summary>
        /// <remarks>
        /// The whole directrix is swept. StartParam and EndParam are read when they span the whole curve (as IFC2X3 writers give them); ones
        /// that trim it are not supported, nor are reference surfaces other
        /// than planes, cylinders, spheres and tori.
        /// </remarks>
        /// <exception cref="NotSupportedException">A profile, curve or surface is not supported, or the parameters trim the directrix.</exception>
        /// <exception cref="ArgumentException">The sweep is invalid, e.g. a directrix off its reference surface.</exception>
        internal BodyItem Sweep(IIfcRepresentationItem item)
        {
            switch (item)
            {
                case IIfcFixedReferenceSweptAreaSolid fixedReference:
                    // IfcDirectrixDerivedReferenceSweptAreaSolid (IFC 4.3) is a subtype that orients the profile by the directrix instead: read
                    // along its alignment (XbimGeometryReader.AlignmentSolids.cs) or faceted.
                    if (item.ExpressType.Name != "IfcFixedReferenceSweptAreaSolid") return null;
                    return new FixedReferenceSweptAreaSolid(ProfileOf(fixedReference.SweptArea), PositionOf(fixedReference), Directrix(fixedReference.Directrix, Parameters(item)),
                        Direction(fixedReference.FixedReference ?? throw new InvalidDataException("A fixed reference sweep has no reference.")));
                case IIfcSurfaceCurveSweptAreaSolid onSurface:
                    {
                        var surface = Surface(onSurface.ReferenceSurface) as ElementarySurface ?? throw Unsupported(onSurface.ReferenceSurface);
                        return new SurfaceCurveSweptAreaSolid(ProfileOf(onSurface.SweptArea), PositionOf(onSurface), Directrix(onSurface.Directrix, Parameters(item)), surface);
                    }
                case IIfcSweptDiskSolidPolygonal polygonal:
                    {
                        var points = polygonal.Directrix is IIfcPolyline polyline ? polyline.Points.Select(Point).ToList()
                            : polygonal.Directrix is IIfcIndexedPolyCurve indexed && (indexed.Segments == null || indexed.Segments.Count == 0) ? PointsOf(indexed, indexed.Points)
                            : throw Unsupported(polygonal.Directrix);
                        CheckWhole(polygonal.Directrix, Parameters(item));
                        return new SweptDiskSolidPolygonal(points, Double(polygonal.Radius), Optional(polygonal.InnerRadius), Optional(polygonal.FilletRadius));
                    }
                case IIfcSweptDiskSolid disk:
                    return new SweptDiskSolid(Directrix(disk.Directrix, Parameters(item)), Double(disk.Radius), Optional(disk.InnerRadius));
                default:
                    return null;
            }
        }

        private static Affine PositionOf(IIfcSweptAreaSolid solid) => solid.Position != null ? Axis(solid.Position) : Affine.Identity;

        private static double? Parameter(object value) => value == null ? (double?)null : Double(value);

        /// <summary>
        /// StartParam and EndParam of a sweep. IFC 4.3 gives those of a directrix curve sweep as an IfcCurveMeasureSelect, which xBIM's
        /// IFC4 interface does not convert (Xbim.Ifc4x3 6.1.605 throws), so they are read from the IFC 4.3 entity; lengths along the
        /// directrix are not supported.
        /// </summary>
        private static (double? Start, double? End) Parameters(IIfcRepresentationItem item)
        {
            switch (item)
            {
                case global::Xbim.Ifc4x3.GeometricModelResource.IfcDirectrixCurveSweptAreaSolid sweep:
                    return (CurveMeasure(sweep.StartParam), CurveMeasure(sweep.EndParam));
                case IIfcFixedReferenceSweptAreaSolid sweep: return (Parameter(sweep.StartParam), Parameter(sweep.EndParam));
                case IIfcSurfaceCurveSweptAreaSolid sweep: return (Parameter(sweep.StartParam), Parameter(sweep.EndParam));
                case IIfcSweptDiskSolid disk: return (Parameter(disk.StartParam), Parameter(disk.EndParam));
                default: return (null, null);
            }
        }

        private static double? CurveMeasure(global::Xbim.Ifc4x3.GeometryResource.IfcCurveMeasureSelect value)
        {
            switch (value)
            {
                case null: return null;
                case global::Xbim.Ifc4x3.MeasureResource.IfcParameterValue parameter: return Double(parameter);
                default: throw new NotSupportedException("StartParam and EndParam as lengths along the directrix");
            }
        }

        /// <summary>The directrix in file units: the whole curve, checked against StartParam and EndParam.</summary>
        private CompositeCurve Directrix(IIfcCurve curve, (double? Start, double? End) parameters)
        {
            if (curve == null) throw new InvalidDataException("A sweep has no directrix.");
            CheckWhole(curve, parameters);
            return ClosedCurve(curve);
        }

        /// <summary>Checks that StartParam and EndParam, when given, span the whole curve.</summary>
        /// <exception cref="NotSupportedException">They trim the curve, or its parameter range is not known here.</exception>
        private void CheckWhole(IIfcCurve curve, (double? Start, double? End) parameters)
        {
            var (start, end) = parameters;
            if (start == null && end == null) return;
            var range = ParameterRange(curve);
            bool Same(double? value, double expected) => value == null || Math.Abs(value.Value - expected) <= 1e-6 * (1 + Math.Abs(range ?? 0));
            if (range == null || !Same(start, 0) || !Same(end, range.Value)) throw new NotSupportedException("StartParam and EndParam that trim the directrix");
        }

        /// <summary>
        /// The parameter range of a curve from 0, as ISO 10303-42 parameterises it (quoted by IFC2X3): a polyline one unit per segment, a
        /// trimmed circle or ellipse its angle in the file's unit, a trimmed line its length over the length of its direction vector, a
        /// whole circle or ellipse a turn, a composite curve the ranges of its segments in turn; null for other curves.
        /// </summary>
        private double? ParameterRange(IIfcCurve curve)
        {
            var toRadians = curve.Model.ModelFactors.AngleToRadiansConversionFactor;
            switch (curve)
            {
                case IIfcPolyline polyline: return polyline.Points.Count - 1;
                case IIfcConic _: return 2 * Math.PI / toRadians;
                case IIfcTrimmedCurve trimmed:
                    switch (TrimmedCurve(trimmed))
                    {
                        case ArcSegment arc: return Math.Abs(arc.Sweep) / toRadians;
                        case PolylineSegment line when trimmed.BasisCurve is IIfcLine basis:
                            return Vector3.Distance(line.StartPoint, line.EndPoint) / Double(basis.Dir.Magnitude);
                        default: return null;
                    }
                case IIfcCompositeCurve composite:
                    {
                        double sum = 0;
                        foreach (var segment in composite.Segments)
                        {
                            var part = segment is IIfcCompositeCurveSegment s ? ParameterRange(s.ParentCurve) : null;
                            if (part == null) return null;
                            sum += part.Value;
                        }
                        return sum;
                    }
                default: return null;
            }
        }
    }
}
