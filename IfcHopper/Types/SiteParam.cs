using System;
using System.Drawing;
using Grasshopper.Kernel;

namespace IfcHopper.Types
{
    public class SiteParam : IfcParam<SiteGoo>
    {
        public SiteParam()
          : base("Site", "Si", "IfcHopper site.", GH_Exposure.primary)
        {
        }

        protected override Bitmap Icon => Properties.Resources.SiteParam;

        public override Guid ComponentGuid => new Guid("5b2e8f41-9c3d-4a76-b18e-0d7f3a6c2e95");
    }
}
