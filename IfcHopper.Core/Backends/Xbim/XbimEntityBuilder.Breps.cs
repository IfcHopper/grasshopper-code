using System.Collections.Generic;
using System.Linq;
using IfcHopper.Core.IO;
using IfcHopper.Core.Model;
using Xbim.Ifc4.Interfaces;
using Xbim.Ifc4.MeasureResource;

namespace IfcHopper.Core.Backends.Xbim
{
    /// <summary>
    /// Writes Breps with exact surfaces (step 5 of the 1.2 design, docs/PARAMETRIC_GEOMETRY.md): a solid as an IfcAdvancedBrep (its voids, if any,
    /// subtracted as IfcAdvancedBreps of their own), an open Brep as an IfcShellBasedSurfaceModel of IfcAdvancedFaces. In the coordinates of the element placement and
    /// the file's length unit. IFC2X3 has no advanced faces: there Breps are faceted, with a warning.
    /// </summary>
    internal sealed partial class XbimEntityBuilder
    {
        /// <summary>The Brep as an IFC item, or null in IFC2X3 (then it is faceted, with a warning). In the coordinates of the representation, metres.</summary>
        private IIfcRepresentationItem NewBrep(BrepGeometry brep)
        {
            if (_schema == IfcSchema.Ifc2x3)
            {
                Warn("Breps are written faceted in IFC2X3, which has no advanced Breps.");
                return null;
            }

            var vertices = brep.Vertices.Select(v => New<IIfcVertexPoint>(p => p.VertexGeometry = NewPoint(v.Select(c => c * _fromMetres)))).ToList();
            var edges = brep.Edges.Select(e => New<IIfcEdgeCurve>(c =>
            {
                c.EdgeStart = vertices[e.Start];
                c.EdgeEnd = vertices[e.End];
                c.EdgeGeometry = NewEdgeCurve(e.Curve);
                c.SameSense = e.SameSense;
            })).ToList();
            // A void is written turned outwards (see below): each of its faces against its surface, its loops run backwards.
            var voidFaces = new HashSet<int>(brep.IsSolid ? brep.Shells.Skip(1).SelectMany(s => s.Faces) : Enumerable.Empty<int>());
            var faces = brep.Faces.Select((f, index) => New<IIfcAdvancedFace>(a =>
            {
                var turned = voidFaces.Contains(index);
                a.FaceSurface = NewBrepSurface(f.Surface);
                a.SameSense = f.SameSense != turned;
                a.Bounds.AddRange(f.Loops.Select((loop, i) =>
                {
                    var oriented = turned ? loop.Reverse().Select(o => (o.Edge, Forward: !o.Forward)) : loop.Select(o => (o.Edge, o.Forward));
                    var edgeLoop = New<IIfcEdgeLoop>(l => l.EdgeList.AddRange(oriented.Select(o => New<IIfcOrientedEdge>(oe =>
                    {
                        oe.EdgeElement = edges[o.Edge];
                        oe.Orientation = o.Forward;
                    }))));
                    // Loops already run counterclockwise about the face: each bound keeps its loop's direction.
                    return i == 0
                        ? New<IIfcFaceOuterBound>(b => { b.Bound = edgeLoop; b.Orientation = true; })
                        : New<IIfcFaceBound>("IfcFaceBound", b => { b.Bound = edgeLoop; b.Orientation = true; });
                }));
            })).ToList();

            if (brep.IsSolid)
            {
                // Voids are subtracted (IfcBooleanResult with DIFFERENCE) rather than written as IfcAdvancedBrepWithVoids: IfcOpenShell 0.9
                // cannot build that entity ("Unexpected configuration of subshapes"), and its rule VoidsHaveAdvancedFaces, as written in IFC4
                // and IFC 4.3, rejects voids made only of advanced faces. Checked with IfcOpenShell 0.9.0 on 2026-12-22.
                var solids = brep.Shells.Select(s => New<IIfcAdvancedBrep>(b => b.Outer = New<IIfcClosedShell>(c => c.CfsFaces.AddRange(s.Faces.Select(i => faces[i]))))).ToList();
                IIfcRepresentationItem result = solids[0];
                foreach (var hollow in solids.Skip(1))
                {
                    var first = result;
                    result = New<IIfcBooleanResult>(b =>
                    {
                        b.Operator = IfcBooleanOperator.DIFFERENCE;
                        b.FirstOperand = (IIfcBooleanOperand)first;
                        b.SecondOperand = hollow;
                    });
                }
                return result;
            }
            return New<IIfcShellBasedSurfaceModel>(m => m.SbsmBoundary.AddRange(brep.Shells.Select(s => s.IsClosed
                ? (IIfcShell)New<IIfcClosedShell>(c => c.CfsFaces.AddRange(s.Faces.Select(i => faces[i])))
                : New<IIfcOpenShell>(c => c.CfsFaces.AddRange(s.Faces.Select(i => faces[i]))))));
        }

        /// <summary>An edge curve: straight polylines as IfcPolyline, other curves as B-splines (IFC4 and later).</summary>
        private IIfcCurve NewEdgeCurve(NurbsSegment curve)
        {
            if (curve.Degree == 1 && !curve.IsRational && Clamped(curve.Knots, 1))
                return New<IIfcPolyline>(p => p.Points.AddRange(curve.ControlPoints.Select(NewPoint3D)));

            var (knots, multiplicities) = Compressed(curve.Knots);
            var spline = curve.IsRational ? New<IIfcRationalBSplineCurveWithKnots>() : New<IIfcBSplineCurveWithKnots>();
            spline.Degree = curve.Degree;
            spline.ControlPointsList.AddRange(curve.ControlPoints.Select(NewPoint3D));
            spline.CurveForm = IfcBSplineCurveForm.UNSPECIFIED;
            spline.ClosedCurve = Vector3Same(curve.StartPoint, curve.EndPoint);
            spline.SelfIntersect = new IfcLogical((bool?)null);
            spline.KnotMultiplicities.AddRange(multiplicities.Select(m => new IfcInteger(m)));
            spline.Knots.AddRange(knots.Select(k => new IfcParameterValue(k)));
            spline.KnotSpec = IfcKnotType.UNSPECIFIED;
            if (spline is IIfcRationalBSplineCurveWithKnots rational) rational.WeightsData.AddRange(curve.Weights.Select(w => new IfcReal(w)));
            return spline;
        }

        private IIfcSurface NewBrepSurface(BrepSurface surface)
        {
            switch (surface)
            {
                case ElementarySurface e:
                    var position = NewAxis(e.Position);
                    switch (e.Kind)
                    {
                        case ElementarySurfaceKind.Plane: return New<IIfcPlane>(p => p.Position = position);
                        case ElementarySurfaceKind.Cylinder:
                            return New<IIfcCylindricalSurface>(c => { c.Position = position; c.Radius = new IfcPositiveLengthMeasure(e.Radius * _fromMetres); });
                        case ElementarySurfaceKind.Sphere:
                            return New<IIfcSphericalSurface>(c => { c.Position = position; c.Radius = new IfcPositiveLengthMeasure(e.Radius * _fromMetres); });
                        default:
                            return New<IIfcToroidalSurface>(c =>
                            {
                                c.Position = position;
                                c.MajorRadius = new IfcPositiveLengthMeasure(e.Radius * _fromMetres);
                                c.MinorRadius = new IfcPositiveLengthMeasure(e.MinorRadius * _fromMetres);
                            });
                    }
                default:
                    var n = (NurbsSurface)surface;
                    var (uKnots, uMultiplicities) = Compressed(n.KnotsU);
                    var (vKnots, vMultiplicities) = Compressed(n.KnotsV);
                    var spline = n.IsRational ? New<IIfcRationalBSplineSurfaceWithKnots>() : New<IIfcBSplineSurfaceWithKnots>();
                    spline.UDegree = n.DegreeU;
                    spline.VDegree = n.DegreeV;
                    for (int u = 0; u < n.CountU; u++)
                        spline.ControlPointsList.GetAt(u).AddRange(Enumerable.Range(0, n.CountV).Select(v => NewPoint3D(n.ControlPoint(u, v))));
                    spline.SurfaceForm = IfcBSplineSurfaceForm.UNSPECIFIED;
                    spline.UClosed = new IfcLogical((bool?)null);
                    spline.VClosed = new IfcLogical((bool?)null);
                    spline.SelfIntersect = new IfcLogical((bool?)null);
                    spline.UMultiplicities.AddRange(uMultiplicities.Select(m => new IfcInteger(m)));
                    spline.VMultiplicities.AddRange(vMultiplicities.Select(m => new IfcInteger(m)));
                    spline.UKnots.AddRange(uKnots.Select(k => new IfcParameterValue(k)));
                    spline.VKnots.AddRange(vKnots.Select(k => new IfcParameterValue(k)));
                    spline.KnotSpec = IfcKnotType.UNSPECIFIED;
                    if (spline is IIfcRationalBSplineSurfaceWithKnots rational)
                        for (int u = 0; u < n.CountU; u++)
                            rational.WeightsData.GetAt(u).AddRange(Enumerable.Range(0, n.CountV).Select(v => new IfcReal(n.Weight(u, v))));
                    return spline;
            }
        }

        private IIfcCartesianPoint NewPoint3D(double[] point) => NewPoint(point.Select(c => c * _fromMetres));

        /// <summary>Distinct knots with their multiplicities, as IFC lists them.</summary>
        private static (List<double> Knots, List<int> Multiplicities) Compressed(IReadOnlyList<double> complete)
        {
            var knots = new List<double>();
            var multiplicities = new List<int>();
            var range = complete[complete.Count - 1] - complete[0];
            foreach (var knot in complete)
            {
                if (knots.Count > 0 && knot - knots[knots.Count - 1] <= 1e-12 * range) multiplicities[multiplicities.Count - 1]++;
                else
                {
                    knots.Add(knot);
                    multiplicities.Add(1);
                }
            }
            return (knots, multiplicities);
        }

        /// <summary>Whether a knot vector repeats its end knots degree + 1 times, so the curve starts and ends at its end control points.</summary>
        private static bool Clamped(IReadOnlyList<double> knots, int degree)
        {
            for (int i = 1; i <= degree; i++)
                if (knots[i] != knots[0] || knots[knots.Count - 1 - i] != knots[knots.Count - 1]) return false;
            return true;
        }

        private static bool Vector3Same(double[] a, double[] b) => Geometry.Vector3.Same(a, b, 1e-9 * (1 + System.Math.Abs(a[0]) + System.Math.Abs(a[1]) + System.Math.Abs(a[2])));
    }
}
