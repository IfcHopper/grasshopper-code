using System;
using System.Drawing;
using Grasshopper.Kernel;

namespace IfcHopper.Types
{
    /// <summary>Units can be internalised: they are small and self-contained.</summary>
    public class UnitsParam : IfcPersistentParam<UnitsGoo>
    {
        public UnitsParam()
          : base("Units", "U", "IfcHopper project units.", GH_Exposure.secondary)
        {
        }

        protected override Bitmap Icon => Properties.Resources.UnitsParam;

        public override Guid ComponentGuid => new Guid("3d7b1e9a-c42f-4a86-b5d0-8e6f2a9c4b17");
    }
}
