using System;
using System.Drawing;
using Grasshopper.Kernel;
using IfcHopper.Core.Model;
using IfcHopper.Types;

namespace IfcHopper.Components
{
    public class ModifyMaterialComponent : CollapsibleComponent
    {
        public ModifyMaterialComponent()
          : base("Modify Material", "ModMaterial",
              "Edits an IFC material or material set. Unconnected inputs keep their value. Written back to its file (through Apply Edits, or as the " +
              "material of an object or type), the material changes for every element using it. To change the layers of a set, build a new set.",
              ComponentCategory.Tab, ComponentCategory.Object)
        {
        }

        public override GH_Exposure Exposure => GH_Exposure.tertiary;

        protected override void RegisterInputParams(GH_InputParamManager pManager)
        {
            pManager.AddParameter(new MaterialParam(), "Material", "Mat", "IfcHopper material or material set to edit.", GH_ParamAccess.item);
            pManager.AddTextParameter("Name", "N", "New name. Unconnected: unchanged. Connected but empty: clears the name of a set; single materials require a name.", GH_ParamAccess.item);
            pManager.AddTextParameter("Description", "D", "New description (IFC4 and later). Unconnected: unchanged. Connected but empty or blank: removes the description.", GH_ParamAccess.item);
            pManager.AddTextParameter("Category", "Cat", "New category of a single material (IFC4 and later). Unconnected: unchanged. Connected but empty or blank: removes the category.", GH_ParamAccess.item);
            pManager.AddColourParameter(ComponentGeometry.ColourName, ComponentGeometry.ColourNickName,
                "New surface colour of a single material; alpha sets the transparency. Unconnected or connected but empty: unchanged.", GH_ParamAccess.item);
            pManager.AddParameter(new PropertySetParam(), ComponentPropertySets.Name, ComponentPropertySets.NickName, ComponentPropertySets.ModifyMaterialDescription, GH_ParamAccess.list);
            for (int i = 1; i < 6; i++) pManager[i].Optional = true;
        }

        protected override void RegisterOutputParams(GH_OutputParamManager pManager)
        {
            pManager.AddParameter(new MaterialParam(), "Material", "Mat", "Edited IfcHopper material or material set.", GH_ParamAccess.item);
        }

        protected override void SolveInstance(IGH_DataAccess DA)
        {
            MaterialGoo goo = null;
            if (!ComponentInputs.TryGetValid(DA, 0, ref goo)) return;

            var definition = goo.Value.Copy();
            if (ComponentInputs.TryReadChange(this, DA, 1, out string name))
            {
                if (definition is Material && string.IsNullOrWhiteSpace(name))
                {
                    AddRuntimeMessage(GH_RuntimeMessageLevel.Error, "Name cannot be empty.");
                    return;
                }
                definition.Name = string.IsNullOrWhiteSpace(name) ? null : name.Trim();
            }
            if (ComponentInputs.TryReadChange(this, DA, 2, out string description))
                definition.Description = string.IsNullOrWhiteSpace(description) ? null : description;

            var colour = ComponentGeometry.ReadColour(DA, 4);
            var hasCategory = ComponentInputs.TryReadChange(this, DA, 3, out string category);
            if (definition is Material material)
            {
                if (hasCategory) material.Category = string.IsNullOrWhiteSpace(category) ? null : category.Trim();
                if (colour != null) material.Colour = colour;
            }
            else if (hasCategory || colour != null)
                AddRuntimeMessage(GH_RuntimeMessageLevel.Warning, "Category and Colour belong to single materials; edit the materials of the set instead.");

            ComponentPropertySets.ApplyToMaterial(this, DA, 5, definition);
            DA.SetData(0, new MaterialGoo(definition));
        }

        protected override Bitmap Icon => Properties.Resources.ModifyMaterial;

        public override Guid ComponentGuid => new Guid("4a7c2e91-b836-4f0d-95e3-d17b6a8c2f05");
    }
}
