using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using IfcHopper.Core.Geometry;
using IfcHopper.Core.Model;
using Xbim.Common;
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
        internal const double DeviationTolerance = 0.001;

        private readonly double _toMetres, _toRadians;
        private readonly XbimAlignments _curves;

        public XbimAlignmentReader(double toMetres, double toRadians, XbimAlignments curves)
        {
            _toMetres = toMetres;
            _toRadians = toRadians;
            _curves = curves;
        }

        /// <summary>The alignment's own horizontal layout, or that of the nearest parent alignment. None for an offset alignment.</summary>
        public HorizontalLayout Horizontal(IfcAlignment alignment)
        {
            if (Curve(alignment) is IfcOffsetCurveByDistances) return null;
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
            if (layout == null) return null;
            var segments = new List<VerticalSegment>();
            foreach (var segment in Nested<IfcAlignmentSegment>(layout))
            {
                if (!(segment.DesignParameters is IfcAlignmentVerticalSegment s) || Double(s.HorizontalLength) == 0) continue;
                var type = s.PredefinedType.ToString();
                segments.Add(new VerticalSegment(type, Length(s.StartDistAlong), Length(s.HorizontalLength), Length(s.StartHeight),
                    Double(s.StartGradient), Double(s.EndGradient), s.RadiusOfCurvature.HasValue ? Length(s.RadiusOfCurvature.Value) : (double?)null,
                    type == "CLOTHOID" ? ClothoidRadii(segment) : null));
            }
            return new VerticalLayout(segments);
        }

        /// <summary>
        /// Radii at the start and end of a vertical clothoid in metres (0 where straight), from the IfcClothoid of its curve segment: IFC stores no
        /// radius for it in the layout. Null when the segment has no such curve.
        /// </summary>
        private (double Start, double End)? ClothoidRadii(IfcAlignmentSegment segment)
        {
            var curve = segment.Representation?.Representations.SelectMany(r => r.Items).OfType<IfcCurveSegment>().FirstOrDefault();
            if (!(curve?.ParentCurve is IfcClothoid clothoid) || Double(clothoid.ClothoidConstant) == 0) return null;
            // The curvature of a clothoid is s·sign(A)/A² at the distance s from its origin.
            double constant = Double(clothoid.ClothoidConstant), start = Double(curve.SegmentStart), end = start + Double(curve.SegmentLength);
            double Radius(double s) => Math.Abs(s) < 1e-12 * Math.Abs(constant) ? 0 : constant * Math.Abs(constant) / s * _toMetres;
            return (Radius(start), Radius(end));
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

        /// <summary>
        /// The offsets in metres of an alignment whose line is an offset curve (IfcOffsetCurveByDistances); null for other alignments, and for
        /// offsets that cannot be read (the line then says why).
        /// </summary>
        public AlignmentOffsets Offsets(IfcAlignment alignment)
        {
            if (!(Curve(alignment) is IfcOffsetCurveByDistances curve)) return null;
            try
            {
                var profile = _curves.Profile(curve);
                return new AlignmentOffsets(profile.Distances.Select(d =>
                {
                    var (lateral, vertical, _, _) = profile.At(d);
                    return new OffsetPoint(d * _toMetres, lateral * _toMetres, vertical * _toMetres);
                }), profile.StraightUp ? VerticalOffsetDirection.StraightUp : VerticalOffsetDirection.Perpendicular);
            }
            catch (Exception error) when (error is NotSupportedException || error is InvalidDataException || error is ArgumentException)
            {
                return null;
            }
        }

        /// <summary>Distance along of a linear placement in metres; null for other placements.</summary>
        public double? DistanceAlong(IfcReferent referent)
        {
            if (!((referent.ObjectPlacement as IfcLinearPlacement)?.RelativePlacement is IfcAxis2PlacementLinear axis) ||
                !(axis.Location is IfcPointByDistanceExpression point) || !(point.DistanceAlong is IfcLengthMeasure distance)) return null;
            return Length(distance) + (point.OffsetLongitudinal.HasValue ? Length(point.OffsetLongitudinal.Value) : 0);
        }

        /// <summary>The alignment whose curve a linear placement refers to, and how that curve relates to the alignment's line.</summary>
        private sealed class CurveOwner
        {
            public IfcAlignment Alignment;
            /// <summary>The alignment's curve without cant.</summary>
            public IfcCurve Upright;
        }

        private Dictionary<IfcCurve, CurveOwner> _owners;

        /// <summary>
        /// Position of a linear placement along its alignment; null when it does not refer to the curve of an alignment by length, or is placed in
        /// another coordinate system than the alignment.
        /// </summary>
        /// <param name="load">Gives the object of an alignment; called on first access to <see cref="LinearPlacement.Alignment"/>.</param>
        public LinearPlacement Linear(IfcLinearPlacement placement, Func<IfcAlignment, Alignment> load)
        {
            var axis = placement.RelativePlacement;
            if (!(axis?.Location is IfcPointByDistanceExpression point) || point.BasisCurve == null || !(point.DistanceAlong is IfcLengthMeasure)) return null;
            _owners = _owners ?? CurveOwners(placement.Model);
            if (!_owners.TryGetValue(point.BasisCurve, out var owner)) return null;
            if (placement.PlacementRelTo != owner.Alignment.ObjectPlacement && !SameFrame(_curves.Resolve(placement.PlacementRelTo), _curves.Resolve(owner.Alignment.ObjectPlacement)))
                return null;

            var (curve, along, lateral, inFile, longitudinal) = _curves.Expression(axis);
            var (distance, vertical, direction) = XbimAlignments.InModel(along, inFile, longitudinal, curve.Gradient(along));
            var cant = point.BasisCurve is IfcSegmentedReferenceCurve;
            // Objects on the horizontal curve of an alignment with heights: the height becomes part of a vertical offset straight up.
            if (!cant && point.BasisCurve != owner.Upright)
            {
                vertical += _curves.Curve(point.BasisCurve).At(distance).Point[2] - _curves.Curve(owner.Upright).At(distance).Point[2];
                direction = VerticalOffsetDirection.StraightUp;
            }
            // The model keeps the axes relative to the curve frame, so they follow the curve when the alignment changes.
            var axes = _curves.RelativeAxes(placement);
            return new LinearPlacement(owner.Alignment.GlobalId, () => load(owner.Alignment), distance * _toMetres, lateral * _toMetres, vertical * _toMetres, axes, cant, direction);
        }

        /// <summary>
        /// The alignment whose line in 3D a solid's directrix is: its IfcGradientCurve, or its IfcSegmentedReferenceCurve (with cant); null for
        /// other curves, so the solid is faceted instead.
        /// </summary>
        /// <param name="load">Gives the object of an alignment; called on first access to <see cref="AlignmentSolid.Alignment"/>.</param>
        public AlignmentLink SolidLink(IfcCurve directrix, Func<IfcAlignment, Alignment> load)
        {
            if (!(directrix is IfcGradientCurve || directrix is IfcSegmentedReferenceCurve)) return null;
            _owners = _owners ?? CurveOwners(directrix.Model);
            if (!_owners.TryGetValue(directrix, out var owner) || directrix != Curve(owner.Alignment) && directrix != owner.Upright) return null;
            var alignment = owner.Alignment;
            return new AlignmentLink(alignment.GlobalId, () => load(alignment), directrix is IfcSegmentedReferenceCurve, alignment.ObjectPlacement);
        }

        private static Dictionary<IfcCurve, CurveOwner> CurveOwners(IModel model)
        {
            var owners = new Dictionary<IfcCurve, CurveOwner>();
            var alignments = model.Instances.OfType<IfcAlignment>().Select(a => new CurveOwner { Alignment = a, Upright = BasisCurve(a, false) }).Where(o => o.Upright != null).ToList();
            // Child alignments share the horizontal curve of their parent, so every alignment first gets its own curve.
            foreach (var owner in alignments)
                foreach (var curve in new[] { Curve(owner.Alignment), owner.Upright })
                    if (!owners.ContainsKey(curve)) owners.Add(curve, owner);
            foreach (var owner in alignments)
                if (owner.Upright is IfcGradientCurve gradient && gradient.BaseCurve != null && !owners.ContainsKey(gradient.BaseCurve)) owners.Add(gradient.BaseCurve, owner);
            return owners;
        }

        private static bool SameFrame(Affine a, Affine b)
        {
            bool Same(double[] u, double[] v) => u.Zip(v, (x, y) => Math.Abs(x - y)).All(d => d < 1e-9);
            return Same(a.Origin, b.Origin) && Same(a.X, b.X) && Same(a.Z, b.Z);
        }

        /// <summary>The line from the curve in the file, or from the layouts when the file has none or it cannot be read.</summary>
        public AlignmentEvaluation Evaluate(IfcAlignment entity, Alignment alignment)
        {
            if (alignment.Placement == null && alignment.PlacementWarning != null) return new AlignmentEvaluation(null, new[] { alignment.PlacementWarning });
            var world = alignment.Placement ?? Placement.World;
            var warnings = new List<string>();

            AlignmentPath path = null;
            var curve = Curve(entity);
            if (curve != null)
                path = AlignmentEvaluation.Try(() => new AlignmentPath(_curves.Curve(curve), _toMetres, world), "The curve in the file cannot be read", warnings);

            // A missing or unsupported layout only matters when there is no curve to use instead.
            var horizontal = alignment.Horizontal;
            var layouts = AlignmentEvaluation.OfLayouts(horizontal, alignment.Vertical, alignment.Cant, world);

            if (path == null)
            {
                if (warnings.Count == 0 || horizontal?.Segments.Count > 0) warnings.AddRange(layouts.Warnings);
                return new AlignmentEvaluation(layouts.Path, warnings);
            }
            if (layouts.Path != null)
            {
                var (deviation, distance) = Deviation(path, layouts.Path, horizontal, alignment.Cant);
                if (deviation > DeviationTolerance)
                    warnings.Add(FormattableString.Invariant($"The curve in the file deviates from its layouts by up to {deviation:0.###} m (at {distance:0.###} m along); the curve is used."));
            }
            return new AlignmentEvaluation(path, warnings);
        }

        /// <summary>Largest distance between both lines, and between their rails when there is cant, at the start, middle and end of the horizontal and cant segments.</summary>
        internal static (double Deviation, double Distance) Deviation(AlignmentPath path, AlignmentPath layoutPath, HorizontalLayout horizontal, CantLayout cant)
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
        internal static IfcCurve Curve(IfcAlignment alignment) =>
            (alignment.Representation?.Representations ?? Enumerable.Empty<IfcRepresentation>())
                .OrderBy(r => r.RepresentationIdentifier == "Axis" ? 0 : 1).SelectMany(r => r.Items).OfType<IfcCurve>().FirstOrDefault();

        /// <summary>The curve objects on the alignment refer to: its line, or without cant the gradient curve under it. Null when the file has none.</summary>
        internal static IfcCurve BasisCurve(IfcAlignment alignment, bool cant)
        {
            var curve = Curve(alignment);
            return !cant && curve is IfcSegmentedReferenceCurve reference ? reference.BaseCurve : curve;
        }

        internal static IEnumerable<T> Nested<T>(IfcObjectDefinition entity) => entity.IsNestedBy.SelectMany(r => r.RelatedObjects).OfType<T>();

        private static IEnumerable<T> Parameters<T>(IfcObjectDefinition layout) => Nested<IfcAlignmentSegment>(layout).Select(s => s.DesignParameters).OfType<T>();

        private double Length(object measure) => Double(measure) * _toMetres;
    }
}

namespace IfcHopper.Core.Backends.Xbim
{
    /// <summary>The alignment a solid's directrix belongs to: its GlobalId, its object, whether the directrix has cant, and its placement.</summary>
    internal sealed class AlignmentLink
    {
        public AlignmentLink(string id, Func<IfcHopper.Core.Model.Alignment> load, bool cant, global::Xbim.Ifc4x3.GeometricConstraintResource.IfcObjectPlacement placement)
        {
            Id = id;
            Load = load;
            Cant = cant;
            Placement = placement;
        }

        public string Id { get; }
        public Func<IfcHopper.Core.Model.Alignment> Load { get; }
        public bool Cant { get; }
        public global::Xbim.Ifc4x3.GeometricConstraintResource.IfcObjectPlacement Placement { get; }
    }
}
