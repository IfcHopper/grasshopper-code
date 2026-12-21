using System;
using System.Collections.Generic;
using System.Linq;
using Grasshopper.Kernel;
using Grasshopper.Kernel.Types;
using IfcHopper.Core.Model;
using IfcHopper.Types;
using Rhino.Geometry;

namespace IfcHopper.Components
{
    /// <summary>Common parts of the layout components: segment types with lists of values, one item per segment, or a Rhino curve.</summary>
    public abstract class LayoutComponentBase : IfcComponent
    {
        /// <summary>Change of direction in radians between segments that is not reported.</summary>
        private const double KinkTolerance = 1e-4;

        /// <summary>Deviation in metres up to which a span is a line, arc or parabola. Larger ones are errors: nothing is approximated.</summary>
        private const double ShapeTolerance = 1e-6;

        protected LayoutComponentBase(string name, string nickname, string description)
          : base(name, nickname, description, ComponentCategory.Tab, ComponentCategory.Alignment)
        {
        }

        protected override void RegisterOutputParams(GH_OutputParamManager pManager)
        {
            pManager.AddParameter(new AlignmentLayoutParam(), "Layout", "La", "Layout, for the Alignment component.", GH_ParamAccess.item);
        }

        protected override void SolveInstance(IGH_DataAccess DA)
        {
            try
            {
                var layout = CreateLayout(DA, DocumentUnits.For(this));
                if (layout != null) DA.SetData(0, new AlignmentLayoutGoo(layout));
            }
            catch (ArgumentException error)
            {
                AddRuntimeMessage(GH_RuntimeMessageLevel.Error, error.Message);
            }
        }

        /// <summary>The layout, or null when inputs are missing. Throws <see cref="ArgumentException"/> for values that cannot be used.</summary>
        private protected abstract AlignmentLayout CreateLayout(IGH_DataAccess DA, DocumentUnits units);

        /// <summary>Segment types; null, with a warning, when there are none.</summary>
        private protected List<string> ReadTypes(IGH_DataAccess DA, int index, string alternative = null)
        {
            var types = new List<GH_String>();
            DA.GetDataList(index, types);
            if (types.Count > 0) return types.Select(t => t?.Value).ToList();
            AddRuntimeMessage(GH_RuntimeMessageLevel.Warning, $"Connect {Params.Input[index].Name} and the values of the segments{alternative}.");
            return null;
        }

        /// <summary>One value per segment; null where an item, or the whole list, is empty.</summary>
        /// <param name="required">Whether every segment needs a value.</param>
        private protected double?[] ReadValues(IGH_DataAccess DA, int index, int count, bool required = false)
        {
            var values = new List<GH_Number>();
            DA.GetDataList(index, values);
            var name = Params.Input[index].Name;
            if (values.Count == 0 && !required) return new double?[count];
            if (values.Count != count) throw new ArgumentException($"{name} has {values.Count} items for {count} segments: give one per segment.");
            var missing = values.IndexOf(null);
            if (required && missing >= 0) throw new ArgumentException($"{name}: item {missing} is empty.");
            return values.Select(v => v?.Value).ToArray();
        }

        /// <summary>The curve to make the layout from; null when the other inputs are used. Both at once is an error.</summary>
        private protected Curve ReadCurve(IGH_DataAccess DA, int index, params int[] others)
        {
            if (!ComponentInputs.IsSupplied(Params.Input[index])) return null;
            Curve curve = null;
            if (!DA.GetData(index, ref curve) || curve == null || !curve.IsValid) throw new ArgumentException("Curve is empty or invalid.");
            var used = others.Where(i => ComponentInputs.IsSupplied(Params.Input[i])).Select(i => Params.Input[i].Name).ToList();
            return used.Count == 0 ? curve : throw new ArgumentException($"Connect either Curve or {string.Join(", ", used)}, not both.");
        }

        /// <summary>The spans of a curve, in order.</summary>
        private protected static Curve[] Spans(Curve curve)
        {
            var spans = curve.DuplicateSegments();
            return spans == null || spans.Length == 0 ? new[] { curve } : spans;
        }

        private protected static double Tolerance(DocumentUnits units) => units.FromMetres(ShapeTolerance);

        private protected static bool IsArc(Curve span, DocumentUnits units, out Arc arc) => span.TryGetArc(out arc, Tolerance(units)) && arc.IsValid;

        /// <summary>1 for an arc that turns left seen from +Z, -1 for one that turns right.</summary>
        private protected static int Turn(Curve span) =>
            Vector3d.CrossProduct(span.TangentAtStart, span.PointAtNormalizedLength(0.5) - span.PointAtStart).Z >= 0 ? 1 : -1;

        /// <summary>Error naming a span by its position.</summary>
        private protected static ArgumentException UnusableSpan(int index, Curve span, string problem) =>
            new ArgumentException($"Span {index} of the curve ({span.GetType().Name}, from {Text(span.PointAtStart)} to {Text(span.PointAtEnd)}) {problem}");

        private static string Text(Point3d point) => FormattableString.Invariant($"{point.X:0.###},{point.Y:0.###},{point.Z:0.###}");

        /// <summary>Warns where the direction changes between segments, given the angles at the end of each segment and at the start of the next.</summary>
        private protected void ReportKinks(IEnumerable<(double End, double Next)> joints)
        {
            var kinks = joints.Select((j, i) => (Index: i, Angle: Math.Abs(Math.IEEERemainder(j.Next - j.End, 2 * Math.PI)))).Where(k => k.Angle > KinkTolerance).ToList();
            if (kinks.Count == 0) return;
            AddRuntimeMessage(GH_RuntimeMessageLevel.Warning, $"The direction changes abruptly after segment {string.Join(", ", kinks.Take(10).Select(k => k.Index))}" +
                $"{(kinks.Count > 10 ? ", …" : "")}, by up to {kinks.Max(k => k.Angle) * 180 / Math.PI:0.###}°.");
        }
    }
}
