using System;
using System.Collections.Generic;
using System.Drawing;
using GH_IO.Serialization;
using Grasshopper.Kernel;
using Rhino;
using Rhino.DocObjects;
using Rhino.Geometry;

namespace IfcHopper.Types
{
    /// <summary>Solid parameter: previews and bakes solids as their Breps; solids can be internalised.</summary>
    public class SolidParam : IfcPersistentParam<SolidGoo>, IGH_PreviewObject, IGH_BakeAwareObject
    {
        public SolidParam()
          : base("Solid", "S", "IfcHopper solid (e.g. IfcExtrudedAreaSolid, IfcRevolvedAreaSolid), previewed as its Brep. Casts to a Brep. Can be internalised.",
              GH_Exposure.quarternary)
        {
        }

        public bool Hidden { get; set; }

        public override bool Read(GH_IReader reader)
        {
            // GH_ActiveObject writes Hidden. Read it explicitly, as PlacementParam does (#40).
            Hidden = reader.ItemExists("Hidden") && reader.GetBoolean("Hidden");
            return base.Read(reader);
        }

        public bool IsPreviewCapable => true;

        public BoundingBox ClippingBox => Preview_ComputeClippingBox();

        public void DrawViewportWires(IGH_PreviewArgs args) => Preview_DrawWires(args);

        public void DrawViewportMeshes(IGH_PreviewArgs args) => Preview_DrawMeshes(args);

        public bool IsBakeCapable => !m_data.IsEmpty;

        public void BakeGeometry(RhinoDoc doc, List<Guid> obj_ids) => BakeGeometry(doc, null, obj_ids);

        public void BakeGeometry(RhinoDoc doc, ObjectAttributes att, List<Guid> obj_ids)
        {
            foreach (var goo in m_data.AllData(true))
                if (goo is SolidGoo solid && solid.BakeGeometry(doc, att, out var id)) obj_ids.Add(id);
        }

        protected override Bitmap Icon => Properties.Resources.SolidParam;

        public override Guid ComponentGuid => new Guid("e7cfd109-e882-4a33-90fb-8d0d9bfbbc5f");
    }
}
