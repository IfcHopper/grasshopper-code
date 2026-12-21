using System;
using System.Linq;
using System.Drawing;
using Grasshopper.Kernel;
using IfcHopper.Core.Model;
using IfcHopper.Types;

namespace IfcHopper.Components
{
    public class AlignmentComponent : CollapsibleComponent
    {
        private static class Input
        {
            public const int Name = 0;
            public const int Description = 1;
            public const int Type = 2;
            public const int Horizontal = 3;
            public const int Vertical = 4;
            public const int Cant = 5;
            public const int StartStation = 6;
            public const int PropertySets = 7;
            public const int GlobalId = 9;
            public const int Referents = 10;
            public const int Alignments = 11;
        }

        public AlignmentComponent()
          : base("Alignment", "Alignment",
              "Creates an alignment (IfcAlignment) from its layouts. Connect it to the Alignments input of Project, or, without a horizontal layout, to that of another alignment as a child alignment with other heights. Alignments are written to IFC4X3 files; IFC4 and IFC2X3 have none.",
              ComponentCategory.Tab, ComponentCategory.Alignment)
        {
        }

        protected override void RegisterInputParams(GH_InputParamManager pManager)
        {
            pManager.AddTextParameter("Name", "N", "Alignment name.", GH_ParamAccess.item, "Alignment");
            pManager[pManager.AddTextParameter("Description", "D", "Alignment description.", GH_ParamAccess.item)].Optional = true;
            pManager[pManager.AddTextParameter("Type", "T", "Type, e.g. Railway or Road. IFC defines no predefined values; it is written as USERDEFINED with the value as object type.", GH_ParamAccess.item)].Optional = true;
            pManager[pManager.AddParameter(new AlignmentLayoutParam(), "Horizontal", "H", "Horizontal layout. Empty: a child alignment, which uses the horizontal layout of the alignment it is connected to and needs a vertical layout.", GH_ParamAccess.item)].Optional = true;
            pManager[pManager.AddParameter(new AlignmentLayoutParam(), "Vertical", "V", "Vertical layout. Empty: an alignment in plan only, at height 0.", GH_ParamAccess.item)].Optional = true;
            pManager[pManager.AddParameter(new AlignmentLayoutParam(), "Cant", "Ca", "Cant layout, e.g. for a railway track. Needs a vertical layout. Empty: no cant.", GH_ParamAccess.item)].Optional = true;
            pManager[pManager.AddNumberParameter("Start Station", "SS", "Station value at the start in document units, written as a referent (IfcReferent) there. Empty: no referent. Distances along the alignment always start at 0.", GH_ParamAccess.item)].Optional = true;
            pManager[pManager.AddParameter(new PropertySetParam(), ComponentPropertySets.Name, ComponentPropertySets.NickName, ComponentPropertySets.Description, GH_ParamAccess.list)].Optional = true;
            ComponentClassifications.RegisterInput(this, ComponentClassifications.Description);
            pManager[pManager.AddTextParameter(ComponentGlobalId.Name, ComponentGlobalId.NickName, ComponentGlobalId.Description, GH_ParamAccess.item)].Optional = true;
            pManager[pManager.AddParameter(new ReferentParam(), "Referents", "Re", "Stations and other points along the alignment, written in the order of their distance. Empty: none.", GH_ParamAccess.list)].Optional = true;
            pManager[pManager.AddParameter(new AlignmentParam(), "Alignments", "Als", "Child alignments: other vertical layouts, and cant, along the horizontal layout of this one, made with Alignment without a horizontal layout; and offset alignments along this one, e.g. the edges of a road, made with Offset Alignment. Empty: none.", GH_ParamAccess.list)].Optional = true;
        }

        protected override void RegisterOutputParams(GH_OutputParamManager pManager)
        {
            pManager.AddParameter(new AlignmentParam(), "Alignment", "Al", "IfcHopper alignment. Objects can be placed along it with Linear Placement.", GH_ParamAccess.item);
        }

        protected override void SolveInstance(IGH_DataAccess DA)
        {
            string description = null, type = null;
            if (!TryReadName(DA, Input.Name, out string name)) return;
            DA.GetData(Input.Description, ref description);
            DA.GetData(Input.Type, ref type);
            if (!ComponentAlignments.TryReadLayout(this, DA, Input.Horizontal, out HorizontalLayout horizontal) ||
                !ComponentAlignments.TryReadLayout(this, DA, Input.Vertical, out VerticalLayout vertical) ||
                !ComponentAlignments.TryReadLayout(this, DA, Input.Cant, out CantLayout cant)) return;

            var units = DocumentUnits.For(this);
            Alignment alignment;
            if (horizontal == null && vertical == null)
            {
                AddRuntimeMessage(GH_RuntimeMessageLevel.Warning, "Connect Horizontal, or only Vertical for a child alignment.");
                return;
            }
            try { alignment = horizontal != null ? new Alignment(name, horizontal, vertical, cant) : new Alignment(name, vertical, cant); }
            catch (ArgumentException error)
            {
                AddRuntimeMessage(GH_RuntimeMessageLevel.Error, error.Message);
                return;
            }
            alignment.Description = ComponentInputs.NormalizeText(description);
            alignment.SetType(type);
            if (!ApplyIdentityAndMetadata(DA, alignment, Input.GlobalId, Input.PropertySets)) return;
            // A child alignment has no line until it is connected to its parent.
            var child = horizontal == null;
            if (!child && alignment.Path == null)
            {
                AddRuntimeMessage(GH_RuntimeMessageLevel.Error, string.Join(" ", alignment.PathWarnings));
                return;
            }
            if (!child) ComponentAlignments.CheckExtents(this, alignment, units);

            try
            {
                alignment.AddReferents(ComponentInputs.ValidItems<Referent>(DA, Input.Referents));
                var hasStart = ComponentInputs.IsSupplied(Params.Input[Input.StartStation]);
                ComponentAlignments.CheckReferents(this, alignment, units);
                var first = ComponentAlignments.FirstStation(alignment, out var atStart);
                if (hasStart && first != null && atStart)
                    AddRuntimeMessage(GH_RuntimeMessageLevel.Warning, $"Start Station and referent '{first.Name}' both give a station at the start. Use one of them.");
                if (!hasStart) ComponentAlignments.CheckFirstStation(this, alignment, units);
                double station = 0;
                if (DA.GetData(Input.StartStation, ref station)) alignment.AddStartStation(units.ToMetres(station));
                var children = ComponentInputs.ValidItems<Alignment>(DA, Input.Alignments).ToList();
                if (children.Count > 0 && child) throw new ArgumentException("A child alignment cannot have child alignments of its own: give it a horizontal layout.");
                foreach (var item in children) ComponentAlignments.CheckExtents(this, alignment.AddChild(item), units);
            }
            catch (ArgumentException error)
            {
                AddRuntimeMessage(GH_RuntimeMessageLevel.Error, error.Message);
                return;
            }
            DA.SetData(0, new AlignmentGoo(alignment));
        }

        protected override Bitmap Icon => Properties.Resources.Alignment;

        public override Guid ComponentGuid => new Guid("8cc28d3c-9137-4103-bc05-1d9c37bfcc95");
    }
}
