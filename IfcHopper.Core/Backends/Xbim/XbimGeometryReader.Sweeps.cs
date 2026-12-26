using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using IfcHopper.Core.Geometry;
using IfcHopper.Core.Model;
using Xbim.Ifc4.Interfaces;
using static IfcHopper.Core.Geometry.Vector3;

namespace IfcHopper.Core.Backends.Xbim
{
    internal partial class XbimGeometryReader
    {
        /// <summary>
        /// The Core value of a sweep along a directrix (fixed reference or surface curve) or a swept disk (plain or polygonal), in file
        /// units and the coordinates of its representation; null for other items.
        /// </summary>
        /// <remarks>
        /// StartParam and EndParam that trim the directrix are read by cutting it (<see cref="TrimmedDirectrix"/>): the item sweeps the part
        /// between them. Reference surfaces other than planes, cylinders, spheres and tori are not supported.
        /// </remarks>
        /// <exception cref="NotSupportedException">A profile, curve or surface is not supported, or a trim falls where it cannot be cut.</exception>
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
                        var points = polygonal.Directrix is IIfcPolyline polyline ? PolygonalPoints(polyline, Parameters(item))
                            : polygonal.Directrix is IIfcIndexedPolyCurve indexed && (indexed.Segments == null || indexed.Segments.Count == 0) ? WholeOnly(PointsOf(indexed, indexed.Points), Parameters(item))
                            : throw Unsupported(polygonal.Directrix);
                        return new SweptDiskSolidPolygonal(points, Double(polygonal.Radius), Optional(polygonal.InnerRadius), Optional(polygonal.FilletRadius));
                    }
                case IIfcSweptDiskSolid disk:
                    return new SweptDiskSolid(Directrix(disk.Directrix, Parameters(item)), Double(disk.Radius), Optional(disk.InnerRadius));
                default:
                    return null;
            }
        }

        private static Affine PositionOf(IIfcSweptAreaSolid solid) => solid.Position != null ? Axis(solid.Position) : Affine.Identity;

        private static CurveMeasure? Parameter(object value) => value == null ? (CurveMeasure?)null : new CurveMeasure(Double(value), false);

        /// <summary>
        /// StartParam and EndParam of a sweep. IFC 4.3 gives those of a directrix curve sweep as an IfcCurveMeasureSelect, which xBIM's
        /// IFC4 interface does not convert (Xbim.Ifc4x3 6.1.605 throws), so they are read from the IFC 4.3 entity, as a parameter or a
        /// length along the directrix.
        /// </summary>
        private static (CurveMeasure? Start, CurveMeasure? End) Parameters(IIfcRepresentationItem item)
        {
            switch (item)
            {
                case global::Xbim.Ifc4x3.GeometricModelResource.IfcDirectrixCurveSweptAreaSolid sweep:
                    return (Measure(sweep.StartParam), Measure(sweep.EndParam));
                case IIfcFixedReferenceSweptAreaSolid sweep: return (Parameter(sweep.StartParam), Parameter(sweep.EndParam));
                case IIfcSurfaceCurveSweptAreaSolid sweep: return (Parameter(sweep.StartParam), Parameter(sweep.EndParam));
                case IIfcSweptDiskSolid disk: return (Parameter(disk.StartParam), Parameter(disk.EndParam));
                default: return (null, null);
            }
        }

        private static CurveMeasure? Measure(global::Xbim.Ifc4x3.GeometryResource.IfcCurveMeasureSelect value)
        {
            switch (value)
            {
                case null: return null;
                case global::Xbim.Ifc4x3.MeasureResource.IfcParameterValue parameter: return new CurveMeasure(Double(parameter), false);
                case global::Xbim.Ifc4x3.MeasureResource.IfcLengthMeasure length: return new CurveMeasure(Double(length), true);
                default: throw new NotSupportedException($"StartParam or EndParam as {value.GetType().Name}");
            }
        }

        /// <summary>The directrix in file units, from StartParam to EndParam (<see cref="TrimmedDirectrix"/>).</summary>
        private CompositeCurve Directrix(IIfcCurve curve, (CurveMeasure? Start, CurveMeasure? End) parameters) => TrimmedDirectrix(curve, parameters);

        /// <summary>The vertices of a polygonal swept disk's polyline from StartParam to EndParam; a cut inside an edge adds a vertex there.</summary>
        private List<double[]> PolygonalPoints(IIfcPolyline polyline, (CurveMeasure? Start, CurveMeasure? End) parameters)
        {
            var curve = TrimmedDirectrix(polyline, parameters);
            var points = new List<double[]>();
            foreach (var segment in curve.Segments)
                foreach (var point in ((PolylineSegment)segment).Vertices)
                    if (points.Count == 0 || Distance(points[points.Count - 1], point) > 0) points.Add(point);
            return points;
        }

        /// <summary>The points of a curve whose parameterisation is not known here, refusing StartParam and EndParam.</summary>
        private static List<double[]> WholeOnly(List<double[]> points, (CurveMeasure? Start, CurveMeasure? End) parameters) =>
            parameters.Start == null && parameters.End == null ? points : throw new NotSupportedException("StartParam and EndParam on an IfcIndexedPolyCurve");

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
