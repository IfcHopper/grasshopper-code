using System;
using System.Collections.Generic;
using System.Linq;
using IfcHopper.Core.Geometry;
using IfcHopper.Core.Model;
using Xbim.Ifc4.Interfaces;

namespace IfcHopper.Core.Backends.Xbim
{
    /// <summary>Reads the Axis and FootPrint curves of a product (step 9 of the 1.2 design, docs/PARAMETRIC_GEOMETRY.md).</summary>
    internal partial class XbimGeometryReader
    {
        /// <summary>
        /// The curves of the product's shape representations with this identifier (Axis or FootPrint, case ignored), in world coordinates,
        /// metres: curve items and the curves of geometric curve sets. Curves that cannot be read, and other items, are left out.
        /// </summary>
        public List<CompositeCurve> ReadCurves(IIfcProduct product, string identifier)
        {
            var curves = new List<CompositeCurve>();
            var shapes = product.Representation?.Representations.OfType<IIfcShapeRepresentation>()
                .Where(r => string.Equals(r.RepresentationIdentifier?.ToString(), identifier, StringComparison.OrdinalIgnoreCase)).ToList();
            if (shapes == null || shapes.Count == 0) return curves;

            Affine toWorld;
            try { toWorld = Affine.Scaling(_toMetres).Compose(_alignments.Resolve(product.ObjectPlacement)); }
            catch (Exception) { return curves; }

            foreach (var item in shapes.SelectMany(s => s.Items))
            {
                var parts = item is IIfcCurve curve ? new[] { curve }
                    : item is IIfcGeometricSet set ? set.Elements.OfType<IIfcCurve>().ToArray()
                    : Array.Empty<IIfcCurve>();
                foreach (var part in parts)
                {
                    try { curves.Add(ClosedCurve(part).Transform(toWorld)); }
                    catch (Exception e) when (e is NotSupportedException || e is System.IO.InvalidDataException || e is ArgumentException || e is InvalidCastException) { }
                }
            }
            return curves;
        }
    }
}
