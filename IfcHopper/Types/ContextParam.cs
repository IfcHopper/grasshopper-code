using System;
using System.Drawing;
using Grasshopper.Kernel;

namespace IfcHopper.Types
{
    /// <summary>Contexts can be internalised: they are small and self-contained.</summary>
    public class ContextParam : IfcPersistentParam<ContextGoo>
    {
        public ContextParam()
          : base("Context", "Cx", "IfcHopper representation context. Connect a value from the Context component, then internalise it to save it on this parameter.", GH_Exposure.secondary)
        {
        }

        protected override Bitmap Icon => Properties.Resources.ContextParam;

        public override Guid ComponentGuid => new Guid("6a3f9c2d-8e14-4b75-a0d6-e5b2c7f1d483");
    }
}
