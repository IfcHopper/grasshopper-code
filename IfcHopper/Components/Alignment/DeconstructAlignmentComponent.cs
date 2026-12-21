using System;
using System.Drawing;
using System.Linq;
using Grasshopper.Kernel;
using IfcHopper.Core.Model;
using IfcHopper.Types;

namespace IfcHopper.Components
{
    public class DeconstructAlignmentComponent : DeconstructComponentBase
    {
        public DeconstructAlignmentComponent()
          : base("Deconstruct Alignment", "DeAlign",
              "Deconstructs an IFC alignment into its layouts, its line and its referents.",
              ComponentCategory.Alignment)
        {
        }

        public override GH_Exposure Exposure => GH_Exposure.secondary;

        protected override void RegisterInputParams(GH_InputParamManager pManager)
        {
            pManager.AddParameter(new AlignmentParam(), "Alignment", "Al", "IfcHopper alignment.", GH_ParamAccess.item);
        }

        protected override void RegisterOutputParams(GH_OutputParamManager pManager)
        {
            RegisterCommonOutputs(pManager);
            pManager.AddTextParameter("Type", "T", "Predefined type, or the object type when user defined.", GH_ParamAccess.item);
            pManager.AddCurveParameter("Curve", "C", "The alignment as a polycurve in world coordinates. Straights are lines, and arcs at constant height or on a straight are arcs. Transitions and curves with a gradient are NURBS curves within the document tolerance. With cant, the height is that of the track centre.", GH_ParamAccess.item);
            pManager.AddCurveParameter("Plan Curve", "PC", "The horizontal curve only, as a polycurve in the XY plane of the alignment's placement. Straights are lines, circular curves are arcs, and transitions are NURBS curves within the document tolerance.", GH_ParamAccess.item);
            pManager.AddNumberParameter("Length", "L", "Length of the horizontal curve in document units. Distances along the alignment are measured on it.", GH_ParamAccess.item);
            pManager.AddParameter(new AlignmentLayoutParam(), "Horizontal", "H", "Horizontal layout. A child alignment gives that of its parent. Empty when the file only has a curve, and for an offset alignment.", GH_ParamAccess.item);
            pManager.AddParameter(new AlignmentLayoutParam(), "Vertical", "V", "Vertical layout. Empty when there is none.", GH_ParamAccess.item);
            pManager.AddParameter(new AlignmentLayoutParam(), "Cant", "Ca", "Cant layout. Empty when there is none.", GH_ParamAccess.item);
            pManager.AddParameter(new ReferentParam(), "Referents", "Re", "Stations and other points along the alignment.", GH_ParamAccess.list);
            pManager.AddParameter(new AlignmentParam(), "Alignments", "Al", "Child alignments, which use the horizontal layout of this one, and offset alignments along it.", GH_ParamAccess.list);
            pManager.AddParameter(new PropertySetParam(), ComponentPropertySets.Name, ComponentPropertySets.NickName, ComponentPropertySets.OutputDescription, GH_ParamAccess.list);
            ComponentClassifications.RegisterOutput(this);
            RegisterPlacementOutput(pManager);
            pManager.AddNumberParameter(OffsetDistances, "OD", "Offset alignment: distances along its parent in document units at which its offsets are given. Empty for other alignments.", GH_ParamAccess.list);
            pManager.AddNumberParameter(LateralOffsets, "OL", "Offset alignment: horizontal offsets from the line of its parent in document units, positive to the left, one per distance.", GH_ParamAccess.list);
            pManager.AddNumberParameter(VerticalOffsets, "OV", "Offset alignment: vertical offsets from the line of its parent in document units, positive upwards, one per distance.", GH_ParamAccess.list);
            pManager.AddBooleanParameter(OffsetsPerpendicular, "OP", "Offset alignment: true when its vertical offsets are perpendicular to the line of its parent, tilted back by its gradient; false when they are straight up. Empty for other alignments.", GH_ParamAccess.item);
        }

        private const string OffsetDistances = "Offset Distances", LateralOffsets = "Lateral Offsets", VerticalOffsets = "Vertical Offsets", OffsetsPerpendicular = "Offsets Perpendicular";

        protected override bool IsAdvancedOutput(IGH_Param parameter) =>
            base.IsAdvancedOutput(parameter) || parameter.Name == OffsetDistances || parameter.Name == LateralOffsets || parameter.Name == VerticalOffsets || parameter.Name == OffsetsPerpendicular;

        protected override void SolveInstance(IGH_DataAccess DA)
        {
            AlignmentGoo goo = null;
            if (!ComponentInputs.TryGetValid(DA, 0, ref goo)) return;

            var alignment = goo.Value;
            var units = DocumentUnits.For(this);
            SetCommonOutputs(DA, alignment);
            DA.SetData(3, TypeOf(alignment));
            foreach (var warning in alignment.PathWarnings) AddRuntimeMessage(GH_RuntimeMessageLevel.Warning, $"{alignment.Name}: {warning}");
            if (alignment.Path != null)
            {
                DA.SetData(4, PathCurves.ToRhino(alignment.Path, units));
                DA.SetData(5, PathCurves.ToRhino(alignment.Path.Plan, units));
                DA.SetData(6, units.FromMetres(alignment.Path.Length));
            }
            if (alignment.Horizontal != null) DA.SetData(7, new AlignmentLayoutGoo(alignment.Horizontal));
            if (alignment.Vertical != null) DA.SetData(8, new AlignmentLayoutGoo(alignment.Vertical));
            if (alignment.Cant != null) DA.SetData(9, new AlignmentLayoutGoo(alignment.Cant));
            DA.SetDataList(10, alignment.Referents.Select(r => new ReferentGoo(r)));
            DA.SetDataList(11, alignment.Alignments.Select(a => new AlignmentGoo(a)));
            SetMetadataOutputs(DA, alignment, 12, 14);
            if (alignment.Offsets is AlignmentOffsets offsets)
            {
                DA.SetDataList(OffsetDistances, offsets.Points.Select(p => units.FromMetres(p.Distance)));
                DA.SetDataList(LateralOffsets, offsets.Points.Select(p => units.FromMetres(p.Lateral)));
                DA.SetDataList(VerticalOffsets, offsets.Points.Select(p => units.FromMetres(p.Vertical)));
                DA.SetData(OffsetsPerpendicular, offsets.Direction == VerticalOffsetDirection.Perpendicular);
            }
        }

        protected override Bitmap Icon => Properties.Resources.DeconstructAlignment;

        public override Guid ComponentGuid => new Guid("1b6c9e42-d7f3-4a85-90be-3f5a7c21e8d6");
    }
}
