using System;
using System.Drawing;
using Grasshopper.Kernel;

namespace IfcHopper.Types
{
    public class AlignmentParam : IfcParam<AlignmentGoo>
    {
        public AlignmentParam()
          : base("Alignment", "Al", "IfcHopper alignment.", GH_Exposure.tertiary)
        {
        }

        protected override Bitmap Icon => Properties.Resources.AlignmentParam;

        public override Guid ComponentGuid => new Guid("c41f7a0e-6b52-4d39-8e7c-15a9d3f0b284");
    }
}
