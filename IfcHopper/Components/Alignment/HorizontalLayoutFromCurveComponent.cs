using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using Grasshopper.Kernel;
using IfcHopper.Core.Model;
using Rhino.Geometry;

namespace IfcHopper.Components
{
    /// <summary>Fits lines, arcs and transitions to a freeform curve in plan (see <see cref="LayoutFit"/>).</summary>
    public class HorizontalLayoutFromCurveComponent : LayoutComponentBase
    {
        private static class Input
        {
            public const int Curve = 0;
            public const int Tolerance = 1;
            public const int Transition = 2;
            public const int MinLength = 3;
        }

        /// <summary>Distance in metres between the samples of the curve, within the limits on their number.</summary>
        private const double SampleSpacing = 0.5;
        private const int MinSamples = 200, MaxSamples = 2000;

        public HorizontalLayoutFromCurveComponent()
          : base("Horizontal Layout from Curve", "HLayoutFit",
              "Fits a horizontal layout of lines, circular arcs and transitions to a freeform curve, such as a sketched line: it starts where the curve starts, " +
              "in its direction, and deviates from it by at most the tolerance where it can. Only the plan of the curve is used. Horizontal Layout, by contrast, takes curves of lines and arcs only.")
        {
        }

        public override GH_Exposure Exposure => GH_Exposure.primary;

        protected override void RegisterInputParams(GH_InputParamManager pManager)
        {
            pManager.AddCurveParameter("Curve", "C", "The curve to follow. Its heights are not used: give them by a vertical layout.", GH_ParamAccess.item);
            pManager[pManager.AddNumberParameter("Tolerance", "Tol", "Largest distance in document units between the curve and the layout. Empty: ten times the document tolerance.", GH_ParamAccess.item)].Optional = true;
            pManager.AddTextParameter("Transition", "Tr", $"Type of the transitions: {string.Join(", ", LayoutFit.TransitionTypes)}.", GH_ParamAccess.item, "CLOTHOID");
            pManager[pManager.AddNumberParameter("Min Length", "ML", "Shortest line, arc or transition in document units. Empty: 0.5 % of the length of the curve.", GH_ParamAccess.item)].Optional = true;
        }

        protected override void RegisterOutputParams(GH_OutputParamManager pManager)
        {
            base.RegisterOutputParams(pManager);
            pManager.AddNumberParameter("Deviation", "Dev", "Largest distance in document units between the curve and the layout.", GH_ParamAccess.item);
        }

        private protected override AlignmentLayout CreateLayout(IGH_DataAccess DA, DocumentUnits units)
        {
            Curve curve = null;
            string transition = null;
            double tolerance = 0, minLength = 0;
            if (!DA.GetData(Input.Curve, ref curve) || !DA.GetData(Input.Transition, ref transition)) return null;
            if (curve == null || !curve.IsValid) throw new ArgumentException("Curve is empty or invalid.");
            if (!DA.GetData(Input.Tolerance, ref tolerance)) tolerance = units.FromMetres(units.ToleranceMetres) * 10;
            if (!(tolerance > 0)) throw new ArgumentException("Tolerance must be larger than 0.");
            if (DA.GetData(Input.MinLength, ref minLength) && !(minLength > 0)) throw new ArgumentException("Min Length must be larger than 0.");

            var plan = Curve.ProjectToPlane(curve, Plane.WorldXY) ?? throw new ArgumentException("The curve has no plan: it is vertical.");
            var box = curve.GetBoundingBox(true);
            if (box.Max.Z - box.Min.Z > Tolerance(units) || Math.Abs(box.Min.Z) > Tolerance(units))
                AddRuntimeMessage(GH_RuntimeMessageLevel.Remark, "The heights of the curve are not used: heights come from the vertical layout.");

            var fit = LayoutFit.Horizontal(Samples(plan, units), units.ToMetres(tolerance), transition, units.ToMetres(minLength));
            DA.SetData(1, units.FromMetres(fit.Deviation));
            if (fit.Deviation > units.ToMetres(tolerance))
                AddRuntimeMessage(GH_RuntimeMessageLevel.Warning, FormattableString.Invariant(
                    $"The layout deviates from the curve by up to {units.FromMetres(fit.Deviation):0.###} at {units.FromMetres(fit.DeviationAt):0.###} along, more than the tolerance. Corners and kinks cannot be followed: give the curve fillets, or a larger tolerance."));
            AddRuntimeMessage(GH_RuntimeMessageLevel.Remark, $"{fit.Layout.Segments.Count} segments: {string.Join(", ", fit.Layout.Segments.GroupBy(s => s.Type).Select(g => $"{g.Count()} {g.Key}"))}.");
            return fit.Layout;
        }

        /// <summary>Samples by length along the curve in plan, in metres, with the curvature positive turning left.</summary>
        private static List<CurveSample> Samples(Curve plan, DocumentUnits units)
        {
            var length = plan.GetLength();
            var count = Math.Max(MinSamples, Math.Min(MaxSamples, (int)Math.Ceiling(units.ToMetres(length) / SampleSpacing)));
            var samples = new List<CurveSample>(count + 1);
            for (int i = 0; i <= count; i++)
            {
                var s = length * i / count;
                if (!plan.LengthParameter(s, out var t)) t = plan.Domain.ParameterAt((double)i / count);
                var point = plan.PointAt(t);
                var tangent = plan.TangentAt(t);
                var bend = plan.CurvatureAt(t);
                var curvature = bend.Length * Math.Sign(Vector3d.CrossProduct(tangent, bend).Z);
                samples.Add(new CurveSample(units.ToMetres(s), units.ToMetres(point.X), units.ToMetres(point.Y), Math.Atan2(tangent.Y, tangent.X), curvature / units.ToMetres(1)));
            }
            return samples;
        }

        protected override Bitmap Icon => Properties.Resources.HorizontalLayoutFromCurve;

        public override Guid ComponentGuid => new Guid("ab24b0e4-e401-4f9b-94fc-7da73fbb06bf");
    }
}
