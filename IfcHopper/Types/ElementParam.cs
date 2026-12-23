using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using GH_IO.Serialization;
using Grasshopper.Kernel;
using Rhino;
using Rhino.DocObjects;
using Rhino.Geometry;

namespace IfcHopper.Types
{
    /// <summary>Element parameter; previews and bakes the body geometry of its elements, also as a component output.</summary>
    public class ElementParam : IfcParam<ElementGoo>, IGH_PreviewObject, IGH_BakeAwareObject
    {
        public ElementParam()
          : base("Element", "E", "IfcHopper element. Standard Grasshopper preview; use Custom Preview with geometry and Colour or Material to apply styles explicitly.", GH_Exposure.secondary)
        {
            // Self-subscription: the handler lives exactly as long as this parameter.
            ObjectChanged += ElementPreviews.OnObjectChanged;
            ElementPreviews.WatchUnits();
        }

        public bool Hidden { get; set; }

        public bool IsPreviewCapable => true;

        public BoundingBox ClippingBox
        {
            get
            {
                var units = DocumentUnits.For(this);
                var bounds = BoundingBox.Empty;
                foreach (var goo in m_data.AllData(true))
                    if (goo is ElementGoo element) bounds.Union(element.Bounds(units));
                return bounds;
            }
        }

        /// <summary>Use Grasshopper's standard preview and selection materials. IFC styles are applied only by an explicit preview workflow.</summary>
        public void DrawViewportMeshes(IGH_PreviewArgs args) => Preview_DrawMeshes(args);

        public void DrawViewportWires(IGH_PreviewArgs args) => Preview_DrawWires(args);

        /// <summary>
        /// Prepares the cut meshes of the elements at the end of the solve when they will be drawn, so that the display pipeline
        /// only draws them (#55). A hidden or locked parameter, or one owned by a hidden or locked component, prepares nothing.
        /// </summary>
        public override void PostProcessData()
        {
            base.PostProcessData();
            PrepareMeshes();
        }

        /// <summary>Computes the shared cut meshes of the elements now when this parameter's preview is visible; see <see cref="CutBodies"/>.</summary>
        internal void PrepareMeshes()
        {
            if (Hidden || Locked) return;
            var owner = Attributes?.GetTopLevel?.DocObject as GH_Component;
            if (owner != null && (owner.Hidden || owner.Locked)) return;
            IGH_ActiveObject reporter = owner == null ? this : owner;
            var units = DocumentUnits.For(this);
            foreach (var goo in m_data.AllData(true))
            {
                var warning = (goo as ElementGoo)?.PrepareMeshes(units);
                if (warning != null && !reporter.RuntimeMessages(GH_RuntimeMessageLevel.Warning).Contains(warning))
                    reporter.AddRuntimeMessage(GH_RuntimeMessageLevel.Warning, warning);
            }
        }

        public bool IsBakeCapable => !m_data.IsEmpty;

        public void BakeGeometry(RhinoDoc doc, List<Guid> obj_ids) => BakeGeometry(doc, null, obj_ids);

        /// <summary>Bakes elements that place their type's geometry as block instances; off bakes every element as its own geometry.</summary>
        public bool BakeAsBlocks { get; set; } = true;

        /// <summary>Bakes solids as meshes, one joined mesh per element, as 1.1 did; off (the default) bakes solids as Breps.</summary>
        public bool BakeAsMeshes { get; set; }

        public void BakeGeometry(RhinoDoc doc, ObjectAttributes att, List<Guid> obj_ids)
        {
            foreach (var goo in m_data.AllData(true))
                (goo as ElementGoo)?.Bake(doc, att, BakeAsBlocks, BakeAsMeshes, obj_ids);
        }

        public override void AppendAdditionalMenuItems(ToolStripDropDown menu)
        {
            base.AppendAdditionalMenuItems(menu);
            Menu_AppendItem(menu, "Bake as blocks", (s, e) =>
            {
                RecordUndoEvent("Bake as blocks");
                BakeAsBlocks = !BakeAsBlocks;
            }, true, BakeAsBlocks).ToolTipText = "Bake elements that place their type's geometry as instances of a block definition per type.";
            Menu_AppendItem(menu, "Bake as meshes", (s, e) =>
            {
                RecordUndoEvent("Bake as meshes");
                BakeAsMeshes = !BakeAsMeshes;
            }, true, BakeAsMeshes).ToolTipText = "Bake solids and Breps as meshes, one mesh per element, as IfcHopper 1.1 did. Off: solids bake as Breps, grouped per element.";
        }

        public override bool Write(GH_IWriter writer)
        {
            // GH_ActiveObject.Write already stores "Hidden" when the preview is hidden. Writing it here as well threw
            // "Item with this name already exists", and Grasshopper then left the whole owning object out of the saved
            // file (#40). Older files may contain "Hidden" = false written by this class; Read accepts both.
            writer.SetBoolean("BakeAsBlocks", BakeAsBlocks);
            writer.SetBoolean("BakeAsMeshes", BakeAsMeshes);
            return base.Write(writer);
        }

        public override bool Read(GH_IReader reader)
        {
            Hidden = reader.ItemExists("Hidden") && reader.GetBoolean("Hidden");
            BakeAsBlocks = !reader.ItemExists("BakeAsBlocks") || reader.GetBoolean("BakeAsBlocks");
            BakeAsMeshes = reader.ItemExists("BakeAsMeshes") && reader.GetBoolean("BakeAsMeshes");
            return base.Read(reader);
        }

        protected override Bitmap Icon => Properties.Resources.ElementParam;

        public override Guid ComponentGuid => new Guid("b7d4e2a9-5f1c-4836-9a0e-c3f8d6b1e275");
    }
}
