using System;
using System.Drawing;
using Grasshopper.Kernel;

namespace IfcHopper.Types
{
    public class ModelParam : IfcParam<ModelGoo>
    {
        public ModelParam()
          : base("Model", "M", "IfcHopper model.", GH_Exposure.primary)
        {
        }

        protected override Bitmap Icon => Properties.Resources.ModelParam;

        public override Guid ComponentGuid => new Guid("8d14b6c9-2e7a-4f3b-a5d8-61c0e9f4b237");
    }
}
