using System;
using System.Drawing;
using Grasshopper.Kernel;

namespace IfcHopper.Types
{
    public class FacilityParam : IfcParam<FacilityGoo>
    {
        public FacilityParam()
          : base("Facility", "F", "IfcHopper facility.", GH_Exposure.primary)
        {
        }

        protected override Bitmap Icon => Properties.Resources.FacilityParam;

        public override Guid ComponentGuid => new Guid("2c7f9a4e-b13d-4e68-95a2-d0e6b8f3c571");
    }
}
