using System;
using System.Drawing;
using System.Linq;
using Grasshopper.Kernel;
using IfcHopper.Core.Model;
using IfcHopper.Types;

namespace IfcHopper.Components
{
    public class ModifyFacilityPartComponent : ModifyComponentBase<FacilityPart, FacilityPartGoo>
    {
        public ModifyFacilityPartComponent()
          : base("Modify Facility Part", "ModPart",
              "Edits any IFC facility part. Unconnected inputs keep their value; the GlobalId is kept.",
              ComponentCategory.FacilityPart)
        {
        }

        public override GH_Exposure Exposure => GH_Exposure.tertiary;

        protected override void RegisterInputParams(GH_InputParamManager pManager)
        {
            pManager.AddParameter(new FacilityPartParam(), "Part", "Part", "IfcHopper facility part to edit.", GH_ParamAccess.item);
            RegisterCommonInputs(pManager);
            pManager.AddTextParameter("Type", "T", "New predefined type. Unconnected: unchanged. Connected but empty: clears the type.", GH_ParamAccess.item);
            pManager.AddTextParameter("Usage", "U", $"New usage: {string.Join(", ", Enum.GetNames(typeof(FacilityUsage)))}. Unconnected or connected but empty: unchanged.", GH_ParamAccess.item);
            pManager.AddParameter(new FacilityPartParam(), "Parts", "FP", "Nested parts." + ChildListNote, GH_ParamAccess.list);
            pManager.AddParameter(new SpaceParam(), "Spaces", "Sp", "Spaces." + ChildListNote, GH_ParamAccess.list);
            pManager.AddParameter(new ElementParam(), "Elements", "E", "Contained objects." + ChildListNote, GH_ParamAccess.list);
            pManager.AddParameter(new PropertySetParam(), ComponentPropertySets.Name, ComponentPropertySets.NickName, ComponentPropertySets.ModifyDescription, GH_ParamAccess.list);
            ComponentClassifications.RegisterInput(this, ComponentClassifications.ModifyDescription);
            ComponentPlacement.RegisterInput(this, ComponentPlacement.ModifyDescription);
            pManager.AddParameter(new AlignmentParam(), ComponentAlignments.ReferencesName, ComponentAlignments.ReferencesNickName,
                ComponentAlignments.ReferencesDescription("part") + ComponentAlignments.ModifyReferencesNote, GH_ParamAccess.list);
            for (int i = 1; i < 12; i++) pManager[i].Optional = true;
        }

        protected override bool IsAdvancedInput(IGH_Param parameter) => base.IsAdvancedInput(parameter) || ComponentAlignments.IsReferences(parameter);

        protected override void RegisterOutputParams(GH_OutputParamManager pManager)
        {
            pManager.AddParameter(new FacilityPartParam(), "Part", "Part", "Edited IfcHopper facility part.", GH_ParamAccess.item);
        }

        protected override bool Edit(IGH_DataAccess DA, FacilityPart part)
        {
            if (!ChildListsValid(DA, 5, 6, 7, 11)) return false;

            ApplyType(DA, 3, part);

            string usageText = null;
            var usage = part.Usage;
            if (DA.GetData(4, ref usageText) && !ComponentInputs.ReadUsage(this, usageText, ref usage)) return false;
            part.Usage = usage;

            if (ReplaceList(DA, 5, part.Parts))
            {
                var accepted = ComponentInputs.AcceptedParts(this, part.IfcClass, part.Accepts, part.Parts).ToList();
                part.Parts.Clear();
                part.Parts.AddRange(accepted);
            }
            ReplaceList(DA, 6, part.Spaces);
            ReplaceList(DA, 7, part.Elements);
            ReplaceList(DA, 11, part.ReferencedAlignments);
            return true;
        }

        protected override Bitmap Icon => Properties.Resources.ModifyFacilityPart;

        public override Guid ComponentGuid => new Guid("a85e2c7d-4f9b-46e1-b3a0-9d6c1e8f4b72");
    }
}
