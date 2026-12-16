using System;
using System.Drawing;
using Grasshopper.Kernel;

namespace IfcHopper.Types
{
    public class ReferentParam : IfcParam<ReferentGoo>
    {
        public ReferentParam()
          : base("Referent", "Re", "IfcHopper referent: a point along an alignment.", GH_Exposure.tertiary)
        {
        }

        protected override Bitmap Icon => Properties.Resources.ReferentParam;

        public override Guid ComponentGuid => new Guid("d08a5c37-f1e4-4926-a7b3-6e4d82c90f1b");
    }
}
