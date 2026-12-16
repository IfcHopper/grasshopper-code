using System;
using System.Drawing;
using Grasshopper.Kernel;

namespace IfcHopper.Types
{
    public class AlignmentLayoutParam : IfcParam<AlignmentLayoutGoo>
    {
        public AlignmentLayoutParam()
          : base("Alignment Layout", "La", "Horizontal, vertical or cant layout of an alignment.", GH_Exposure.tertiary)
        {
        }

        protected override Bitmap Icon => Properties.Resources.AlignmentLayoutParam;

        public override Guid ComponentGuid => new Guid("7e93b6d5-20af-4c18-b5f4-92c6e17d4a3b");
    }
}
