using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using IfcHopper.Core.Geometry;
using IfcHopper.Core.Model;
using Xbim.Ifc4x3.GeometricConstraintResource;
using Xbim.Ifc4x3.GeometryResource;
using Xbim.Ifc4x3.Kernel;
using Xbim.Ifc4x3.MeasureResource;
using Xbim.Ifc4x3.ProductExtension;
using Xbim.Ifc4x3.RepresentationResource;
using static IfcHopper.Core.Backends.Xbim.XbimGeometryReader;

namespace IfcHopper.Core.Backends.Xbim
{
    /// <summary>Reads the layouts, line and referent positions of IfcAlignment (IFC4X3), converting file units to metres and radians.</summary>
    internal sealed class XbimAlignmentReader
    {
        /// <summary>Largest distance in metres between the curve in the file and its layouts that is not reported.</summary>
        private const double DeviationTolerance = 0.001;

        private readonly double _toMetres, _toRadians;
        private readonly XbimAlignments _curves;

        public XbimAlignmentReader(double toMetres, double toRadians, XbimAlignments curves)
        {
            _toMetres = toMetres;
            _toRadians = toRadians;
            _curves = curves;
        }

        /// <summary>The alignment's own horizontal layout, or that of the nearest parent alignment.</summary>
        public HorizontalLayout Horizontal(IfcAlignment alignment)
        {
            var visited = new HashSet<IfcAlignment>();
            for (var current = alignment; current != null && visited.Add(current);
                current = current.Decomposes.Select(r => r.RelatingObject).OfType<IfcAlignment>().FirstOrDefault())
            {
                var layout = Nested<IfcAlignmentHorizontal>(current).FirstOrDefault();
                if (layout == null) continue;

                var distance = 0.0;
                var segments = new List<HorizontalSegment>();
                foreach (var s in Parameters<IfcAlignmentHorizontalSegment>(layout))
                {
                    var length = Length(s.SegmentLength);
                    if (length == 0) continue;
                    var start = Point(s.StartPoint);
                    segments.Add(new HorizontalSegment(s.PredefinedType.ToString(), distance, length, start[0] * _toMetres, start[1] * _toMetres,
                        Double(s.StartDirection) * _toRadians, Length(s.StartRadiusOfCurvature), Length(s.EndRadiusOfCurvature),
                        s.GravityCenterLineHeight.HasValue ? Length(s.GravityCenterLineHeight.Value) : (double?)null));
                    distance += length;
                }
                return new HorizontalLayout(segments);
            }
            return null;
        }

        public VerticalLayout Vertical(IfcAlignment alignment)
        {
            var layout = Nested<IfcAlignmentVertical>(alignment).FirstOrDefault();
            return layout == null ? null : new VerticalLayout(Parameters<IfcAlignmentVerticalSegment>(layout).Where(s => Double(s.HorizontalLength) != 0)
                .Select(s => new VerticalSegment(s.PredefinedType.ToString(), Length(s.StartDistAlong), Length(s.HorizontalLength), Length(s.StartHeight),
                    Double(s.StartGradient), Double(s.EndGradient), s.RadiusOfCurvature.HasValue ? Length(s.RadiusOfCurvature.Value) : (double?)null)));
        }

        public CantLayout Cant(IfcAlignment alignment)
        {
            var layout = Nested<IfcAlignmentCant>(alignment).FirstOrDefault();
            return layout == null ? null : new CantLayout(Parameters<IfcAlignmentCantSegment>(layout).Where(s => Double(s.HorizontalLength) != 0)
                .Select(s => new CantSegment(s.PredefinedType.ToString(), Length(s.StartDistAlong), Length(s.HorizontalLength),
                    Length(s.StartCantLeft), Length(s.EndCantLeft ?? s.StartCantLeft), Length(s.StartCantRight), Length(s.EndCantRight ?? s.StartCantRight))),
                Length(layout.RailHeadDistance));
        }

        public IEnumerable<IfcReferent> Referents(IfcAlignment alignment) => Nested<IfcReferent>(alignment);

        /// <summary>Distance along of a linear placement in metres; null for other placements.</summary>
        public double? DistanceAlong(IfcReferent referent)
        {
            if (!((referent.ObjectPlacement as IfcLinearPlacement)?.RelativePlacement is IfcAxis2PlacementLinear axis) ||
                !(axis.Location is IfcPointByDistanceExpression point) || !(point.DistanceAlong is IfcLengthMeasure distance)) return null;
            return Length(distance) + (point.OffsetLongitudinal.HasValue ? Length(point.OffsetLongitudinal.Value) : 0);
        }

        /// <summary>The line from the curve in the file, or from the layouts when the file has none or it cannot be read.</summary>
        public AlignmentEvaluation Evaluate(IfcAlignment entity, Alignment alignment)
        {
            if (alignment.Placement == null && alignment.PlacementWarning != null) return new AlignmentEvaluation(null, new[] { alignment.PlacementWarning });
            var world = alignment.Placement ?? Placement.World;
            var warnings = new List<string>();

            AlignmentPath path = null, layoutPath = null;
            var curve = Curve(entity);
            if (curve != null)
                path = Try(() => new AlignmentPath(_curves.Curve(curve), _toMetres, world), "The curve in the file cannot be read", warnings);

            // A missing or unsupported layout only matters when there is no curve to use instead.
            var layoutWarnings = new List<string>();
            var horizontal = alignment.Horizontal;
            if (horizontal != null && horizontal.Segments.Count > 0)
                layoutPath = Try(() => new AlignmentPath(LayoutCurves.Build(horizontal, alignment.Vertical, alignment.Cant), 1, world),
                    "The layouts cannot be evaluated", layoutWarnings);

            if (path == null)
            {
                warnings.AddRange(layoutWarnings);
                if (layoutPath == null && warnings.Count == 0) warnings.Add(AlignmentEvaluation.NothingToEvaluate);
                return new AlignmentEvaluation(layoutPath, warnings);
            }
            if (layoutPath != null)
            {
                var (deviation, distance) = Deviation(path, layoutPath, horizontal, alignment.Cant);
                if (deviation > DeviationTolerance)
                    warnings.Add(FormattableString.Invariant($"The curve in the file deviates from its layouts by up to {deviation:0.###} m (at {distance:0.###} m along); the curve is used."));
            }
            return new AlignmentEvaluation(path, warnings);
        }

        private static AlignmentPath Try(Func<AlignmentPath> create, string problem, List<string> warnings)
        {
            try
            {
                var path = create();
                // Points are computed on demand: evaluate both ends here, so unusable parameters are reported.
                if (new[] { path.PlacementAt(0), path.PlacementAt(path.Length) }.SelectMany(p => p.Origin).All(v => !double.IsNaN(v) && !double.IsInfinity(v))) return path;
                warnings.Add(problem + ": it has non-finite coordinates.");
            }
            catch (Exception error) when (error is NotSupportedException || error is InvalidDataException || error is ArgumentException)
            {
                warnings.Add($"{problem}: {error.Message}");
            }
            return null;
        }

        /// <summary>Largest distance between both lines, and between their rails when there is cant, at the start, middle and end of the horizontal and cant segments.</summary>
        private static (double Deviation, double Distance) Deviation(AlignmentPath path, AlignmentPath layoutPath, HorizontalLayout horizontal, CantLayout cant)
        {
            var largest = (Deviation: 0.0, Distance: 0.0);
            var halfTrack = path.HasCant && cant != null ? cant.RailHeadDistance / 2 : 0;
            var segments = horizontal.AllSegments.Concat(cant?.AllSegments ?? Enumerable.Empty<AlignmentLayoutSegment>());
            foreach (var distance in segments.SelectMany(s => new[] { s.StartDistance, s.StartDistance + s.Length / 2, s.StartDistance + s.Length }))
            {
                Placement a = path.PlacementAt(distance), b = layoutPath.PlacementAt(distance);
                foreach (var side in halfTrack == 0 ? new[] { 0.0 } : new[] { 0, halfTrack, -halfTrack })
                {
                    var across = new[] { 0, side, 0 };
                    var deviation = Math.Sqrt(a.PointToWorld(across).Zip(b.PointToWorld(across), (x, y) => (x - y) * (x - y)).Sum());
                    if (deviation > largest.Deviation) largest = (deviation, distance);
                }
            }
            return largest;
        }

        /// <summary>The alignment's curve: its Axis representation, else any other curve (e.g. FootPrint).</summary>
        private static IfcCurve Curve(IfcAlignment alignment) =>
            (alignment.Representation?.Representations ?? Enumerable.Empty<IfcRepresentation>())
                .OrderBy(r => r.RepresentationIdentifier == "Axis" ? 0 : 1).SelectMany(r => r.Items).OfType<IfcCurve>().FirstOrDefault();

        private static IEnumerable<T> Nested<T>(IfcObjectDefinition entity) => entity.IsNestedBy.SelectMany(r => r.RelatedObjects).OfType<T>();

        private static IEnumerable<T> Parameters<T>(IfcObjectDefinition layout) => Nested<IfcAlignmentSegment>(layout).Select(s => s.DesignParameters).OfType<T>();

        private double Length(object measure) => Double(measure) * _toMetres;
    }
}
