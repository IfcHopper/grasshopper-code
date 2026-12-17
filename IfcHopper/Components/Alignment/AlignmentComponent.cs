using System;
using System.Drawing;
using System.Linq;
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
        }

        /// <summary>Difference in metres between the lengths of the layouts that is not reported.</summary>
        private const double LengthTolerance = 0.001;

        public AlignmentComponent()
          : base("Alignment", "Alignment",
              "Creates an alignment (IfcAlignment) from its layouts. Connect it to the Alignments input of Project. Alignments are written to IFC4X3 files; IFC4 and IFC2X3 have none.",
              ComponentCategory.Tab, ComponentCategory.Alignment)
        {
        }

        protected override void RegisterInputParams(GH_InputParamManager pManager)
        {
            pManager.AddTextParameter("Name", "N", "Alignment name.", GH_ParamAccess.item, "Alignment");
            pManager[pManager.AddTextParameter("Description", "D", "Alignment description.", GH_ParamAccess.item)].Optional = true;
            pManager[pManager.AddTextParameter("Type", "T", "Type, e.g. Railway or Road. IFC defines no predefined values; it is written as USERDEFINED with the value as object type.", GH_ParamAccess.item)].Optional = true;
            pManager.AddParameter(new AlignmentLayoutParam(), "Horizontal", "H", "Horizontal layout.", GH_ParamAccess.item);
            pManager[pManager.AddParameter(new AlignmentLayoutParam(), "Vertical", "V", "Vertical layout. Empty: an alignment in plan only, at height 0.", GH_ParamAccess.item)].Optional = true;
            pManager[pManager.AddParameter(new AlignmentLayoutParam(), "Cant", "Ca", "Cant layout, e.g. for a railway track. Needs a vertical layout. Empty: no cant.", GH_ParamAccess.item)].Optional = true;
            pManager[pManager.AddNumberParameter("Start Station", "SS", "Station value at the start in document units, written as a referent (IfcReferent) there. Empty: no referent. Distances along the alignment always start at 0.", GH_ParamAccess.item)].Optional = true;
            pManager[pManager.AddParameter(new PropertySetParam(), ComponentPropertySets.Name, ComponentPropertySets.NickName, ComponentPropertySets.Description, GH_ParamAccess.list)].Optional = true;
            ComponentClassifications.RegisterInput(this, ComponentClassifications.Description);
            pManager[pManager.AddTextParameter(ComponentGlobalId.Name, ComponentGlobalId.NickName, ComponentGlobalId.Description, GH_ParamAccess.item)].Optional = true;
            pManager[pManager.AddParameter(new ReferentParam(), "Referents", "Re", "Stations and other points along the alignment, written in the order of their distance. Empty: none.", GH_ParamAccess.list)].Optional = true;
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
            if (!TryReadLayout(DA, Input.Horizontal, out HorizontalLayout horizontal) || horizontal == null ||
                !TryReadLayout(DA, Input.Vertical, out VerticalLayout vertical) || !TryReadLayout(DA, Input.Cant, out CantLayout cant)) return;

            var units = DocumentUnits.For(this);
            Alignment alignment;
            try { alignment = new Alignment(name, horizontal, vertical, cant); }
            catch (ArgumentException error)
            {
                AddRuntimeMessage(GH_RuntimeMessageLevel.Error, error.Message);
                return;
            }
            alignment.Description = ComponentInputs.NormalizeText(description);
            alignment.SetType(type);
            if (!ApplyIdentityAndMetadata(DA, alignment, Input.GlobalId, Input.PropertySets)) return;
            if (alignment.Path == null)
            {
                AddRuntimeMessage(GH_RuntimeMessageLevel.Error, string.Join(" ", alignment.PathWarnings));
                return;
            }
            CheckExtent(vertical, horizontal, units, "The heights continue along the end gradients.");
            CheckExtent(cant, horizontal, units, "The cant keeps its end values.");

            try
            {
                alignment.AddReferents(ComponentInputs.ValidItems<Referent>(DA, Input.Referents));
                CheckReferents(alignment, horizontal, ComponentInputs.IsSupplied(Params.Input[Input.StartStation]), units);
                double station = 0;
                if (DA.GetData(Input.StartStation, ref station)) alignment.AddStartStation(units.ToMetres(station));
            }
            catch (ArgumentException error)
            {
                AddRuntimeMessage(GH_RuntimeMessageLevel.Error, error.Message);
                return;
            }
            DA.SetData(0, new AlignmentGoo(alignment));
        }

        /// <summary>Reads a layout, null when the input is not connected. False, with an error, for a layout of another kind or an invalid item.</summary>
        private bool TryReadLayout<T>(IGH_DataAccess DA, int index, out T layout) where T : AlignmentLayout
        {
            layout = null;
            var input = Params.Input[index];
            if (!ComponentInputs.IsSupplied(input)) return true;
            AlignmentLayoutGoo goo = null;
            if (!ComponentInputs.TryGetValid(DA, index, ref goo))
                // Leaving a layout out silently would give another alignment than the definition shows.
                AddRuntimeMessage(GH_RuntimeMessageLevel.Error, $"{input.Name} is connected but has no valid layout.");
            else if ((layout = goo.Value as T) == null)
                AddRuntimeMessage(GH_RuntimeMessageLevel.Error, $"{input.Name} needs a {input.Name.ToLowerInvariant()} layout, but gets a {goo.Value.Kind.ToLowerInvariant()} one.");
            return layout != null;
        }

        private void CheckReferents(Alignment alignment, HorizontalLayout horizontal, bool hasStart, DocumentUnits units)
        {
            var outside = alignment.Referents.Where(r => r.DistanceAlong < -LengthTolerance || r.DistanceAlong > horizontal.Length + LengthTolerance).ToList();
            if (outside.Count > 0)
                AddRuntimeMessage(GH_RuntimeMessageLevel.Warning, $"{string.Join(", ", outside.Take(10).Select(r => $"'{r.Name}'"))}{(outside.Count > 10 ? ", …" : "")} " +
                    $"{(outside.Count == 1 ? "is" : "are")} beyond the ends of the alignment, which runs from 0 to {units.FromMetres(horizontal.Length):0.###}. The line continues along its end tangents.");

            var first = alignment.Referents.FirstOrDefault(r => r.Station.HasValue);
            if (first == null) return;
            var atStart = Math.Abs(first.DistanceAlong.Value) <= LengthTolerance;
            if (hasStart && atStart)
                AddRuntimeMessage(GH_RuntimeMessageLevel.Warning, $"Start Station and referent '{first.Name}' both give a station at the start. Use one of them.");
            else if (!hasStart && !atStart)
                AddRuntimeMessage(GH_RuntimeMessageLevel.Warning, $"The first station, '{first.Name}', is at {units.FromMetres(first.DistanceAlong.Value):0.###}. IFC takes the first referent as the start of the stationing: connect Start Station too.");
        }

        private void CheckExtent(AlignmentLayout layout, HorizontalLayout horizontal, DocumentUnits units, string consequence)
        {
            if (layout == null) return;
            double start = layout.AllSegments[0].StartDistance, end = start + layout.Length;
            if (Math.Abs(start) > LengthTolerance || Math.Abs(end - horizontal.Length) > LengthTolerance)
                AddRuntimeMessage(GH_RuntimeMessageLevel.Warning, $"The {layout.Kind.ToLowerInvariant()} layout runs from {units.FromMetres(start):0.###} to {units.FromMetres(end):0.###}, " +
                    $"the horizontal layout from 0 to {units.FromMetres(horizontal.Length):0.###}. {consequence}");
        }

        protected override Bitmap Icon => Properties.Resources.Alignment;

        public override Guid ComponentGuid => new Guid("8cc28d3c-9137-4103-bc05-1d9c37bfcc95");
    }
}
