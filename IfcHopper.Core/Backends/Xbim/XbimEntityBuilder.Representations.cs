using System;
using System.Collections.Generic;
using System.Linq;
using IfcHopper.Core.Geometry;
using IfcHopper.Core.Model;
using Xbim.Ifc4.Interfaces;
using Xbim.Ifc4.MeasureResource;

namespace IfcHopper.Core.Backends.Xbim
{
    /// <summary>
    /// Writes the representations of an element besides its Body (step 9 of the 1.2 design, docs/PARAMETRIC_GEOMETRY.md): Axis curves
    /// (Curve2D or Curve3D), FootPrint curves (Curve2D or GeometricCurveSet) and the Box around the Body (BoundingBox), relative to the
    /// element placement, each in the subcontext of the 3D model context named as its identifier.
    /// </summary>
    internal sealed partial class XbimEntityBuilder
    {
        internal const string AxisIdentifier = "Axis";
        internal const string FootprintIdentifier = "FootPrint";
        internal const string BoxIdentifier = "Box";

        /// <summary>Writes every body item faceted, as meshes (<see cref="IfcHopperModel.MeshesOnly"/>).</summary>
        internal bool MeshesOnly { get; set; }

        /// <summary>The element's Axis, FootPrint and Box representations, in that order, leaving out those it has none of.</summary>
        /// <param name="element">The element.</param>
        /// <param name="placement">The placement the representations are relative to, in world coordinates.</param>
        internal IEnumerable<IIfcShapeRepresentation> NewOtherRepresentations(Element element, Placement placement) =>
            new[] { NewAxisRepresentation(element.Axis, placement), NewFootprintRepresentation(element.Footprint, placement, element.Name), NewBoxRepresentation(element.Body, placement) }
                .Where(r => r != null);

        /// <summary>
        /// The Axis representation of curves in world coordinates (metres): Curve2D when every curve lies in the XY plane of the placement,
        /// else Curve3D. Null for no curves.
        /// </summary>
        internal IIfcShapeRepresentation NewAxisRepresentation(IReadOnlyList<CompositeCurve> curves, Placement placement)
        {
            if (curves.Count == 0) return null;
            var toLocal = placement.ToAffine().Inverse();
            var local = curves.Select(c => c.Transform(toLocal)).ToList();
            var flat = local.Select(PlanarCurves.Flattened).ToList();
            var planar = flat.All(c => c != null);
            var items = planar ? flat.Select(c => (IIfcRepresentationItem)NewPlanarCurve(c)).ToList()
                : local.Select(c => (IIfcRepresentationItem)NewDirectrix(c, out _)).ToList();
            return NewShapeRepresentation(AxisIdentifier, planar ? "Curve2D" : "Curve3D", items);
        }

        /// <summary>
        /// The FootPrint representation of curves in world coordinates (metres): Curve2D for one curve, else a GeometricCurveSet. Null for no curves.
        /// </summary>
        /// <exception cref="InvalidOperationException">A curve does not lie in the XY plane of the placement.</exception>
        internal IIfcShapeRepresentation NewFootprintRepresentation(IReadOnlyList<CompositeCurve> curves, Placement placement, string name)
        {
            if (curves.Count == 0) return null;
            var toLocal = placement.ToAffine().Inverse();
            var flat = curves.Select(c => PlanarCurves.Flattened(c.Transform(toLocal))
                ?? throw new InvalidOperationException($"The footprint of '{name}' does not lie in the XY plane of its placement: footprint curves must be planar, in that plane.")).ToList();
            var written = flat.Select(NewPlanarCurve).ToList();
            if (written.Count == 1) return NewShapeRepresentation(FootprintIdentifier, "Curve2D", new IIfcRepresentationItem[] { written[0] });
            var set = New<IIfcGeometricCurveSet>(s => s.Elements.AddRange(written));
            return NewShapeRepresentation(FootprintIdentifier, "GeometricCurveSet", new IIfcRepresentationItem[] { set });
        }

        /// <summary>
        /// The Box representation: the IfcBoundingBox of the body in the coordinates of the placement, from the faceted items. Null for an
        /// empty or flat body (an IfcBoundingBox needs positive sizes) and for items that cannot be faceted here (Breps without Rhino).
        /// </summary>
        internal IIfcShapeRepresentation NewBoxRepresentation(IEnumerable<BodyItem> body, Placement placement)
        {
            var toLocal = placement.ToAffine().Inverse();
            var min = new[] { double.PositiveInfinity, double.PositiveInfinity, double.PositiveInfinity };
            var max = new[] { double.NegativeInfinity, double.NegativeInfinity, double.NegativeInfinity };
            foreach (var item in body)
            {
                MeshGeometry mesh;
                try { mesh = item.ToMesh(); }
                catch (InvalidOperationException) { return null; }
                if (mesh == null) return null;
                foreach (var vertex in mesh.Vertices)
                {
                    var p = toLocal.Apply(vertex);
                    for (int i = 0; i < 3; i++)
                    {
                        min[i] = Math.Min(min[i], p[i]);
                        max[i] = Math.Max(max[i], p[i]);
                    }
                }
            }
            // A size below a micrometre makes no box: a flat body.
            if (Enumerable.Range(0, 3).Any(i => !(max[i] - min[i] > PlanarCurves.Tolerance))) return null;
            var box = New<IIfcBoundingBox>(b =>
            {
                b.Corner = NewPoint(min.Select(v => v * _fromMetres));
                b.XDim = new IfcPositiveLengthMeasure((max[0] - min[0]) * _fromMetres);
                b.YDim = new IfcPositiveLengthMeasure((max[1] - min[1]) * _fromMetres);
                b.ZDim = new IfcPositiveLengthMeasure((max[2] - min[2]) * _fromMetres);
            });
            return NewShapeRepresentation(BoxIdentifier, "BoundingBox", new IIfcRepresentationItem[] { box });
        }

        /// <summary>A curve in the XY plane: a whole circle or ellipse as an IfcCircle or IfcEllipse, any other curve as it runs (not closed).</summary>
        private IIfcCurve NewPlanarCurve(CompositeCurve curve) =>
            curve.Segments.Count == 1 && curve.Segments[0] is ArcSegment arc && Math.Abs(Math.Abs(arc.Sweep) - 2 * Math.PI) < 1e-12 ? NewClosedCurve(curve) : NewCurve(curve, false);

        private IIfcShapeRepresentation NewShapeRepresentation(string identifier, string type, IEnumerable<IIfcRepresentationItem> items) =>
            New<IIfcShapeRepresentation>(r =>
            {
                r.ContextOfItems = SubContext(identifier);
                r.RepresentationIdentifier = identifier;
                r.RepresentationType = type;
                r.Items.AddRange(items);
            });
    }
}
