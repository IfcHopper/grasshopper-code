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
    /// <summary>Reads the public alignment fixtures and deconstructs their alignments, layouts, referents and linear placements in metres and millimetres.</summary>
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
                    CheckLinearPlacement(path, scale);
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
                CheckPolycurve(curve, scale);
                var plan = Goo(alignment, "Plan Curve").OfType<GH_Curve>().Single().Value;
                CheckPolycurve(plan, scale);
                var arcs = Enumerable.Range(0, ((PolyCurve)plan).SegmentCount).Select(((PolyCurve)plan).SegmentCurve).OfType<ArcCurve>().ToArray();
                Require(arcs.Length == 2 && arcs.All(a => Math.Abs(a.Radius - 1000 * scale) < 0.01 * scale), "The plan curve must have two arcs with a radius of 1000 m.");
                Require(plan.IsPlanar(1e-6 * scale), "The plan curve must be planar.");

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

        /// <summary>The curve is a connected polycurve of lines, arcs and NURBS curves whose tangent and curvature continue those of the layout.</summary>
        private static void CheckPolycurve(Curve curve, double scale)
        {
            Require(curve.IsValid, "The alignment curve is invalid.");
            var polycurve = curve as PolyCurve;
            Require(polycurve != null && !polycurve.HasGap, "The alignment curve must be a polycurve without gaps.");
            var segments = Enumerable.Range(0, polycurve.SegmentCount).Select(polycurve.SegmentCurve).ToArray();
            Require(segments.All(s => s is LineCurve || s is ArcCurve || s is NurbsCurve) && segments.OfType<LineCurve>().Any() && segments.OfType<NurbsCurve>().Any(),
                "The alignment curve must consist of lines, arcs and NURBS curves: " + string.Join(", ", segments.Select(s => s.GetType().Name)));
            Require(segments.All(s => s.IsValid && s.GetLength() > 0.5 * scale), "The alignment curve has an invalid or tiny segment.");
            for (int i = 1; i < segments.Length; i++)
            {
                var angle = Vector3d.VectorAngle(segments[i - 1].TangentAtEnd, segments[i].TangentAtStart);
                Require(angle < 1e-4, $"The alignment curve has a kink of {angle} rad after segment {i}.");
            }
            // Parameters are distances along. The first circular curve, radius 1000 m, starts at 427.7 m after a clothoid.
            Near(curve.Domain.Length, Length * scale, 0.001 * scale, "domain of the alignment curve");
            Near(1 / curve.CurvatureAt(450 * scale).Length, 1000 * scale, 1 * scale, "radius in the first curve");
            foreach (var spline in segments.OfType<NurbsCurve>())
                Require(!spline.GetNextDiscontinuity(Continuity.C2_continuous, spline.Domain.Min, spline.Domain.Max, out _), "A transition has a discontinuous curvature.");
            Console.WriteLine($"Alignment curve: {segments.OfType<LineCurve>().Count()} lines, {segments.OfType<ArcCurve>().Count()} arcs, " +
                $"{segments.OfType<NurbsCurve>().Count()} NURBS curves with at most {segments.OfType<NurbsCurve>().Max(s => s.Points.Count)} points.");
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

        /// <summary>
        /// Reads the position of a signal, moves the signal 100 m along the alignment, writes the file and reads it back. Also places by a list of
        /// distances, one of them beyond the end.
        /// </summary>
        private static void CheckLinearPlacement(string path, double scale)
        {
            var directory = Path.Combine(Path.GetTempPath(), "ifchopper-linear-" + Guid.NewGuid().ToString("N"));
            var canvas = new Canvas();
            using (canvas.Document)
            {
                GH_Component Place(string name) => (GH_Component)canvas.Ifc(name, 0, 0);
                GH_Component Position(string file, out GH_Component find, out GH_Component read, out GH_Component placement)
                {
                    read = Place("Read IFC");
                    Canvas.Set(read, "Path", file);
                    find = Place("Find Objects");
                    canvas.Wire(read, find, "Model");
                    Canvas.Set(find, "Name", "^Route Indicator_01$");
                    placement = Place("Deconstruct Object");
                    canvas.Wire(find, placement, "Object", "Elements");
                    var linear = Place("Deconstruct Linear Placement");
                    canvas.Wire(placement, linear, "Placement", "Linear Placement");
                    return linear;
                }

                var source = Position(path, out var found, out var model, out _);
                var place = Place("Linear Placement");
                foreach (var name in new[] { "Alignment", "Lateral", "Vertical", "Axes", "Follow Cant" }) canvas.Wire(source, place, name, name);
                Canvas.Set(place, "Distance", 453.1 * scale);
                var modify = Place("Modify Object");
                canvas.Wire(found, modify, "Object", "Elements");
                canvas.Wire(place, modify, "Placement");
                var apply = Place("Apply Edits");
                canvas.Wire(model, apply, "Model");
                canvas.Wire(modify, apply, "Edits");
                var write = Place("Write IFC");
                canvas.Wire(apply, write, "Model");
                Canvas.Set(write, "Name", "moved");
                Canvas.Set(write, "Directory", directory);
                Canvas.Set(write, "Write", true);
                var plane = (GH_Component)canvas.Native("Deconstruct Plane", 0, 0);
                canvas.Wire(place, plane, "Plane");

                var row = Place("Linear Placement");
                canvas.Wire(source, row, "Alignment", "Alignment");
                Canvas.Set(row, "Distance", 0.0, 10 * scale, 2000 * scale);
                Canvas.Set(row, "Follow Cant", true);
                canvas.Document.Enabled = true;
                canvas.Document.NewSolution(true, GH_SolutionMode.Silent);

                foreach (var component in new[] { source, place, modify, apply, write, plane })
                    Require(component.RuntimeMessages(GH_RuntimeMessageLevel.Error).Count == 0 && component.RuntimeMessages(GH_RuntimeMessageLevel.Warning).Count == 0,
                        component.Name + ": " + string.Join("; ", component.RuntimeMessages(GH_RuntimeMessageLevel.Error).Concat(component.RuntimeMessages(GH_RuntimeMessageLevel.Warning))));
                Near(Numbers(source, "Distance").Single(), 353.1 * scale, 1e-6 * scale, "distance of the signal");
                Near(Numbers(source, "Lateral").Single(), 3 * scale, 1e-6 * scale, "lateral offset of the signal");
                Require(Goo(source, "Follow Cant").OfType<GH_Boolean>().Single().Value == false, "The signal refers to the line without cant.");
                var origin = Goo(plane, "Origin").OfType<GH_Point>().Single().Value;

                Require(Goo(row, "Placement").Length == 3, "Linear Placement must give one placement per distance.");
                Require(row.RuntimeMessages(GH_RuntimeMessageLevel.Warning).Count == 1, "A distance beyond the end must give one warning.");

                // Internalised data keeps the plane.
                var goo = Goo(place, "Placement").Single();
                var chunk = new GH_IO.Serialization.GH_LooseChunk("placement");
                var copy = (IGH_Goo)Activator.CreateInstance(goo.GetType());
                Require(goo.Write(chunk) && copy.Read(chunk) && copy.CastTo(out GH_Plane saved) && saved.Value.Origin.DistanceTo(origin) < 1e-9 * scale,
                    "An internalised linear placement must keep its plane.");

                var check = new Canvas();
                try
                {
                    canvas = check;
                    using (check.Document)
                    {
                        var written = Position(Path.Combine(directory, "moved.ifc"), out _, out _, out var signal);
                        check.Document.Enabled = true;
                        check.Document.NewSolution(true, GH_SolutionMode.Silent);
                        Near(Numbers(written, "Distance").Single(), 453.1 * scale, 1e-6 * scale, "distance of the written signal");
                        var position = Goo(signal, "Placement").OfType<GH_Plane>().Single().Value.Origin;
                        Require(position.DistanceTo(origin) < 1e-6 * scale, $"The written signal is at {position} instead of {origin}.");
                    }
                }
                finally { Directory.Delete(directory, true); }
            }
        }

        private static IGH_Goo[] Goo(GH_Component component, string output) => Canvas.Output(component, output).VolatileData.AllData(false).ToArray();

        private static double[] Numbers(GH_Component component, string output) => Goo(component, output).Select(g => Value(g) ?? double.NaN).ToArray();

        private static double? Value(IGH_Goo goo) => (goo as GH_Number)?.Value;

        private static void Near(double actual, double expected, double tolerance, string what) =>
            Require(Math.Abs(actual - expected) <= tolerance, $"Wrong {what}: {actual} instead of {expected}.");
    }
}
