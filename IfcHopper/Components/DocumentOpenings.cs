using System.Collections.Generic;
using System.Linq;
using IfcHopper.Core.Geometry;
using IfcHopper.Core.Model;
using Rhino.Geometry;

namespace IfcHopper.Components
{
    /// <summary>
    /// Subtracts openings from element bodies with Rhino mesh booleans, for preview, bake and Deconstruct Object. Core keeps the uncut body,
    /// as IFC stores it.
    /// </summary>
    internal static class DocumentOpenings
    {
        /// <summary>
        /// Colour-free body meshes of the element (document units) with openings subtracted, paired with their IFC colour data. A mesh the openings
        /// remove entirely is left out. <paramref name="failed"/> is true when a boolean failed; that mesh is kept uncut.
        /// </summary>
        public static List<(Mesh Mesh, Colour Colour)> CutBody(Element element, DocumentUnits units, out bool failed)
        {
            failed = false;
            var result = new List<(Mesh, Colour)>();
            var openings = element.Openings.SelectMany(o => o.Geometry).ToList();
            var cutters = openings.Select(mesh => DocumentGeometry.Welded(mesh, units)).Where(m => m.Faces.Count > 0).ToList();
            foreach (var body in element.Geometry)
            {
                var colour = element.DisplayColour(body);
                var mesh = DocumentGeometry.Welded(body, units);
                var box = mesh.GetBoundingBox(false);
                var hits = cutters.Where(c => BoundingBox.Intersection(box, c.GetBoundingBox(false)).IsValid).ToList();
                if (hits.Count > 0)
                {
                    // Openings filling the whole body are common, e.g. a wall piece modelled in a window hole. Rhino returns no
                    // pieces for that empty difference, as it does on failure, or a zero-volume leftover of the coincident faces.
                    if (MeshContainment.IsInside(body, openings, units.ToleranceMetres)) continue;
                    var cut = Mesh.CreateBooleanDifference(new[] { mesh }, hits);
                    if (cut != null && cut.Length > 0)
                    {
                        result.AddRange(cut.Select(piece => (DocumentGeometry.Finish(piece, null), colour)));
                        continue;
                    }
                    failed = true;
                }
                result.Add((DocumentGeometry.Finish(mesh, null), colour));
            }
            return result;
        }
    }
}
