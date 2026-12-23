using System;
using System.Drawing;
using GH_IO.Serialization;
using Grasshopper.Kernel;
using Rhino.Geometry;

namespace IfcHopper.Types
{
    /// <summary>Half space parameter: previews half spaces (a square of the plane and an arrow into the half space); half spaces can be internalised.</summary>
    public class HalfSpaceParam : IfcPersistentParam<HalfSpaceGoo>, IGH_PreviewObject
    {
        public HalfSpaceParam()
          : base("Half Space", "H",
              "IfcHopper half space (IfcHalfSpaceSolid): the side of a plane that Clip cuts away, previewed as a square of the plane with an arrow into it. Can be internalised.",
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

        public void DrawViewportMeshes(IGH_PreviewArgs args) { }

        protected override Bitmap Icon => Properties.Resources.HalfSpaceParam;

        public override Guid ComponentGuid => new Guid("c6a59b4d-be97-4c12-9bae-c73ac254b927");
    }
}
