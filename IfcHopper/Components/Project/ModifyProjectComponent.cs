using System;
using System.Drawing;
using Grasshopper.Kernel;
using IfcHopper.Core.Model;
using IfcHopper.Types;

namespace IfcHopper.Components
{
    public class ModifyProjectComponent : ModifyComponentBase<Project, ProjectGoo>
    {
        public ModifyProjectComponent()
          : base("Modify Project", "ModProject",
              "Edits an IFC project. Unconnected inputs keep their value; the GlobalId is kept.",
              ComponentCategory.Project)
        {
        }

        public override GH_Exposure Exposure => GH_Exposure.quarternary;

        protected override void RegisterInputParams(GH_InputParamManager pManager)
        {
            pManager.AddParameter(new ProjectParam(), "Project", "Pr", "IfcHopper project to edit.", GH_ParamAccess.item);
            RegisterCommonInputs(pManager);
            pManager.AddParameter(new SiteParam(), "Sites", "Si", "Sites." + ChildListNote, GH_ParamAccess.list);
            pManager.AddParameter(new FacilityParam(), "Facilities", "F", "Facilities directly under the project." + ChildListNote, GH_ParamAccess.list);
            pManager.AddParameter(new ContextParam(), "Contexts", "Cx", "Representation contexts. Connected: replaces the list, including clearing it when empty. Unconnected: unchanged.", GH_ParamAccess.list);
            pManager.AddParameter(new UnitsParam(), "Units", "U", "Units. Unconnected or connected but empty: unchanged. Changing the units of a file read from disk is not supported.", GH_ParamAccess.item);
            pManager.AddParameter(new GeoreferenceParam(), "Georeference", "Geo", "Map conversion. Unconnected: unchanged. Connected but empty: removes georeferencing.", GH_ParamAccess.item);
            pManager.AddParameter(new PropertySetParam(), ComponentPropertySets.Name, ComponentPropertySets.NickName, ComponentPropertySets.ModifyDescription, GH_ParamAccess.list);
            ComponentClassifications.RegisterInput(this, ComponentClassifications.ModifyDescription);
            pManager.AddParameter(new AlignmentParam(), "Alignments", "Al", "Alignments. Connected: replaces the list. Include the alignments of the file, and flatten the input so that all are in one list: deleting or replacing them is not supported yet and is an error on write. Unconnected: unchanged.", GH_ParamAccess.list);
            for (int i = 1; i <= 10; i++) pManager[i].Optional = true;
        }

        protected override void RegisterOutputParams(GH_OutputParamManager pManager)
        {
            pManager.AddParameter(new ProjectParam(), "Project", "Pr", "Edited IfcHopper project.", GH_ParamAccess.item);
        }

        protected override bool Edit(IGH_DataAccess DA, Project project)
        {
            if (!ChildListsValid(DA, 3, 4, 5, 10)) return false;

            ReplaceList(DA, 3, project.Sites);
            ReplaceList(DA, 4, project.Facilities);
            ReplaceList(DA, 5, project.Contexts);
            ReplaceList(DA, 10, project.Alignments);
            UnitsGoo units = null;
            if (ComponentInputs.TryGetValid(DA, 6, ref units)) project.Units = units.Value;
            if (ComponentInputs.TryReadChange(this, DA, 7, out GeoreferenceGoo georeference)) project.Georeference = georeference?.Value;
            return true;
        }

        protected override Bitmap Icon => Properties.Resources.ModifyProject;

        public override Guid ComponentGuid => new Guid("0c7e3a95-f218-4b6d-a4e9-b5d1c8f2a637");
    }
}
