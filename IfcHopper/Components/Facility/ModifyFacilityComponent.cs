using System;
using System.Drawing;
using System.Linq;
using Grasshopper.Kernel;
using IfcHopper.Core.Model;
using IfcHopper.Types;

namespace IfcHopper.Components
{
    public class ModifyFacilityComponent : ModifyComponentBase<Facility, FacilityGoo>
    {
        private static class Input
        {
            public const int Type = 3;
            public const int Storeys = 4;
            public const int Parts = 5;
            public const int Spaces = 6;
            public const int Elements = 7;
            public const int Alignments = 11;
        }

        public ModifyFacilityComponent()
          : base("Modify Facility", "ModFacility",
              "Edits any IFC facility. Unconnected inputs keep their value; the GlobalId is kept.",
              ComponentCategory.Facility)
        {
        }

        public override GH_Exposure Exposure => GH_Exposure.tertiary;

        protected override void RegisterInputParams(GH_InputParamManager pManager)
        {
            pManager.AddParameter(new FacilityParam(), "Facility", "F", "IfcHopper facility to edit.", GH_ParamAccess.item);
            RegisterCommonInputs(pManager);
            pManager[pManager.AddTextParameter("Type", "T", "New predefined type (bridges, roads, railways, marine facilities). Unconnected: unchanged. Connected but empty: clears the type.", GH_ParamAccess.item)].Optional = true;
            pManager[pManager.AddParameter(new StoreyParam(), "Storeys", "St", "Storeys (buildings only)." + ChildListNote, GH_ParamAccess.list)].Optional = true;
            pManager[pManager.AddParameter(new FacilityPartParam(), "Parts", "FP", "Facility parts." + ChildListNote, GH_ParamAccess.list)].Optional = true;
            pManager[pManager.AddParameter(new SpaceParam(), "Spaces", "Sp", "Spaces directly in the facility." + ChildListNote, GH_ParamAccess.list)].Optional = true;
            pManager[pManager.AddParameter(new ElementParam(), "Elements", "E", "Objects contained directly in the facility." + ChildListNote, GH_ParamAccess.list)].Optional = true;
            pManager[pManager.AddParameter(new PropertySetParam(), ComponentPropertySets.Name, ComponentPropertySets.NickName, ComponentPropertySets.ModifyDescription, GH_ParamAccess.list)].Optional = true;
            ComponentClassifications.RegisterInput(this, ComponentClassifications.ModifyDescription);
            ComponentPlacement.RegisterInput(this, ComponentPlacement.ModifyDescription);
            pManager[pManager.AddParameter(new AlignmentParam(), ComponentAlignments.ReferencesName, ComponentAlignments.ReferencesNickName,
                ComponentAlignments.ReferencesDescription("facility") + ComponentAlignments.ModifyReferencesNote, GH_ParamAccess.list)].Optional = true;
        }

        protected override bool IsAdvancedInput(IGH_Param parameter) => base.IsAdvancedInput(parameter) || ComponentAlignments.IsReferences(parameter);

        protected override void RegisterOutputParams(GH_OutputParamManager pManager)
        {
            pManager.AddParameter(new FacilityParam(), "Facility", "F", "Edited IfcHopper facility.", GH_ParamAccess.item);
        }

        protected override bool Edit(IGH_DataAccess DA, Facility facility)
        {
            if (!ChildListsValid(DA, Input.Storeys, Input.Parts, Input.Spaces, Input.Elements, Input.Alignments)) return false;

            ApplyType(DA, Input.Type, facility);

            if (facility is Building building) ReplaceList(DA, Input.Storeys, building.Storeys);
            else if (ComponentInputs.IsSupplied(Params.Input[Input.Storeys]))
                AddRuntimeMessage(GH_RuntimeMessageLevel.Warning, $"{facility.IfcClass} has no storeys; Storeys is ignored.");

            if (ReplaceList(DA, Input.Parts, facility.Parts))
            {
                var accepted = ComponentInputs.AcceptedParts(this, facility.IfcClass, facility.Accepts, facility.Parts).ToList();
                facility.Parts.Clear();
                facility.Parts.AddRange(accepted);
            }
            ReplaceList(DA, Input.Spaces, facility.Spaces);
            ReplaceList(DA, Input.Elements, facility.Elements);
            ReplaceList(DA, Input.Alignments, facility.ReferencedAlignments);
            return true;
        }

        protected override Bitmap Icon => Properties.Resources.ModifyFacility;

        public override Guid ComponentGuid => new Guid("d3a96f2b-5e17-4c08-b4d2-1f8e7a6c9b45");
    }
}
