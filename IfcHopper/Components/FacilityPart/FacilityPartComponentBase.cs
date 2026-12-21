using System;
using System.Collections.Generic;
using System.Linq;
using Grasshopper.Kernel;
using IfcHopper.Core.Model;
using IfcHopper.Types;

namespace IfcHopper.Components
{
    /// <summary>Common inputs and output for the facility part components (Road Part, Bridge Part, ...).</summary>
    public abstract class FacilityPartComponentBase : CollapsibleComponent
    {
        protected FacilityPartComponentBase(string name, string description)
          : base(name, name, description, ComponentCategory.Tab, ComponentCategory.FacilityPart)
        {
        }

        /// <summary>Facility kind the part belongs to; <see cref="FacilityType.Facility"/> for IfcFacilityPartCommon.</summary>
        protected abstract FacilityType PartKind { get; }

        public override GH_Exposure Exposure => GH_Exposure.primary;

        protected override void RegisterInputParams(GH_InputParamManager pManager)
        {
            pManager.AddTextParameter("Name", "N", "Part name.", GH_ParamAccess.item, FacilityPart.GetDefaultName(PartKind));
            pManager.AddTextParameter("Description", "D", "Part description.", GH_ParamAccess.item);
            pManager.AddTextParameter("Type", "T",
                $"Predefined type: {string.Join(", ", FacilityPart.GetPredefinedTypes(PartKind))}. Other values are written as USERDEFINED with the value as object type.",
                GH_ParamAccess.item);
            pManager.AddTextParameter("Usage", "U",
                $"How the part divides the facility: {string.Join(", ", Enum.GetNames(typeof(FacilityUsage)))}.",
                GH_ParamAccess.item, FacilityUsage.NotDefined.ToString());
            pManager[1].Optional = true;
            pManager[2].Optional = true;
            pManager[3].Optional = true;
            pManager.AddParameter(new FacilityPartParam(), "Parts", "FP", $"Nested parts ({FacilityPart.GetIfcClass(PartKind)} or IfcFacilityPartCommon).", GH_ParamAccess.list);
            pManager[4].Optional = true;
            pManager.AddParameter(new SpaceParam(), "Spaces", "Sp", "Spaces in the part.", GH_ParamAccess.list);
            pManager.AddParameter(new ElementParam(), "Elements", "E", "Objects contained in the part.", GH_ParamAccess.list);
            pManager.AddParameter(new PropertySetParam(), ComponentPropertySets.Name, ComponentPropertySets.NickName, ComponentPropertySets.Description, GH_ParamAccess.list);
            ComponentClassifications.RegisterInput(this, ComponentClassifications.Description);
            ComponentPlacement.RegisterInput(this, ComponentPlacement.Description);
            pManager.AddTextParameter(ComponentGlobalId.Name, ComponentGlobalId.NickName, ComponentGlobalId.Description, GH_ParamAccess.item);
            pManager.AddParameter(new AlignmentParam(), ComponentAlignments.ReferencesName, ComponentAlignments.ReferencesNickName, ComponentAlignments.ReferencesDescription("part"), GH_ParamAccess.list);
            for (int i = 5; i < 12; i++) pManager[i].Optional = true;
        }

        protected override bool IsAdvancedInput(IGH_Param parameter) => base.IsAdvancedInput(parameter) || ComponentAlignments.IsReferences(parameter);

        protected override void RegisterOutputParams(GH_OutputParamManager pManager)
        {
            pManager.AddParameter(new FacilityPartParam(), Name, "FP", $"IfcHopper facility part ({FacilityPart.GetIfcClass(PartKind)}).", GH_ParamAccess.item);
        }

        protected override void SolveInstance(IGH_DataAccess DA)
        {
            string description = null, type = null, usageText = null;
            if (!TryReadName(DA, 0, out string name)) return;
            DA.GetData(1, ref description);
            DA.GetData(2, ref type);
            DA.GetData(3, ref usageText);

            var usage = FacilityUsage.NotDefined;
            if (!ComponentInputs.ReadUsage(this, usageText, ref usage)) return;

            var part = new FacilityPart(PartKind, name) { Description = ComponentInputs.NormalizeText(description), Usage = usage };
            if (!part.SetType(type))
                AddRuntimeMessage(GH_RuntimeMessageLevel.Remark, $"'{type}' is not a predefined type; written as USERDEFINED.");
            part.Parts.AddRange(ComponentInputs.AcceptedParts(this, part.IfcClass, part.Accepts,
                ComponentInputs.ValidItems<FacilityPart>(DA, 4)));
            if (!ApplyIdentityAndMetadata(DA, part, 10, 7, 9)) return;
            part.Spaces.AddRange(ComponentInputs.ValidItems<Space>(DA, 5));
            part.Elements.AddRange(ComponentInputs.ValidItems<Element>(DA, 6));
            part.ReferencedAlignments.AddRange(ComponentInputs.ValidItems<Alignment>(DA, 11));
            DA.SetData(0, new FacilityPartGoo(part));
        }
    }
}
