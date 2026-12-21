using System;
using System.Linq;
using Grasshopper.Kernel;
using IfcHopper.Core.Model;
using IfcHopper.Types;

namespace IfcHopper.Components
{
    /// <summary>Layout and referent inputs shared by the components that create and modify alignments.</summary>
    internal static class ComponentAlignments
    {
        /// <summary>Name of the input and output with the alignments a facility or facility part references; shown with the advanced parameters.</summary>
        public const string ReferencesName = "Alignments";

        public const string ReferencesNickName = "Als";

        public static string ReferencesDescription(string owner) =>
            $"Alignments that run through the {owner}, e.g. the tracks of a railway, referenced by it (IfcRelReferencedInSpatialStructure). " +
            "An alignment belongs to the project: connect it to the Alignments input of Project or Modify Project too. Written to IFC4X3 files only.";

        public const string ModifyReferencesNote =
            " Connected: replaces the references, including clearing them when empty; the alignments themselves stay in the project. Unconnected: unchanged.";

        public static string ReferencesOutputDescription(string owner) => $"Alignments the {owner} references (IfcRelReferencedInSpatialStructure).";

        /// <summary>True for the references input or output, which components with metadata show with their advanced parameters.</summary>
        public static bool IsReferences(IGH_Param parameter) => parameter.Name == ReferencesName && parameter is AlignmentParam;

        /// <summary>Name of the input and output that tell the direction of vertical offsets (<see cref="VerticalOffsetDirection"/>).</summary>
        public const string Perpendicular = "Perpendicular";

        public const string PerpendicularNickName = "Pe";

        public const string PerpendicularDescription =
            "True (default): vertical offsets are perpendicular to the line of the alignment, tilted back by its gradient, as IFC measures them. " +
            "False: straight up, e.g. for heights from a cross slope; written to IFC with an OffsetLongitudinal that makes up the difference. " +
            "The two differ by the offset times the gradient along the line, e.g. 3.5 mm for 10 cm at 3.5 %. No effect without vertical offsets or on a level line.";

        /// <summary>Difference in metres between the lengths of the layouts that is not reported.</summary>
        private const double LengthTolerance = 0.001;

        /// <summary>Reads a layout, null when the input is not connected. False, with an error, for a layout of another kind or an invalid item.</summary>
        /// <param name="emptyRemoves">True when a connected input without data is a change to no layout; otherwise it is an error.</param>
        public static bool TryReadLayout<T>(GH_Component component, IGH_DataAccess DA, int index, out T layout, bool emptyRemoves = false) where T : AlignmentLayout
        {
            layout = null;
            var input = component.Params.Input[index];
            if (!ComponentInputs.IsSupplied(input)) return true;
            if (emptyRemoves && input.VolatileData.DataCount == 0 && input.RuntimeMessages(GH_RuntimeMessageLevel.Error).Count == 0) return true;
            AlignmentLayoutGoo goo = null;
            if (!ComponentInputs.TryGetValid(DA, index, ref goo))
                // Leaving a layout out silently would give another alignment than the definition shows.
                component.AddRuntimeMessage(GH_RuntimeMessageLevel.Error, $"{input.Name} is connected but has no valid layout.");
            else if ((layout = goo.Value as T) == null)
                component.AddRuntimeMessage(GH_RuntimeMessageLevel.Error, $"{input.Name} needs a {input.Name.ToLowerInvariant()} layout, but gets a {goo.Value.Kind.ToLowerInvariant()} one.");
            return layout != null;
        }

        /// <summary>Warns about referents beyond the ends of the alignment.</summary>
        public static void CheckReferents(GH_Component component, Alignment alignment, DocumentUnits units)
        {
            if (alignment.Path == null) return;
            var length = alignment.Path.Length;
            var outside = alignment.Referents.Where(r => r.DistanceAlong < -LengthTolerance || r.DistanceAlong > length + LengthTolerance).ToList();
            if (outside.Count > 0)
                component.AddRuntimeMessage(GH_RuntimeMessageLevel.Warning, $"{string.Join(", ", outside.Take(10).Select(r => $"'{r.Name}'"))}{(outside.Count > 10 ? ", …" : "")} " +
                    $"{(outside.Count == 1 ? "is" : "are")} beyond the ends of the alignment, which runs from 0 to {units.FromMetres(length):0.###}. The line continues along its end tangents.");
        }

        /// <summary>The first referent with a station value, and whether it is at the start of the alignment.</summary>
        public static Referent FirstStation(Alignment alignment, out bool atStart)
        {
            var first = alignment.Referents.FirstOrDefault(r => r.Station.HasValue);
            atStart = first?.DistanceAlong != null && Math.Abs(first.DistanceAlong.Value) <= LengthTolerance;
            return first;
        }

        /// <summary>Warns when the alignment has stations but none at its start.</summary>
        public static void CheckFirstStation(GH_Component component, Alignment alignment, DocumentUnits units)
        {
            var first = FirstStation(alignment, out var atStart);
            if (first?.DistanceAlong != null && !atStart)
                component.AddRuntimeMessage(GH_RuntimeMessageLevel.Warning, $"The first station, '{first.Name}', is at {units.FromMetres(first.DistanceAlong.Value):0.###}. IFC takes the first referent as the start of the stationing: connect Start Station too.");
        }

        /// <summary>Warns when the vertical or cant layout is not as long as the horizontal one.</summary>
        public static void CheckExtents(GH_Component component, Alignment alignment, DocumentUnits units)
        {
            Check(alignment.Vertical, "The heights continue along the end gradients.");
            Check(alignment.Cant, "The cant keeps its end values.");

            void Check(AlignmentLayout layout, string consequence)
            {
                if (layout == null || layout.AllSegments.Count == 0) return;
                double start = layout.AllSegments[0].StartDistance, end = start + layout.Length, length = alignment.Horizontal.Length;
                if (Math.Abs(start) > LengthTolerance || Math.Abs(end - length) > LengthTolerance)
                    component.AddRuntimeMessage(GH_RuntimeMessageLevel.Warning, $"The {layout.Kind.ToLowerInvariant()} layout runs from {units.FromMetres(start):0.###} to {units.FromMetres(end):0.###}, " +
                        $"the horizontal layout from 0 to {units.FromMetres(length):0.###}. {consequence}");
            }
        }
    }
}
