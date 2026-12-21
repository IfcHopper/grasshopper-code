using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using Grasshopper.Kernel;
using IfcHopper.Core.Model;
using IfcHopper.Types;

namespace IfcHopper.Components
{
    public class ProjectComponent : CollapsibleComponent
    {
        private static class Input
        {
            public const int Name = 0;
            public const int Description = 1;
            public const int Sites = 2;
            public const int Facilities = 3;
            public const int Contexts = 4;
            public const int Units = 5;
            public const int Georeference = 6;
            public const int PropertySets = 7;
            public const int GlobalId = 9;
            public const int Alignments = 10;
        }

        private const int Output = 0;

        public ProjectComponent()
          : base("Project", "Project",
              "Creates an IFC project (IfcProject) from sites, or from facilities placed directly under the project.",
              ComponentCategory.Tab, ComponentCategory.Project)
        {
        }

        protected override void RegisterInputParams(GH_InputParamManager pManager)
        {
            pManager.AddTextParameter("Name", "N", "Project name.", GH_ParamAccess.item, Project.DefaultName);
            pManager[pManager.AddTextParameter("Description", "D", "Project description.", GH_ParamAccess.item)].Optional = true;
            pManager[pManager.AddParameter(new SiteParam(), "Sites", "Si", "Sites of the project.", GH_ParamAccess.list)].Optional = true;
            pManager[pManager.AddParameter(new FacilityParam(), "Facilities", "F", "Facilities directly under the project, without a site.", GH_ParamAccess.list)].Optional = true;
            pManager[pManager.AddParameter(new ContextParam(), "Contexts", "Cx", "Representation contexts. When empty, a default 3D Model context is written.", GH_ParamAccess.list)].Optional = true;
            pManager[pManager.AddParameter(new UnitsParam(), "Units", "U", "Units written to the file. Defaults to the Rhino document length unit with m2, m3 and radians.", GH_ParamAccess.item)].Optional = true;
            pManager[pManager.AddParameter(new GeoreferenceParam(), "Georeference", "Geo", "Map conversion to a projected CRS. Empty: not georeferenced.", GH_ParamAccess.item)].Optional = true;
            pManager[pManager.AddParameter(new PropertySetParam(), ComponentPropertySets.Name, ComponentPropertySets.NickName, ComponentPropertySets.Description, GH_ParamAccess.list)].Optional = true;
            ComponentClassifications.RegisterInput(this, ComponentClassifications.Description);
            pManager[pManager.AddTextParameter(ComponentGlobalId.Name, ComponentGlobalId.NickName, ComponentGlobalId.Description, GH_ParamAccess.item)].Optional = true;
            pManager[pManager.AddParameter(new AlignmentParam(), "Alignments", "Al", "Alignments of the project. Objects placed along an alignment need it here. Written to IFC4X3 files only.", GH_ParamAccess.list)].Optional = true;
        }

        protected override void RegisterOutputParams(GH_OutputParamManager pManager)
        {
            pManager.AddParameter(new ProjectParam(), "Project", "Pr", "IfcHopper project.", GH_ParamAccess.item);
        }

        protected override void SolveInstance(IGH_DataAccess DA)
        {
            string description = null;
            UnitsGoo units = null;
            if (!TryReadName(DA, Input.Name, out string name)) return;
            DA.GetData(Input.Description, ref description);
            DA.GetData(Input.Units, ref units);

            var project = new Project(name) { Description = ComponentInputs.NormalizeText(description) };
            project.Sites.AddRange(ComponentInputs.ValidItems<Site>(DA, Input.Sites));
            project.Facilities.AddRange(ComponentInputs.ValidItems<Facility>(DA, Input.Facilities));
            project.Alignments.AddRange(ComponentInputs.ValidItems<Alignment>(DA, Input.Alignments));
            project.Contexts.AddRange(ComponentInputs.ValidItems<RepresentationContext>(DA, Input.Contexts));
            project.Units = units != null && units.IsValid ? units.Value : new Units { Length = DocumentUnits.DocumentLength(this) };
            GeoreferenceGoo georeference = null;
            if (ComponentInputs.TryGetValid(DA, Input.Georeference, ref georeference)) project.Georeference = georeference.Value;
            if (!ApplyIdentityAndMetadata(DA, project, Input.GlobalId, Input.PropertySets)) return;
            DA.SetData(Output, new ProjectGoo(project));
        }

        protected override Bitmap Icon => Properties.Resources.Project;

        public override Guid ComponentGuid => new Guid("e2d5f8a3-91c6-4b7e-8a20-3f6d1c9b5e74");
    }
}
