using System;
using System.Collections.Generic;
using System.Linq;
using IfcHopper.Core.Geometry;
using IfcHopper.Core.IO;
using IfcHopper.Core.Model;
using Xbim.Common;
using Xbim.Ifc4.Interfaces;
using Xbim.Ifc4x3.GeometricConstraintResource;
using Xbim.Ifc4x3.GeometryResource;
using Xbim.Ifc4x3.Kernel;
using Xbim.Ifc4x3.MeasureResource;
using Xbim.Ifc4x3.ProductExtension;
using Xbim.Ifc4x3.RepresentationResource;
using IfcTransitionCode = Xbim.Ifc4x3.GeometryResource.IfcTransitionCode;

namespace IfcHopper.Core.Backends.Xbim
{
    /// <remarks>
    /// Layouts are written as design parameters and as curves derived from them. As IFC asks, each layout and each curve ends with a segment
    /// of zero length.
    /// </remarks>
    internal sealed partial class XbimEntityBuilder
    {
        /// <summary>Alignments written here, by GlobalId.</summary>
        private readonly Dictionary<string, IfcAlignment> _newAlignments = new Dictionary<string, IfcAlignment>(StringComparer.Ordinal);

        /// <summary>GlobalIds of alignments left out with a warning.</summary>
        private readonly HashSet<string> _omittedAlignments = new HashSet<string>(StringComparer.Ordinal);

        /// <summary>Writes an alignment with its layouts, curves and referents; null, with a warning, when it cannot be written.</summary>
        private IIfcObjectDefinition AddAlignment(ModelObject parent, Alignment source, Frame frame)
        {
            if (_schema != IfcSchema.Ifc4x3)
            {
                Warn($"Alignments are not written: {SchemaName} has none. Write an IFC4X3 file to keep them.");
                if (source.Source != null && source.LayoutsEdited)
                    Warn($"Objects placed along the edited alignment '{source.Name}' are written at their position before the edit. Write an IFC4X3 file first, then read and convert that.");
                return Omit();
            }
            var problem = parent is Alignment ? "child alignments cannot be written yet." : Unwritable(source);
            if (problem != null)
            {
                Warn($"Alignment '{source.Name}' is not written: {problem}");
                return Omit();
            }

            var world = source.Placement ?? Placement.World;
            var entity = _ifc.Instances.New<IfcAlignment>(a => SetRoot(a, source));
            _newAlignments[entity.GlobalId] = entity;
            entity.ObjectPlacement = (IfcObjectPlacement)NewLocalPlacement(frame, world);
            SetPredefinedType(entity, source, Alignment.IfcClass);

            CheckCurve(entity, source, AddLayouts(entity, source));
            AddReferents(entity, source.Referents);
            AddPropertySets(source, entity);
            Classify(entity, source.Classifications);
            AddChildren(source, entity, new Frame(entity.ObjectPlacement, world));
            return entity;

            IIfcObjectDefinition Omit()
            {
                foreach (var omitted in new[] { source }.Concat(source.Alignments))
                    if (omitted.GlobalId != null) _omittedAlignments.Add(omitted.GlobalId);
                return null;
            }
        }

        /// <summary>Why an alignment cannot be written, or null.</summary>
        private static string Unwritable(Alignment source)
        {
            if (source.Horizontal == null || source.Horizontal.Segments.Count == 0) return "it has no horizontal layout.";
            if (source.Cant?.Segments.Count > 0 && !(source.Vertical?.Segments.Count > 0)) return "it has cant but no vertical layout.";
            var unsupported = Unsupported(source.Horizontal, HorizontalLayout.CreatableTypes)
                .Concat(Unsupported(source.Vertical, VerticalLayout.CreatableTypes)).Concat(Unsupported(source.Cant, CantLayout.CreatableTypes)).ToList();
            if (unsupported.Count > 0) return $"segments of type {string.Join(", ", unsupported)} can only be read.";
            var evaluation = AlignmentEvaluation.OfLayouts(source.Horizontal, source.Vertical, source.Cant, Placement.World);
            return evaluation.Path == null ? string.Join(" ", evaluation.Warnings) : null;
        }

        internal static IEnumerable<string> Unsupported(AlignmentLayout layout, IReadOnlyList<string> creatable) =>
            layout == null ? Enumerable.Empty<string>() : layout.AllSegments.Select(s => s.Type).Except(creatable).Select(t => $"{t} ({layout.Kind.ToLowerInvariant()})");

        /// <summary>Writes the layouts and the representation of the alignment; returns its line.</summary>
        private IfcCurve AddLayouts(IfcAlignment entity, Alignment source)
        {
            // Layouts and segments have the coordinate system of the alignment.
            var placement = _ifc.Instances.New<IfcLocalPlacement>(p =>
            {
                p.PlacementRelTo = entity.ObjectPlacement;
                p.RelativePlacement = (IfcAxis2Placement3D)NewAxis(Placement.World);
            });

            var horizontal = NewLayout<IfcAlignmentHorizontal>(entity, placement);
            var layouts = new List<IfcObjectDefinition> { horizontal };
            var plan = NewCurve<IfcCompositeCurve>();
            WriteSegments(horizontal, plan, source.Horizontal);
            IfcCurve line = plan;

            if (source.Vertical?.Segments.Count > 0)
            {
                var vertical = NewLayout<IfcAlignmentVertical>(entity, placement);
                layouts.Add(vertical);
                var gradient = NewCurve<IfcGradientCurve>(c => c.BaseCurve = plan);
                WriteSegments(vertical, gradient, source.Vertical);
                line = gradient;

                if (source.Cant?.Segments.Count > 0)
                {
                    var cant = NewLayout<IfcAlignmentCant>(entity, placement);
                    layouts.Add(cant);
                    var reference = NewCurve<IfcSegmentedReferenceCurve>(c => c.BaseCurve = gradient);
                    WriteSegments(cant, reference, source.Cant);
                    line = reference;
                }
            }
            Nest(entity, layouts, "layouts");

            entity.Representation = _ifc.Instances.New<IfcProductDefinitionShape>(s =>
            {
                s.Representations.Add(NewCurveRepresentation("Axis", line == plan ? "Curve2D" : "Curve3D", line));
                if (line != plan) s.Representations.Add(NewCurveRepresentation("FootPrint", "Curve2D", plan));
            });
            return line;
        }

        private static readonly IfcLogical Unknown = new IfcLogical((bool?)null);

        /// <summary>A layout without segments; the caller nests it in the alignment. Its id is derived from its kind, e.g. "horizontal".</summary>
        internal T NewLayout<T>(IfcAlignment alignment, IfcObjectPlacement placement) where T : IfcLinearElement =>
            _ifc.Instances.New<T>(l =>
            {
                SetRelation(l, alignment, typeof(T).Name.Substring(Alignment.IfcClass.Length).ToLowerInvariant());
                l.ObjectPlacement = placement;
            });

        internal T NewCurve<T>(Action<T> init = null) where T : IfcCompositeCurve =>
            _ifc.Instances.New<T>(c =>
            {
                c.SelfIntersect = Unknown;
                init?.Invoke(c);
            });

        /// <summary>Writes the segments of a layout and of its curve; both must have none.</summary>
        internal void WriteSegments(IfcLinearElement layout, IfcCompositeCurve curve, AlignmentLayout source)
        {
            switch (source)
            {
                case HorizontalLayout horizontal:
                    AddSegments(layout, NewParameters(horizontal),
                        NewSegments(horizontal.Segments.Select(s => LayoutCurves.Horizontal(s, null)).ToList(), i => Parent(horizontal.Segments[i])), curve);
                    break;
                case VerticalLayout vertical:
                    var profile = vertical.Segments.Select(LayoutCurves.Vertical).ToList();
                    AddSegments(layout, NewParameters(vertical), NewSegments(profile, i => Parent(vertical.Segments[i], profile[i])), curve);
                    break;
                case CantLayout cant:
                    ((IfcAlignmentCant)layout).RailHeadDistance = cant.RailHeadDistance * _fromMetres;
                    AddSegments(layout, NewParameters(cant), NewSegments(cant), curve);
                    break;
            }
        }

        /// <summary>Nests a segment for each design parameter and curve in the layout, and adds the curves to the curve of the layout.</summary>
        private void AddSegments(IfcLinearElement layout, IReadOnlyList<IfcAlignmentParameterSegment> parameters, IReadOnlyList<IfcCurveSegment> curves, IfcCompositeCurve curve)
        {
            var placement = layout.ObjectPlacement;
            Nest(layout, parameters.Select((p, i) => (IfcObjectDefinition)_ifc.Instances.New<IfcAlignmentSegment>(s =>
            {
                SetRelation(s, layout, "segment/" + i);
                s.ObjectPlacement = placement;
                s.DesignParameters = p;
                s.Representation = _ifc.Instances.New<IfcProductDefinitionShape>(r => r.Representations.Add(NewCurveRepresentation("Axis", "Segment", curves[i])));
            })).ToList(), "segments");
            curve.Segments.AddRange(curves);
        }

        internal IfcShapeRepresentation NewCurveRepresentation(string identifier, string type, IfcRepresentationItem item) =>
            _ifc.Instances.New<IfcShapeRepresentation>(r =>
            {
                r.ContextOfItems = (IfcRepresentationContext)SubContext("Axis");
                r.RepresentationIdentifier = identifier;
                r.RepresentationType = type;
                r.Items.Add(item);
            });

        internal void Nest(IfcObjectDefinition parent, IReadOnlyCollection<IfcObjectDefinition> children, string kind) =>
            _ifc.Instances.New<IfcRelNests>(r =>
            {
                SetRelation(r, parent, kind);
                r.RelatingObject = parent;
                r.RelatedObjects.AddRange(children);
            });

        private List<IfcAlignmentParameterSegment> NewParameters(HorizontalLayout layout)
        {
            IfcAlignmentParameterSegment New(string type, double[] point, double direction, double length, double startRadius, double endRadius) =>
                _ifc.Instances.New<IfcAlignmentHorizontalSegment>(p =>
                {
                    p.StartPoint = (IfcCartesianPoint)NewPoint(point.Select(v => v * _fromMetres));
                    p.StartDirection = Math.IEEERemainder(direction, 2 * Math.PI) / _units.Angle.ToSi;
                    p.StartRadiusOfCurvature = startRadius * _fromMetres;
                    p.EndRadiusOfCurvature = endRadius * _fromMetres;
                    p.SegmentLength = length * _fromMetres;
                    SetEnum(p, "PredefinedType", type);
                });
            var last = layout.Segments[layout.Segments.Count - 1];
            var end = LayoutCurves.Horizontal(last, null).At(last.Length);
            return layout.Segments.Select(s => New(s.Type, new[] { s.StartX, s.StartY }, s.StartDirection, s.Length, s.StartRadius, s.EndRadius))
                .Append(New("LINE", end.Point, end.Angle, 0, 0, 0)).ToList();
        }

        private List<IfcAlignmentParameterSegment> NewParameters(VerticalLayout layout)
        {
            IfcAlignmentParameterSegment New(string type, double distance, double length, double height, double start, double end, double? radius) =>
                _ifc.Instances.New<IfcAlignmentVerticalSegment>(p =>
                {
                    p.StartDistAlong = distance * _fromMetres;
                    p.HorizontalLength = length * _fromMetres;
                    p.StartHeight = height * _fromMetres;
                    p.StartGradient = start;
                    p.EndGradient = end;
                    if (radius.HasValue) p.RadiusOfCurvature = radius.Value * _fromMetres;
                    SetEnum(p, "PredefinedType", type);
                });
            var last = layout.Segments[layout.Segments.Count - 1];
            var curve = LayoutCurves.Vertical(last);
            var (point, angle) = curve.At(curve.Length);
            return layout.Segments.Select(s => New(s.Type, s.StartDistance, s.Length, s.StartHeight, s.StartGradient, s.EndGradient, s.Radius))
                .Append(New("CONSTANTGRADIENT", last.StartDistance + last.Length, 0, point[1], Math.Tan(angle), Math.Tan(angle), null)).ToList();
        }

        private List<IfcAlignmentParameterSegment> NewParameters(CantLayout layout)
        {
            IfcAlignmentParameterSegment New(string type, double distance, double length, double startLeft, double endLeft, double startRight, double endRight) =>
                _ifc.Instances.New<IfcAlignmentCantSegment>(p =>
                {
                    p.StartDistAlong = distance * _fromMetres;
                    p.HorizontalLength = length * _fromMetres;
                    p.StartCantLeft = startLeft * _fromMetres;
                    p.EndCantLeft = endLeft * _fromMetres;
                    p.StartCantRight = startRight * _fromMetres;
                    p.EndCantRight = endRight * _fromMetres;
                    SetEnum(p, "PredefinedType", type);
                });
            var last = layout.Segments[layout.Segments.Count - 1];
            return layout.Segments.Select(s => New(s.Type, s.StartDistance, s.Length, s.StartLeft, s.EndLeft, s.StartRight, s.EndRight))
                .Append(New("CONSTANTCANT", last.StartDistance + last.Length, 0, last.EndLeft, last.EndLeft, last.EndRight, last.EndRight)).ToList();
        }

        /// <summary>Curve segments of a horizontal or vertical layout, placed at their start point and direction, with the closing segment.</summary>
        private List<IfcCurveSegment> NewSegments(IReadOnlyList<CurveSegment2D> curves, Func<int, (IfcCurve Curve, double Start, double Length)> parent)
        {
            IfcCurveSegment New((double[] Point, double Angle) start, (IfcCurve, double, double) trimmed, IfcTransitionCode transition) =>
                NewSegment(_ifc.Instances.New<IfcAxis2Placement2D>(a =>
                {
                    a.Location = (IfcCartesianPoint)NewPoint(start.Point.Select(v => v * _fromMetres));
                    a.RefDirection = (IfcDirection)NewDirection(new[] { Math.Cos(start.Angle), Math.Sin(start.Angle) });
                }), trimmed, transition);

            var ends = curves.Select(c => c.At(c.Length)).ToList();
            var result = new List<IfcCurveSegment>();
            for (int i = 0; i < curves.Count; i++)
            {
                var last = i == curves.Count - 1;
                result.Add(New(curves[i].At(0), parent(i), Join(ends[i], curves[i].CurvatureAt(curves[i].Length),
                    last ? ends[i] : curves[i + 1].At(0), last ? 0 : curves[i + 1].CurvatureAt(0))));
            }
            result.Add(New(ends[curves.Count - 1], NewLine(0), IfcTransitionCode.DISCONTINUOUS));
            return result;
        }

        /// <summary>How a segment continues in the next one, in metres and radians.</summary>
        private static IfcTransitionCode Join((double[] Point, double Angle) end, double endCurvature, (double[] Point, double Angle) next, double nextCurvature)
        {
            const double position = 1e-5, direction = 1e-6, curvature = 1e-7;
            if (Math.Abs(end.Point[0] - next.Point[0]) > position || Math.Abs(end.Point[1] - next.Point[1]) > position) return IfcTransitionCode.DISCONTINUOUS;
            if (Math.Abs(Math.IEEERemainder(end.Angle - next.Angle, 2 * Math.PI)) > direction) return IfcTransitionCode.CONTINUOUS;
            return Math.Abs(endCurvature - nextCurvature) > curvature ? IfcTransitionCode.CONTSAMEGRADIENT : IfcTransitionCode.CONTSAMEGRADIENTSAMECURVATURE;
        }

        /// <summary>
        /// Curve segments of a cant layout: placed at (distance along, height of the track centre) with the tilted up direction as Axis. Between them
        /// both change in proportion to the curvature of the parent curve.
        /// </summary>
        /// <remarks>
        /// IFC does not say how curvature gives a height. The height written here is curvature · length², which holds in every length unit and is what
        /// IfcOpenShell reads; some older files use curvature · length.
        /// </remarks>
        private List<IfcCurveSegment> NewSegments(CantLayout layout)
        {
            IfcCurveSegment New(double distance, double left, double right, (IfcCurve, double, double) trimmed, IfcTransitionCode transition)
            {
                var sine = (right - left) / layout.RailHeadDistance;
                return NewSegment(_ifc.Instances.New<IfcAxis2Placement3D>(a =>
                {
                    a.Location = (IfcCartesianPoint)NewPoint(new[] { distance * _fromMetres, (left + right) / 2 * _fromMetres, 0 });
                    a.Axis = (IfcDirection)NewDirection(new[] { 0, sine, Math.Sqrt(1 - sine * sine) });
                    a.RefDirection = (IfcDirection)NewDirection(new[] { 1.0, 0, 0 });
                }), trimmed, transition);
            }

            var result = layout.Segments.Select(s =>
            {
                double start = s.StartLeft + s.StartRight, end = s.EndLeft + s.EndRight;
                // Rails that move in opposite directions leave the centre where it is: use the cant instead.
                if (Math.Abs(end - start) < 1e-12)
                {
                    start = s.StartRight - s.StartLeft;
                    end = s.EndRight - s.EndLeft;
                }
                var parent = Math.Abs(end - start) < 1e-12 ? NewLine(s.Length * _fromMetres)
                    : Transition(s.Type, s.Length * _fromMetres, start / 2 / (s.Length * s.Length * _fromMetres), end / 2 / (s.Length * s.Length * _fromMetres));
                return New(s.StartDistance, s.StartLeft, s.StartRight, parent, IfcTransitionCode.CONTINUOUS);
            }).ToList();
            var last = layout.Segments[layout.Segments.Count - 1];
            result.Add(New(last.StartDistance + last.Length, last.EndLeft, last.EndRight, NewLine(0), IfcTransitionCode.DISCONTINUOUS));
            return result;
        }

        private IfcCurveSegment NewSegment(IfcPlacement placement, (IfcCurve Curve, double Start, double Length) trimmed, IfcTransitionCode transition) =>
            _ifc.Instances.New<IfcCurveSegment>(s =>
            {
                s.Transition = transition;
                s.Placement = placement;
                s.SegmentStart = new IfcLengthMeasure(trimmed.Start);
                s.SegmentLength = new IfcLengthMeasure(trimmed.Length);
                s.ParentCurve = trimmed.Curve;
            });

        // The parent curves below are in file units: start and length are distances on the curve, the length negative for right turns on a circle.

        private (IfcCurve Curve, double Start, double Length) Parent(HorizontalSegment segment)
        {
            double Curvature(double radius) => radius == 0 ? 0 : 1 / (radius * _fromMetres);
            double length = segment.Length * _fromMetres, start = Curvature(segment.StartRadius), end = Curvature(segment.EndRadius);
            return segment.Type == "LINE" ? NewLine(length)
                : segment.Type == "CIRCULARARC" || start == end ? NewArc(start, length)
                : Transition(segment.Type, length, start, end);
        }

        private (IfcCurve Curve, double Start, double Length) Parent(VerticalSegment segment, CurveSegment2D curve)
        {
            var length = curve.Length * _fromMetres;
            switch (curve.Shape)
            {
                case SegmentShape.Straight: return NewLine(length);
                case SegmentShape.Circular:
                    {
                        // The same part of the circle as the segment: other software does not turn the parent curves of heights into the gradient.
                        double radius = _fromMetres / curve.CurvatureAt(0), angle = Math.Atan(segment.StartGradient);
                        var circle = _ifc.Instances.New<IfcCircle>(c =>
                        {
                            c.Position = NewPosition(-radius * Math.Sin(angle), radius * Math.Cos(angle));
                            c.Radius = Math.Abs(radius);
                        });
                        return radius > 0 ? (circle, radius * (angle + 1.5 * Math.PI), length) : (circle, -radius * (angle + Math.PI / 2), -length);
                    }
                default:
                    return (NewPolynomial(0, segment.StartGradient, (segment.EndGradient - segment.StartGradient) / (2 * segment.Length * _fromMetres)), 0, length);
            }
        }

        private (IfcCurve Curve, double Start, double Length) NewLine(double length) =>
            (_ifc.Instances.New<IfcLine>(l =>
            {
                l.Pnt = (IfcCartesianPoint)NewPoint(new[] { 0.0, 0 });
                l.Dir = _ifc.Instances.New<IfcVector>(v =>
                {
                    v.Orientation = (IfcDirection)NewDirection(new[] { 1.0, 0 });
                    v.Magnitude = 1;
                });
            }), 0, length);

        private (IfcCurve Curve, double Start, double Length) NewArc(double curvature, double length)
        {
            if (curvature == 0) return NewLine(length);
            return (_ifc.Instances.New<IfcCircle>(c =>
            {
                c.Position = Origin2D();
                c.Radius = Math.Abs(1 / curvature);
            }), 0, curvature > 0 ? length : -length);
        }

        private IfcAxis2Placement2D Origin2D() => NewPosition(0, 0);

        private IfcAxis2Placement2D NewPosition(double x, double y) =>
            _ifc.Instances.New<IfcAxis2Placement2D>(a =>
            {
                a.Location = (IfcCartesianPoint)NewPoint(new[] { x, y });
                a.RefDirection = (IfcDirection)NewDirection(new[] { 1.0, 0 });
            });

        /// <summary>y as a polynomial of x.</summary>
        private IfcCurve NewPolynomial(params double[] coefficients) =>
            _ifc.Instances.New<IfcPolynomialCurve>(c =>
            {
                c.Position = Origin2D();
                c.CoefficientsX.AddRange(new[] { 0.0, 1 }.Select(v => new IfcReal(v)));
                c.CoefficientsY.AddRange(coefficients.Select(v => new IfcReal(v)));
            });

        /// <summary>
        /// Parent curve whose curvature changes from <paramref name="start"/> to <paramref name="end"/> over a length. The terms are the coefficients of
        /// the curvature formula of each type in IfcAlignmentHorizontalSegmentTypeEnum, expressed as the lengths that IFC stores.
        /// </summary>
        private (IfcCurve Curve, double Start, double Length) Transition(string type, double length, double start, double end)
        {
            var change = end - start;
            IfcLengthMeasure? Inverse(double curvature) => Math.Abs(curvature) < 1e-12 * Math.Abs(change) ? (IfcLengthMeasure?)null : new IfcLengthMeasure(1 / curvature);
            // A term A gives the curvature coefficient sign(A) / |A|^(order + 1).
            double Term(double coefficient, int order) => Math.Sign(coefficient) * Math.Pow(Math.Abs(coefficient), -1.0 / (order + 1));
            switch (type)
            {
                case "CLOTHOID":
                case "LINEARTRANSITION":
                    // The part of a clothoid from where it has the start curvature.
                    return (_ifc.Instances.New<IfcClothoid>(c =>
                    {
                        c.Position = Origin2D();
                        c.ClothoidConstant = Term(change / length, 1);
                    }), start * length / change, length);
                case "CUBIC":
                    return (NewPolynomial(0, 0, 0, change / (6 * length)), start * length / change, length);
                case "BLOSSCURVE":
                    return (_ifc.Instances.New<IfcThirdOrderPolynomialSpiral>(c =>
                    {
                        c.Position = Origin2D();
                        c.ConstantTerm = Inverse(start);
                        c.QuadraticTerm = Term(3 * change / (length * length), 2);
                        c.CubicTerm = Term(-2 * change / (length * length * length), 3);
                    }), 0, length);
                case "COSINECURVE":
                    return (_ifc.Instances.New<IfcCosineSpiral>(c =>
                    {
                        c.Position = Origin2D();
                        c.CosineTerm = -2 / change;
                        c.ConstantTerm = Inverse(start + change / 2);
                    }), 0, length);
                case "SINECURVE":
                    return (_ifc.Instances.New<IfcSineSpiral>(c =>
                    {
                        c.Position = Origin2D();
                        c.SineTerm = -2 * Math.PI / change;
                        c.LinearTerm = Term(change / length, 1);
                        c.ConstantTerm = Inverse(start);
                    }), 0, length);
                default:
                    throw new NotSupportedException($"Segments of type {type} cannot be written.");
            }
        }

        /// <summary>Warns when the written curve differs from the layouts, e.g. because layouts read from another file have gaps or jumps.</summary>
        internal void CheckCurve(IfcAlignment entity, Alignment source, IfcCurve curve)
        {
            var written = new AlignmentPath(_curves.Curve(curve), 1 / _fromMetres, Placement.World);
            var layouts = new AlignmentPath(LayoutCurves.Build(source.Horizontal, source.Vertical, source.Cant), 1, Placement.World);
            var (deviation, distance) = XbimAlignmentReader.Deviation(written, layouts, source.Horizontal, source.Cant);
            if (deviation > XbimAlignmentReader.DeviationTolerance)
                Warn(FormattableString.Invariant($"The curve written for alignment '{entity.Name}' deviates from its layouts by up to {deviation:0.###} m (at {distance:0.###} m along)."));
        }

        private void AddReferents(IfcAlignment alignment, IReadOnlyCollection<Referent> referents)
        {
            if (referents.Count == 0) return;
            Nest(alignment, referents.Select((source, i) => (IfcObjectDefinition)NewReferent(alignment, source, i)).ToList(), "referents");
        }

        /// <param name="index">Position among the new referents of the alignment, for the id of a referent without one.</param>
        internal IfcReferent NewReferent(IfcAlignment alignment, Referent source, int index)
        {
            var entity = _ifc.Instances.New<IfcReferent>(r =>
            {
                if (source.GlobalId != null)
                {
                    SetRoot(r, source);
                    return;
                }
                // An id derived from the alignment, like those of the layouts.
                SetRelation(r, alignment, "referent/" + index);
                r.Name = source.Name;
                if (source.Description != null) r.Description = source.Description;
            });
            SetPredefinedType(entity, source, Referent.IfcClass);
            entity.ObjectPlacement = NewReferentPlacement(alignment, source);
            AddPropertySets(source, entity);
            Classify(entity, source.Classifications);
            return entity;
        }

        internal IfcObjectPlacement NewReferentPlacement(IfcAlignment alignment, Referent source)
        {
            var linear = source.Placement?.Linear;
            if (linear != null)
                return NewPlacementAlong(alignment, XbimAlignmentReader.BasisCurve(alignment, linear.FollowsCant),
                    linear.DistanceAlong, linear.OffsetLateral, linear.OffsetVertical, linear.Axes);
            if (source.DistanceAlong.HasValue)
                return NewPlacementAlong(alignment, XbimAlignmentReader.BasisCurve(alignment, false), source.DistanceAlong.Value);
            return source.Placement == null ? null : (IfcObjectPlacement)NewLocalPlacement(Frame.Root, source.Placement);
        }
    }
}
