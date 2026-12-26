using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using IfcHopper.Core.Geometry;
using IfcHopper.Core.Model;
using Xbim.Ifc4.Interfaces;

namespace IfcHopper.Core.Backends.Xbim
{
    /// <summary>
    /// Reads Breps with exact surfaces (step 5 of the 1.2 design): IfcAdvancedBrep (with voids) and IfcShellBasedSurfaceModels of faces on
    /// surfaces, as <see cref="BrepGeometry"/> in file units and the coordinates of their representation.
    /// </summary>
    /// <remarks>
    /// Surfaces: B-splines (rational or not), planes, cylinders, spheres and tori. Edge curves: lines, polylines, circles, ellipses and
    /// B-splines, also trimmed. Swept surfaces and other curves are not read: the item is skipped, as before. Without a host to facet
    /// Breps (<see cref="BrepGeometry.Mesher"/>), advanced Breps are skipped too.
    /// </remarks>
    internal partial class XbimGeometryReader
    {
        /// <summary>The parametric value of an item: a swept solid or surface (<see cref="Solid"/>), a sweep along a curve or swept disk (<see cref="Sweep"/>), a Brep with exact surfaces, or null.</summary>
        internal BodyItem Parametric(IIfcRepresentationItem item) => (BodyItem)Solid(item) ?? Sweep(item) ?? (BodyItem)Primitive(item) ?? Brep(item) ?? SectionedSurface(item) ?? SectionedSpine(item);

        /// <summary>
        /// A solid or Brep in file units moved by <paramref name="transform"/> and scaled to metres. A Brep becomes a new item in metres, not a
        /// copy of the one in file units, so the host builds and facets it in metres; it is faceted here, so that one the host cannot rebuild
        /// is skipped now rather than failing later.
        /// </summary>
        private BodyItem Placed(BodyItem item, Affine transform)
        {
            var placed = item.Transform(transform).Scaled(_toMetres);
            if (!(placed is BrepGeometry brep)) return placed;
            var detached = brep.Detached();
            try
            {
                detached.ToMesh();
            }
            catch (InvalidOperationException)
            {
                throw new NotSupportedException("Rhino could not rebuild it");
            }
            return detached;
        }

        /// <summary>Whether the item is a Brep with exact surfaces: an IfcAdvancedBrep, or a surface model with faces on surfaces.</summary>
        internal static bool IsAdvanced(IIfcRepresentationItem item) =>
            item is IIfcAdvancedBrep ||
            item is IIfcShellBasedSurfaceModel model && model.SbsmBoundary.OfType<IIfcConnectedFaceSet>().SelectMany(s => s.CfsFaces).Any(f => f is IIfcFaceSurface);

        /// <summary>The Brep of an advanced item in file units, or null when the item is not one.</summary>
        /// <exception cref="NotSupportedException">A surface or curve is not supported, or there is no host to facet Breps.</exception>
        internal BrepGeometry Brep(IIfcRepresentationItem item)
        {
            if (!IsAdvanced(item)) return null;
            if (BrepGeometry.Mesher == null) throw Unsupported(item);

            var shells = new List<(IIfcConnectedFaceSet Shell, bool Closed)>();
            switch (item)
            {
                case IIfcAdvancedBrepWithVoids voids:
                    shells.Add((voids.Outer, true));
                    shells.AddRange(voids.Voids.Select(v => ((IIfcConnectedFaceSet)v, true)));
                    break;
                case IIfcAdvancedBrep brep:
                    shells.Add((brep.Outer, true));
                    break;
                case IIfcShellBasedSurfaceModel model:
                    shells.AddRange(model.SbsmBoundary.OfType<IIfcConnectedFaceSet>().Select(s => (s, s is IIfcClosedShell)));
                    break;
            }

            var vertices = new List<double[]>();
            var vertexIndex = new Dictionary<int, int>();
            var edges = new List<BrepEdge>();
            var edgeIndex = new Dictionary<int, int>();
            var faces = new List<BrepFace>();
            var coreShells = new List<BrepShell>();

            int Vertex(IIfcVertex vertex)
            {
                if (!(vertex is IIfcVertexPoint point) || !(point.VertexGeometry is IIfcCartesianPoint cartesian)) throw Unsupported(vertex);
                if (vertexIndex.TryGetValue(vertex.EntityLabel, out var index)) return index;
                vertices.Add(Point(cartesian));
                return vertexIndex[vertex.EntityLabel] = vertices.Count - 1;
            }

            int Edge(IIfcEdge edge)
            {
                if (!(edge is IIfcEdgeCurve curve)) throw Unsupported(edge);
                if (edgeIndex.TryGetValue(edge.EntityLabel, out var index)) return index;
                int start = Vertex(curve.EdgeStart), end = Vertex(curve.EdgeEnd);
                var (nurbs, sameSense) = EdgeCurve(curve.EdgeGeometry, curve.SameSense, vertices[start], vertices[end]);
                edges.Add(new BrepEdge(start, end, nurbs, sameSense));
                return edgeIndex[edge.EntityLabel] = edges.Count - 1;
            }

            foreach (var (shell, closed) in shells)
            {
                var shellFaces = new List<int>();
                foreach (var face in shell.CfsFaces)
                {
                    if (!(face is IIfcFaceSurface surfaceFace)) throw Unsupported(face);
                    var bounds = face.Bounds.ToList();
                    var outer = bounds.FirstOrDefault(b => b is IIfcFaceOuterBound) ?? bounds.FirstOrDefault() ?? throw new InvalidDataException("A face has no bounds.");
                    var loops = new[] { outer }.Concat(bounds.Where(b => b != outer)).Select(bound =>
                    {
                        if (!(bound.Bound is IIfcEdgeLoop loop)) throw Unsupported(bound.Bound);
                        var oriented = loop.EdgeList.Select(o => new BrepOrientedEdge(Edge(o.EdgeElement), o.Orientation)).ToList();
                        // A bound against its loop runs the loop backwards.
                        if (!bound.Orientation)
                        {
                            oriented.Reverse();
                            oriented = oriented.Select(o => new BrepOrientedEdge(o.Edge, !o.Forward)).ToList();
                        }
                        return oriented;
                    }).ToList();
                    faces.Add(new BrepFace(Surface(surfaceFace.FaceSurface), loops, surfaceFace.SameSense));
                    shellFaces.Add(faces.Count - 1);
                }
                if (shellFaces.Count > 0) coreShells.Add(new BrepShell(shellFaces, closed));
            }
            return new BrepGeometry(vertices, edges, faces, coreShells);
        }

        /// <summary>
        /// The curve of an edge as a B-spline in file units, and whether it runs from the start vertex to the end vertex. Lines become the
        /// segment between the vertices, circles and ellipses whole B-spline circles (the vertices trim them); trimmed curves give their basis
        /// curve, its sense combined with the edge's.
        /// </summary>
        private static (NurbsSegment Curve, bool SameSense) EdgeCurve(IIfcCurve curve, bool sameSense, double[] start, double[] end)
        {
            while (curve is IIfcTrimmedCurve trimmed)
            {
                sameSense = sameSense == (bool)trimmed.SenseAgreement;
                curve = trimmed.BasisCurve;
            }
            switch (curve)
            {
                case IIfcLine _:
                    return (Polyline(new[] { start, end }), true);
                case IIfcPolyline polyline:
                    return (Polyline(polyline.Points.Select(Point).ToList()), sameSense);
                case IIfcBSplineCurveWithKnots spline:
                    {
                        var knots = spline.Knots.Zip(spline.KnotMultiplicities, (k, m) => Enumerable.Repeat(Double(k), Int(m))).SelectMany(k => k);
                        var weights = spline is IIfcRationalBSplineCurveWithKnots rational ? rational.WeightsData.Select(w => Double(w)).ToList() : null;
                        return (new NurbsSegment((int)spline.Degree, spline.ControlPointsList.Select(Point), knots, weights), sameSense);
                    }
                case IIfcConic conic:
                    {
                        double a, b;
                        if (conic is IIfcCircle circle) a = b = Double(circle.Radius);
                        else if (conic is IIfcEllipse ellipse)
                        {
                            a = Double(ellipse.SemiAxis1);
                            b = Double(ellipse.SemiAxis2);
                        }
                        else throw Unsupported(conic);
                        return (new ArcSegment(Axis(conic.Position), a, b, 0, 2 * Math.PI).ToNurbs(), sameSense);
                    }
                default:
                    throw Unsupported(curve);
            }
        }

        private static NurbsSegment Polyline(IReadOnlyList<double[]> points)
        {
            var knots = new List<double> { 0 };
            knots.AddRange(Enumerable.Range(0, points.Count).Select(i => (double)i));
            knots.Add(points.Count - 1);
            return new NurbsSegment(1, points, knots);
        }

        private BrepSurface Surface(IIfcSurface surface)
        {
            switch (surface)
            {
                case IIfcSurfaceOfLinearExtrusion _:
                case IIfcSurfaceOfRevolution _:
                    return SweptSurface((IIfcSweptSurface)surface);
                case IIfcBSplineSurfaceWithKnots spline:
                    {
                        IEnumerable<double> Knots(System.Collections.IEnumerable knots, System.Collections.IEnumerable multiplicities) =>
                            knots.Cast<object>().Zip(multiplicities.Cast<object>(), (k, m) => Enumerable.Repeat(Double(k), Int(m))).SelectMany(k => k);
                        var weights = spline is IIfcRationalBSplineSurfaceWithKnots rational
                            ? rational.WeightsData.Select(row => row.Select(w => Double(w)).ToList()).ToList()
                            : null;
                        return new NurbsSurface((int)spline.UDegree, (int)spline.VDegree, spline.ControlPointsList.Select(row => row.Select(Point)),
                            Knots(spline.UKnots, spline.UMultiplicities), Knots(spline.VKnots, spline.VMultiplicities), weights);
                    }
                case IIfcPlane plane:
                    return new ElementarySurface(ElementarySurfaceKind.Plane, Axis(plane.Position));
                case IIfcCylindricalSurface cylinder:
                    return new ElementarySurface(ElementarySurfaceKind.Cylinder, Axis(cylinder.Position), Double(cylinder.Radius));
                case IIfcSphericalSurface sphere:
                    return new ElementarySurface(ElementarySurfaceKind.Sphere, Axis(sphere.Position), Double(sphere.Radius));
                case IIfcToroidalSurface torus:
                    return new ElementarySurface(ElementarySurfaceKind.Torus, Axis(torus.Position), Double(torus.MajorRadius), Double(torus.MinorRadius));
                default:
                    throw Unsupported(surface);
            }
        }
    }
}
