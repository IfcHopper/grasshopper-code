using System;
using System.Drawing;
using Grasshopper.Kernel;

namespace IfcHopper.Types
{
    public class SpaceParam : IfcParam<SpaceGoo>
    {
        public SpaceParam()
          : base("Space", "Sp", "IfcHopper space.", GH_Exposure.primary)
        {
        }

        protected override Bitmap Icon => Properties.Resources.SpaceParam;

        public override Guid ComponentGuid => new Guid("211b05b1-5e98-4adb-97d1-3c1c99a166cc");
    }
}
