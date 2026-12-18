using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using Grasshopper.Kernel;
using Grasshopper.Kernel.Types;
using IfcHopper.Core.Model;
using Rhino.Geometry;

namespace IfcHopper.Components
{
    /// <summary>Horizontal layout set out as a designer does: straights between vertices, then a radius and transitions at each vertex.</summary>
    public class HorizontalLayoutFromVerticesComponent : LayoutComponentBase
    {
        private static class Input
        {
            public const int Vertices = 0;
            public const int Radii = 1;
            public const int TransitionsIn = 2;
            public const int TransitionsOut = 3;
            public const int TransitionTypes = 4;
        }

        private static class Output
        {
            public const int Deflections = 1;
            public const int TangentsIn = 2;
            public const int TangentsOut = 3;
            public const int CurveStarts = 4;
            public const int CurveEnds = 5;
            public const int ArcLengths = 6;
        }

        public HorizontalLayoutFromVerticesComponent()
          : base("Horizontal Layout from Vertices", "HLayoutV",
              "Layout of an alignment in plan (IfcAlignmentHorizontal) from the straights between vertices and a curve at each vertex: a transition, " +
              "a circular arc of the given radius and a transition. The line starts at the first vertex and ends at the last; the vertices themselves are not stored in IFC.")
        {
        }

        protected override void RegisterInputParams(GH_InputParamManager pManager)
        {
            pManager.AddPointParameter("Vertices", "V", "Points where the straights meet, in order, e.g. the corners of a polyline. At least two. Their heights are not used: heights come from the vertical layout.", GH_ParamAccess.list);
            pManager.AddNumberParameter("Radii", "R", "Radius of the arc at each vertex between the first and the last, in document units, larger than 0. The side follows from the vertices. Not needed where the line does not turn.", GH_ParamAccess.list);
            pManager.AddNumberParameter("Transitions In", "L1", "Length of the transition from the straight before into each arc, in document units; 0 for none. Empty: no transitions.", GH_ParamAccess.list);
            pManager.AddNumberParameter("Transitions Out", "L2", "Length of the transition from each arc to the straight after, in document units; 0 for none. Empty: as Transitions In.", GH_ParamAccess.list);
            pManager.AddTextParameter("Transition Types", "T", $"Type of the transitions: {string.Join(", ", LayoutDesign.HorizontalTransitionTypes)}. One item for all vertices, or one per vertex. Empty: CLOTHOID.", GH_ParamAccess.list);
            for (int i = 1; i < pManager.ParamCount; i++) pManager[i].Optional = true;
        }

        protected override void RegisterOutputParams(GH_OutputParamManager pManager)
        {
            base.RegisterOutputParams(pManager);
            pManager.AddNumberParameter("Deflections", "Df", "Change of direction at each vertex between the first and the last, in radians: positive turning left.", GH_ParamAccess.list);
            pManager.AddNumberParameter("Tangents In", "T1", "Distance from the start of each curve to its vertex, along the straight before, in document units.", GH_ParamAccess.list);
            pManager.AddNumberParameter("Tangents Out", "T2", "Distance from each vertex to the end of its curve, along the straight after, in document units.", GH_ParamAccess.list);
            pManager.AddNumberParameter("Curve Starts", "CS", "Distance along the layout at which each curve starts (end of the straight), in document units.", GH_ParamAccess.list);
            pManager.AddNumberParameter("Curve Ends", "CE", "Distance along the layout at which each curve ends (start of the straight), in document units.", GH_ParamAccess.list);
            pManager.AddNumberParameter("Arc Lengths", "AL", "Length of the circular arc of each curve, in document units; 0 where the transitions meet.", GH_ParamAccess.list);
        }

        private protected override AlignmentLayout CreateLayout(IGH_DataAccess DA, DocumentUnits units)
        {
            var vertices = new List<Point3d>();
            DA.GetDataList(Input.Vertices, vertices);
            if (vertices.Count < 2)
            {
                AddRuntimeMessage(GH_RuntimeMessageLevel.Warning, "Connect Vertices: at least two points.");
                return null;
            }
            var heights = vertices.Select(v => v.Z).ToList();
            if (heights.Max() - heights.Min() > Tolerance(units) || Math.Abs(heights[0]) > Tolerance(units))
                AddRuntimeMessage(GH_RuntimeMessageLevel.Remark, "The heights of the vertices are not used: heights come from the vertical layout.");

            var count = vertices.Count - 2;
            double?[] radii = ReadValues(DA, Input.Radii, count), transitionsIn = ReadValues(DA, Input.TransitionsIn, count), transitionsOut = ReadValues(DA, Input.TransitionsOut, count);
            var types = ReadTransitionTypes(DA, count);
            var design = LayoutDesign.Horizontal(vertices.Select(v => (units.ToMetres(v.X), units.ToMetres(v.Y))).ToList(),
                Enumerable.Range(0, count).Select(i => (
                    units.ToMetres(radii[i] ?? 0),
                    units.ToMetres(transitionsIn[i] ?? 0),
                    units.ToMetres(transitionsOut[i] ?? transitionsIn[i] ?? 0),
                    types[i])).ToList());

            var curves = design.Curves;
            DA.SetDataList(Output.Deflections, curves.Select(c => c.Deflection));
            DA.SetDataList(Output.TangentsIn, curves.Select(c => units.FromMetres(c.TangentIn)));
            DA.SetDataList(Output.TangentsOut, curves.Select(c => units.FromMetres(c.TangentOut)));
            DA.SetDataList(Output.CurveStarts, curves.Select(c => c.Radius == 0 ? (double?)null : units.FromMetres(c.StartDistance)));
            DA.SetDataList(Output.CurveEnds, curves.Select(c => c.Radius == 0 ? (double?)null : units.FromMetres(c.EndDistance)));
            DA.SetDataList(Output.ArcLengths, curves.Select(c => units.FromMetres(c.ArcLength)));
            var straight = curves.Select((c, i) => (c, i)).Where(x => x.c.Radius == 0).Select(x => x.i + 1).ToList();
            if (straight.Count > 0)
                AddRuntimeMessage(GH_RuntimeMessageLevel.Remark, $"The line does not turn at vertex {string.Join(", ", straight.Take(10))}{(straight.Count > 10 ? ", …" : "")}: no curve there, and Curve Starts and Curve Ends are empty.");
            return design.Layout;
        }

        /// <summary>One type per vertex: none given is CLOTHOID (null), one is for all.</summary>
        private string[] ReadTransitionTypes(IGH_DataAccess DA, int count)
        {
            var given = new List<GH_String>();
            DA.GetDataList(Input.TransitionTypes, given);
            if (given.Count == 0) return new string[count];
            if (given.Count == 1) return Enumerable.Repeat(given[0]?.Value, count).ToArray();
            if (given.Count != count) throw new ArgumentException($"Transition Types has {given.Count} items for {count} vertices between the first and the last: give one, or one per vertex.");
            return given.Select(t => t?.Value).ToArray();
        }

        protected override Bitmap Icon => Properties.Resources.HorizontalLayoutFromVertices;

        public override Guid ComponentGuid => new Guid("c4fe4cd1-859b-4a90-b40a-87577553f49c");
    }
}
