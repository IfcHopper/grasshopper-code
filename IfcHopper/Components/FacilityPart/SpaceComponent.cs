using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using Grasshopper.Kernel;
using IfcHopper.Core.Model;
using IfcHopper.Types;

namespace IfcHopper.Components
{
    public class SpaceComponent : CollapsibleComponent
    {
        public SpaceComponent()
          : base("Space", "Space",
              "Creates an IFC space (IfcSpace), e.g. a room. Connect it to a site, facility, storey, facility part or space.",
              ComponentCategory.Tab, ComponentCategory.FacilityPart)
        {
        }

        public override GH_Exposure Exposure => GH_Exposure.primary;

        protected override void RegisterInputParams(GH_InputParamManager pManager)
        {
            pManager.AddTextParameter("Name", "N", "Space name.", GH_ParamAccess.item, Space.DefaultName);
            pManager.AddTextParameter("Description", "D", "Space description.", GH_ParamAccess.item);
            pManager.AddTextParameter("Type", "T",
                $"Predefined type: {string.Join(", ", new Space().PredefinedTypes)}. Other values are written as USERDEFINED with the value as object type.",
                GH_ParamAccess.item);
            pManager.AddParameter(new SpaceParam(), "Spaces", "Sp", "Nested (partial) spaces.", GH_ParamAccess.list);
            pManager.AddParameter(new ElementParam(), "Elements", "E", "Objects contained in the space.", GH_ParamAccess.list);
            pManager.AddParameter(new PropertySetParam(), ComponentPropertySets.Name, ComponentPropertySets.NickName, ComponentPropertySets.Description, GH_ParamAccess.list);
            ComponentClassifications.RegisterInput(this, ComponentClassifications.Description);
            ComponentPlacement.RegisterInput(this, ComponentPlacement.Description);
            pManager.AddTextParameter(ComponentGlobalId.Name, ComponentGlobalId.NickName, ComponentGlobalId.Description, GH_ParamAccess.item);
            for (int i = 1; i < 9; i++) pManager[i].Optional = true;
        }

        protected override void RegisterOutputParams(GH_OutputParamManager pManager)
        {
            pManager.AddParameter(new SpaceParam(), "Space", "Sp", "IfcHopper space.", GH_ParamAccess.item);
        }

        protected override void SolveInstance(IGH_DataAccess DA)
        {
            string description = null, type = null;
            if (!TryReadName(DA, 0, out string name)) return;
            DA.GetData(1, ref description);
            DA.GetData(2, ref type);

            var space = new Space(name) { Description = ComponentInputs.NormalizeText(description) };
            if (!space.SetType(type))
                AddRuntimeMessage(GH_RuntimeMessageLevel.Remark, $"'{type}' is not a predefined type; written as USERDEFINED.");
            space.Spaces.AddRange(ComponentInputs.ValidItems<Space>(DA, 3));
            space.Elements.AddRange(ComponentInputs.ValidItems<Element>(DA, 4));
            if (!ApplyIdentityAndMetadata(DA, space, 8, 5, 7)) return;
            DA.SetData(0, new SpaceGoo(space));
        }

        protected override Bitmap Icon => Properties.Resources.Space;

        public override Guid ComponentGuid => new Guid("e7113307-9566-4c50-8150-a5f8f24551a2");
    }
}
