using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using Grasshopper.Kernel;
using IfcHopper.Core.Model;
using IfcHopper.Types;

namespace IfcHopper.Components
{
    /// <summary>Creates an offset alignment (IfcOffsetCurveByDistances), to connect to the Alignments input of the alignment it follows.</summary>
    public class OffsetAlignmentComponent : CollapsibleComponent
    {
        private static class Input
        {
            public const int Name = 0;
            public const int Description = 1;
            public const int Type = 2;
            public const int Distances = 3;
            public const int Lateral = 4;
            public const int Vertical = 5;
            public const int PropertySets = 6;
            public const int GlobalId = 8;
            public const int Referents = 9;
            public const int Perpendicular = 10;
        }

        public OffsetAlignmentComponent()
          : base("Offset Alignment", "OffsetAlign",
              "Creates an offset alignment: a line at offsets from another alignment, e.g. the edge of a road, a kerb or a rail. Connect it to the Alignments input of the alignment it follows. " +
              "It is written as an alignment whose line is an IfcOffsetCurveByDistances on the line of its parent, to IFC4X3 files only. Objects placed along it are written along its parent, with the offsets added.",
              ComponentCategory.Tab, ComponentCategory.Alignment)
        {
        }

        protected override void RegisterInputParams(GH_InputParamManager pManager)
        {
            pManager.AddTextParameter("Name", "N", "Alignment name.", GH_ParamAccess.item, "Offset alignment");
            pManager[pManager.AddTextParameter("Description", "D", "Alignment description.", GH_ParamAccess.item)].Optional = true;
            pManager[pManager.AddTextParameter("Type", "T", "Type, e.g. Kerb or Edge. IFC defines no predefined values; it is written as USERDEFINED with the value as object type.", GH_ParamAccess.item)].Optional = true;
            pManager[pManager.AddNumberParameter("Distances", "Di", "Distances along the parent alignment in document units at which the offsets are given. Between them the offsets change linearly; before the first and after the last they stay the same. Empty: one offset all along.", GH_ParamAccess.list)].Optional = true;
            pManager.AddNumberParameter("Lateral", "La", "Horizontal offsets from the line of the parent in document units, positive to the left: one per distance, or one for all.", GH_ParamAccess.list);
            pManager[pManager.AddNumberParameter("Vertical", "Ve", "Vertical offsets from the line of the parent in document units, positive upwards, perpendicular to the line of the parent or straight up (see Perpendicular): one per distance, or one for all. Empty: none. Needs a parent with heights.", GH_ParamAccess.list)].Optional = true;
            pManager[pManager.AddParameter(new PropertySetParam(), ComponentPropertySets.Name, ComponentPropertySets.NickName, ComponentPropertySets.Description, GH_ParamAccess.list)].Optional = true;
            ComponentClassifications.RegisterInput(this, ComponentClassifications.Description);
            pManager[pManager.AddTextParameter(ComponentGlobalId.Name, ComponentGlobalId.NickName, ComponentGlobalId.Description +
                " The GlobalId of an offset alignment of a file gives it these offsets when connected to the Alignments input of Modify Alignment.", GH_ParamAccess.item)].Optional = true;
            pManager[pManager.AddParameter(new ReferentParam(), "Referents", "Re", "Stations and other points along it, at distances along the parent. Empty: none.", GH_ParamAccess.list)].Optional = true;
            pManager[pManager.AddBooleanParameter(ComponentAlignments.Perpendicular, ComponentAlignments.PerpendicularNickName, ComponentAlignments.PerpendicularDescription, GH_ParamAccess.item, true)].Optional = true;
        }

        protected override void RegisterOutputParams(GH_OutputParamManager pManager)
        {
            pManager.AddParameter(new AlignmentParam(), "Alignment", "Al", "IfcHopper offset alignment. It has a line once connected to the Alignments input of Alignment or Modify Alignment.", GH_ParamAccess.item);
        }

        protected override void SolveInstance(IGH_DataAccess DA)
        {
            string description = null, type = null;
            if (!TryReadName(DA, Input.Name, out string name)) return;
            DA.GetData(Input.Description, ref description);
            DA.GetData(Input.Type, ref type);
            List<double> distances = new List<double>(), lateral = new List<double>(), vertical = new List<double>();
            DA.GetDataList(Input.Distances, distances);
            if (!DA.GetDataList(Input.Lateral, lateral)) return;
            DA.GetDataList(Input.Vertical, vertical);
            var perpendicular = true;
            DA.GetData(Input.Perpendicular, ref perpendicular);

            var units = DocumentUnits.For(this);
            AlignmentOffsets offsets;
            try { offsets = Offsets(distances, lateral, vertical, units, perpendicular ? VerticalOffsetDirection.Perpendicular : VerticalOffsetDirection.StraightUp); }
            catch (ArgumentException error)
            {
                AddRuntimeMessage(GH_RuntimeMessageLevel.Error, error.Message);
                return;
            }
            var alignment = new Alignment(name, offsets) { Description = ComponentInputs.NormalizeText(description) };
            alignment.SetType(type);
            if (!ApplyIdentityAndMetadata(DA, alignment, Input.GlobalId, Input.PropertySets)) return;
            try { alignment.AddReferents(ComponentInputs.ValidItems<Referent>(DA, Input.Referents)); }
            catch (ArgumentException error)
            {
                AddRuntimeMessage(GH_RuntimeMessageLevel.Error, error.Message);
                return;
            }
            DA.SetData(0, new AlignmentGoo(alignment));
        }

        /// <summary>The offsets in metres; one lateral and one vertical value apply to all distances.</summary>
        /// <exception cref="ArgumentException">The lists do not match, or the distances are not distinct.</exception>
        internal static AlignmentOffsets Offsets(IReadOnlyList<double> distances, IReadOnlyList<double> lateral, IReadOnlyList<double> vertical, DocumentUnits units,
            VerticalOffsetDirection direction = VerticalOffsetDirection.Perpendicular)
        {
            var count = Math.Max(1, distances.Count);
            if (lateral.Count != 1 && lateral.Count != count)
                throw new ArgumentException($"Lateral has {lateral.Count} values for {distances.Count} distances: give one per distance, or one for all.");
            if (vertical.Count > 1 && vertical.Count != count)
                throw new ArgumentException($"Vertical has {vertical.Count} values for {distances.Count} distances: give one per distance, one for all, or none.");
            double At(IReadOnlyList<double> values, int i) => values.Count == 0 ? 0 : values[values.Count == 1 ? 0 : i];
            return new AlignmentOffsets(Enumerable.Range(0, count).Select(i =>
                new OffsetPoint(distances.Count == 0 ? 0 : units.ToMetres(distances[i]), units.ToMetres(At(lateral, i)), units.ToMetres(At(vertical, i)))), direction);
        }

        protected override Bitmap Icon => Properties.Resources.OffsetAlignment;

        public override Guid ComponentGuid => new Guid("be08d73b-ccd1-40bc-a0f4-c70d9bb23311");
    }
}
