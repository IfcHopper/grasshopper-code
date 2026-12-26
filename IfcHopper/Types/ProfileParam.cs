using System;
using System.Drawing;
using GH_IO.Serialization;
using Grasshopper.Kernel;
using Rhino.Geometry;

namespace IfcHopper.Types
{
    /// <summary>Profile parameter: previews profiles in the world XY plane; profiles can be internalised.</summary>
    public class ProfileParam : IfcPersistentParam<ProfileGoo>, IGH_PreviewObject
    {
        public ProfileParam()
          : base("Profile", "Pf", "IfcHopper profile (IfcProfileDef): the cross section of swept solids, previewed in the world XY plane. Can be internalised.",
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

        protected override Bitmap Icon => Properties.Resources.ProfileParam;

        public override Guid ComponentGuid => new Guid("76047530-82a6-4bac-99b0-8fe0df8affd5");
    }
}
