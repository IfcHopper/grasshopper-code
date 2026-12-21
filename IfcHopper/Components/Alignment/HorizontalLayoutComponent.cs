using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using Grasshopper.Kernel;
using IfcHopper.Core.Model;
using Rhino.Geometry;

namespace IfcHopper.Components
{
    public class HorizontalLayoutComponent : LayoutComponentBase
    {
        private static class Input
        {
            public const int Start = 0;
            public const int Types = 1;
            public const int Lengths = 2;
            public const int StartRadii = 3;
            public const int EndRadii = 4;
            public const int Curve = 5;
            public const int GravityHeights = 6;
        }

        public HorizontalLayoutComponent()
          : base("Horizontal Layout", "HLayout",
              "Layout of an alignment in plan (IfcAlignmentHorizontal), from segment types, lengths and radii, or from a curve of lines and arcs. " +
              "Each segment starts where the one before ends, in the same direction.")
        {
        }

        protected override void RegisterInputParams(GH_InputParamManager pManager)
        {
            pManager.AddPlaneParameter("Start", "S", "Start point, with X along the start direction, level and with Z up. Empty: world XY. The height comes from the vertical layout. Not used with Curve.", GH_ParamAccess.item);
            pManager.AddTextParameter("Types", "T", $"Type of each segment: {string.Join(", ", HorizontalLayout.CreatableTypes)}.", GH_ParamAccess.list);
            pManager.AddNumberParameter("Lengths", "L", "Length of each segment in document units.", GH_ParamAccess.list);
            pManager.AddNumberParameter("Start Radii", "R0", "Radius at the start of each segment in document units: positive turning left, negative turning right, 0 when straight. Empty: straight.", GH_ParamAccess.list);
            pManager.AddNumberParameter("End Radii", "R1", "Radius at the end of each segment, like Start Radii. Empty: equal to the start. Transitions need different radii.", GH_ParamAccess.list);
            pManager.AddCurveParameter("Curve", "C", "Curve of lines and arcs to use instead of the other inputs. It must be level; its height is not used. Other spans are an error: use the lists for transitions.", GH_ParamAccess.item);
            pManager.AddNumberParameter("Gravity Heights", "GH", "Height of the gravity centre line above the track for each segment in document units, needed by Viennese bends and ignored by other types. Empty: none.", GH_ParamAccess.list);
            for (int i = 0; i < pManager.ParamCount; i++) pManager[i].Optional = true;
        }

        private protected override AlignmentLayout CreateLayout(IGH_DataAccess DA, DocumentUnits units)
        {
            var curve = ReadCurve(DA, Input.Curve, Input.Start, Input.Types, Input.Lengths, Input.StartRadii, Input.EndRadii, Input.GravityHeights);
            if (curve != null) return FromCurve(curve, units);

            var types = ReadTypes(DA, Input.Types, ", or a curve of lines and arcs");
            if (types == null) return null;
            double?[] lengths = ReadValues(DA, Input.Lengths, types.Count, true), start = ReadValues(DA, Input.StartRadii, types.Count), end = ReadValues(DA, Input.EndRadii, types.Count),
                gravity = ReadValues(DA, Input.GravityHeights, types.Count);

            var plane = Plane.WorldXY;
            if (ComponentInputs.IsSupplied(Params.Input[Input.Start]) && (!DA.GetData(Input.Start, ref plane) || !plane.IsValid)) throw new ArgumentException("Start is empty or invalid.");
            if (plane.ZAxis.Z < 1 - 1e-9) throw new ArgumentException("The start plane must be level, with Z up.");
            ReportHeight(plane.OriginZ, units);

            var layout = HorizontalLayout.Create(units.ToMetres(plane.OriginX), units.ToMetres(plane.OriginY), Math.Atan2(plane.XAxis.Y, plane.XAxis.X),
                types.Select((type, i) => (type, units.ToMetres(lengths[i].Value), units.ToMetres(start[i] ?? 0), units.ToMetres(end[i] ?? start[i] ?? 0),
                    gravity[i].HasValue ? units.ToMetres(gravity[i].Value) : (double?)null)));
            var bend = layout.Segments.FirstOrDefault(s => s.Type == "VIENNESEBEND");
            if (bend != null && bend != layout.Segments[layout.Segments.Count - 1])
                AddRuntimeMessage(GH_RuntimeMessageLevel.Remark, "A Viennese bend also turns with the change of the cant over it. The segments after it are placed as if the cant did not change; the Alignment component places them with its cant.");
            return layout;
        }

        private HorizontalLayout FromCurve(Curve curve, DocumentUnits units)
        {
            var box = curve.GetBoundingBox(true);
            if (box.Max.Z - box.Min.Z > Tolerance(units)) throw new ArgumentException("The curve must be level. Project it to a horizontal plane, and give the heights by a vertical layout.");
            ReportHeight(box.Min.Z, units);

            var segments = new List<HorizontalSegment>();
            var directions = new List<(double Start, double End)>();
            var distance = 0.0;
            foreach (var span in Spans(curve))
            {
                double length, radius = 0;
                if (IsLine(span, units)) length = span.PointAtStart.DistanceTo(span.PointAtEnd);
                else if (IsArc(span, units, out var arc))
                {
                    length = arc.Length;
                    radius = Turn(span) * arc.Radius;
                }
                else throw UnusableSpan(segments.Count, span, "is not a line or an arc. Give transitions by Types, Lengths and radii.");

                Point3d point = span.PointAtStart;
                directions.Add((Direction(span.TangentAtStart), Direction(span.TangentAtEnd)));
                segments.Add(new HorizontalSegment(radius == 0 ? "LINE" : "CIRCULARARC", distance, units.ToMetres(length), units.ToMetres(point.X), units.ToMetres(point.Y),
                    directions[directions.Count - 1].Start, units.ToMetres(radius), units.ToMetres(radius)));
                distance += units.ToMetres(length);
            }
            ReportKinks(directions.Zip(directions.Skip(1), (a, b) => (a.End, b.Start)));
            return new HorizontalLayout(segments);
        }

        private static bool IsLine(Curve span, DocumentUnits units) => span.IsLinear(Tolerance(units));

        private static double Direction(Vector3d tangent) => Math.Atan2(tangent.Y, tangent.X);

        private void ReportHeight(double height, DocumentUnits units)
        {
            if (Math.Abs(height) > Tolerance(units))
                AddRuntimeMessage(GH_RuntimeMessageLevel.Remark, $"The height {height:0.###} is not used: heights come from the vertical layout.");
        }

        protected override Bitmap Icon => Properties.Resources.HorizontalLayout;

        public override Guid ComponentGuid => new Guid("8f3668e6-90a2-4806-95b6-bb840425564a");
    }
}
