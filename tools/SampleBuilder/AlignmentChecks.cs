using System;
using System.IO;
using System.Linq;
using Grasshopper.Kernel;
using Grasshopper.Kernel.Types;
using Rhino;
using Rhino.Geometry;
using static SampleBuilder.HostCheck;

namespace SampleBuilder
{
    /// <summary>Reads the public alignment fixtures and deconstructs their alignments, layouts and referents in metres and millimetres.</summary>
    internal static class AlignmentChecks
    {
        private const double Length = 1029.3720713;

        public static void Run(string root)
        {
            var cache = Path.Combine(root, "IfcHopper.Tests", "Fixtures", "cache");
            var path = Path.Combine(cache, "linear-placement-of-signal.ifc");
            var cosine = Path.Combine(cache, "segmented-reference-curve.ifc");
            Require(File.Exists(path) && File.Exists(cosine), "Fetch public fixtures first: powershell -File tools/FetchTestFixtures.ps1");
            using (var doc = RhinoDoc.CreateHeadless(null))
            {
                RhinoDoc.ActiveDoc = doc;
                foreach (var unit in new[] { UnitSystem.Meters, UnitSystem.Millimeters })
                {
                    doc.ModelUnitSystem = unit;
                    var scale = RhinoMath.UnitScale(UnitSystem.Meters, unit);
                    doc.ModelAbsoluteTolerance = 0.001 * scale;
                    Check(path, scale);
                    CheckCosineCant(cosine, scale);
                }
            }
            Console.WriteLine("Alignment checks passed in metres and millimetres.");
        }

        private static void Check(string path, double scale)
        {
            var canvas = new Canvas();
            using (canvas.Document)
            {
                GH_Component Place(string name, GH_Component from = null, string input = null, string output = null)
                {
                    var component = (GH_Component)canvas.Ifc(name, 0, 0);
                    if (from != null) canvas.Wire(from, component, input, output);
                    return component;
                }

                var read = Place("Read IFC");
                Canvas.Set(read, "Path", path);
                var model = Place("Deconstruct Model", read, "Model");
                var project = Place("Deconstruct Project", model, "Project", "Project");
                var alignment = Place("Deconstruct Alignment", project, "Alignment", "Alignments");
                var horizontal = Place("Deconstruct Layout", alignment, "Layout", "Horizontal");
                var vertical = Place("Deconstruct Layout", alignment, "Layout", "Vertical");
                var cant = Place("Deconstruct Layout", alignment, "Layout", "Cant");
                var referent = Place("Deconstruct Referent", alignment, "Referent", "Referents");
                canvas.Document.Enabled = true;
                canvas.Document.NewSolution(true, GH_SolutionMode.Silent);

                foreach (var component in new[] { read, model, project, alignment, horizontal, vertical, cant, referent })
                    Require(component.RuntimeMessages(GH_RuntimeMessageLevel.Error).Count == 0,
                        component.Name + ": " + string.Join("; ", component.RuntimeMessages(GH_RuntimeMessageLevel.Error)));
                Require(alignment.RuntimeMessages(GH_RuntimeMessageLevel.Warning).Count == 0, "Deconstruct Alignment must not warn for the fixture.");

                Near(Numbers(alignment, "Length").Single(), Length * scale, 0.001 * scale, "alignment length");
                var curve = Goo(alignment, "Curve").OfType<GH_Curve>().Single().Value;
                Require(curve.IsValid, "The alignment curve is invalid.");

                var types = Goo(horizontal, "Types").Select(t => t.ToString()).ToList();
                Require(types.Count > 0 && types.Contains("CLOTHOID"), "The horizontal layout has no clothoids.");
                Require(Numbers(horizontal, "Start Radii").Length == types.Count, "Start Radii must have one item per segment.");
                Near(Numbers(horizontal, "Lengths").Sum(), Length * scale, 0.001 * scale, "sum of the horizontal segments");
                Require(Goo(horizontal, "Start Planes").Length == types.Count, "Start Planes must have one item per segment.");
                Require(Goo(horizontal, "Start Heights").Length == 0, "A horizontal layout has no heights.");
                foreach (var plane in Goo(horizontal, "Start Planes").OfType<GH_Plane>().Select(p => p.Value))
                    Require(plane.IsValid && Math.Abs(plane.ZAxis.Z - 1) < 1e-9, "A start plane is not horizontal.");

                // Radii follow the gradients: positive in sags, negative on crests.
                var radii = Goo(vertical, "Start Radii");
                var start = Numbers(vertical, "Start Gradients");
                var end = Numbers(vertical, "End Gradients");
                Require(radii.Length == start.Length, "The vertical lists must have the same length.");
                for (int i = 0; i < radii.Length; i++)
                    if (Value(radii[i]) is double radius && radius != 0)
                        Require(Math.Sign(radius) == Math.Sign(end[i] - start[i]), $"Vertical segment {i} has the wrong radius sign.");

                Near(Numbers(cant, "Rail Head Distance").Single(), 1.435 * scale, 1e-9 * scale, "rail head distance");
                Require(Numbers(cant, "End Cant Left").Length == 9, "The cant layout must have nine segments.");

                var distances = Numbers(referent, "Distance");
                var placements = Goo(referent, "Placement").OfType<GH_Plane>().Select(p => p.Value.Origin).ToArray();
                Require(distances.Length == 23 && placements.Length == 23, "The fixture has 23 placed referents.");
                Near(Numbers(referent, "Station")[0], -153.1 * scale, 1e-9 * scale, "first station");
                foreach (var point in placements)
                {
                    Require(curve.ClosestPoint(point, out var t), "A referent has no closest point on the curve.");
                    Require(curve.PointAt(t).DistanceTo(point) <= 0.0011 * scale, $"The curve is {curve.PointAt(t).DistanceTo(point)} from a referent.");
                }
            }
        }

        /// <summary>A cosine transition whose cant raises the right rail by 0.16 m at the start: the curve starts 0.08 m up and ends level.</summary>
        private static void CheckCosineCant(string path, double scale)
        {
            var canvas = new Canvas();
            using (canvas.Document)
            {
                var read = (GH_Component)canvas.Ifc("Read IFC", 0, 0);
                Canvas.Set(read, "Path", path);
                var model = (GH_Component)canvas.Ifc("Deconstruct Model", 0, 0);
                canvas.Wire(read, model, "Model");
                var project = (GH_Component)canvas.Ifc("Deconstruct Project", 0, 0);
                canvas.Wire(model, project, "Project", "Project");
                var alignment = (GH_Component)canvas.Ifc("Deconstruct Alignment", 0, 0);
                canvas.Wire(project, alignment, "Alignment", "Alignments");
                canvas.Document.Enabled = true;
                canvas.Document.NewSolution(true, GH_SolutionMode.Silent);
                Require(alignment.RuntimeMessages(GH_RuntimeMessageLevel.Warning).Count == 0 && alignment.RuntimeMessages(GH_RuntimeMessageLevel.Error).Count == 0,
                    "The cosine alignment must be read without warnings.");
                var curve = Goo(alignment, "Curve").OfType<GH_Curve>().Single().Value;
                Require(curve.PointAtStart.DistanceTo(new Point3d(0, 0, 0.08 * scale)) < 1e-6 * scale, $"Wrong start of the cosine alignment: {curve.PointAtStart}.");
                Require(curve.PointAtEnd.DistanceTo(new Point3d(98.9298874 * scale, 13.1346247 * scale, 0)) < 1e-5 * scale, $"Wrong end of the cosine alignment: {curve.PointAtEnd}.");
            }
        }

        private static IGH_Goo[] Goo(GH_Component component, string output) => Canvas.Output(component, output).VolatileData.AllData(false).ToArray();

        private static double[] Numbers(GH_Component component, string output) => Goo(component, output).Select(g => Value(g) ?? double.NaN).ToArray();

        private static double? Value(IGH_Goo goo) => (goo as GH_Number)?.Value;

        private static void Near(double actual, double expected, double tolerance, string what) =>
            Require(Math.Abs(actual - expected) <= tolerance, $"Wrong {what}: {actual} instead of {expected}.");
    }
}
