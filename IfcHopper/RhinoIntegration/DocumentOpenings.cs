using System;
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
        /// <see cref="CutBody.MeshDifference"/> with Rhino's mesh booleans: <paramref name="body"/> minus <paramref name="cuts"/>, in metres. An
        /// empty mesh when the cuts remove the body entirely, the body itself when no cut reaches it, null when the boolean fails.
        /// </summary>
        public static MeshGeometry Difference(MeshGeometry body, IReadOnlyList<MeshGeometry> cuts)
        {
            var units = DocumentUnits.Fallback;
            using var mesh = DocumentGeometry.Welded(body, units);
            var cutters = cuts.Select(c => DocumentGeometry.Welded(c, units)).ToList();
            try
            {
                var box = mesh.GetBoundingBox(false);
                var hits = cutters.Where(c => c.Faces.Count > 0 && BoundingBox.Intersection(box, c.GetBoundingBox(false)).IsValid).ToList();
                if (hits.Count == 0) return body;
                if (MeshContainment.IsInside(body, cuts, units.ToleranceMetres)) return new MeshGeometry(new double[0][], new int[0][], true);
                var pieces = Mesh.CreateBooleanDifference(new[] { mesh }, hits);
                if (pieces == null || pieces.Length == 0) return null;
                using var joined = new Mesh();
                joined.Vertices.UseDoublePrecisionVertices = true;
                foreach (var piece in pieces)
                {
                    joined.Append(piece);
                    piece.Dispose();
                }
                var result = DocumentGeometry.ToMesh(joined, units);
                return result == null ? null : new MeshGeometry(result.Vertices, result.Faces, joined.IsClosed);
            }
            finally
            {
                foreach (var cutter in cutters) cutter.Dispose();
            }
        }

        /// <summary>
        /// <see cref="BooleanResult.MeshBoolean"/> with Rhino's mesh booleans: the union or intersection of two closed meshes, in metres. Null
        /// when the boolean fails; an empty mesh when an intersection is empty.
        /// </summary>
        /// <remarks>
        /// Rhino's mesh booleans are unstable where vertices of one mesh lie exactly on faces of the other (a sphere centred on a corner of a
        /// box): they may give a mesh of the wrong volume. A result whose volume a union or intersection cannot have is tried once more with the
        /// second mesh moved by a hundred-thousandth of its size, and refused if still wrong.
        /// </remarks>
        public static MeshGeometry Boolean(BooleanOperation operation, MeshGeometry first, MeshGeometry second)
        {
            var units = DocumentUnits.Fallback;
            using var a = DocumentGeometry.Welded(first, units);
            using var b = DocumentGeometry.Welded(second, units);
            if (a.Faces.Count == 0 || b.Faces.Count == 0) return null;
            var apart = !BoundingBox.Intersection(a.GetBoundingBox(false), b.GetBoundingBox(false)).IsValid;
            if (apart && operation == BooleanOperation.Intersection) return new MeshGeometry(new double[0][], new int[0][], true);
            if (apart) return Joined(new[] { a.DuplicateMesh(), b.DuplicateMesh() }, units);

            double va = Math.Abs(a.Volume()), vb = Math.Abs(b.Volume());
            bool Plausible(Mesh m)
            {
                if (m == null || !m.IsClosed) return false;
                var v = Math.Abs(m.Volume());
                var slack = 1e-3 * (va + vb);
                return operation == BooleanOperation.Union ? v >= Math.Max(va, vb) - slack && v <= va + vb + slack : v <= Math.Min(va, vb) + slack;
            }
            Mesh Try(Mesh other)
            {
                var pieces = operation == BooleanOperation.Union ? Mesh.CreateBooleanUnion(new[] { a, other }) : Mesh.CreateBooleanIntersection(new[] { a }, new[] { other });
                if (pieces == null || pieces.Length == 0) return null;
                var joined = new Mesh();
                joined.Vertices.UseDoublePrecisionVertices = true;
                foreach (var piece in pieces)
                {
                    joined.Append(piece);
                    piece.Dispose();
                }
                return joined;
            }

            var result = Try(b);
            if (!Plausible(result))
            {
                result?.Dispose();
                using var moved = b.DuplicateMesh();
                var shift = 1e-5 * b.GetBoundingBox(false).Diagonal.Length;
                moved.Translate(new Vector3d(shift, 0.7 * shift, 0.3 * shift));
                result = Try(moved);
                if (!Plausible(result))
                {
                    result?.Dispose();
                    return null;
                }
            }
            using (result)
            {
                var mesh = DocumentGeometry.ToMesh(result, units);
                return mesh == null ? null : new MeshGeometry(mesh.Vertices, mesh.Faces, result.IsClosed);
            }
        }

        /// <summary>Separate closed meshes as one mesh in metres; disposes them.</summary>
        private static MeshGeometry Joined(Mesh[] pieces, DocumentUnits units)
        {
            using var joined = new Mesh();
            joined.Vertices.UseDoublePrecisionVertices = true;
            foreach (var piece in pieces)
            {
                joined.Append(piece);
                piece.Dispose();
            }
            var result = DocumentGeometry.ToMesh(joined, units);
            return result == null ? null : new MeshGeometry(result.Vertices, result.Faces, joined.IsClosed);
        }

        /// <summary>
        /// Colour-free body meshes of the element (document units) with openings subtracted, paired with their IFC colour data. A mesh the openings
        /// remove entirely is left out. <paramref name="failed"/> is true when a boolean failed; that mesh is kept uncut. <paramref name="items"/>
        /// says how each body item that is kept was cut, for <see cref="Preview"/>; its meshes are entries of the result.
        /// </summary>
        public static List<(Mesh Mesh, Colour Colour)> CutBody(Element element, DocumentUnits units, out bool failed, out List<ItemCut> items)
        {
            failed = false;
            items = new List<ItemCut>();
            var result = new List<(Mesh, Colour)>();
            var openingItems = element.Openings.SelectMany(o => o.Body).ToList();
            var openings = openingItems.Select(item => item.ToMesh()).ToList();
            var cutters = new List<(Mesh Mesh, BodyItem Item)>();
            try
            {
                for (int i = 0; i < openings.Count; i++)
                {
                    var cutter = DocumentGeometry.Welded(openings[i], units);
                    if (cutter.Faces.Count > 0) cutters.Add((cutter, openingItems[i]));
                    else cutter.Dispose();
                }

                foreach (var item in element.Body)
                {
                    var body = item.ToMesh();
                    var colour = element.DisplayColour(body);
                    var mesh = DocumentGeometry.Welded(body, units);
                    var first = result.Count;
                    var cutBy = new List<BodyItem>();
                    try
                    {
                        var box = mesh.GetBoundingBox(false);
                        var hits = cutters.Where(c => BoundingBox.Intersection(box, c.Mesh.GetBoundingBox(false)).IsValid).ToList();
                        if (hits.Count > 0)
                        {
                            // Rhino returns no pieces both for a failed boolean and for an empty difference.
                            if (MeshContainment.IsInside(body, openings, units.ToleranceMetres)) continue;
                            var cut = Mesh.CreateBooleanDifference(new[] { mesh }, hits.Select(h => h.Mesh));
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
                                cutBy.AddRange(hits.Select(h => h.Item));
                                continue;
                            }
                            failed = true;
                        }
                        result.Add((DocumentGeometry.Finish(mesh, null), colour));
                        mesh = null; // Ownership passes to the result.
                    }
                    finally
                    {
                        mesh?.Dispose();
                        if (result.Count > first)
                            items.Add(new ItemCut(item, cutBy, result.Skip(first).Select(r => r.Item1).ToList(), colour));
                    }
                }
            }
            catch
            {
                foreach (var entry in result) entry.Item1.Dispose();
                throw;
            }
            finally
            {
                foreach (var cutter in cutters) cutter.Mesh.Dispose();
            }
            return result;
        }

        /// <summary>
        /// The preview of a cut body item: its Brep minus the openings that cut it when it is a solid cut only by solids and Rhino makes
        /// that Brep, else its cut meshes. Brep booleans with faceted openings are not tried: they are slow and show the facets anyway.
        /// </summary>
        public static IEnumerable<PreviewPart> Preview(ItemCut cut, DocumentUnits units)
        {
            BrepPreview solid = null;
            if (!(cut.Item is MeshGeometry) && !cut.Cuts.Any(c => c is MeshGeometry))
                solid = BrepPreview.Of(cut.Cuts.Count == 0 ? cut.Item : new Core.Model.CutBody(cut.Item, cut.Cuts), units);
            return solid != null ? new[] { new PreviewPart(solid, null, cut.Colour) } : cut.Meshes.Select(m => new PreviewPart(null, m, cut.Colour));
        }

        /// <summary>How one body item of an element was cut: the openings' items that cut it (none when none reach it or the boolean failed) and its cut meshes (shared).</summary>
        internal sealed class ItemCut
        {
            public ItemCut(BodyItem item, IReadOnlyList<BodyItem> cuts, IReadOnlyList<Mesh> meshes, Colour colour)
            {
                Item = item;
                Cuts = cuts;
                Meshes = meshes;
                Colour = colour;
            }

            public BodyItem Item { get; }
            public IReadOnlyList<BodyItem> Cuts { get; }
            public IReadOnlyList<Mesh> Meshes { get; }
            public Colour Colour { get; }
        }
    }

    /// <summary>One part of an element preview, with its IFC display colour: a solid's Brep, or a mesh when there is no Brep. Shared: never change it.</summary>
    internal sealed class PreviewPart
    {
        public PreviewPart(BrepPreview solid, Mesh mesh, Colour colour)
        {
            Solid = solid;
            Mesh = mesh;
            Colour = colour;
        }

        /// <summary>The solid, or null for a mesh part.</summary>
        public BrepPreview Solid { get; }

        /// <summary>The mesh, or null for a solid part.</summary>
        public Mesh Mesh { get; }

        public Colour Colour { get; }

        public BoundingBox Bounds => Solid?.Bounds ?? Mesh.GetBoundingBox(false);

        public void DrawShaded(Rhino.Display.DisplayPipeline pipeline, Rhino.Display.DisplayMaterial material)
        {
            if (Solid != null) Solid.DrawShaded(pipeline, material);
            else pipeline.DrawMeshShaded(Mesh, material);
        }

        /// <summary>Brep edges always, as Grasshopper draws Breps; mesh edges only when Grasshopper's mesh edge preview is on.</summary>
        public void DrawWires(Rhino.Display.DisplayPipeline pipeline, System.Drawing.Color colour, int thickness)
        {
            if (Solid != null) Solid.DrawWires(pipeline, colour);
            else if (Grasshopper.CentralSettings.PreviewMeshEdges) pipeline.DrawMeshWires(Mesh, colour, thickness);
        }
    }
}
