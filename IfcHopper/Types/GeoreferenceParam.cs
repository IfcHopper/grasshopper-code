using System;
using System.Drawing;
using Grasshopper.Kernel;

namespace IfcHopper.Types
{
    /// <summary>Georeferences can be internalised: they are small and self-contained.</summary>
    public class GeoreferenceParam : IfcPersistentParam<GeoreferenceGoo>
    {
        public GeoreferenceParam()
          : base("Georeference", "Geo", "IfcHopper georeference. Connect a value from the Georeference component, then internalise it to save it on this parameter.", GH_Exposure.secondary)
        {
        }

        protected override Bitmap Icon => Properties.Resources.GeoreferenceParam;

        public override Guid ComponentGuid => new Guid("c5d8f2a1-7e43-4b96-8a0f-2d6b9e1c4f37");
    }
}
