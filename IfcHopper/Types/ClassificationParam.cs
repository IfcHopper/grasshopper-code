using System;
using System.Drawing;
using Grasshopper.Kernel;

namespace IfcHopper.Types
{
    public class ClassificationParam : IfcParam<ClassificationGoo>
    {
        public ClassificationParam()
          : base("Classification", "Cl", "IfcHopper classification reference (IfcClassificationReference).", GH_Exposure.secondary)
        {
        }

        protected override Bitmap Icon => Properties.Resources.ClassificationParam;

        public override Guid ComponentGuid => new Guid("7332e1b5-4fc7-4e78-aaf8-c187d360404d");
    }
}
