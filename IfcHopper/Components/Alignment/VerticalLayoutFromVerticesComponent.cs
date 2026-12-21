using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using Grasshopper.Kernel;
using Grasshopper.Kernel.Types;
using IfcHopper.Core.Model;

namespace IfcHopper.Components
{
    /// <summary>Vertical layout set out as a designer does: gradients between vertices by station and height, then a vertical curve at each vertex.</summary>
    public class VerticalLayoutFromVerticesComponent : LayoutComponentBase
    {
        private static class Input
        {
            public const int Stations = 0;
            public const int Heights = 1;
            public const int Radii = 2;
            public const int Types = 3;
            public const int StartStation = 4;
        }

        private static class Output
        {
            public const int Gradients = 1;
            public const int CurveLengths = 2;
            public const int CurveStarts = 3;
            public const int CurveEnds = 4;
        }

        public VerticalLayoutFromVerticesComponent()
          : base("Vertical Layout from Vertices", "VLayoutV",
              "Heights of an alignment (IfcAlignmentVertical) from the gradients between vertices, given by station and height, and a parabolic or circular " +
              "vertical curve of the given radius at each vertex. The layout starts at the first vertex and ends at the last; the vertices themselves are not stored in IFC.")
        {
        }

        protected override void RegisterInputParams(GH_InputParamManager pManager)
        {
            pManager.AddNumberParameter("Stations", "St", "Station of each vertex, where two gradients meet, in document units, increasing. At least two.", GH_ParamAccess.list);
            pManager.AddNumberParameter("Heights", "H", "Height of each vertex in document units.", GH_ParamAccess.list);
            pManager.AddNumberParameter("Radii", "R", "Radius of the vertical curve at each vertex between the first and the last, in document units; of a parabola, at its vertex. " +
                "The side follows from the gradients. 0 or empty: no curve, the gradient changes abruptly.", GH_ParamAccess.list);
            pManager.AddTextParameter("Types", "T", $"Type of the vertical curves: {string.Join(", ", LayoutDesign.VerticalCurveTypes)}. One item for all vertices, or one per vertex. Empty: PARABOLICARC.", GH_ParamAccess.list);
            pManager.AddNumberParameter("Start Station", "SS", "Station at the start of the horizontal layout, in document units, as given to the Alignment; a vertex is at distance Station - Start Station along it. " +
                "Stations with jumps are not supported here. Empty: 0, stations are distances.", GH_ParamAccess.item);
            for (int i = 2; i < pManager.ParamCount; i++) pManager[i].Optional = true;
        }

        protected override void RegisterOutputParams(GH_OutputParamManager pManager)
        {
            base.RegisterOutputParams(pManager);
            pManager.AddNumberParameter("Gradients", "G", "Gradient from each vertex to the next as a ratio, e.g. 0.02 for 2 %.", GH_ParamAccess.list);
            pManager.AddNumberParameter("Curve Lengths", "CL", "Length of the vertical curve at each vertex between the first and the last, along the horizontal layout, in document units; 0 where there is none.", GH_ParamAccess.list);
            pManager.AddNumberParameter("Curve Starts", "CS", "Station at which each vertical curve starts, in document units; empty where there is none.", GH_ParamAccess.list);
            pManager.AddNumberParameter("Curve Ends", "CE", "Station at which each vertical curve ends, in document units; empty where there is none.", GH_ParamAccess.list);
        }

        private protected override AlignmentLayout CreateLayout(IGH_DataAccess DA, DocumentUnits units)
        {
            var stations = new List<double>();
            var heights = new List<double>();
            DA.GetDataList(Input.Stations, stations);
            DA.GetDataList(Input.Heights, heights);
            if (stations.Count < 2 || heights.Count == 0)
            {
                AddRuntimeMessage(GH_RuntimeMessageLevel.Warning, "Connect Stations and Heights: at least two vertices.");
                return null;
            }
            if (heights.Count != stations.Count) throw new ArgumentException($"Heights has {heights.Count} items for {stations.Count} stations: give one per vertex.");
            double start = 0;
            if (ComponentInputs.IsSupplied(Params.Input[Input.StartStation]) && !DA.GetData(Input.StartStation, ref start)) throw new ArgumentException("Start Station is empty.");

            var count = stations.Count - 2;
            var radii = ReadValues(DA, Input.Radii, count);
            var types = ReadCurveTypes(DA, count);
            var design = LayoutDesign.Vertical(stations.Select((s, i) => (units.ToMetres(s - start), units.ToMetres(heights[i]))).ToList(),
                Enumerable.Range(0, count).Select(i => (units.ToMetres(radii[i] ?? 0), types[i])).ToList());

            var curves = design.Curves;
            DA.SetDataList(Output.Gradients, stations.Zip(stations.Skip(1), (a, b) => (a, b)).Select((leg, i) => (heights[i + 1] - heights[i]) / (leg.b - leg.a)));
            DA.SetDataList(Output.CurveLengths, curves.Select(c => units.FromMetres(c.Length)));
            DA.SetDataList(Output.CurveStarts, curves.Select(c => c.Length > 0 ? units.FromMetres(c.StartDistance) + start : (double?)null));
            DA.SetDataList(Output.CurveEnds, curves.Select(c => c.Length > 0 ? units.FromMetres(c.EndDistance) + start : (double?)null));
            var abrupt = curves.Select((c, i) => (c, i)).Where(x => x.c.Length == 0 && Math.Abs(x.c.EndGradient - x.c.StartGradient) > 1e-9).Select(x => x.i + 1).ToList();
            if (abrupt.Count > 0)
                AddRuntimeMessage(GH_RuntimeMessageLevel.Warning, $"Vertex {string.Join(", ", abrupt.Take(10))}{(abrupt.Count > 10 ? ", â€¦" : "")} has no vertical curve: the gradient changes abruptly there. Give a radius.");
            return design.Layout;
        }

        /// <summary>One type per vertex: none given is PARABOLICARC (null), one is for all.</summary>
        private string[] ReadCurveTypes(IGH_DataAccess DA, int count)
        {
            var given = new List<GH_String>();
            DA.GetDataList(Input.Types, given);
            if (given.Count == 0) return new string[count];
            if (given.Count == 1) return Enumerable.Repeat(given[0]?.Value, count).ToArray();
            if (given.Count != count) throw new ArgumentException($"Types has {given.Count} items for {count} vertices between the first and the last: give one, or one per vertex.");
            return given.Select(t => t?.Value).ToArray();
        }

        protected override Bitmap Icon => Properties.Resources.VerticalLayoutFromVertices;

        public override Guid ComponentGuid => new Guid("d56f2392-8a68-490c-a942-85f51ea09717");
    }
}
