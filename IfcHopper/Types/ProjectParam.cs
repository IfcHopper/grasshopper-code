using System;
using System.Drawing;
using Grasshopper.Kernel;

namespace IfcHopper.Types
{
    public class ProjectParam : IfcParam<ProjectGoo>
    {
        public ProjectParam()
          : base("Project", "Pr", "IfcHopper project.", GH_Exposure.primary)
        {
        }

        protected override Bitmap Icon => Properties.Resources.ProjectParam;

        public override Guid ComponentGuid => new Guid("c3a7e2f1-58b4-4d09-9e1c-7f2b6a4d8e51");
    }
}
