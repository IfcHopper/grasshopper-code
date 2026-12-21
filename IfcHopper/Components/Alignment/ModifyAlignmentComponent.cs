using System;
using System.Linq;
using System.Drawing;
using Grasshopper.Kernel;
using IfcHopper.Core.Model;
using IfcHopper.Types;

namespace IfcHopper.Components
{
    public class ModifyAlignmentComponent : ModifyComponentBase<Alignment, AlignmentGoo>
    {
        private static class Input
        {
            public const int Type = 3;
            public const int Horizontal = 4;
            public const int Vertical = 5;
            public const int Cant = 6;
            public const int StartStation = 7;
            public const int Referents = 8;
            public const int Alignments = 11;
        }

        private const string Removable = " Unconnected: unchanged. Connected but empty: removed.";

        public ModifyAlignmentComponent()
          : base("Modify Alignment", "ModAlign",
              "Edits an alignment (IfcAlignment). Unconnected inputs keep their value; the GlobalId is kept. Connect the result to Apply Edits. Objects placed along the alignment in the file move with it, with their geometry, when the file is written: read the written file to see them.",
              ComponentCategory.Alignment)
        {
        }

        public override GH_Exposure Exposure => GH_Exposure.tertiary;

        protected override void RegisterInputParams(GH_InputParamManager pManager)
        {
            pManager.AddParameter(new AlignmentParam(), "Alignment", "Al", "IfcHopper alignment to edit.", GH_ParamAccess.item);
            RegisterCommonInputs(pManager);
            pManager.AddTextParameter("Type", "T", "New type, e.g. Railway or Road. IFC defines no predefined values; it is written as USERDEFINED with the value as object type." + Removable, GH_ParamAccess.item);
            pManager.AddParameter(new AlignmentLayoutParam(), "Horizontal", "H", "New horizontal layout, in the coordinate system of the alignment. Unconnected: unchanged. A child alignment has that of its parent: change it there.", GH_ParamAccess.item);
            pManager.AddParameter(new AlignmentLayoutParam(), "Vertical", "V", "New vertical layout." + Removable + " Remove the cant too when removing the vertical layout.", GH_ParamAccess.item);
            pManager.AddParameter(new AlignmentLayoutParam(), "Cant", "Ca", "New cant layout. Needs a vertical layout." + Removable, GH_ParamAccess.item);
            pManager.AddNumberParameter("Start Station", "SS", "New station value at the start in document units. It changes the station that is there, or adds one. Unconnected or connected but empty: unchanged.", GH_ParamAccess.item);
            pManager.AddParameter(new ReferentParam(), "Referents", "Re", "Stations and other points along the alignment." + ChildListNote + " Referents from Deconstruct Alignment stay the same objects in the file; a new one with the GlobalId of one of them replaces its data.", GH_ParamAccess.list);
            pManager.AddParameter(new PropertySetParam(), ComponentPropertySets.Name, ComponentPropertySets.NickName, ComponentPropertySets.ModifyDescription, GH_ParamAccess.list);
            ComponentClassifications.RegisterInput(this, ComponentClassifications.ModifyDescription);
            pManager.AddParameter(new AlignmentParam(), "Alignments", "Als", "Child alignments, which use the horizontal layout of this one, and offset alignments along it. New ones come from Alignment without a horizontal layout and from Offset Alignment; an Offset Alignment with the GlobalId of one of the file gives it new offsets." + ChildListNote, GH_ParamAccess.list);
            for (int i = 1; i <= 11; i++) pManager[i].Optional = true;
        }

        protected override void RegisterOutputParams(GH_OutputParamManager pManager)
        {
            pManager.AddParameter(new AlignmentParam(), "Alignment", "Al", "Edited IfcHopper alignment. Place objects along this one to put them on the new line.", GH_ParamAccess.item);
        }

        protected override bool Edit(IGH_DataAccess DA, Alignment alignment)
        {
            if (!ChildListsValid(DA, Input.Referents, Input.Alignments) ||
                !ComponentAlignments.TryReadLayout(this, DA, Input.Horizontal, out HorizontalLayout horizontal) ||
                !ComponentAlignments.TryReadLayout(this, DA, Input.Vertical, out VerticalLayout vertical, emptyRemoves: true) ||
                !ComponentAlignments.TryReadLayout(this, DA, Input.Cant, out CantLayout cant, emptyRemoves: true)) return false;
            ApplyType(DA, Input.Type, alignment);

            bool Supplied(int index) => ComponentInputs.IsSupplied(Params.Input[index]);
            var units = DocumentUnits.For(this);
            var relaid = Supplied(Input.Horizontal) || Supplied(Input.Vertical) || Supplied(Input.Cant);
            try
            {
                if (relaid)
                {
                    alignment.SetLayouts(horizontal ?? alignment.Horizontal, Supplied(Input.Vertical) ? vertical : alignment.Vertical, Supplied(Input.Cant) ? cant : alignment.Cant);
                    if (alignment.Path == null)
                    {
                        AddRuntimeMessage(GH_RuntimeMessageLevel.Error, string.Join(" ", alignment.PathWarnings));
                        return false;
                    }
                    ComponentAlignments.CheckExtents(this, alignment, units);
                    if (horizontal != null && alignment.Placement is Placement placement && !IsWorld(placement))
                        AddRuntimeMessage(GH_RuntimeMessageLevel.Remark, "The alignment has its own coordinate system, so a layout in world coordinates gives a displaced line. Check the output.");
                }
                if (Supplied(Input.Alignments)) SetChildren(alignment, ComponentInputs.ValidItems<Alignment>(DA, Input.Alignments).ToList(), units);
                // New children copied the old horizontal layout: give them the new one. Those of the file follow it when written.
                else if (horizontal != null) SetChildren(alignment, alignment.Alignments.ToList(), units);
                if (Supplied(Input.Referents)) alignment.SetReferents(ComponentInputs.ValidItems<Referent>(DA, Input.Referents));
                double station = 0;
                if (DA.GetData(Input.StartStation, ref station)) alignment.SetStartStation(units.ToMetres(station));
                else if (Supplied(Input.Referents)) ComponentAlignments.CheckFirstStation(this, alignment, units);
                if (relaid || Supplied(Input.Referents)) ComponentAlignments.CheckReferents(this, alignment, units);
            }
            catch (ArgumentException error)
            {
                AddRuntimeMessage(GH_RuntimeMessageLevel.Error, error.Message);
                return false;
            }
            return true;
        }

        private void SetChildren(Alignment alignment, System.Collections.Generic.List<Alignment> children, DocumentUnits units)
        {
            alignment.Alignments.Clear();
            foreach (var child in children)
            {
                var added = alignment.AddChild(child);
                if (added != child) ComponentAlignments.CheckExtents(this, added, units);
            }
        }

        private static bool IsWorld(Placement placement) => placement.HasDefaultAxes && Array.TrueForAll(placement.Origin, v => Math.Abs(v) < 1e-9);

        protected override Bitmap Icon => Properties.Resources.ModifyAlignment;

        public override Guid ComponentGuid => new Guid("5f0e2b7a-c814-4d69-a3f5-96b1d7e8402c");
    }
}
