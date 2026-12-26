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
            var (curve, distance, lateral, vertical, longitudinal) = Expression(placement);
            var frame = CurveFrame(curve, distance, lateral, vertical, longitudinal);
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
            var (curve, distance, lateral, vertical, longitudinal) = Expression(axis);
            var frame = CurveFrame(curve, distance, lateral, vertical, longitudinal);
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

        /// <summary>The frame of <paramref name="curve"/> at a distance, moved by offsets: see <see cref="AlignmentCurve.Frame"/>.</summary>
        public static Affine CurveFrame(AlignmentCurve curve, double distance, double lateral = 0, double vertical = 0, double longitudinal = 0) =>
            curve.Frame(distance, lateral, vertical, longitudinal);

        /// <summary>Curve, distance along and lateral, vertical and longitudinal offsets of a linear placement, in file units.</summary>
        public (AlignmentCurve Curve, double Distance, double Lateral, double Vertical, double Longitudinal) Expression(IfcAxis2PlacementLinear placement)
        {
            if (!(placement.Location is IfcPointByDistanceExpression point)) throw Unsupported(placement.Location);
            return (Curve(point.BasisCurve), Double(point.DistanceAlong),
                point.OffsetLateral.HasValue ? Double(point.OffsetLateral.Value) : 0,
                point.OffsetVertical.HasValue ? Double(point.OffsetVertical.Value) : 0,
                point.OffsetLongitudinal.HasValue ? Double(point.OffsetLongitudinal.Value) : 0);
        }

        /// <summary>
        /// The OffsetVertical and OffsetLongitudinal by which IFC gives a vertical offset at a <paramref name="gradient"/>: the offset itself when it
        /// is perpendicular to the curve; v·cos θ perpendicular and v·sin θ along the curve, which add up to v straight up, when it is straight up.
        /// </summary>
        public static (double Vertical, double Longitudinal) InFile(double vertical, VerticalOffsetDirection direction, double gradient)
        {
            if (direction == VerticalOffsetDirection.Perpendicular || gradient == 0) return (vertical, 0);
            var norm = Math.Sqrt(1 + gradient * gradient);
            return (vertical / norm, vertical * gradient / norm);
        }

        /// <summary>
        /// Reverses <see cref="InFile"/>: a vertical offset straight up when the longitudinal offset is the one that goes with it, otherwise one
        /// perpendicular to the curve. Another longitudinal offset, which the model does not keep, moves the distance along instead: on a straight
        /// grade that gives the same point.
        /// </summary>
        public static (double Distance, double Vertical, VerticalOffsetDirection Direction) InModel(double distance, double vertical, double longitudinal, double gradient)
        {
            if (longitudinal == 0) return (distance, vertical, VerticalOffsetDirection.Perpendicular);
            var norm = Math.Sqrt(1 + gradient * gradient);
            // The values are written with full precision, and the gradient is that of the same curve: allow for rounding only.
            if (Math.Abs(longitudinal - vertical * gradient) <= 1e-9 * (1 + Math.Abs(vertical)))
                return (distance, vertical * norm, VerticalOffsetDirection.StraightUp);
            return (distance + longitudinal / norm, vertical, VerticalOffsetDirection.Perpendicular);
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
                case IIfcIndexedPolyCurve indexed:
                    result = IndexedPolyCurve(indexed);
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
        /// <remarks>
        /// The vertical offsets are straight up when every point has the longitudinal offset that goes with it (<see cref="InModel"/>), and
        /// perpendicular to the basis otherwise. IFC does not say how offsets vary between the points: in both cases those of the model do so
        /// linearly. For offsets straight up, the file then differs by up to |v|·Δθ²/8 between points where the angle of the gradient changes by
        /// Δθ, a tenth of a millimetre for 1 m over a 3 % change.
        /// </remarks>
        /// <exception cref="NotSupportedException">An offset is given at a parameter value instead of a length, or the basis is not supported.</exception>
        /// <exception cref="InvalidDataException">There are no offsets, or two at the same distance.</exception>
        internal OffsetProfile Profile(IfcOffsetCurveByDistances curve)
        {
            var values = curve.OffsetValues.Select(p =>
            {
                if (!(p.DistanceAlong is global::Xbim.Ifc4x3.MeasureResource.IfcLengthMeasure))
                    throw new NotSupportedException("Offsets at parameter values of a curve are not supported, only at lengths along it.");
                return (Distance: Double(p.DistanceAlong), Lateral: p.OffsetLateral.HasValue ? Double(p.OffsetLateral.Value) : 0,
                    Vertical: p.OffsetVertical.HasValue ? Double(p.OffsetVertical.Value) : 0, Longitudinal: p.OffsetLongitudinal.HasValue ? Double(p.OffsetLongitudinal.Value) : 0);
            }).ToList();
            if (values.Count == 0) throw new InvalidDataException("The offset curve has no offsets.");
            var basis = values.Any(p => p.Longitudinal != 0) ? Curve(curve.BasisCurve) : null;
            var read = values.Select(p => basis == null ? (Distance: p.Distance, Vertical: p.Vertical, Direction: VerticalOffsetDirection.Perpendicular)
                : InModel(p.Distance, p.Vertical, p.Longitudinal, basis.Gradient(p.Distance))).ToList();
            // Straight up only when all points say so; points without vertical and longitudinal offsets fit either.
            var straightUp = read.Any(p => p.Direction == VerticalOffsetDirection.StraightUp) &&
                read.Select((p, i) => p.Direction == VerticalOffsetDirection.StraightUp || values[i].Vertical == 0 && values[i].Longitudinal == 0).All(b => b);
            var points = values.Select((p, i) =>
            {
                if (straightUp || read[i].Direction == VerticalOffsetDirection.Perpendicular) return (read[i].Distance, p.Lateral, read[i].Vertical);
                // A point that would be straight up among others that are not: perpendicular, with the longitudinal offset moving the distance.
                return (p.Distance + p.Longitudinal / Math.Sqrt(1 + Math.Pow(basis.Gradient(p.Distance), 2)), p.Lateral, p.Vertical);
            }).OrderBy(p => p.Item1).ToList();
            try { return new OffsetProfile(points, straightUp); }
            catch (ArgumentException error) { throw new InvalidDataException(error.Message); }
        }

        /// <summary>Polyline as straight horizontal segments with straight grades between the point heights (3D only).</summary>
        private static AlignmentCurve Polyline(List<double[]> points, bool threeD)
        {
            var path = new PathBuilder();
            for (int i = 0; i + 1 < points.Count; i++) path.Line(points[i], points[i + 1]);
            return path.Curve(threeD);
        }

        /// <summary>
        /// Indexed poly curve, 2D or 3D. Lines are read as in <see cref="Polyline"/>. An arc in 2D, or a 3D arc whose points are at one
        /// height, is a horizontal circle on a level grade; a 3D arc in a vertical plane is a straight line in plan with a vertical circle.
        /// </summary>
        /// <exception cref="NotSupportedException">A 3D arc is tilted (its plan is an ellipse), or a vertical arc is not traversed forwards in plan.</exception>
        /// <exception cref="InvalidDataException">A segment refers to a point that is not in the list.</exception>
        private static AlignmentCurve IndexedPolyCurve(IIfcIndexedPolyCurve curve)
        {
            List<double[]> points;
            bool threeD;
            switch (curve.Points)
            {
                case IIfcCartesianPointList3D list:
                    points = list.CoordList.Select(c => new[] { Double(c[0]), Double(c[1]), Double(c[2]) }).ToList();
                    threeD = true;
                    break;
                case IIfcCartesianPointList2D list:
                    points = list.CoordList.Select(c => new[] { Double(c[0]), Double(c[1]), 0.0 }).ToList();
                    threeD = false;
                    break;
                default:
                    throw Unsupported(curve.Points);
            }
            if (curve.Segments == null || curve.Segments.Count == 0) return Polyline(points, threeD);

            var path = new PathBuilder();
            foreach (var segment in curve.Segments)
            {
                var indices = ((System.Collections.IEnumerable)((global::Xbim.Common.IExpressValueType)segment).Value).Cast<object>()
                    .Select(o => (int)Double(o) - 1).ToList();
                if (indices.Any(i => i < 0 || i >= points.Count))
                    throw new InvalidDataException("A segment of the indexed poly curve refers to a point that is not in its list.");
                if (segment.GetType().Name == "IfcArcIndex" && indices.Count == 3) path.Arc(points[indices[0]], points[indices[1]], points[indices[2]], threeD);
                else for (int i = 0; i + 1 < indices.Count; i++) path.Line(points[indices[i]], points[indices[i + 1]]);
            }
            return path.Curve(threeD);
        }

        /// <summary>Horizontal and vertical segments of a path through points, by distance along the plan.</summary>
        private sealed class PathBuilder
        {
            private readonly List<CurveSegment2D> _horizontal = new List<CurveSegment2D>();
            private readonly List<CurveSegment2D> _vertical = new List<CurveSegment2D>();
            private double _distance;

            public void Line(double[] a, double[] b)
            {
                double dx = b[0] - a[0], dy = b[1] - a[1], dz = b[2] - a[2], length = Math.Sqrt(dx * dx + dy * dy);
                if (length == 0) return;
                _horizontal.Add(Straight(new[] { a[0], a[1] }, length, Math.Atan2(dy, dx)));
                _vertical.Add(Straight(new[] { _distance, a[2] }, Math.Sqrt(length * length + dz * dz), Math.Atan2(dz, length)));
                _distance += length;
            }

            public void Arc(double[] a, double[] m, double[] b, bool threeD)
            {
                var size = new[] { a, m, b }.SelectMany(p => p.Select(Math.Abs)).Max() + Distance(a, b);
                var tolerance = 1e-9 * Math.Max(size, 1e-300);
                if (!threeD || Math.Abs(m[2] - a[2]) <= tolerance && Math.Abs(b[2] - a[2]) <= tolerance)
                {
                    var arc = Circular(new[] { a[0], a[1] }, new[] { m[0], m[1] }, new[] { b[0], b[1] }, tolerance);
                    if (arc == null) { Line(a, m); Line(m, b); return; }
                    _horizontal.Add(arc);
                    _vertical.Add(Straight(new[] { _distance, a[2] }, arc.Length, 0));
                    _distance += arc.Length;
                    return;
                }
                double dx = b[0] - a[0], dy = b[1] - a[1], length = Math.Sqrt(dx * dx + dy * dy);
                double side = length == 0 ? 0 : ((m[0] - a[0]) * dy - (m[1] - a[1]) * dx) / length;
                if (length == 0 || Math.Abs(side) > tolerance)
                    throw new NotSupportedException("A tilted arc of an indexed poly curve is an ellipse in plan, which alignments do not have; only level arcs and arcs in a vertical plane are supported.");
                var along = ((m[0] - a[0]) * dx + (m[1] - a[1]) * dy) / length;
                if (!(along > 0 && along < length))
                    throw new NotSupportedException("An arc of an indexed poly curve in a vertical plane must run forwards in plan.");
                var vertical = Circular(new[] { _distance, a[2] }, new[] { _distance + along, m[2] }, new[] { _distance + length, b[2] }, tolerance);
                if (vertical == null) { Line(a, m); Line(m, b); return; }
                _horizontal.Add(Straight(new[] { a[0], a[1] }, length, Math.Atan2(dy, dx)));
                _vertical.Add(vertical);
                _distance += length;
            }

            public AlignmentCurve Curve(bool threeD) => new AlignmentCurve(new Polycurve2D(_horizontal), threeD ? new Polycurve2D(_vertical) : null);

            private static CurveSegment2D Straight(double[] origin, double length, double angle) =>
                new CurveSegment2D(new LineCurve(new[] { 0.0, 0 }, 0), 0, length, origin, angle);

            /// <summary>Circular segment from <paramref name="a"/> through <paramref name="m"/> to <paramref name="b"/>; null when they are in a line.</summary>
            private static CurveSegment2D Circular(double[] a, double[] m, double[] b, double tolerance)
            {
                double px = m[0] - a[0], py = m[1] - a[1], qx = b[0] - a[0], qy = b[1] - a[1];
                double cross = px * qy - py * qx, chord = Math.Sqrt(qx * qx + qy * qy);
                if (chord == 0 || Math.Abs(cross) / chord <= tolerance) return null;
                double p2 = px * px + py * py, q2 = qx * qx + qy * qy, d = 2 * cross;
                // Centre relative to a.
                double ux = (qy * p2 - py * q2) / d, uy = (px * q2 - qx * p2) / d, radius = Math.Sqrt(ux * ux + uy * uy);
                bool left = cross > 0;
                double from = Math.Atan2(-uy, -ux), to = Math.Atan2(qy - uy, qx - ux);
                double sweep = left ? Positive(to - from) : Positive(from - to);
                var length = radius * sweep;
                var tangent = from + (left ? Math.PI / 2 : -Math.PI / 2);
                // A clockwise arc runs backwards along the counterclockwise circle.
                return new CurveSegment2D(new CircleCurve(new[] { 0.0, 0 }, 0, radius), 0, left ? length : -length, a, tangent);
            }

            private static double Positive(double angle)
            {
                angle %= 2 * Math.PI;
                return angle <= 0 ? angle + 2 * Math.PI : angle;
            }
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
