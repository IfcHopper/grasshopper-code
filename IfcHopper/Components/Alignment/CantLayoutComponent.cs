using System;
using System.Collections.Generic;
using System.Drawing;
using Grasshopper.Kernel;
using IfcHopper.Core.Model;

namespace IfcHopper.Components
{
    public class CantLayoutComponent : LayoutComponentBase
    {
        private static class Input
        {
            public const int Types = 0;
            public const int Lengths = 1;
            public const int StartLeft = 2;
            public const int EndLeft = 3;
            public const int StartRight = 4;
            public const int EndRight = 5;
            public const int RailHeadDistance = 6;
        }

        private const string Start = " at the start of each segment, in document units above the vertical layout. Empty item: the end value of the segment before, or 0 for the first.";
        private const string End = " at the end of each segment. Empty item: equal to the start.";

        public CantLayoutComponent()
          : base("Cant Layout", "CLayout",
              "Raising of both rails by distance along the horizontal layout (IfcAlignmentCant), from segment types, lengths and values. An alignment with cant also needs a vertical layout.")
        {
        }

        protected override void RegisterInputParams(GH_InputParamManager pManager)
        {
            pManager.AddTextParameter("Types", "T", $"Type of each segment: {string.Join(", ", CantLayout.CreatableTypes)}.", GH_ParamAccess.list);
            pManager.AddNumberParameter("Lengths", "L", "Length of each segment along the horizontal layout in document units.", GH_ParamAccess.list);
            pManager.AddNumberParameter("Start Cant Left", "L0", "Raising of the left rail" + Start, GH_ParamAccess.list);
            pManager.AddNumberParameter("End Cant Left", "L1", "Raising of the left rail" + End, GH_ParamAccess.list);
            pManager.AddNumberParameter("Start Cant Right", "C0", "Raising of the right rail" + Start, GH_ParamAccess.list);
            pManager.AddNumberParameter("End Cant Right", "C1", "Raising of the right rail" + End, GH_ParamAccess.list);
            pManager.AddNumberParameter("Rail Head Distance", "RD", "Distance between the contact points of the two rails in document units, e.g. 1.5 m for standard gauge.", GH_ParamAccess.item);
            for (int i = Input.StartLeft; i <= Input.EndRight; i++) pManager[i].Optional = true;
        }

        private protected override AlignmentLayout CreateLayout(IGH_DataAccess DA, DocumentUnits units)
        {
            var types = ReadTypes(DA, Input.Types);
            double distance = 0;
            if (types == null || !DA.GetData(Input.RailHeadDistance, ref distance)) return null;

            double?[] Read(int index) => ReadValues(DA, index, types.Count);
            var lengths = ReadValues(DA, Input.Lengths, types.Count, true);
            double?[] startLeft = Read(Input.StartLeft), endLeft = Read(Input.EndLeft), startRight = Read(Input.StartRight), endRight = Read(Input.EndRight);

            var segments = new List<(string, double, double, double, double, double)>();
            double left = 0, right = 0;
            for (int i = 0; i < types.Count; i++)
            {
                double fromLeft = startLeft[i] ?? left, fromRight = startRight[i] ?? right;
                left = endLeft[i] ?? fromLeft;
                right = endRight[i] ?? fromRight;
                segments.Add((types[i], units.ToMetres(lengths[i].Value), units.ToMetres(fromLeft), units.ToMetres(left), units.ToMetres(fromRight), units.ToMetres(right)));
            }
            return CantLayout.Create(0, units.ToMetres(distance), segments);
        }

        protected override Bitmap Icon => Properties.Resources.CantLayout;

        public override Guid ComponentGuid => new Guid("a97433a9-86da-40d3-9feb-2fbfb37891cb");
    }
}
