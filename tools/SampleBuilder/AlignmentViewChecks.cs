using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Grasshopper.Kernel;
using Grasshopper.Kernel.Types;
using Rhino;
using Rhino.DocObjects;
using Rhino.Geometry;
using static SampleBuilder.HostCheck;

namespace SampleBuilder
{
    /// <summary>
    /// Draws the alignment of the public signal fixture with Alignment Plan View, Alignment Profile View and Alignment 3D View, in metres and
    /// millimetres: stations, the profile on a plane, preview bounds, repeated solves, bakes and invalid inputs.
    /// </summary>
    internal static class AlignmentViewChecks
    {
        /// <summary>Length of the fixture's horizontal curve and its first station, in metres.</summary>
        private const double Length = 1029.3720713, FirstStation = -153.1;

        public static void Run(string root)
        {
            var path = Path.Combine(root, "IfcHopper.Tests", "Fixtures", "cache", "linear-placement-of-signal.ifc");
            Require(File.Exists(path), "Fetch public fixtures first: powershell -File tools/FetchTestFixtures.ps1");
            using (var doc = RhinoDoc.CreateHeadless(null))
            {
                RhinoDoc.ActiveDoc = doc;
                foreach (var unit in new[] { UnitSystem.Meters, UnitSystem.Millimeters })
                {
                    doc.ModelUnitSystem = unit;
                    var scale = RhinoMath.UnitScale(UnitSystem.Meters, unit);
                    doc.ModelAbsoluteTolerance = 0.001 * scale;
                    Check(doc, path, scale, unit);
                    CheckInvalidInputs(path, scale);
                    CheckSurfaceOnDatum(doc, scale);
                }
            }
            Console.WriteLine("Alignment view checks passed in metres and millimetres.");
        }

        private static void Check(RhinoDoc doc, string path, double scale, UnitSystem unit)
        {
            var canvas = new Canvas();
            using (canvas.Document)
            {
                var alignment = Alignment(canvas, path, out var source);
                var plan = View(canvas, "Alignment Plan View", source);
                var profile = View(canvas, "Alignment Profile View", source);
                var view3D = View(canvas, "Alignment 3D View", source);
                // A second profile on a vertical plane, with heights ten times larger.
                var section = View(canvas, "Alignment Profile View", source);
                Canvas.Set(section, "Plane", Plane.WorldZX);
                Canvas.Set(section, "Vertical Scale", 10.0);
                Solve(canvas, alignment, plan, profile, view3D, section);

                // Automatic interval: 100 m, counted from the first station.
                var stations = Numbers(plan, "Stations");
                var distances = Numbers(plan, "Distances");
                Require(stations.SequenceEqual(Enumerable.Range(-1, 10).Select(k => k * 100 * scale), new Close(1e-6 * scale)),
                    $"Wrong stations: {string.Join(", ", stations)}.");
                for (int i = 0; i < stations.Length; i++) Near(distances[i], stations[i] - FirstStation * scale, 1e-6 * scale, $"distance of station {stations[i]}");
                foreach (var view in new[] { profile, view3D })
                    Require(Numbers(view, "Stations").SequenceEqual(stations), view.Name + " must label the same stations.");

                // The profile runs from distance 0 to the length, above the datum, with the heights of the line.
                var line = Goo(alignment, "Curve").OfType<GH_Curve>().Single().Value;
                var datum = Numbers(profile, "Datum").Single();
                var drawn = Goo(profile, "Curve").OfType<GH_Curve>().Single().Value;
                Near(drawn.PointAtStart.X, 0, 1e-9 * scale, "start of the profile");
                Near(drawn.PointAtEnd.X, Length * scale, 0.001 * scale, "end of the profile");
                Require(drawn.GetBoundingBox(true).Min.Y >= -1e-9 * scale && Math.Abs(drawn.GetBoundingBox(true).Min.Z) < 1e-9 * scale,
                    "The profile must lie on World XY above the datum.");
                var lineBox = line.GetBoundingBox(true);
                Require(datum <= lineBox.Min.Z + 0.01 * scale, $"The datum {datum} is above the lowest point {lineBox.Min.Z}.");
                // Without cant the profile can only differ from the line where the cant raises it: a few centimetres here.
                Near(drawn.GetBoundingBox(true).Max.Y + datum, lineBox.Max.Z, 0.2 * scale, "highest point of the profile");

                var sectionCurve = Goo(section, "Curve").OfType<GH_Curve>().Single().Value;
                var sectionBox = sectionCurve.GetBoundingBox(true);
                Require(Math.Abs(sectionBox.Min.Y) < 1e-9 * scale && Math.Abs(sectionBox.Max.Y) < 1e-9 * scale, "The profile on World ZX must lie in that plane.");
                Near(sectionBox.Max.X - sectionBox.Min.X, 10 * (drawn.GetBoundingBox(true).Max.Y - drawn.GetBoundingBox(true).Min.Y), 0.01 * scale, "scaled height range");
                Near(sectionBox.Max.Z, Length * scale, 0.001 * scale, "length on World ZX");

                Require(Numbers(view3D, "Datum").Single() == datum, "The 3D view and the profile must take the same automatic datum.");

                foreach (var view in new[] { plan, profile, view3D })
                {
                    var box = ((IGH_PreviewObject)view).ClippingBox;
                    Require(box.IsValid && box.Diagonal.Length > Length * scale * 0.5, $"{view.Name} has no preview bounds.");
                }
                var counts = new[] { plan, profile, view3D }.Select(v => Bake(doc, v)).ToList();

                // Solving again replaces the drawing instead of adding to it.
                canvas.Document.NewSolution(true, GH_SolutionMode.Silent);
                var again = new[] { plan, profile, view3D }.Select(v => Bake(doc, v)).ToList();
                for (int i = 0; i < counts.Count; i++)
                {
                    var (before, after) = (counts[i], again[i]);
                    Require(before.Curves == after.Curves && before.Texts == after.Texts && before.Dots == after.Dots && before.Meshes == after.Meshes && before.Points == after.Points &&
                        before.Labels.SequenceEqual(after.Labels), $"A second solve changed what is baked: {before.Curves}/{before.Texts}/{before.Dots}/{before.Meshes} then " +
                        $"{after.Curves}/{after.Texts}/{after.Dots}/{after.Meshes}.");
                }

                var (planCurves, planTexts, planDots, planMeshes, planLabels, planPoints) = counts[0];
                Require(planCurves > 50 && planTexts >= 10 + 23 && planDots == 0 && planPoints == 23 && planMeshes == 0, $"Plan View baked {planCurves} curves, {planTexts} texts, {planDots} dots, {planPoints} points, {planMeshes} meshes.");
                Require(planLabels.Count(l => l.StartsWith("Referent_")) == 21, "Plan View must label each referent next to its marker.");
                var expected = unit == UnitSystem.Meters ? "0+100" : "100000";
                Require(planLabels.Contains(expected), $"Plan View has no station label '{expected}': {string.Join(", ", planLabels.Take(12))}.");
                Require(planLabels.Contains(unit == UnitSystem.Meters ? "-0+100" : "-100000"), "Plan View must label negative stations.");
                var (profileCurves, profileTexts, _, _, profileLabels, _) = counts[1];
                Require(profileCurves > 20 && profileTexts > 20 && profileLabels.Any(l => l.StartsWith("PVI ")) && profileLabels.Any(l => l.Contains(" %  L ")),
                    $"Profile View must draw gradients and PVIs: {profileCurves} curves, {profileTexts} texts: {string.Join(" | ", profileLabels)}");
                var (curves3D, _, dots3D, meshes3D, _, points3D) = counts[2];
                Require(curves3D > 20 && dots3D >= 23 + 10 && points3D == 23 && meshes3D == 1, $"3D View baked {curves3D} curves, {dots3D} dots, {points3D} points, {meshes3D} meshes.");

                // The markers are exactly on the referents: with heights at scale 1, the 3D markers are their placements.
                var referents = (GH_Component)canvas.Ifc("Deconstruct Referent", 0, 0);
                canvas.Wire(alignment, referents, "Referent", "Referents");
                canvas.Document.NewSolution(true, GH_SolutionMode.Silent);
                var positions = Goo(referents, "Placement").OfType<GH_Plane>().Select(p => p.Value.Origin).ToList();
                var ids = new List<Guid>();
                ((IGH_BakeAwareObject)view3D).BakeGeometry(doc, null, ids);
                var markers = ids.Select(id => doc.Objects.FindId(id)?.Geometry).OfType<Point>().Select(p => p.Location).ToList();
                foreach (var id in ids) doc.Objects.Delete(id, true);
                Require(markers.Count == positions.Count, $"{markers.Count} markers for {positions.Count} referents.");
                for (int i = 0; i < positions.Count; i++)
                    Require(markers[i].DistanceTo(positions[i]) < 1e-6 * scale, $"Referent {i} is at {positions[i]}, its marker at {markers[i]}.");

                // Plan labels read the same way all along the line, for someone walking along it: station and referent labels across it, from left
                // to right with the top ahead (text towards the right of the line), segment labels along it.
                var planCurve = Goo(alignment, "Plan Curve").OfType<GH_Curve>().Single().Value;
                ids.Clear();
                ((IGH_BakeAwareObject)plan).BakeGeometry(doc, null, ids);
                var texts = ids.Select(id => doc.Objects.FindId(id)?.Geometry).OfType<TextEntity>().ToList();
                foreach (var id in ids) doc.Objects.Delete(id, true);
                int across = 0, along = 0;
                foreach (var label in texts)
                {
                    planCurve.ClosestPoint(label.Plane.Origin, out var t);
                    var tangent = planCurve.TangentAt(t);
                    var left = Vector3d.CrossProduct(Vector3d.ZAxis, tangent);
                    var isStation = System.Text.RegularExpressions.Regex.IsMatch(label.PlainText, @"^-?\d+(\+\d+)?$");
                    if (isStation || label.PlainText.StartsWith("Referent_"))
                    {
                        Require(label.Plane.XAxis * left < -0.999 && label.Plane.YAxis * tangent > 0.999, $"Label '{label.PlainText}' does not read across the line from left to right, top ahead, for someone walking along it.");
                        across++;
                    }
                    else if (label.PlainText.Contains("  L "))
                    {
                        Require(label.Plane.XAxis * tangent > 0.999, $"Label '{label.PlainText}' does not read along the line.");
                        along++;
                    }
                }
                Require(across >= stations.Length + 21 && along > 0, $"Checked {across} labels across and {along} along the line.");

                // Preview off: nothing is drawn, but outputs stay.
                plan.Hidden = true;
                Require(Numbers(plan, "Stations").Length == stations.Length, "Hiding the preview must keep the outputs.");
            }
        }

        /// <summary>
        /// A line that starts at a round height touches the datum below it there. The profile surface must still be drawn: a face with coincident
        /// corners once made the whole surface invalid.
        /// </summary>
        private static void CheckSurfaceOnDatum(RhinoDoc doc, double scale)
        {
            var canvas = new Canvas();
            using (canvas.Document)
            {
                var horizontal = (GH_Component)canvas.Ifc("Horizontal Layout", 0, 0);
                Canvas.Set(horizontal, "Types", "LINE");
                Canvas.Set(horizontal, "Lengths", 100 * scale);
                var vertical = (GH_Component)canvas.Ifc("Vertical Layout", 0, 0);
                Canvas.Set(vertical, "Types", "CONSTANTGRADIENT");
                Canvas.Set(vertical, "Lengths", 100 * scale);
                Canvas.Set(vertical, "Start Gradients", 0.01);
                var alignment = (GH_Component)canvas.Ifc("Alignment", 0, 0);
                canvas.Wire(horizontal, alignment, "Horizontal");
                canvas.Wire(vertical, alignment, "Vertical");
                var view = (GH_Component)canvas.Ifc("Alignment 3D View", 0, 0);
                canvas.Wire(alignment, view, "Alignment");
                canvas.Document.Enabled = true;
                canvas.Document.NewSolution(true, GH_SolutionMode.Silent);
                Require(Math.Abs(Goo(view, "Datum").OfType<GH_Number>().Single().Value) < 1e-9 * scale, "The datum of a line that starts at height 0 must be 0.");
                var meshes = Bake(doc, view).Meshes;
                Require(meshes == 1, $"3D View must draw the profile surface down to a datum that the line touches, but baked {meshes} meshes.");
            }
        }

        private static void CheckInvalidInputs(string path, double scale)
        {
            var canvas = new Canvas();
            using (canvas.Document)
            {
                Alignment(canvas, path, out var source);
                var negative = View(canvas, "Alignment Plan View", source);
                Canvas.Set(negative, "Interval", -1.0);
                var tiny = View(canvas, "Alignment Plan View", source);
                Canvas.Set(tiny, "Interval", 1e-6 * scale);
                var flat = View(canvas, "Alignment Profile View", source);
                Canvas.Set(flat, "Vertical Scale", 0.0);
                var text = View(canvas, "Alignment 3D View", source);
                Canvas.Set(text, "Text Size", 0.0);
                canvas.Document.Enabled = true;
                canvas.Document.NewSolution(true, GH_SolutionMode.Silent);
                foreach (var (view, message) in new[] { (negative, "Interval must be"), (tiny, "too small"), (flat, "Vertical Scale must be"), (text, "Text Size must be") })
                {
                    var errors = string.Join("; ", view.RuntimeMessages(GH_RuntimeMessageLevel.Error));
                    Require(errors.Contains(message), $"{view.Name} must report '{message}', not '{errors}'.");
                    Require(!((IGH_BakeAwareObject)view).IsBakeCapable && !((IGH_PreviewObject)view).ClippingBox.IsValid, $"{view.Name} must draw nothing after an error.");
                }
            }
        }

        /// <summary>Bakes a view into the document, counts the objects by type with the text of the labels, and deletes them again.</summary>
        private static (int Curves, int Texts, int Dots, int Meshes, List<string> Labels, int Points) Bake(RhinoDoc doc, GH_Component view)
        {
            var ids = new List<Guid>();
            ((IGH_BakeAwareObject)view).BakeGeometry(doc, null, ids);
            var objects = ids.Select(id => doc.Objects.FindId(id)).ToList();
            Require(objects.All(o => o != null), view.Name + " reported an object it did not bake.");
            var labels = objects.Select(o => o.Geometry).OfType<TextEntity>().Select(t => t.PlainText).ToList();
            var result = (objects.Count(o => o.ObjectType == ObjectType.Curve), labels.Count, objects.Count(o => o.ObjectType == ObjectType.TextDot),
                objects.Count(o => o.ObjectType == ObjectType.Mesh), labels, objects.Count(o => o.ObjectType == ObjectType.Point));
            foreach (var id in ids) doc.Objects.Delete(id, true);
            return result;
        }

        private static GH_Component Alignment(Canvas canvas, string path, out GH_Component project)
        {
            var read = (GH_Component)canvas.Ifc("Read IFC", 0, 0);
            Canvas.Set(read, "Path", path);
            var model = (GH_Component)canvas.Ifc("Deconstruct Model", 0, 0);
            canvas.Wire(read, model, "Model");
            project = (GH_Component)canvas.Ifc("Deconstruct Project", 0, 0);
            canvas.Wire(model, project, "Project", "Project");
            var alignment = (GH_Component)canvas.Ifc("Deconstruct Alignment", 0, 0);
            canvas.Wire(project, alignment, "Alignment", "Alignments");
            return alignment;
        }

        private static GH_Component View(Canvas canvas, string name, GH_Component project)
        {
            var view = (GH_Component)canvas.Ifc(name, 0, 0);
            canvas.Wire(project, view, "Alignment", "Alignments");
            return view;
        }

        private static void Solve(Canvas canvas, params GH_Component[] components)
        {
            canvas.Document.Enabled = true;
            canvas.Document.NewSolution(true, GH_SolutionMode.Silent);
            foreach (var component in components)
            {
                var messages = component.RuntimeMessages(GH_RuntimeMessageLevel.Error).Concat(component.RuntimeMessages(GH_RuntimeMessageLevel.Warning)).ToList();
                Require(messages.Count == 0, component.Name + ": " + string.Join("; ", messages));
            }
        }

        private sealed class Close : IEqualityComparer<double>
        {
            private readonly double _tolerance;
            public Close(double tolerance) => _tolerance = tolerance;
            public bool Equals(double a, double b) => Math.Abs(a - b) <= _tolerance;
            public int GetHashCode(double value) => 0;
        }

        private static IGH_Goo[] Goo(GH_Component component, string output) => Canvas.Output(component, output).VolatileData.AllData(false).ToArray();

        private static double[] Numbers(GH_Component component, string output) => Goo(component, output).Select(g => (g as GH_Number)?.Value ?? double.NaN).ToArray();

        private static void Near(double actual, double expected, double tolerance, string what) =>
            Require(Math.Abs(actual - expected) <= tolerance, $"Wrong {what}: {actual} instead of {expected}.");
    }
}
