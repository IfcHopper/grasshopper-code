using System.Drawing;
using IfcHopper.Core.Model;
using Rhino.Display;
using Rhino.Geometry;

namespace IfcHopper
{
    /// <summary>
    /// The preview of one solid body item, in document units: its Brep (<see cref="SolidBreps"/>) and a render mesh made from it once, so
    /// that previews show solids as Rhino shows Breps (smooth shading and edges, not the IFC faceting) without meshing while drawing.
    /// </summary>
    /// <remarks>
    /// Shared by every preview of the item (<see cref="CutBodies"/>, <see cref="Types.SolidGoo"/>): never change <see cref="Brep"/> or
    /// <see cref="Mesh"/>, and duplicate them before handing them out as data. Not disposed: entries live as long as the cache that holds
    /// them and are then left to the garbage collector, like the cached cut meshes.
    /// </remarks>
    internal sealed class BrepPreview
    {
        private BrepPreview(Brep brep, Mesh mesh, Polyline[] edges)
        {
            Brep = brep;
            Mesh = mesh;
            _edges = edges;
            Bounds = brep.GetBoundingBox(false);
        }

        /// <summary>The solid Brep; shared, never change it.</summary>
        public Brep Brep { get; }

        /// <summary>The render mesh of <see cref="Brep"/> (Rhino's fast render mesh settings); shared, never change it.</summary>
        public Mesh Mesh { get; }

        /// <summary>The bounding box of the Brep.</summary>
        public BoundingBox Bounds { get; }

        /// <summary>The Brep's edges as polylines, made once so that drawing them neither tessellates curves nor uses Rhino's 2 px Brep wires.</summary>
        private readonly Polyline[] _edges;

        /// <summary>
        /// The preview of <paramref name="item"/> (a solid or a cut body), or null when it has no Brep (meshes, booleans Rhino cannot do) or
        /// the Brep meshes to nothing; callers then preview the item's mesh.
        /// </summary>
        public static BrepPreview Of(BodyItem item, DocumentUnits units)
        {
            if (item == null || item is MeshGeometry) return null;
            var brep = SolidBreps.Of(item, units);
            if (brep == null || !brep.IsValid || brep.Faces.Count == 0) return null;
            var mesh = RenderMesh(brep);
            return mesh == null ? null : new BrepPreview(brep, mesh, Edges(brep, units));
        }

        /// <summary>
        /// The render mesh, made near the origin and moved back with double precision vertices: meshing far from the origin would round
        /// survey coordinates to single precision, as <see cref="DocumentGeometry"/> avoids for meshes (#19).
        /// </summary>
        private static Mesh RenderMesh(Brep brep)
        {
            var offset = new Vector3d(brep.GetBoundingBox(false).Center);
            Mesh[] faces;
            using (var local = brep.DuplicateBrep())
            {
                local.Translate(-offset);
                faces = Mesh.CreateFromBrep(local, MeshingParameters.FastRenderMesh);
            }
            if (faces == null) return null;
            var mesh = new Mesh();
            mesh.Vertices.UseDoublePrecisionVertices = true;
            foreach (var face in faces)
            {
                if (face == null) continue;
                mesh.Append(face);
                face.Dispose();
            }
            if (mesh.Faces.Count == 0)
            {
                mesh.Dispose();
                return null;
            }
            if (mesh.Normals.Count != mesh.Vertices.Count) mesh.Normals.ComputeNormals();
            mesh.Translate(offset);
            return mesh;
        }

        /// <summary>
        /// The edges as polylines within the document tolerance (straight edges stay two points). An edge that cannot be made a polyline
        /// is left out of the wires; the shading still shows it.
        /// </summary>
        private static Polyline[] Edges(Brep brep, DocumentUnits units)
        {
            var tolerance = System.Math.Max(units.FromMetres(units.ToleranceMetres), 1e-6);
            var edges = new System.Collections.Generic.List<Polyline>();
            foreach (var edge in brep.Edges)
            {
                using var polyline = edge.ToPolyline(0, 0, Rhino.RhinoMath.ToRadians(5), 0, 0, tolerance, 0, 0, true);
                if (polyline != null && polyline.TryGetPolyline(out var points) && points.Count > 1) edges.Add(points);
            }
            return edges.ToArray();
        }

        /// <summary>Draws the shaded render mesh.</summary>
        public void DrawShaded(DisplayPipeline pipeline, DisplayMaterial material) => pipeline.DrawMeshShaded(Mesh, material);

        /// <summary>Draws the Brep's edges, 1 px wide (no isocurves).</summary>
        public void DrawWires(DisplayPipeline pipeline, Color colour)
        {
            foreach (var edge in _edges) pipeline.DrawPolyline(edge, colour, 1);
        }
    }
}
