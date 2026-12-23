using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using IfcHopper.Core.Model;
using Xbim.Ifc4.Interfaces;
using static IfcHopper.Core.Geometry.Vector3;

namespace IfcHopper.Core.Backends.Xbim
{
    internal partial class XbimGeometryReader
    {
        /// <summary>StartParam or EndParam of a sweep: a parameter of the directrix, or (IFC 4.3 IfcLengthMeasure) a length along it.</summary>
        internal readonly struct CurveMeasure
        {
            public CurveMeasure(double value, bool isLength)
            {
                Value = value;
                IsLength = isLength;
            }

            public double Value { get; }

            /// <summary>Whether <see cref="Value"/> is a length along the curve (file units) rather than a curve parameter.</summary>
            public bool IsLength { get; }
        }

        /// <summary>
        /// One piece of a directrix: a line, an arc or a B-spline, with its parameter range as ISO 10303-42 parameterises it (see
        /// <see cref="ParameterRange"/>) and its length. Within a line, a polyline edge or an arc, the parameter is linear in the position
        /// along the piece (in the angle, for an arc).
        /// </summary>
        private sealed class Piece
        {
            public Piece(CurveSegment segment, double range)
            {
                Segment = segment;
                Range = range;
                Length = LengthOf(segment);
            }

            public CurveSegment Segment { get; }
            public double Range { get; }
            public double Length { get; }

            /// <summary>The part of the piece from fraction <paramref name="from"/> to <paramref name="to"/> of its parameter range.</summary>
            /// <exception cref="NotSupportedException">The part starts or ends inside a B-spline.</exception>
            public CurveSegment Part(double from, double to)
            {
                if (from <= 0 && to >= 1) return Segment;
                switch (Segment)
                {
                    case PolylineSegment line:
                        {
                            var points = line.Vertices;
                            return new PolylineSegment(new[] { Lerp(points[0], points[points.Count - 1], from), Lerp(points[0], points[points.Count - 1], to) });
                        }
                    case ArcSegment arc:
                        return new ArcSegment(arc.Position, arc.SemiAxis1, arc.SemiAxis2, arc.StartAngle + from * arc.Sweep, (to - from) * arc.Sweep);
                    default:
                        throw new NotSupportedException("StartParam or EndParam inside a B-spline");
                }
            }

            /// <summary>The fraction of the piece's parameter range at a length along it.</summary>
            /// <exception cref="NotSupportedException">The piece is an arc of an ellipse or a B-spline, whose parameter is not linear in length.</exception>
            public double FractionAtLength(double length)
            {
                if (Length <= 0) return 0;
                if (Segment is PolylineSegment || Segment is ArcSegment arc && Math.Abs(arc.SemiAxis1 - arc.SemiAxis2) <= 1e-12 * arc.SemiAxis1)
                    return length / Length;
                if (length <= 0) return 0;
                if (length >= Length) return 1;
                throw new NotSupportedException("StartParam or EndParam as a length inside an ellipse or a B-spline");
            }

            private static double LengthOf(CurveSegment segment)
            {
                switch (segment)
                {
                    case PolylineSegment line: return Distance(line.StartPoint, line.EndPoint);
                    case ArcSegment arc when Math.Abs(arc.SemiAxis1 - arc.SemiAxis2) <= 1e-12 * arc.SemiAxis1: return arc.SemiAxis1 * Math.Abs(arc.Sweep);
                    default:
                        {
                            var points = segment.Points();
                            double sum = 0;
                            for (int i = 1; i < points.Count; i++) sum += Distance(points[i - 1], points[i]);
                            return sum;
                        }
                }
            }

            private static double[] Lerp(double[] a, double[] b, double f) => new[] { a[0] + f * (b[0] - a[0]), a[1] + f * (b[1] - a[1]), a[2] + f * (b[2] - a[2]) };
        }

        /// <summary>
        /// The directrix in file units from StartParam to EndParam: the whole curve when they are not given or span it, else the part between
        /// them, cut at a parameter (or, for IFC 4.3 lengths, at a length) along the curve.
        /// </summary>
        /// <exception cref="NotSupportedException">The curve's parameter range is not known here (e.g. an indexed poly curve), or a cut falls inside a B-spline.</exception>
        /// <exception cref="InvalidDataException">StartParam is not before EndParam, or one lies outside the curve.</exception>
        private CompositeCurve TrimmedDirectrix(IIfcCurve curve, (CurveMeasure? Start, CurveMeasure? End) parameters)
        {
            if (curve == null) throw new InvalidDataException("A sweep has no directrix.");
            var (start, end) = parameters;
            if (start == null && end == null) return ClosedCurve(curve);

            var pieces = Pieces(curve) ?? throw new NotSupportedException($"StartParam and EndParam on an {curve.ExpressType.Name}");
            var range = pieces.Sum(p => p.Range);
            // IFC defines no parameterisation of an IfcIndexedPolyCurve (IFC 4.3 documentation), so only lengths along one are read.
            if (double.IsNaN(range) && (start?.IsLength == false || end?.IsLength == false))
                throw new NotSupportedException("StartParam and EndParam as parameters of an IfcIndexedPolyCurve, which IFC does not parameterise");
            var length = pieces.Sum(p => p.Length);
            double Total(CurveMeasure measure) => measure.IsLength ? length : range;
            bool Near(double a, double b, double scale) => Math.Abs(a - b) <= 1e-6 * (1 + Math.Abs(scale));
            var from = start?.Value ?? 0;
            var whole = (start == null || Near(start.Value.Value, 0, Total(start.Value))) && (end == null || Near(end.Value.Value, Total(end.Value), Total(end.Value)));
            if (whole) return ClosedCurve(curve);

            // A position along the curve: the piece it falls in and the fraction of that piece's parameter range.
            (int Piece, double Fraction) Locate(CurveMeasure measure)
            {
                var total = Total(measure);
                var value = measure.Value;
                if (value < -1e-6 * (1 + total) || value > total + 1e-6 * (1 + total))
                    throw new InvalidDataException($"StartParam or EndParam {value} lies outside the directrix (0 to {total}).");
                value = Math.Max(0, Math.Min(total, value));
                for (int i = 0; i < pieces.Count; i++)
                {
                    var size = measure.IsLength ? pieces[i].Length : pieces[i].Range;
                    if (value <= size || i == pieces.Count - 1)
                        return (i, measure.IsLength ? pieces[i].FractionAtLength(value) : size <= 0 ? 0 : Math.Min(1, value / size));
                    value -= size;
                }
                return (pieces.Count - 1, 1);
            }

            var a = start == null ? (0, 0.0) : Locate(start.Value);
            var b = end == null ? (pieces.Count - 1, 1.0) : Locate(end.Value);
            if (a.Item1 > b.Item1 || a.Item1 == b.Item1 && a.Item2 >= b.Item2)
                throw new InvalidDataException("StartParam must lie before EndParam along the directrix.");

            var segments = new List<CurveSegment>();
            for (int i = a.Item1; i <= b.Item1; i++)
            {
                var f0 = i == a.Item1 ? a.Item2 : 0;
                var f1 = i == b.Item1 ? b.Item2 : 1;
                if (f1 - f0 <= 1e-12 && segments.Count > 0) continue;
                segments.Add(pieces[i].Part(f0, f1));
            }
            return new CompositeCurve(segments);
        }

        /// <summary>
        /// The pieces of a curve in its own sense, with their parameter ranges; null when the curve is not supported here. A polyline gives
        /// one piece per edge. Pieces of an IfcIndexedPolyCurve have a NaN range: IFC does not define its parameterisation, so only lengths
        /// along it can be located.
        /// </summary>
        private List<Piece> Pieces(IIfcCurve curve)
        {
            var toRadians = curve.Model.ModelFactors.AngleToRadiansConversionFactor;
            switch (curve)
            {
                case IIfcPolyline polyline:
                    {
                        var points = polyline.Points.Select(Point).ToList();
                        return Enumerable.Range(1, points.Count - 1).Select(i => new Piece(new PolylineSegment(new[] { points[i - 1], points[i] }), 1)).ToList();
                    }
                case IIfcConic _:
                    {
                        var whole = ClosedCurve(curve).Segments[0];
                        return new List<Piece> { new Piece(whole, 2 * Math.PI / toRadians) };
                    }
                case IIfcIndexedPolyCurve indexed:
                    {
                        var pieces = new List<Piece>();
                        foreach (var segment in IndexedPolyCurve(indexed))
                        {
                            if (!(segment is PolylineSegment line))
                            {
                                pieces.Add(new Piece(segment, double.NaN));
                                continue;
                            }
                            var points = line.Vertices;
                            for (int i = 1; i < points.Count; i++) pieces.Add(new Piece(new PolylineSegment(new[] { points[i - 1], points[i] }), double.NaN));
                        }
                        return pieces;
                    }
                case IIfcBSplineCurveWithKnots spline:
                    {
                        var nurbs = (NurbsSegment)BSpline(spline);
                        return new List<Piece> { new Piece(nurbs, nurbs.EndParameter - nurbs.StartParameter) };
                    }
                case IIfcTrimmedCurve trimmed:
                    {
                        var range = ParameterRange(trimmed);
                        return range == null ? null : new List<Piece> { new Piece(TrimmedCurve(trimmed), range.Value) };
                    }
                case IIfcCompositeCurve composite:
                    {
                        var pieces = new List<Piece>();
                        foreach (var segment in composite.Segments)
                        {
                            if (!(segment is IIfcCompositeCurveSegment part)) return null;
                            var parts = Pieces(part.ParentCurve);
                            if (parts == null) return null;
                            if (!part.SameSense)
                            {
                                parts.Reverse();
                                parts = parts.Select(p => new Piece(p.Segment.Reversed(), p.Range)).ToList();
                            }
                            pieces.AddRange(parts);
                        }
                        return pieces;
                    }
                default:
                    return null;
            }
        }
    }
}
