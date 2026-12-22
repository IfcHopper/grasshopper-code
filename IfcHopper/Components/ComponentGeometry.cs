using System.Collections.Generic;
using System.Linq;
using Grasshopper.Kernel;
using Grasshopper.Kernel.Types;
using IfcHopper.Core.Model;
using Rhino.DocObjects;

namespace IfcHopper.Components
{
    /// <summary>Geometry input of object components (world geometry in document units, faceted to meshes).</summary>
    internal static class ComponentGeometry
    {
        public const string Name = "Geometry";
        public const string NickName = "G";
        public const string Description = "Body geometry in world coordinates. Meshes are kept; Breps, extrusions, surfaces and SubDs are faceted; block instances are exploded.";

        /// <summary>The Geometry description of the 1.2 components, which keep solids.</summary>
        public const string BodyDescription = "Body geometry in world coordinates: IfcHopper solids (e.g. from Extrusion) are written as solids, meshes as meshes; " +
            "Breps, extrusions, surfaces and SubDs are faceted; block instances are exploded.";

        public const string ColourName = "Colour";
        public const string ColourNickName = "Col";
        public const string ColourDescription = "Surface colour data of the geometry (IfcStyledItem); alpha sets transparency. Stored for IFC export/bake; use Custom Preview to display colours explicitly.";

        /// <summary>A body item as output data: a mesh as a Rhino mesh (document units, colour-free), anything else as an IfcHopper solid.</summary>
        public static IGH_Goo ToGoo(BodyItem item, DocumentUnits units) =>
            item is MeshGeometry mesh ? new GH_Mesh(DocumentGeometry.ToRhino(mesh, units)) : (IGH_Goo)new Types.SolidGoo(item);

        /// <summary>
        /// The element's body items, each item that an opening's body reaches (by bounding boxes) as a cut body of the item minus those
        /// opening items, in world coordinates. The file keeps the body uncut; this is what the element looks like.
        /// </summary>
        public static List<BodyItem> CutByOpenings(Element element)
        {
            var cuts = element.Openings.SelectMany(o => o.Body).Select(c => (Item: c, Box: Box(c))).ToList();
            return element.Body.Select(item =>
            {
                if (cuts.Count == 0) return item;
                var box = Box(item);
                var reaching = cuts.Where(c => Overlap(box, c.Box)).Select(c => c.Item).ToList();
                return reaching.Count == 0 ? item : new CutBody(item, reaching);
            }).ToList();
        }

        private static (double[] Min, double[] Max) Box(BodyItem item)
        {
            var vertices = item.ToMesh().Vertices;
            var min = new[] { double.MaxValue, double.MaxValue, double.MaxValue };
            var max = new[] { double.MinValue, double.MinValue, double.MinValue };
            foreach (var v in vertices)
                for (int i = 0; i < 3; i++)
                {
                    min[i] = System.Math.Min(min[i], v[i]);
                    max[i] = System.Math.Max(max[i], v[i]);
                }
            return (min, max);
        }

        private static bool Overlap((double[] Min, double[] Max) a, (double[] Min, double[] Max) b) =>
            Enumerable.Range(0, 3).All(i => a.Min[i] <= b.Max[i] && b.Min[i] <= a.Max[i]);

        /// <summary>The colour at <paramref name="index"/>, or null when the input is empty.</summary>
        public static Colour ReadColour(IGH_DataAccess DA, int index)
        {
            var color = System.Drawing.Color.Empty;
            return DA.GetData(index, ref color) ? DocumentGeometry.ToColour(color) : null;
        }

        /// <summary>
        /// The body items at <paramref name="index"/>: solids when <paramref name="keepSolids"/>, else meshes; items that cannot be meshed are
        /// skipped with a warning.
        /// </summary>
        public static List<BodyItem> Read(GH_Component component, IGH_DataAccess DA, int index, bool keepSolids = false)
        {
            var geometry = new List<IGH_GeometricGoo>();
            DA.GetDataList(index, geometry);
            return Read(component, geometry, keepSolids);
        }

        public const string TypeDescription =
            "Body geometry in type coordinates, written as a representation map: meshes, Breps, extrusions, surfaces and SubDs (faceted), " +
            "or a block definition or instance (the objects of its definition; nested blocks are flattened).";

        /// <summary>The type Geometry description of the 1.2 components, which keep solids.</summary>
        public const string TypeBodyDescription =
            "Body geometry in type coordinates, written as a representation map: IfcHopper solids (as solids), meshes, Breps, extrusions, surfaces " +
            "and SubDs (faceted), or a block definition or instance (the objects of its definition; nested blocks are flattened).";

        /// <summary>
        /// Type geometry of the input at <paramref name="index"/>: geometry, or the objects of block definitions in block coordinates. Solids
        /// stay solids when <paramref name="keepSolids"/>, else they are faceted, as the 1.0 components do.
        /// </summary>
        public static List<BodyItem> ReadType(GH_Component component, IGH_DataAccess DA, int index, out InstanceDefinition firstBlock, bool keepSolids = false)
        {
            var data = new List<IGH_Goo>();
            DA.GetDataList(index, data);
            var units = DocumentUnits.For(component);
            var items = new List<BodyItem>();
            firstBlock = null;
            foreach (var goo in data.Where(g => g != null))
            {
                if (DocumentBlocks.Find(goo, units) is InstanceDefinition block)
                {
                    firstBlock = firstBlock ?? block;
                    items.AddRange(DocumentBlocks.Meshes(block, Rhino.Geometry.Transform.Identity, units));
                }
                else if (goo is IGH_GeometricGoo geometry) items.AddRange(Read(component, new[] { geometry }, keepSolids));
                else component.AddRuntimeMessage(GH_RuntimeMessageLevel.Warning, $"{goo.TypeName} is not geometry or a block and is ignored.");
            }
            return items;
        }

        /// <summary>
        /// Body items of geometry items: IfcHopper solids as they are when <paramref name="keepSolids"/>, everything else as meshes; block
        /// instances are exploded and items that cannot be meshed are skipped with a warning.
        /// </summary>
        public static List<BodyItem> Read(GH_Component component, IEnumerable<IGH_GeometricGoo> geometry, bool keepSolids = false)
        {
            var units = DocumentUnits.For(component);
            var meshes = new List<BodyItem>();
            foreach (var goo in geometry)
            {
                if (goo == null) continue;
                if (goo is Types.SolidGoo solid && solid.Value != null)
                {
                    meshes.Add(keepSolids ? solid.Value : solid.Value.ToMesh());
                    continue;
                }
                if (goo is GH_InstanceReference instance && DocumentBlocks.Find(instance, units) is InstanceDefinition block)
                {
                    meshes.AddRange(DocumentBlocks.Meshes(block, instance.Value.Xform, units));
                    continue;
                }
                var mesh = DocumentGeometry.ToMesh(GH_Convert.ToGeometryBase(goo), units);
                if (mesh != null) meshes.Add(mesh);
                else component.AddRuntimeMessage(GH_RuntimeMessageLevel.Warning, $"{goo.TypeName} cannot be converted to a mesh and is ignored.");
            }
            return meshes;
        }
    }
}
