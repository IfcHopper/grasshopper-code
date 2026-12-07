using System.Collections.Generic;
using System.Linq;
using IfcHopper.Core.Geometry;
using IfcHopper.Core.Model;
using Rhino.Geometry;

namespace IfcHopper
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
            var cutters = new List<Mesh>();
            try
            {
                foreach (var opening in openings)
                {
                    var cutter = DocumentGeometry.Welded(opening, units);
                    if (cutter.Faces.Count > 0) cutters.Add(cutter);
                    else cutter.Dispose();
                }

                foreach (var body in element.Geometry)
                {
                    var colour = element.DisplayColour(body);
                    var mesh = DocumentGeometry.Welded(body, units);
                    try
                    {
                        var box = mesh.GetBoundingBox(false);
                        var hits = cutters.Where(c => BoundingBox.Intersection(box, c.GetBoundingBox(false)).IsValid).ToList();
                        if (hits.Count > 0)
                        {
                            // Rhino returns no pieces both for a failed boolean and for an empty difference.
                            if (MeshContainment.IsInside(body, openings, units.ToleranceMetres)) continue;
                            var cut = Mesh.CreateBooleanDifference(new[] { mesh }, hits);
                            if (cut != null && cut.Length > 0)
                            {
                                try
                                {
                                    foreach (var piece in cut)
                                        result.Add((DocumentGeometry.Finish(piece, null), colour));
                                }
                                catch
                                {
                                    // Pieces already transferred to the result are disposed by the outer handler.
                                    foreach (var piece in cut.Where(p => !result.Any(r => ReferenceEquals(r.Item1, p))))
                                        piece?.Dispose();
                                    throw;
                                }
                                continue;
                            }
                            failed = true;
                        }
                        result.Add((DocumentGeometry.Finish(mesh, null), colour));
                        mesh = null; // Ownership passes to the result.
                    }
                    finally { mesh?.Dispose(); }
                }
            }
            catch
            {
                foreach (var entry in result) entry.Item1.Dispose();
                throw;
            }
            finally
            {
                foreach (var cutter in cutters) cutter.Dispose();
            }
            return result;
        }
    }
}
