using System;
using System.Collections.Generic;
using System.Linq;
using IfcHopper.Core.Geometry;
using IfcHopper.Core.IO;
using IfcHopper.Core.Model;
using Xbim.Ifc4.Interfaces;
using Xbim.Ifc4.MeasureResource;
using static IfcHopper.Core.Geometry.Vector3;

namespace IfcHopper.Core.Backends.Xbim
{
    /// <summary>
    /// Writes sweeps along a directrix (fixed reference and surface curve sweeps) and swept disks (step 6 of the 1.2 design,
    /// docs/PARAMETRIC_GEOMETRY.md), relative to the element placement, lengths in the file's length unit.
    /// </summary>
    /// <remarks>
    /// The whole directrix is swept: StartParam and EndParam are left out (IFC4 and later allow that for bounded curves,
    /// DirectrixBounded); IFC2X3 requires them, so there they span the whole parameter range of the written curve (ISO 10303-42 as IFC2X3
    /// quotes it: a polyline one unit per segment, a trimmed circle its angle, a composite curve the ranges of its segments in turn).
    /// Downgrades, each with a warning: uncapped sweeps are faceted (IFC has no such surfaces); in IFC2X3 a fixed reference sweep is a
    /// surface curve sweep on the plane of its directrix when that gives the same solid, else faceted; a surface curve sweep on a surface
    /// other than a plane is faceted; a polygonal swept disk is a swept disk along its rounded polyline.
    /// </remarks>
    internal sealed partial class XbimEntityBuilder
    {
        /// <summary>A sweep along a directrix as an IFC solid, or null when it is to be faceted (with a warning).</summary>
        private IIfcRepresentationItem NewDirectrixSweep(DirectrixSweptAreaSolid solid)
        {
            if (!solid.Capped)
            {
                Warn("Uncapped sweeps along a curve are written as open faceted meshes: IFC has no such surfaces.");
                return null;
            }
            ElementarySurface surface;
            switch (solid)
            {
                case FixedReferenceSweptAreaSolid fixedReference when _schema != IfcSchema.Ifc2x3:
                    return New<IIfcFixedReferenceSweptAreaSolid>(s =>
                    {
                        s.SweptArea = NewProfile(solid.SweptArea);
                        s.Position = NewAxis(solid.Position);
                        s.Directrix = NewDirectrix(solid.Directrix, out _);
                        s.FixedReference = NewDirection(fixedReference.FixedReference);
                    });
                case FixedReferenceSweptAreaSolid fixedReference:
                    surface = PlaneOf(fixedReference);
                    if (surface == null)
                    {
                        Warn("Fixed reference sweeps are written faceted in IFC2X3, which has none, unless the directrix lies in a plane across the reference.");
                        return null;
                    }
                    Warn("Fixed reference sweeps are written in IFC2X3, which has none, as surface curve sweeps on the plane of their directrix: the same solid.");
                    break;
                case SurfaceCurveSweptAreaSolid onSurface:
                    surface = onSurface.ReferenceSurface;
                    if (_schema == IfcSchema.Ifc2x3 && surface.Kind != ElementarySurfaceKind.Plane)
                    {
                        Warn("Surface curve sweeps on surfaces other than planes are written faceted in IFC2X3, which has no other elementary surfaces.");
                        return null;
                    }
                    break;
                default:
                    return null;
            }
            return New<IIfcSurfaceCurveSweptAreaSolid>(s =>
            {
                s.SweptArea = NewProfile(solid.SweptArea);
                s.Position = NewAxis(solid.Position);
                s.Directrix = NewDirectrix(solid.Directrix, out var range);
                s.ReferenceSurface = NewBrepSurface(surface);
                if (_schema == IfcSchema.Ifc2x3)
                {
                    s.StartParam = new IfcParameterValue(0);
                    s.EndParam = new IfcParameterValue(range);
                }
            });
        }

        /// <summary>
        /// The plane a fixed reference sweep can be written on as a surface curve sweep: the plane of the directrix, whose normal is the
        /// profile's X axis all along (the reference across a planar directrix, or any reference along a straight one); null when there is none.
        /// </summary>
        private static ElementarySurface PlaneOf(FixedReferenceSweptAreaSolid solid)
        {
            var frames = solid.Frames().ToList();
            var normal = frames[0].XAxis;
            var origin = frames[0].Point;
            var size = frames.Max(f => Math.Max(Math.Abs(f.Point[0] - origin[0]), Math.Max(Math.Abs(f.Point[1] - origin[1]), Math.Abs(f.Point[2] - origin[2]))));
            if (frames.Any(f => Math.Abs(Dot(Subtract(f.Point, origin), normal)) > 1e-9 * (1 + size) || Dot(f.XAxis, normal) < 1 - 1e-12)) return null;
            var x = frames[0].Tangent;
            return new ElementarySurface(ElementarySurfaceKind.Plane, new Affine(origin, x, Cross(normal, x), normal));
        }

        /// <summary>A swept disk as an IFC solid; a polygonal one in IFC2X3 (which has none) as a swept disk along its rounded polyline, with a warning.</summary>
        private IIfcRepresentationItem NewSweptDisk(SweptDiskSolid disk)
        {
            if (disk is SweptDiskSolidPolygonal polygonal && _schema != IfcSchema.Ifc2x3)
                return New<IIfcSweptDiskSolidPolygonal>(s =>
                {
                    s.Directrix = NewPolyline3D(polygonal.Points);
                    s.Radius = new IfcPositiveLengthMeasure(disk.Radius * _fromMetres);
                    if (disk.InnerRadius is double inner) s.InnerRadius = new IfcPositiveLengthMeasure(inner * _fromMetres);
                    if (polygonal.FilletRadius is double fillet) s.FilletRadius = new IfcPositiveLengthMeasure(fillet * _fromMetres);
                });
            if (disk is SweptDiskSolidPolygonal)
                Warn("Polygonal swept disks are written in IFC2X3, which has none, as swept disks along their polyline with its corners rounded: the same solid.");
            return New<IIfcSweptDiskSolid>(s =>
            {
                s.Directrix = NewDirectrix(disk.Path, out var range);
                s.Radius = new IfcPositiveLengthMeasure(disk.Radius * _fromMetres);
                if (disk.InnerRadius is double inner) s.InnerRadius = new IfcPositiveLengthMeasure(inner * _fromMetres);
                if (_schema == IfcSchema.Ifc2x3)
                {
                    s.StartParam = new IfcParameterValue(0);
                    s.EndParam = new IfcParameterValue(range);
                }
            });
        }

        /// <summary>
        /// A 3D curve in the file's units: an IfcIndexedPolyCurve of lines and circular arcs (IFC4 and later) when it has only those, else
        /// an IfcPolyline when it has only lines, or an IfcCompositeCurve of polylines, trimmed circles and ellipses and B-splines. IFC2X3 has
        /// no B-splines with knots: there they are faceted into polylines, with a warning. Gaps between segments are bridged by lines.
        /// </summary>
        /// <param name="range">The curve's parameter range from 0, as IFC2X3 parameterises the written curve.</param>
        private IIfcBoundedCurve NewDirectrix(CompositeCurve curve, out double range)
        {
            var pieces = Pieces3D(curve);
            if (_schema == IfcSchema.Ifc2x3 && pieces.Any(p => p is NurbsSegment))
            {
                Warn("NURBS directrices are written as polylines through their faceted points (IFC2X3 has no B-spline curves with knots).");
                pieces = pieces.Select(p => p is NurbsSegment nurbs ? new PolylineSegment(nurbs.Points()) : p).ToList();
            }
            var arcs = pieces.OfType<ArcSegment>().ToList();
            var nurbsCurves = pieces.Any(p => p is NurbsSegment);
            var angleUnit = _units.Angle.ToSi;
            if (_schema != IfcSchema.Ifc2x3 && !nurbsCurves && arcs.All(IsCircle))
            {
                range = 0;
                return NewIndexedPolyCurve(pieces, threeD: true);
            }
            // A single B-spline is written bare, not as the one segment of a composite curve: IfcOpenShell 0.9.0 cannot sweep along a composite
            // curve whose segment is a B-spline (a swept disk fails with "Unexpected topology", a fixed reference sweep crashes), but sweeps a
            // disk along the bare curve. Either is valid IFC: any IfcCurve may be a directrix.
            if (pieces.Count == 1 && pieces[0] is NurbsSegment single)
            {
                range = single.EndParameter - single.StartParameter;
                return (IIfcBoundedCurve)NewEdgeCurve(single);
            }
            if (arcs.Count == 0 && !nurbsCurves)
            {
                var polyline = NewPolyline3D(pieces.SelectMany(p => ((PolylineSegment)p).Vertices).ToList());
                range = polyline.Points.Count - 1;
                return polyline;
            }

            var parents = new List<IIfcBoundedCurve>();
            range = 0;
            for (int i = 0; i < pieces.Count; i++)
            {
                switch (pieces[i])
                {
                    case ArcSegment arc:
                        parents.Add(NewTrimmedArc3D(arc));
                        range += Math.Abs(arc.Sweep) / angleUnit;
                        continue;
                    case NurbsSegment nurbs:
                        parents.Add((IIfcBoundedCurve)NewEdgeCurve(nurbs));
                        range += nurbs.EndParameter - nurbs.StartParameter;
                        continue;
                }
                var run = new List<double[]>();
                for (; i < pieces.Count && pieces[i] is PolylineSegment line; i++) run.AddRange(line.Vertices);
                i--;
                var polyline = NewPolyline3D(run);
                parents.Add(polyline);
                range += polyline.Points.Count - 1;
            }
            var closed = SweepFaceting.Near(pieces[0].StartPoint, pieces[pieces.Count - 1].EndPoint);
            // IfcCompositeCurve: a closed curve has no discontinuous segment, an open one exactly one, its last.
            return New<IIfcCompositeCurve>(c =>
            {
                c.SelfIntersect = new IfcLogical((bool?)null);
                c.Segments.AddRange(parents.Select((parent, i) => New<IIfcCompositeCurveSegment>(s =>
                {
                    s.Transition = closed || i < parents.Count - 1 ? IfcTransitionCode.CONTINUOUS : IfcTransitionCode.DISCONTINUOUS;
                    s.SameSense = true;
                    s.ParentCurve = parent;
                })));
            });
        }

        /// <summary>The segments to write: gaps bridged by lines, arcs over a half turn split in two (so that three points or two trims define each).</summary>
        private static List<CurveSegment> Pieces3D(CompositeCurve curve)
        {
            var pieces = new List<CurveSegment>();
            double[] end = null;
            foreach (var segment in curve.Segments)
            {
                var start = segment.StartPoint;
                if (end != null && !SweepFaceting.Near(start, end)) pieces.Add(new PolylineSegment(new[] { end, start }));
                if (segment is ArcSegment arc && Math.Abs(arc.Sweep) > Math.PI + 1e-9)
                {
                    var half = arc.Sweep / 2;
                    var middle = arc.At(arc.StartAngle + half);
                    pieces.Add(new ArcSegment(arc.Position, arc.SemiAxis1, arc.SemiAxis2, arc.StartAngle, half, start, middle));
                    pieces.Add(new ArcSegment(arc.Position, arc.SemiAxis1, arc.SemiAxis2, arc.StartAngle + half, half, middle, arc.EndPoint));
                }
                else pieces.Add(segment);
                end = segment.EndPoint;
            }
            return pieces;
        }

        /// <summary>A 3D polyline; consecutive repeated points are written once, and a closed polyline ends on its first point entity.</summary>
        private IIfcPolyline NewPolyline3D(IReadOnlyList<double[]> vertices)
        {
            var kept = new List<double[]>();
            foreach (var vertex in vertices)
                if (kept.Count == 0 || !SweepFaceting.Near(kept[kept.Count - 1], vertex)) kept.Add(vertex);
            var closed = kept.Count > 2 && SweepFaceting.Near(kept[0], kept[kept.Count - 1]);
            var points = kept.Take(closed ? kept.Count - 1 : kept.Count).Select(NewPoint3D).ToList();
            if (closed) points.Add(points[0]);
            return New<IIfcPolyline>(p => p.Points.AddRange(points));
        }

        /// <summary>
        /// A 3D arc as a trimmed circle or ellipse on an IfcAxis2Placement3D: each trim its Cartesian point and its angle in the file's plane
        /// angle unit, the point preferred; counterclockwise about the placement's Z from Trim1 to Trim2 when the sense agrees.
        /// </summary>
        private IIfcTrimmedCurve NewTrimmedArc3D(ArcSegment arc)
        {
            var position = NewAxis(arc.Position);
            IIfcConic conic = IsCircle(arc)
                ? (IIfcConic)New<IIfcCircle>(c =>
                {
                    c.Position = position;
                    c.Radius = Length(arc.SemiAxis1);
                })
                : New<IIfcEllipse>(e =>
                {
                    e.Position = position;
                    e.SemiAxis1 = Length(arc.SemiAxis1);
                    e.SemiAxis2 = Length(arc.SemiAxis2);
                });
            return New<IIfcTrimmedCurve>(t =>
            {
                t.BasisCurve = conic;
                t.Trim1.Add(NewPoint3D(arc.StartPoint));
                t.Trim1.Add(new IfcParameterValue(arc.StartAngle / _units.Angle.ToSi));
                t.Trim2.Add(NewPoint3D(arc.EndPoint));
                t.Trim2.Add(new IfcParameterValue((arc.StartAngle + arc.Sweep) / _units.Angle.ToSi));
                t.SenseAgreement = arc.Sweep > 0;
                t.MasterRepresentation = IfcTrimmingPreference.CARTESIAN;
            });
        }
    }
}
