using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using IfcHopper.Core.Geometry;
using IfcHopper.Core.Model;
using Xbim.Ifc.Extensions;
using Xbim.Ifc4.Interfaces;
using Xbim.Ifc4x3.GeometricConstraintResource;
using Xbim.Ifc4x3.GeometryResource;
using static IfcHopper.Core.Backends.Xbim.XbimGeometryReader;
using static IfcHopper.Core.Geometry.Vector3;

namespace IfcHopper.Core.Backends.Xbim
{
    /// <summary>
    /// Resolves object placements to world transforms (file units), including IFC4X3 linear placements along alignment curves
    /// (IfcGradientCurve, IfcCompositeCurve of IfcCurveSegment with line, circle, spiral and polynomial parent curves).
    /// Results are cached per instance; use one instance per model.
    /// </summary>
    internal class XbimAlignments
    {
        private readonly Dictionary<IIfcObjectPlacement, Affine> _placements = new Dictionary<IIfcObjectPlacement, Affine>();
        private readonly Dictionary<IfcCurve, AlignmentCurve> _curves = new Dictionary<IfcCurve, AlignmentCurve>();
        private readonly HashSet<IIfcObjectPlacement> _resolving = new HashSet<IIfcObjectPlacement>();

        /// <summary>World transform of a placement; throws <see cref="NotSupportedException"/> for unsupported linear placements.</summary>
        public Affine Resolve(IIfcObjectPlacement placement)
        {
            if (placement == null) return Affine.Identity;
            if (_placements.TryGetValue(placement, out var cached)) return cached;

            if (!_resolving.Add(placement)) throw new InvalidDataException("Cyclic object placement.");
            try
            {
                switch (placement)
                {
                    case IfcLinearPlacement linear when linear.RelativePlacement != null:
                        return _placements[placement] = Resolve(linear.PlacementRelTo).Compose(Frame(linear));
                    case IIfcLocalPlacement local when local.RelativePlacement is IIfcAxis2Placement axis:
                        return _placements[placement] = Resolve(local.PlacementRelTo).Compose(Axis(axis));
                    case IfcLinearPlacement _:
                    case IIfcLocalPlacement _:
                        throw new InvalidDataException("Missing or invalid relative placement.");
                    case IIfcGridPlacement _:
                        throw new NotSupportedException("Grid placements are not supported.");
                    default:
                        return _placements[placement] = FromMatrix(placement.ToMatrix3D());
                }
            }
            finally { _resolving.Remove(placement); }
        }

        /// <summary>
        /// Frame of a linear placement relative to its PlacementRelTo: origin on the curve plus offsets, with the axes of
        /// <see cref="RelativeAxes"/> applied to the curve frame (<see cref="CurveFrame"/>).
        /// </summary>
        public Affine Frame(IfcLinearPlacement placement) => Frame(placement.RelativePlacement, RelativeAxes(placement));

        /// <summary>Frame of an IfcAxis2PlacementLinear with the given axes relative to the curve frame; null keeps the curve frame.</summary>
        public Affine Frame(IfcAxis2PlacementLinear placement, Placement relativeAxes)
        {
            var (curve, distance, lateral, vertical) = Expression(placement);
            var frame = CurveFrame(curve, distance, lateral, vertical);
            if (relativeAxes == null) return frame;
            var axes = new Placement(frame.Origin, frame.ApplyVector(relativeAxes.XAxis), frame.ApplyVector(relativeAxes.ZAxis));
            return new Affine(axes.Origin, axes.XAxis, axes.YAxis, axes.ZAxis);
        }

        /// <summary>
        /// Axes of a linear placement relative to the curve frame at its point (X along the horizontal tangent, Y to the left, Z up, tilted by
        /// cant), with a zero origin; null when it has no Axis and RefDirection or they give the curve frame itself.
        /// </summary>
        /// <remarks>
        /// IFC 4.3 says Axis and RefDirection are "relative to the curve ... maintaining the relationship to the tangent", but also that Axis is
        /// "the exact direction of the local Z axis". IfcOpenShell 0.8 reads them as directions in the coordinate system of PlacementRelTo, and
        /// so does IfcHopper since 1.1 when writing (see docs/ALIGNMENT.md). Files of other software, and of the 1.1 previews, may give them in
        /// the curve frame: CartesianPosition, the same placement in the coordinate system of PlacementRelTo, tells which reading the file
        /// means. Without it, they are read as directions in the coordinate system of PlacementRelTo.
        /// </remarks>
        public Placement RelativeAxes(IfcLinearPlacement placement)
        {
            var axis = placement.RelativePlacement;
            if (axis == null || axis.Axis == null && axis.RefDirection == null) return null;
            var (curve, distance, lateral, vertical) = Expression(axis);
            var frame = CurveFrame(curve, distance, lateral, vertical);
            double[] Into(double[] v) => new[] { Dot(v, frame.X), Dot(v, frame.Y), Dot(v, frame.Z) };

            // Given in the coordinate system of PlacementRelTo: missing directions are those of the curve frame.
            var plain = new Placement(new double[3],
                Into(axis.RefDirection != null ? Normalize(Direction(axis.RefDirection)) : frame.X),
                Into(axis.Axis != null ? Normalize(Direction(axis.Axis)) : frame.Z));
            var result = plain;
            if (placement.CartesianPosition != null)
            {
                var curveFrame = new Placement(new double[3],
                    axis.RefDirection != null ? Normalize(Direction(axis.RefDirection)) : new[] { 1.0, 0, 0 },
                    axis.Axis != null ? Normalize(Direction(axis.Axis)) : new[] { 0, 0, 1.0 });
                var cached = Axis(placement.CartesianPosition);
                double Misfit(Placement relative) =>
                    Distance(frame.ApplyVector(relative.XAxis), cached.X) + Distance(frame.ApplyVector(relative.ZAxis), cached.Z);
                if (Misfit(curveFrame) < Misfit(plain)) result = curveFrame;
            }
            return IsIdentity(result) ? null : result;
        }

        /// <summary>Directions in the coordinate system of PlacementRelTo for axes relative to the curve frame of a placement; null keeps the curve frame.</summary>
        public Placement PlainAxes(IfcAxis2PlacementLinear placement, Placement relativeAxes)
        {
            var frame = Frame(placement, relativeAxes);
            return new Placement(new double[3], frame.X, frame.Z);
        }

        // IfcHopper writes the default axes too, and the curve read back can differ from the one written in the last digits: 1e-7 (0.02") keeps
        // them recognised as the default, so the objects keep following the curve when it is edited.
        private static bool IsIdentity(Placement axes) => Same(axes.XAxis, new[] { 1.0, 0, 0 }, 1e-7) && Same(axes.ZAxis, new[] { 0, 0, 1.0 }, 1e-7);

        /// <summary>
        /// Curve-aligned frame at <paramref name="distance"/>, moved by lateral (to the left) and vertical offsets. IFC measures these horizontally
        /// and vertically, so cant tilts the axes but not the offsets.
        /// </summary>
        public static Affine CurveFrame(AlignmentCurve curve, double distance, double lateral = 0, double vertical = 0)
        {
            var (point, angle, tilt) = curve.At(distance);
            var axes = AlignmentCurve.Axes(angle, tilt);
            double cos = Math.Cos(angle), sin = Math.Sin(angle);
            return new Affine(new[] { point[0] - lateral * sin, point[1] + lateral * cos, point[2] + vertical },
                axes.X, axes.Y, axes.Z);
        }

        /// <summary>Curve, distance along (with the longitudinal offset) and lateral and vertical offsets of a linear placement.</summary>
        public (AlignmentCurve Curve, double Distance, double Lateral, double Vertical) Expression(IfcAxis2PlacementLinear placement)
        {
            if (!(placement.Location is IfcPointByDistanceExpression point)) throw Unsupported(placement.Location);
            var distance = Double(point.DistanceAlong) + (point.OffsetLongitudinal.HasValue ? Double(point.OffsetLongitudinal.Value) : 0);
            return (Curve(point.BasisCurve), distance,
                point.OffsetLateral.HasValue ? Double(point.OffsetLateral.Value) : 0,
                point.OffsetVertical.HasValue ? Double(point.OffsetVertical.Value) : 0);
        }

        /// <summary>Alignment curve of a gradient curve, segmented reference curve (with cant) or composite curve of curve segments.</summary>
        public AlignmentCurve Curve(IfcCurve curve)
        {
            if (_curves.TryGetValue(curve, out var cached)) return cached;
            AlignmentCurve result;
            switch (curve)
            {
                case IfcSegmentedReferenceCurve reference:
                    result = Curve(reference.BaseCurve).WithCant(Cant(reference));
                    break;
                case IfcGradientCurve gradient:
                    result = new AlignmentCurve(Polycurve(gradient.BaseCurve), Polycurve(gradient.Segments));
                    break;
                case IfcCompositeCurve composite:
                    result = new AlignmentCurve(Polycurve(composite.Segments));
                    break;
                case IfcOffsetCurveByDistances offset:
                    result = Curve(offset.BasisCurve).Offset(Profile(offset));
                    break;
                case IfcPolyline polyline:
                    result = Polyline(polyline.Points.Select(p => Point(p)).ToList(), polyline.Points.All(p => p.Coordinates.Count == 3));
                    break;
                default:
                    throw Unsupported(curve);
            }
            return _curves[curve] = result;
        }

        /// <summary>
        /// Offsets of an offset curve by distance along its basis, in file units. A distance along an offset curve is taken as one along its basis,
        /// which is where IfcHopper writes linear placements; IFC does not say how far along such a curve its distances are.
        /// </summary>
        /// <exception cref="NotSupportedException">An offset is given at a parameter value instead of a length.</exception>
        /// <exception cref="InvalidDataException">There are no offsets, or two at the same distance.</exception>
        internal static OffsetProfile Profile(IfcOffsetCurveByDistances curve)
        {
            var points = curve.OffsetValues.Select(p =>
            {
                if (!(p.DistanceAlong is global::Xbim.Ifc4x3.MeasureResource.IfcLengthMeasure))
                    throw new NotSupportedException("Offsets at parameter values of a curve are not supported, only at lengths along it.");
                return (Distance: Double(p.DistanceAlong) + (p.OffsetLongitudinal.HasValue ? Double(p.OffsetLongitudinal.Value) : 0),
                    Lateral: p.OffsetLateral.HasValue ? Double(p.OffsetLateral.Value) : 0, Vertical: p.OffsetVertical.HasValue ? Double(p.OffsetVertical.Value) : 0);
            }).OrderBy(p => p.Distance).ToList();
            if (points.Count == 0) throw new InvalidDataException("The offset curve has no offsets.");
            try { return new OffsetProfile(points); }
            catch (ArgumentException error) { throw new InvalidDataException(error.Message); }
        }

        /// <summary>Polyline as straight horizontal segments with straight grades between the point heights (3D only).</summary>
        private static AlignmentCurve Polyline(List<double[]> points, bool threeD)
        {
            var horizontal = new List<CurveSegment2D>();
            var vertical = new List<CurveSegment2D>();
            var distance = 0.0;
            for (int i = 0; i + 1 < points.Count; i++)
            {
                double[] a = points[i], b = points[i + 1];
                double dx = b[0] - a[0], dy = b[1] - a[1], dz = b[2] - a[2], length = Math.Sqrt(dx * dx + dy * dy);
                if (length == 0) continue;
                horizontal.Add(new CurveSegment2D(new LineCurve(new[] { 0.0, 0 }, 0), 0, length, new[] { a[0], a[1] }, Math.Atan2(dy, dx)));
                vertical.Add(new CurveSegment2D(new LineCurve(new[] { 0.0, 0 }, 0), 0, Math.Sqrt(length * length + dz * dz), new[] { distance, a[2] }, Math.Atan2(dz, length)));
                distance += length;
            }
            return new AlignmentCurve(new Polycurve2D(horizontal), threeD ? new Polycurve2D(vertical) : null);
        }

        private static Polycurve2D Polycurve(IfcBoundedCurve curve) =>
            curve is IfcCompositeCurve composite ? Polycurve(composite.Segments) : throw Unsupported(curve);

        internal static Polycurve2D Polycurve(IEnumerable<IfcSegment> segments) =>
            new Polycurve2D(segments.Select(s => s is IfcCurveSegment segment ? Segment(segment) : throw Unsupported(s)));

        private static CurveSegment2D Segment(IfcCurveSegment segment)
        {
            var (origin, angle) = Plane(segment.Placement);
            var (parent, start, length) = Trimmed(segment);
            return new CurveSegment2D(parent, start, length, origin, angle);
        }

        /// <summary>Parent curve of a segment, with the start and signed length on it as arc lengths.</summary>
        private static (PlanarCurve Parent, double Start, double Length) Trimmed(IfcCurveSegment segment)
        {
            // Only lines and circles have a parameter other than arc length, so the spirals that need the length can take it as given.
            var parent = Parent(segment.ParentCurve, Math.Abs(Double(segment.SegmentLength)), out var parameterScale);
            double Measure(object value) => Double(value) * (value is global::Xbim.Ifc4x3.MeasureResource.IfcParameterValue ? parameterScale : 1);
            return (parent, Measure(segment.SegmentStart), Measure(segment.SegmentLength));
        }

        /// <summary>
        /// Cant of a segmented reference curve. Segments are placed at (distance along, height of the track centre), with the tilted up direction
        /// as their Axis (along, left, up). Both change to the values of the next segment, or of EndPoint after the last one, in proportion to
        /// the curvature of the parent curve.
        /// </summary>
        private static CantCurve Cant(IfcSegmentedReferenceCurve curve)
        {
            (double Distance, double Height, double Tilt) Position(IfcPlacement placement)
            {
                var axes = Axis(placement as IIfcAxis2Placement ?? throw Unsupported(placement));
                return (axes.Origin[0], axes.Origin[1], Math.Atan2(axes.Z[1], axes.Z[2]));
            }

            var segments = curve.Segments.Select(s => s as IfcCurveSegment ?? throw Unsupported(s)).ToList();
            var result = new List<CantCurve.Segment>();
            for (int i = 0; i < segments.Count; i++)
            {
                if (Double(segments[i].SegmentLength) == 0) continue;
                var start = Position(segments[i].Placement);
                var end = i + 1 < segments.Count ? Position(segments[i + 1].Placement) : curve.EndPoint != null ? Position(curve.EndPoint) : start;
                var (parent, from, length) = Trimmed(segments[i]);
                if (!(parent is LineCurve || parent is SpiralCurve)) throw Unsupported(segments[i].ParentCurve);
                double first = parent.Curvature(from), change = parent.Curvature(from + length) - first;
                // A parent without a change in curvature, such as a line, does not say how to vary: both values change linearly.
                var shape = change != 0 ? (Func<double, double>)(x => (parent.Curvature(from + length * x) - first) / change) : x => x;
                result.Add(new CantCurve.Segment(start.Distance, Math.Abs(length), start.Height, end.Height, f => start.Tilt + f * (end.Tilt - start.Tilt), shape));
            }
            return new CantCurve(result);
        }

        /// <summary>
        /// Parent curve; <paramref name="parameterScale"/> converts IfcParameterValue measures to arc length. Cosine and sine spirals depend on
        /// the <paramref name="length"/> of the segment.
        /// </summary>
        private static PlanarCurve Parent(IfcCurve curve, double length, out double parameterScale)
        {
            parameterScale = 1;
            switch (curve)
            {
                case IfcLine line:
                    {
                        var direction = Direction(line.Dir.Orientation);
                        parameterScale = Double(line.Dir.Magnitude);
                        return new LineCurve(Point(line.Pnt), Math.Atan2(direction[1], direction[0]));
                    }
                case IfcCircle circle:
                    {
                        var (center, angle) = Plane(circle.Position);
                        parameterScale = Double(circle.Radius);
                        return new CircleCurve(center, angle, Double(circle.Radius));
                    }
                case IfcClothoid clothoid:
                    {
                        var (origin, angle) = Plane(clothoid.Position);
                        return SpiralCurve.Polynomial(origin, angle, null, Double(clothoid.ClothoidConstant));
                    }
                case IfcSecondOrderPolynomialSpiral spiral:
                    {
                        var (origin, angle) = Plane(spiral.Position);
                        return SpiralCurve.Polynomial(origin, angle, Term(spiral.ConstantTerm), Term(spiral.LinearTerm), Double(spiral.QuadraticTerm));
                    }
                case IfcThirdOrderPolynomialSpiral spiral:
                    {
                        var (origin, angle) = Plane(spiral.Position);
                        return SpiralCurve.Polynomial(origin, angle, Term(spiral.ConstantTerm), Term(spiral.LinearTerm), Term(spiral.QuadraticTerm), Double(spiral.CubicTerm));
                    }
                case IfcSeventhOrderPolynomialSpiral spiral:
                    {
                        var (origin, angle) = Plane(spiral.Position);
                        return SpiralCurve.Polynomial(origin, angle, Term(spiral.ConstantTerm), Term(spiral.LinearTerm), Term(spiral.QuadraticTerm),
                            Term(spiral.CubicTerm), Term(spiral.QuarticTerm), Term(spiral.QuinticTerm), Term(spiral.SexticTerm), Double(spiral.SepticTerm));
                    }
                case IfcCosineSpiral spiral:
                    {
                        var (origin, angle) = Plane(spiral.Position);
                        return SpiralCurve.Cosine(origin, angle, Double(spiral.CosineTerm), Term(spiral.ConstantTerm), length);
                    }
                case IfcSineSpiral spiral:
                    {
                        var (origin, angle) = Plane(spiral.Position);
                        return SpiralCurve.Sine(origin, angle, Double(spiral.SineTerm), Term(spiral.LinearTerm), Term(spiral.ConstantTerm), length);
                    }
                case IfcPolynomialCurve polynomial:
                    {
                        var (origin, angle) = Plane(polynomial.Position);
                        return new PolynomialCurve(origin, angle,
                            polynomial.CoefficientsX?.Select(c => Double(c)).ToArray() ?? new double[0],
                            polynomial.CoefficientsY?.Select(c => Double(c)).ToArray() ?? new double[0]);
                    }
                default:
                    throw Unsupported(curve);
            }
        }

        private static double? Term(global::Xbim.Ifc4x3.MeasureResource.IfcLengthMeasure? value) => value.HasValue ? Double(value.Value) : (double?)null;

        /// <summary>Origin (X, Y) and X axis angle of a 2D or 3D placement.</summary>
        private static (double[] Origin, double Angle) Plane(object placement)
        {
            var axes = Axis(placement as IIfcAxis2Placement);
            return (new[] { axes.Origin[0], axes.Origin[1] }, Math.Atan2(axes.X[1], axes.X[0]));
        }
    }
}
