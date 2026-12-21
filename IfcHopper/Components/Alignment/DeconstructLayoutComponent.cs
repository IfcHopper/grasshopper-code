using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using Grasshopper.Kernel;
using IfcHopper.Core.Model;
using IfcHopper.Types;

namespace IfcHopper.Components
{
    public class DeconstructLayoutComponent : IfcComponent
    {
        private static class Output
        {
            public const int Kind = 0;
            public const int Types = 1;
            public const int Distances = 2;
            public const int Lengths = 3;
            public const int StartPlanes = 4;
            public const int StartRadii = 5;
            public const int EndRadii = 6;
            public const int StartHeights = 7;
            public const int StartGradients = 8;
            public const int EndGradients = 9;
            public const int StartLeft = 10;
            public const int EndLeft = 11;
            public const int StartRight = 12;
            public const int EndRight = 13;
            public const int RailHeadDistance = 14;
            public const int GravityHeights = 15;
        }

        public DeconstructLayoutComponent()
          : base("Deconstruct Layout", "DeLayout",
              "Lists the segments of a horizontal, vertical or cant layout, one item per segment. Outputs that do not apply to the layout are empty.",
              ComponentCategory.Tab, ComponentCategory.Alignment)
        {
        }

        public override GH_Exposure Exposure => GH_Exposure.secondary;

        protected override void RegisterInputParams(GH_InputParamManager pManager)
        {
            pManager.AddParameter(new AlignmentLayoutParam(), "Layout", "La", "Layout of an alignment.", GH_ParamAccess.item);
        }

        protected override void RegisterOutputParams(GH_OutputParamManager pManager)
        {
            pManager.AddTextParameter("Kind", "K", "Horizontal, Vertical or Cant.", GH_ParamAccess.item);
            pManager.AddTextParameter("Types", "T", "Segment types, e.g. LINE, CLOTHOID, PARABOLICARC or LINEARTRANSITION.", GH_ParamAccess.list);
            pManager.AddNumberParameter("Distances", "Di", "Distance along the alignment at the start of each segment, in document units.", GH_ParamAccess.list);
            pManager.AddNumberParameter("Lengths", "L", "Length of each segment along the horizontal curve, in document units.", GH_ParamAccess.list);
            pManager.AddPlaneParameter("Start Planes", "SP", "Horizontal: start point, with X along the start direction, in the coordinate system of the alignment.", GH_ParamAccess.list);
            pManager.AddNumberParameter("Start Radii", "R0", "Horizontal: radius at the start, positive turning left, negative turning right, 0 when straight. Vertical: radius of arcs and parabolas as given in the file, usually positive in sags and negative on crests; empty when not given.", GH_ParamAccess.list);
            pManager.AddNumberParameter("End Radii", "R1", "Horizontal: radius at the end.", GH_ParamAccess.list);
            pManager.AddNumberParameter("Start Heights", "H", "Vertical: height at the start, in document units.", GH_ParamAccess.list);
            pManager.AddNumberParameter("Start Gradients", "G0", "Vertical: gradient at the start as a ratio, e.g. 0.02 for 2 %.", GH_ParamAccess.list);
            pManager.AddNumberParameter("End Gradients", "G1", "Vertical: gradient at the end as a ratio.", GH_ParamAccess.list);
            pManager.AddNumberParameter("Start Cant Left", "L0", "Cant: raising of the left rail at the start, in document units.", GH_ParamAccess.list);
            pManager.AddNumberParameter("End Cant Left", "L1", "Cant: raising of the left rail at the end.", GH_ParamAccess.list);
            pManager.AddNumberParameter("Start Cant Right", "C0", "Cant: raising of the right rail at the start.", GH_ParamAccess.list);
            pManager.AddNumberParameter("End Cant Right", "C1", "Cant: raising of the right rail at the end.", GH_ParamAccess.list);
            pManager.AddNumberParameter("Rail Head Distance", "RD", "Cant: distance between the contact points of the rails, in document units.", GH_ParamAccess.item);
            pManager.AddNumberParameter("Gravity Heights", "GH", "Horizontal: height of the gravity centre line above the track, used by Viennese bends. Empty when not given.", GH_ParamAccess.list);
        }

        protected override void SolveInstance(IGH_DataAccess DA)
        {
            AlignmentLayoutGoo goo = null;
            if (!ComponentInputs.TryGetValid(DA, 0, ref goo)) return;

            var units = DocumentUnits.For(this);
            var layout = goo.Value;
            DA.SetData(Output.Kind, layout.Kind);
            DA.SetDataList(Output.Types, layout.AllSegments.Select(s => s.Type));
            SetLengths(Output.Distances, layout.AllSegments.Select(s => (double?)s.StartDistance));
            SetLengths(Output.Lengths, layout.AllSegments.Select(s => (double?)s.Length));
            switch (layout)
            {
                case HorizontalLayout horizontal:
                    DA.SetDataList(Output.StartPlanes, horizontal.Segments.Select(s => units.ToPlane(new Placement(new[] { s.StartX, s.StartY, 0 },
                        new[] { Math.Cos(s.StartDirection), Math.Sin(s.StartDirection), 0 }, new[] { 0.0, 0, 1 }))));
                    SetLengths(Output.StartRadii, horizontal.Segments.Select(s => (double?)s.StartRadius));
                    SetLengths(Output.EndRadii, horizontal.Segments.Select(s => (double?)s.EndRadius));
                    if (horizontal.Segments.Any(s => s.GravityCenterLineHeight.HasValue))
                        SetLengths(Output.GravityHeights, horizontal.Segments.Select(s => s.GravityCenterLineHeight));
                    break;
                case VerticalLayout vertical:
                    SetLengths(Output.StartRadii, vertical.Segments.Select(s => s.Radius));
                    SetLengths(Output.StartHeights, vertical.Segments.Select(s => (double?)s.StartHeight));
                    DA.SetDataList(Output.StartGradients, vertical.Segments.Select(s => s.StartGradient));
                    DA.SetDataList(Output.EndGradients, vertical.Segments.Select(s => s.EndGradient));
                    break;
                case CantLayout cant:
                    SetLengths(Output.StartLeft, cant.Segments.Select(s => (double?)s.StartLeft));
                    SetLengths(Output.EndLeft, cant.Segments.Select(s => (double?)s.EndLeft));
                    SetLengths(Output.StartRight, cant.Segments.Select(s => (double?)s.StartRight));
                    SetLengths(Output.EndRight, cant.Segments.Select(s => (double?)s.EndRight));
                    DA.SetData(Output.RailHeadDistance, units.FromMetres(cant.RailHeadDistance));
                    break;
            }

            // Missing values stay as nulls, so every list keeps one item per segment.
            void SetLengths(int index, IEnumerable<double?> metres) =>
                DA.SetDataList(index, metres.Select(v => v.HasValue ? new Grasshopper.Kernel.Types.GH_Number(units.FromMetres(v.Value)) : null));
        }

        protected override Bitmap Icon => Properties.Resources.DeconstructLayout;

        public override Guid ComponentGuid => new Guid("92e4a1d8-5c7b-4f03-8d62-b7f1c03e9a54");
    }
}
