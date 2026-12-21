using System.Collections.Generic;
using System.Linq;
using Grasshopper.Kernel;
using IfcHopper.Core.Model;
using IfcHopper.Types;

namespace IfcHopper.Components
{
    /// <summary>Common inputs and output for the facility components (Building, Road, Bridge, ...).</summary>
    public abstract class FacilityComponentBase : CollapsibleComponent
    {
        protected FacilityComponentBase(string name, string description)
          : base(name, name, description, ComponentCategory.Tab, ComponentCategory.Facility)
        {
        }

        protected abstract FacilityType FacilityType { get; }

        /// <summary>Nickname of the output parameter.</summary>
        protected abstract string OutputNickName { get; }

        public override GH_Exposure Exposure => GH_Exposure.primary;

        /// <summary>Whether this component's saved input layout includes a Type input.</summary>
        protected abstract bool HasTypeInput { get; }

        /// <summary>Index of the children input (parts or storeys), after the optional Type input.</summary>
        protected int ChildrenIndex => HasTypeInput ? 3 : 2;

        protected override void RegisterInputParams(GH_InputParamManager pManager)
        {
            pManager.AddTextParameter("Name", "N", "Facility name.", GH_ParamAccess.item, Facility.GetDefaultName(FacilityType));
            pManager.AddTextParameter("Description", "D", "Facility description.", GH_ParamAccess.item);
            pManager[1].Optional = true;
            if (HasTypeInput)
            {
                var predefinedTypes = Facility.GetPredefinedTypes(FacilityType);
                var values = predefinedTypes == null || predefinedTypes.Count == 0
                    ? "IFC defines no predefined values; any value"
                    : $"Predefined type: {string.Join(", ", predefinedTypes)}. Other values";
                pManager.AddTextParameter("Type", "T", $"{values} is written as USERDEFINED with the value as object type.", GH_ParamAccess.item);
                pManager[2].Optional = true;
            }
            RegisterChildrenInput(pManager);
            pManager.AddParameter(new SpaceParam(), "Spaces", "Sp", "Spaces directly in the facility.", GH_ParamAccess.list);
            pManager.AddParameter(new ElementParam(), "Elements", "E", "Objects contained directly in the facility.", GH_ParamAccess.list);
            pManager.AddParameter(new PropertySetParam(), ComponentPropertySets.Name, ComponentPropertySets.NickName, ComponentPropertySets.Description, GH_ParamAccess.list);
            ComponentClassifications.RegisterInput(this, ComponentClassifications.Description);
            ComponentPlacement.RegisterInput(this, ComponentPlacement.Description);
            pManager.AddTextParameter(ComponentGlobalId.Name, ComponentGlobalId.NickName, ComponentGlobalId.Description, GH_ParamAccess.item);
            pManager.AddParameter(new AlignmentParam(), ComponentAlignments.ReferencesName, ComponentAlignments.ReferencesNickName, ComponentAlignments.ReferencesDescription("facility"), GH_ParamAccess.list);
            for (int i = ChildrenIndex; i <= ChildrenIndex + 7; i++) pManager[i].Optional = true;
        }

        protected override bool IsAdvancedInput(IGH_Param parameter) => base.IsAdvancedInput(parameter) || ComponentAlignments.IsReferences(parameter);

        /// <summary>Registers the children input at <see cref="ChildrenIndex"/>. Defaults to facility parts.</summary>
        protected virtual void RegisterChildrenInput(GH_InputParamManager pManager)
        {
            pManager.AddParameter(new FacilityPartParam(), "Parts", "FP", $"Facility parts ({FacilityPart.GetIfcClass(FacilityType)} or IfcFacilityPartCommon).", GH_ParamAccess.list);
        }

        protected override void RegisterOutputParams(GH_OutputParamManager pManager)
        {
            pManager.AddParameter(new FacilityParam(), Name, OutputNickName, $"IfcHopper facility ({Name}).", GH_ParamAccess.item);
        }

        protected override void SolveInstance(IGH_DataAccess DA)
        {
            string description = null, type = null;
            if (!TryReadName(DA, 0, out string name)) return;
            DA.GetData(1, ref description);
            if (HasTypeInput) DA.GetData(2, ref type);

            var facility = CreateFacility(DA, name);
            facility.Description = ComponentInputs.NormalizeText(description);
            if (facility.HasPredefinedType && !facility.SetType(type))
                AddRuntimeMessage(GH_RuntimeMessageLevel.Remark, $"'{type}' is not a predefined type; written as USERDEFINED.");
            facility.Spaces.AddRange(ComponentInputs.ValidItems<Space>(DA, ChildrenIndex + 1));
            facility.Elements.AddRange(ComponentInputs.ValidItems<Element>(DA, ChildrenIndex + 2));
            facility.ReferencedAlignments.AddRange(ComponentInputs.ValidItems<Alignment>(DA, ChildrenIndex + 7));
            if (!ApplyIdentityAndMetadata(DA, facility, ChildrenIndex + 6, ChildrenIndex + 3, ChildrenIndex + 5)) return;
            DA.SetData(0, new FacilityGoo(facility));
        }

        /// <summary>Creates the facility and reads the children input; overrides can read other inputs.</summary>
        protected virtual Facility CreateFacility(IGH_DataAccess DA, string name)
        {
            var facility = new Facility(FacilityType, name);
            facility.Parts.AddRange(ComponentInputs.AcceptedParts(this, facility.IfcClass, facility.Accepts,
                ComponentInputs.ValidItems<FacilityPart>(DA, ChildrenIndex)));
            return facility;
        }
    }
}
