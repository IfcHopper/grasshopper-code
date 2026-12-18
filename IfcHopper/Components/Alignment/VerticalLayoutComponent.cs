using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using Grasshopper.Kernel;
using IfcHopper.Core.Model;
using Rhino.Geometry;

namespace IfcHopper.Components
{
    public class VerticalLayoutComponent : LayoutComponentBase
    {
        private static class Input
        {
            public const int StartHeight = 0;
            public const int Types = 1;
            public const int Lengths = 2;
            public const int StartGradients = 3;
            public const int EndGradients = 4;
            public const int Radii = 5;
            public const int Curve = 6;
            public const int EndRadii = 7;
        }

        /// <summary>Relative difference between a given radius and the one that follows from the gradients that is not reported.</summary>
        private const double RadiusTolerance = 0.001;

        public VerticalLayoutComponent()
          : base("Vertical Layout", "VLayout",
              "Heights of an alignment by distance along its horizontal layout (IfcAlignmentVertical), from segment types, lengths and gradients or radii, or from a distance/height curve. " +
              "Each segment starts at the end height of the one before.")
        {
        }

        protected override void RegisterInputParams(GH_InputParamManager pManager)
        {
            pManager.AddNumberParameter("Start Height", "H", "Height at the start in document units. Empty: 0. Not used with Curve.", GH_ParamAccess.item);
            pManager.AddTextParameter("Types", "T", $"Type of each segment: {string.Join(", ", VerticalLayout.CreatableTypes)}.", GH_ParamAccess.list);
            pManager.AddNumberParameter("Lengths", "L", "Length of each segment along the horizontal layout in document units, not along the slope.", GH_ParamAccess.list);
            pManager.AddNumberParameter("Start Gradients", "G0", "Gradient at the start of each segment as a ratio, e.g. 0.02 for 2 %, positive when rising. Empty item: the end gradient of the segment before.", GH_ParamAccess.list);
            pManager.AddNumberParameter("End Gradients", "G1", "Gradient at the end of each segment as a ratio. Empty item: equal to the start for a constant gradient, from the radius for arcs and parabolas. Leave it empty for clothoids: it follows from their radii.", GH_ParamAccess.list);
            pManager.AddNumberParameter("Radii", "R", "Radius of arcs, and of parabolas at their vertex, in document units: positive in sags, negative on crests. Only needed without an end gradient. For clothoids: the radius at the start, 0 or empty where straight.", GH_ParamAccess.list);
            pManager.AddCurveParameter("Curve", "C", "Curve to use instead of the other inputs, in the world XY plane: X is the distance along, Y the height, in document units. Lines, arcs and parabolas (degree 2 with a vertical axis); other spans are an error.", GH_ParamAccess.item);
            pManager.AddNumberParameter("End Radii", "R1", "Radius at the end of each clothoid in document units, like Radii; 0 or empty where straight. The radius changes linearly in curvature along the slope. Ignored by other types.", GH_ParamAccess.list);
            for (int i = 0; i < pManager.ParamCount; i++) pManager[i].Optional = true;
        }

        private protected override AlignmentLayout CreateLayout(IGH_DataAccess DA, DocumentUnits units)
        {
            var curve = ReadCurve(DA, Input.Curve, Input.StartHeight, Input.Types, Input.Lengths, Input.StartGradients, Input.EndGradients, Input.Radii, Input.EndRadii);
            if (curve != null) return FromCurve(curve, units);

            var types = ReadTypes(DA, Input.Types, ", or a distance/height curve");
            if (types == null) return null;
            var height = 0.0;
            if (ComponentInputs.IsSupplied(Params.Input[Input.StartHeight]) && !DA.GetData(Input.StartHeight, ref height)) throw new ArgumentException("Start Height is empty.");
            var lengths = ReadValues(DA, Input.Lengths, types.Count, true);
            double?[] start = ReadValues(DA, Input.StartGradients, types.Count), end = ReadValues(DA, Input.EndGradients, types.Count), radii = ReadValues(DA, Input.Radii, types.Count),
                endRadii = ReadValues(DA, Input.EndRadii, types.Count);

            var segments = new List<(string Type, double Length, double Start, double End, double StartRadius, double EndRadius)>();
            for (int i = 0; i < types.Count; i++)
            {
                var from = start[i] ?? (i > 0 ? segments[i - 1].End : throw new ArgumentException("Segment 0: it needs a start gradient."));
                var length = units.ToMetres(lengths[i].Value);
                if (IsClothoid(types[i]))
                {
                    if (end[i].HasValue) throw new ArgumentException($"Segment {i}: the end gradient of a clothoid follows from its radii. Leave its item of End Gradients empty.");
                    double r0 = units.ToMetres(radii[i] ?? 0), r1 = units.ToMetres(endRadii[i] ?? 0);
                    segments.Add((types[i], length, from, ClothoidEndGradient(i, types[i], length, from, r0, r1), r0, r1));
                }
                else
                {
                    if (endRadii[i] is double unused && unused != 0)
                        AddRuntimeMessage(GH_RuntimeMessageLevel.Warning, $"Segment {i}: End Radii is only used by clothoids; it is ignored.");
                    segments.Add((types[i], length, from, end[i] ?? EndGradient(i, types[i], length, from, radii[i], units), 0, 0));
                }
            }
            return Checked(VerticalLayout.Create(0, units.ToMetres(height), segments), radii, units);
        }

        private static bool IsClothoid(string type) => string.Equals(type?.Trim(), "CLOTHOID", StringComparison.OrdinalIgnoreCase);

        /// <summary>Gradient at the end of a vertical clothoid, which the next segment may start with.</summary>
        private static double ClothoidEndGradient(int index, string type, double length, double start, double startRadius, double endRadius)
        {
            try { return VerticalLayout.Create(0, 0, new[] { (type, length, start, start, startRadius, endRadius) }).Segments[0].EndGradient; }
            // One segment alone: the message starts with "Segment 0: ".
            catch (ArgumentException error) { throw new ArgumentException($"Segment {index}: {error.Message.Substring(error.Message.IndexOf(':') + 2)}", error); }
        }

        private static double EndGradient(int index, string type, double length, double start, double? radius, DocumentUnits units)
        {
            if (string.Equals(type?.Trim(), "CONSTANTGRADIENT", StringComparison.OrdinalIgnoreCase)) return start;
            // Types that do not exist are reported when the layout is created.
            if (!VerticalLayout.CreatableTypes.Contains(type?.Trim(), StringComparer.OrdinalIgnoreCase)) return start;
            if (!radius.HasValue) throw new ArgumentException($"Segment {index}: it needs an end gradient or a radius.");
            try { return VerticalLayout.EndGradient(type, length, start, units.ToMetres(radius.Value)); }
            catch (ArgumentException error) { throw new ArgumentException($"Segment {index}: {error.Message}", error); }
        }

        /// <summary>The layout, after warnings about radii that do not fit the gradients and about kinks.</summary>
        private VerticalLayout Checked(VerticalLayout layout, double?[] radii, DocumentUnits units)
        {
            for (int i = 0; i < layout.Segments.Count; i++)
            {
                var actual = layout.Segments[i].Radius;
                // Files differ in the sign of the radius, so values taken from one are compared without it.
                if (radii?[i] is double given && given != 0 && actual.HasValue && Math.Abs(Math.Abs(units.ToMetres(given)) - Math.Abs(actual.Value)) > RadiusTolerance * Math.Abs(actual.Value))
                    AddRuntimeMessage(GH_RuntimeMessageLevel.Warning, $"Segment {i}: radius {given:0.###} does not fit the gradients, which give {units.FromMetres(actual.Value):0.###}. The gradients are used.");
            }
            ReportKinks(layout.Segments.Zip(layout.Segments.Skip(1), (a, b) => (Math.Atan(a.EndGradient), Math.Atan(b.StartGradient))));
            return layout;
        }

        private VerticalLayout FromCurve(Curve curve, DocumentUnits units)
        {
            var box = curve.GetBoundingBox(true);
            if (box.Max.Z - box.Min.Z > Tolerance(units)) throw new ArgumentException("The curve must lie in the world XY plane: X is the distance along, Y the height.");
            var segments = new List<(string Type, double Length, double Start, double End)>();
            foreach (var span in Spans(curve))
            {
                var index = segments.Count;
                var arc = Arc.Unset;
                var type = span.IsLinear(Tolerance(units)) ? "CONSTANTGRADIENT" : IsArc(span, units, out arc) ? "CIRCULARARC" : IsParabola(span, units) ? "PARABOLICARC"
                    : throw UnusableSpan(index, span, "is not a line, an arc or a parabola with a vertical axis.");
                Vector3d start = span.TangentAtStart, end = span.TangentAtEnd;
                // An arc longer than a half circle turns back although both ends run forward.
                if (!(start.X > 1e-9 && end.X > 1e-9) || type == "CIRCULARARC" && arc.Angle >= Math.PI)
                    throw UnusableSpan(index, span, "does not run towards larger distances (+X) everywhere. Flip the curve if it runs the other way.");
                double from = start.Y / start.X;
                segments.Add((type, units.ToMetres(span.PointAtEnd.X - span.PointAtStart.X), from, type == "CONSTANTGRADIENT" ? from : end.Y / end.X));
            }
            return Checked(VerticalLayout.Create(units.ToMetres(curve.PointAtStart.X), units.ToMetres(curve.PointAtStart.Y), segments), null, units);
        }

        /// <summary>True when the height is a quadratic polynomial of the distance: degree 2, not rational, with evenly spaced distances.</summary>
        private static bool IsParabola(Curve span, DocumentUnits units)
        {
            var nurbs = span.ToNurbsCurve();
            return nurbs != null && nurbs.Degree == 2 && nurbs.Points.Count == 3 && !nurbs.IsRational &&
                Math.Abs(nurbs.Points[0].Location.X + nurbs.Points[2].Location.X - 2 * nurbs.Points[1].Location.X) <= Tolerance(units);
        }

        protected override Bitmap Icon => Properties.Resources.VerticalLayout;

        public override Guid ComponentGuid => new Guid("bed987ea-1580-4872-bdad-0804c381959f");
    }
}
