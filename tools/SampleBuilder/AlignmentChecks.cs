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
    /// <summary>Reads the public alignment fixtures, deconstructs their alignments, layouts, referents and linear placements, and creates, modifies and deletes alignments, in metres and millimetres.</summary>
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
                    CheckCreated(path, scale);
                    CheckFromCurves(scale);
                    CheckTransitionsAndChildren(scale);
                    CheckFromVertices(scale);
                    CheckAddedToFile(path, scale);
                    CheckModified(path, scale);
                    CheckDeleted(path, scale);
                    CheckMoved(path, scale);
                    CheckUnmapped(scale);
                    CheckUnusableInputs(scale);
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
                foreach (var name in new[] { "Alignment", "Lateral", "Vertical", "Axes", "Follow Cant", "Perpendicular" }) canvas.Wire(source, place, name, name);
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

        /// <summary>
        /// Makes the layouts of the fixture again from their deconstructed values, writes the alignment with an object along it to a new IFC4X3 file
        /// and reads that back. All three curves must be the same.
        /// </summary>
        private static void CheckCreated(string path, double scale)
        {
            var directory = Path.Combine(Path.GetTempPath(), "ifchopper-alignment-" + Guid.NewGuid().ToString("N"));
            try
            {
                var canvas = new Canvas();
                Curve expected;
                Point3d origin;
                using (canvas.Document)
                {
                    GH_Component Place(string name) => (GH_Component)canvas.Ifc(name, 0, 0);
                    GH_Component Copy(string kind, GH_Component alignment, params string[] lists)
                    {
                        var from = Place("Deconstruct Layout");
                        canvas.Wire(alignment, from, "Layout", kind);
                        var to = Place(kind + " Layout");
                        foreach (var list in lists) canvas.Wire(from, to, list, list);
                        if (kind == "Cant") canvas.Wire(from, to, "Rail Head Distance", "Rail Head Distance");
                        else
                        {
                            // The start is one item: the first of the segments.
                            var first = (GH_Component)canvas.Native("List Item", 0, 0);
                            canvas.Wire(from, first, "List", kind == "Horizontal" ? "Start Planes" : "Start Heights");
                            canvas.Wire(first, to, kind == "Horizontal" ? "Start" : "Start Height");
                        }
                        if (kind == "Vertical") canvas.Wire(from, to, "Radii", "Start Radii");
                        return to;
                    }

                    var source = ReadAlignment(canvas, path, out _);
                    var horizontal = Copy("Horizontal", source, "Types", "Lengths", "Start Radii", "End Radii");
                    var vertical = Copy("Vertical", source, "Types", "Lengths", "Start Gradients", "End Gradients");
                    var cant = Copy("Cant", source, "Types", "Lengths", "Start Cant Left", "End Cant Left", "Start Cant Right", "End Cant Right");
                    var create = Place("Alignment");
                    canvas.Wire(horizontal, create, "Horizontal");
                    canvas.Wire(vertical, create, "Vertical");
                    canvas.Wire(cant, create, "Cant");
                    Canvas.Set(create, "Name", "Track");
                    Canvas.Set(create, "Type", "Railway");
                    Canvas.Set(create, "Start Station", -153.1 * scale);
                    // Not in order, and given as lists: one component makes both.
                    var stations = Place("Referent");
                    Canvas.Set(stations, "Name", "Far", "Near");
                    Canvas.Set(stations, "Distance", 600 * scale, 200 * scale);
                    Canvas.Set(stations, "Station", 5000 * scale, 46.9 * scale);
                    canvas.Wire(stations, create, "Referents");
                    var created = Place("Deconstruct Alignment");
                    canvas.Wire(create, created, "Alignment");

                    var place = Place("Linear Placement");
                    canvas.Wire(create, place, "Alignment");
                    Canvas.Set(place, "Distance", 453.1 * scale);
                    Canvas.Set(place, "Lateral", 3 * scale);
                    var plane = (GH_Component)canvas.Native("Deconstruct Plane", 0, 0);
                    canvas.Wire(place, plane, "Plane");
                    var signal = Place("Object");
                    Canvas.Set(signal, "Class", "IfcSignal");
                    Canvas.Set(signal, "Name", "Signal");
                    canvas.Wire(place, signal, "Placement");
                    var site = Place("Site");
                    canvas.Wire(signal, site, "Elements");
                    var project = Place("Project");
                    canvas.Wire(site, project, "Sites");
                    canvas.Wire(create, project, "Alignments");
                    var model = Place("Model");
                    canvas.Wire(project, model, "Project");
                    var write = Place("Write IFC");
                    canvas.Wire(model, write, "Model");
                    Canvas.Set(write, "Name", "created");
                    Canvas.Set(write, "Directory", directory);
                    Canvas.Set(write, "Schema", "IFC4X3");
                    Canvas.Set(write, "Write", true);
                    Solve(canvas, horizontal, vertical, cant, stations, create, created, place, signal, project, write);

                    expected = Goo(source, "Curve").OfType<GH_Curve>().Single().Value;
                    Same(Goo(created, "Curve").OfType<GH_Curve>().Single().Value, expected, scale, "created");
                    origin = Goo(plane, "Origin").OfType<GH_Point>().Single().Value;
                }

                canvas = new Canvas();
                using (canvas.Document)
                {
                    var alignment = ReadAlignment(canvas, Path.Combine(directory, "created.ifc"), out var read);
                    var referent = (GH_Component)canvas.Ifc("Deconstruct Referent", 0, 0);
                    canvas.Wire(alignment, referent, "Referent", "Referents");
                    var find = (GH_Component)canvas.Ifc("Find Objects", 0, 0);
                    canvas.Wire(read, find, "Model");
                    Canvas.Set(find, "Name", "^Signal$");
                    var signal = (GH_Component)canvas.Ifc("Deconstruct Object", 0, 0);
                    canvas.Wire(find, signal, "Object", "Elements");
                    var linear = (GH_Component)canvas.Ifc("Deconstruct Linear Placement", 0, 0);
                    canvas.Wire(signal, linear, "Placement", "Linear Placement");
                    // Read IFC reports the large map coordinates of this fixture.
                    Solve(canvas, alignment, referent, find, signal, linear);

                    Same(Goo(alignment, "Curve").OfType<GH_Curve>().Single().Value, expected, scale, "written");
                    Require(Goo(alignment, "Type").Single().ToString() == "Railway", "The written alignment has another type.");
                    double[] written = Numbers(referent, "Station"), distances = Numbers(referent, "Distance");
                    Require(string.Join("|", Goo(referent, "Name").Select(n => n.ToString())) == "Start|Near|Far", "The written referents are not in the order of their distance.");
                    for (int i = 0; i < 3; i++)
                    {
                        Near(written[i], new[] { -153.1, 46.9, 5000 }[i] * scale, 1e-6 * scale, $"written station {i}");
                        Near(distances[i], new[] { 0.0, 200, 600 }[i] * scale, 1e-6 * scale, $"distance of station {i}");
                    }
                    Near(Numbers(linear, "Distance").Single(), 453.1 * scale, 1e-6 * scale, "distance of the signal in the new file");
                    var position = Goo(signal, "Placement").OfType<GH_Plane>().Single().Value.Origin;
                    Require(position.DistanceTo(origin) < 1e-6 * scale, $"The signal in the new file is at {position} instead of {origin}.");
                }
            }
            finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
        }

        /// <summary>
        /// A Helmert curve and a Viennese bend in plan, a vertical clothoid and cant over both transitions, a child alignment with other heights
        /// and an object placed by station. Written to a new IFC4X3 file and read back, the curves and the placement must be the same.
        /// </summary>
        private static void CheckTransitionsAndChildren(double scale)
        {
            var directory = Path.Combine(Path.GetTempPath(), "ifchopper-children-" + Guid.NewGuid().ToString("N"));
            // Transitions become NURBS curves within the document tolerance: a finer one compares the geometry, not two approximations of it.
            var tolerance = RhinoDoc.ActiveDoc.ModelAbsoluteTolerance;
            RhinoDoc.ActiveDoc.ModelAbsoluteTolerance = tolerance / 100;
            try
            {
                Curve parentCurve, childCurve;
                Point3d origin;
                var canvas = new Canvas();
                using (canvas.Document)
                {
                    GH_Component Place(string name) => (GH_Component)canvas.Ifc(name, 0, 0);
                    object[] Lengths(params double[] values) => values.Select(v => (object)(v * scale)).ToArray();

                    var horizontal = Place("Horizontal Layout");
                    Canvas.Set(horizontal, "Types", "LINE", "HELMERTCURVE", "CIRCULARARC", "VIENNESEBEND", "LINE");
                    Canvas.Set(horizontal, "Lengths", Lengths(100, 60, 150, 60, 100));
                    Canvas.Set(horizontal, "Start Radii", Lengths(0, 0, 500, 500, 0));
                    Canvas.Set(horizontal, "End Radii", Lengths(0, 500, 500, 0, 0));
                    Canvas.Set(horizontal, "Gravity Heights", Lengths(1.8, 1.8, 1.8, 1.8, 1.8));
                    var vertical = Place("Vertical Layout");
                    Canvas.Set(vertical, "Start Height", 10 * scale);
                    Canvas.Set(vertical, "Types", "CONSTANTGRADIENT", "CLOTHOID");
                    Canvas.Set(vertical, "Lengths", Lengths(200, 270));
                    Canvas.Set(vertical, "Start Gradients", 0.01, 0.01);
                    Canvas.Set(vertical, "Radii", Lengths(0, 0));
                    Canvas.Set(vertical, "End Radii", Lengths(0, 8000));
                    var cant = Place("Cant Layout");
                    Canvas.Set(cant, "Types", "CONSTANTCANT", "HELMERTCURVE", "CONSTANTCANT", "VIENNESEBEND", "CONSTANTCANT");
                    Canvas.Set(cant, "Lengths", Lengths(100, 60, 150, 60, 100));
                    Canvas.Set(cant, "Start Cant Left", Lengths(0, 0, 0.1, 0.1, 0));
                    Canvas.Set(cant, "End Cant Left", Lengths(0, 0.1, 0.1, 0, 0));
                    Canvas.Set(cant, "Rail Head Distance", 1.5 * scale);
                    var parent = Place("Alignment");
                    Canvas.Set(parent, "Name", "Track");
                    Canvas.Set(parent, "Start Station", 1000 * scale);
                    canvas.Wire(horizontal, parent, "Horizontal");
                    canvas.Wire(vertical, parent, "Vertical");
                    canvas.Wire(cant, parent, "Cant");

                    var heights = Place("Vertical Layout");
                    Canvas.Set(heights, "Start Height", 11 * scale);
                    Canvas.Set(heights, "Types", "CONSTANTGRADIENT");
                    Canvas.Set(heights, "Lengths", 470 * scale);
                    Canvas.Set(heights, "Start Gradients", 0.02);
                    var child = Place("Alignment");
                    Canvas.Set(child, "Name", "Edge");
                    canvas.Wire(heights, child, "Vertical");
                    canvas.Wire(child, parent, "Alignments");
                    var created = Place("Deconstruct Alignment");
                    canvas.Wire(parent, created, "Alignment");
                    var createdChild = Place("Deconstruct Alignment");
                    canvas.Wire(created, createdChild, "Alignment", "Alignments");

                    var place = Place("Linear Placement");
                    canvas.Wire(parent, place, "Alignment");
                    Canvas.Set(place, "Station", 1250 * scale);
                    var position = Place("Deconstruct Linear Placement");
                    canvas.Wire(place, position, "Placement", "Placement");
                    var plane = (GH_Component)canvas.Native("Deconstruct Plane", 0, 0);
                    canvas.Wire(place, plane, "Plane");
                    var signal = Place("Object");
                    Canvas.Set(signal, "Class", "IfcSignal");
                    Canvas.Set(signal, "Name", "Signal");
                    canvas.Wire(place, signal, "Placement");
                    var site = Place("Site");
                    canvas.Wire(signal, site, "Elements");
                    var project = Place("Project");
                    canvas.Wire(site, project, "Sites");
                    canvas.Wire(parent, project, "Alignments");
                    var model = Place("Model");
                    canvas.Wire(project, model, "Project");
                    var write = Place("Write IFC");
                    canvas.Wire(model, write, "Model");
                    Canvas.Set(write, "Name", "children");
                    Canvas.Set(write, "Directory", directory);
                    Canvas.Set(write, "Schema", "IFC4X3");
                    Canvas.Set(write, "Write", true);
                    Solve(canvas, horizontal, vertical, cant, heights, child, parent, created, createdChild, place, position, signal, project, write);

                    Require(Goo(child, "Alignment").Length == 1, "A child alignment must be given out.");
                    Require(Numbers(position, "Distance").Single() is var distance && Math.Abs(distance - 250 * scale) < 1e-6 * scale, "Station 1250 must be at distance 250.");
                    Near(Numbers(position, "Station").Single(), 1250 * scale, 1e-6 * scale, "station of the placement");
                    parentCurve = Goo(created, "Curve").OfType<GH_Curve>().Single().Value;
                    childCurve = Goo(createdChild, "Curve").OfType<GH_Curve>().Single().Value;
                    // Same plan, other heights.
                    var end = childCurve.PointAtEnd;
                    Require(Math.Abs(end.Z - (11 + 0.02 * 470) * scale) < 0.001 * scale, $"The child alignment ends at height {end.Z / scale} instead of {11 + 0.02 * 470}.");
                    Require(new Point3d(end.X, end.Y, 0).DistanceTo(new Point3d(parentCurve.PointAtEnd.X, parentCurve.PointAtEnd.Y, 0)) < 0.001 * scale, "The child alignment must end where its parent ends in plan.");
                    origin = Goo(plane, "Origin").OfType<GH_Point>().Single().Value;
                }

                canvas = new Canvas();
                using (canvas.Document)
                {
                    var alignment = ReadAlignment(canvas, Path.Combine(directory, "children.ifc"), out var read);
                    var layout = (GH_Component)canvas.Ifc("Deconstruct Layout", 0, 0);
                    canvas.Wire(alignment, layout, "Layout", "Horizontal");
                    var heights = (GH_Component)canvas.Ifc("Deconstruct Layout", 0, 0);
                    canvas.Wire(alignment, heights, "Layout", "Vertical");
                    var child = (GH_Component)canvas.Ifc("Deconstruct Alignment", 0, 0);
                    canvas.Wire(alignment, child, "Alignment", "Alignments");
                    var find = (GH_Component)canvas.Ifc("Find Objects", 0, 0);
                    canvas.Wire(read, find, "Model");
                    Canvas.Set(find, "Name", "^Signal$");
                    var signal = (GH_Component)canvas.Ifc("Deconstruct Object", 0, 0);
                    canvas.Wire(find, signal, "Object", "Elements");
                    var linear = (GH_Component)canvas.Ifc("Deconstruct Linear Placement", 0, 0);
                    canvas.Wire(signal, linear, "Placement", "Linear Placement");
                    Solve(canvas, alignment, layout, heights, child, find, signal, linear);

                    Require(string.Join(",", Goo(layout, "Types").Select(t => t.ToString())) == "LINE,HELMERTCURVE,CIRCULARARC,VIENNESEBEND,LINE", "The written horizontal layout has other types.");
                    Require(string.Join(",", Goo(heights, "Types").Select(t => t.ToString())) == "CONSTANTGRADIENT,CLOTHOID", "The written vertical layout has other types.");
                    Near(Numbers(layout, "Gravity Heights")[3], 1.8 * scale, 1e-9 * scale, "gravity height of the Viennese bend");
                    Same(Goo(alignment, "Curve").OfType<GH_Curve>().Single().Value, parentCurve, scale, "written parent");
                    Require(Goo(child, "Name").Single().ToString() == "Edge", "The written child alignment has another name.");
                    Same(Goo(child, "Curve").OfType<GH_Curve>().Single().Value, childCurve, scale, "written child");
                    Near(Numbers(linear, "Station").Single(), 1250 * scale, 1e-6 * scale, "station of the signal in the new file");
                    var position = Goo(signal, "Placement").OfType<GH_Plane>().Single().Value.Origin;
                    Require(position.DistanceTo(origin) < 1e-6 * scale, $"The signal in the new file is at {position} instead of {origin}.");
                }
            }
            finally
            {
                RhinoDoc.ActiveDoc.ModelAbsoluteTolerance = tolerance;
                if (Directory.Exists(directory)) Directory.Delete(directory, true);
            }
        }

        /// <summary>
        /// Layouts set out from vertices, far from the origin: straights with a clothoid curve between them in plan, draped over a sloping terrain,
        /// then gradients with a parabola between them along the whole line; the ground drawn in the profile view with and without the heights.
        /// </summary>
        private static void CheckFromVertices(double scale)
        {
            var canvas = new Canvas();
            using (canvas.Document)
            {
                GH_Component Place(string name) => (GH_Component)canvas.Ifc(name, 0, 0);
                var start = new Point3d(500000 * scale, 4000000 * scale, 0);
                var turn = Math.PI / 6;
                var corner = start + new Vector3d(400 * scale, 0, 0);
                var last = corner + new Vector3d(400 * scale * Math.Cos(turn), 400 * scale * Math.Sin(turn), 0);

                var horizontal = Place("Horizontal Layout from Vertices");
                Canvas.Set(horizontal, "Vertices", start, corner, last);
                Canvas.Set(horizontal, "Radii", 500 * scale);
                Canvas.Set(horizontal, "Transitions In", 80 * scale);
                var plan = Place("Alignment");
                Canvas.Set(plan, "Name", "Plan");
                Canvas.Set(plan, "Start Station", 1000 * scale);
                canvas.Wire(horizontal, plan, "Horizontal", "Layout");

                // A plane rising 1 % along X from height 50 at the start.
                Func<Point3d, double> ground = p => 50 * scale + 0.01 * (p.X - start.X);
                var terrain = Mesh.CreateFromPlane(new Plane(new Point3d(start.X, start.Y, 50 * scale), new Vector3d(-0.01, 0, 1)),
                    new Interval(-2000 * scale, 2000 * scale), new Interval(-2000 * scale, 2000 * scale), 4, 4);
                var drape = Place("Ground Profile");
                canvas.Wire(plan, drape, "Alignment");
                Canvas.Set(drape, "Terrain", terrain);
                Canvas.Set(drape, "Interval", 10 * scale);
                var view = Place("Alignment Profile View");
                canvas.Wire(plan, view, "Alignment");
                canvas.Wire(drape, view, "Ground", "Profile");
                Solve(canvas, horizontal, plan, drape, view);

                Require(Goo(horizontal, "Layout").Length == 1, "Horizontal Layout from Vertices must give a layout.");
                Require(view.RuntimeMessages(GH_RuntimeMessageLevel.Remark).Any(m => m.Contains("only the ground")), "Without heights, the profile view must draw only the ground.");
                Require(!Goo(view, "Curve").OfType<GH_Curve>().Any(), "Without heights, the profile view must give no curve.");
                var tangent = Numbers(horizontal, "Tangents In").Single();
                var curveStart = Numbers(horizontal, "Curve Starts").Single();
                Near(curveStart, 400 * scale - tangent, 1e-6 * scale, "start of the curve");
                var distances = Numbers(drape, "Distances");
                var length = distances.Last();
                var points = Goo(drape, "Points").OfType<GH_Point>().Select(p => p.Value).ToList();
                Require(points.Count == distances.Length && distances[1] - distances[0] == 10 * scale, "Ground Profile must sample every 10 m to the end.");
                Require(points.Last().DistanceTo(new Point3d(last.X, last.Y, ground(last))) < 1e-6 * scale, $"The ground profile ends at {points.Last()} instead of above the last vertex.");
                foreach (var (point, height) in points.Zip(Numbers(drape, "Heights"), (p, h) => (p, h))) Near(height, ground(point), 1e-6 * scale, "ground height");
                var profile = Goo(drape, "Profile").OfType<GH_Curve>().Single().Value;
                Require(profile.PointAtEnd.DistanceTo(new Point3d(length, ground(last), 0)) < 1e-6 * scale, "The ground profile curve must end at the length and the last height.");

                // Heights: up 1 % to the middle, down 0.75 % to the end, a parabola of radius 10000 between.
                var heights = Place("Vertical Layout from Vertices");
                Canvas.Set(heights, "Stations", 1000 * scale, 1000 * scale + length / 2, 1000 * scale + length);
                Canvas.Set(heights, "Heights", 50 * scale, 50 * scale + 0.01 * length / 2, 50 * scale + 0.0025 * length / 2);
                Canvas.Set(heights, "Radii", 10000 * scale);
                Canvas.Set(heights, "Start Station", 1000 * scale);
                var track = Place("Alignment");
                Canvas.Set(track, "Name", "Track");
                Canvas.Set(track, "Start Station", 1000 * scale);
                canvas.Wire(horizontal, track, "Horizontal", "Layout");
                canvas.Wire(heights, track, "Vertical", "Layout");
                var profileView = Place("Alignment Profile View");
                canvas.Wire(track, profileView, "Alignment");
                canvas.Wire(drape, profileView, "Ground", "Profile");
                var created = Place("Deconstruct Alignment");
                canvas.Wire(track, created, "Alignment");
                Solve(canvas, horizontal, plan, drape, heights, track, profileView, created);

                Near(Numbers(heights, "Curve Lengths").Single(), 10000 * scale * 0.0175, 1e-6 * scale, "length of the vertical curve");
                Near(Numbers(heights, "Curve Starts").Single(), 1000 * scale + length / 2 - 87.5 * scale, 1e-6 * scale, "station at the start of the vertical curve");
                Require(Goo(profileView, "Curve").OfType<GH_Curve>().Count() == 1, "With heights, the profile view must give its curve.");
                var line = Goo(created, "Curve").OfType<GH_Curve>().Single().Value;
                Require(line.PointAtEnd.DistanceTo(new Point3d(last.X, last.Y, 50 * scale + 0.0025 * length / 2)) < 0.001 * scale, $"The track ends at {line.PointAtEnd}.");

                // The same vertex with an unsymmetrical parabola, 60 m in and 100 m out, measured horizontally; a radius with lengths is an error.
                Canvas.Set(heights, "Radii");
                Canvas.Set(heights, "Length In", 60 * scale);
                Canvas.Set(heights, "Length Out", 100 * scale);
                canvas.Document.NewSolution(true, GH_SolutionMode.Silent);
                Require(!heights.RuntimeMessages(GH_RuntimeMessageLevel.Error).Any(), "Lengths in and out: " + string.Join(" ", heights.RuntimeMessages(GH_RuntimeMessageLevel.Error)));
                Near(Numbers(heights, "Curve Lengths").Single(), 160 * scale, 1e-6 * scale, "length of the unsymmetrical vertical curve");
                Near(Numbers(heights, "Curve Starts").Single(), 1000 * scale + length / 2 - 60 * scale, 1e-6 * scale, "station at the start of the unsymmetrical vertical curve");
                Near(Numbers(heights, "Curve Ends").Single(), 1000 * scale + length / 2 + 100 * scale, 1e-6 * scale, "station at the end of the unsymmetrical vertical curve");
                line = Goo(created, "Curve").OfType<GH_Curve>().Single().Value;
                Require(line.PointAtEnd.DistanceTo(new Point3d(last.X, last.Y, 50 * scale + 0.0025 * length / 2)) < 0.001 * scale, $"With lengths, the track ends at {line.PointAtEnd}.");
                Canvas.Set(heights, "Radii", 10000 * scale);
                canvas.Document.NewSolution(true, GH_SolutionMode.Silent);
                Require(heights.RuntimeMessages(GH_RuntimeMessageLevel.Error).Any(m => m.Contains("not both")), "A radius with lengths in and out must be an error.");
                Canvas.Set(heights, "Length In");
                Canvas.Set(heights, "Length Out");

                // Curves too large for the straights between them.
                Canvas.Set(horizontal, "Radii", 5000 * scale);
                canvas.Document.NewSolution(true, GH_SolutionMode.Silent);
                Require(horizontal.RuntimeMessages(GH_RuntimeMessageLevel.Error).Any(m => m.StartsWith("The curve at vertex 1 needs")), "A curve larger than its straights must be an error naming the vertex.");
            }
        }

        /// <summary>Layouts from curves: line, arc to the right and line in plan; line, parabola, line, arc and line in height.</summary>
        private static void CheckFromCurves(double scale)
        {
            var plan = new PolyCurve();
            var start = new Point3d(500000 * scale, 4000000 * scale, 0);
            var end = start + new Vector3d(100 * scale, 0, 0);
            plan.Append(new Line(start, end));
            var corner = end + new Vector3d(200 * scale, -200 * scale, 0);
            plan.Append(new Arc(end, Vector3d.XAxis, corner));
            plan.Append(new Line(corner, corner + new Vector3d(0, -100 * scale, 0)));

            var angle = Math.Atan(0.02);
            Point3d At(double x, double y) => new Point3d(x * scale, y * scale, 0);
            var profile = new PolyCurve();
            profile.Append(new Line(At(0, 10), At(100, 12)));
            // Gradient 0.02 to -0.02 over 100 m: the middle control point is where the tangents meet.
            profile.Append(NurbsCurve.Create(false, 2, new[] { At(100, 12), At(150, 13), At(200, 12) }));
            profile.Append(new Line(At(200, 12), At(300, 10)));
            profile.Append(new Arc(At(300, 10), new Vector3d(Math.Cos(angle), -Math.Sin(angle), 0), At(340, 10)));
            profile.Append(new Line(At(340, 10), At(514.1592653589793, 10 + 174.1592653589793 * 0.02)));

            var canvas = new Canvas();
            using (canvas.Document)
            {
                GH_Component Place(string name, GH_Component from = null, string input = null)
                {
                    var component = (GH_Component)canvas.Ifc(name, 0, 0);
                    if (from != null) canvas.Wire(from, component, input);
                    return component;
                }

                var horizontal = Place("Horizontal Layout");
                Canvas.Set(horizontal, "Curve", plan);
                var vertical = Place("Vertical Layout");
                Canvas.Set(vertical, "Curve", profile);
                var create = Place("Alignment", horizontal, "Horizontal");
                canvas.Wire(vertical, create, "Vertical");
                GH_Component inPlan = Place("Deconstruct Layout", horizontal, "Layout"), inHeight = Place("Deconstruct Layout", vertical, "Layout"), alignment = Place("Deconstruct Alignment", create, "Alignment");
                Solve(canvas, horizontal, vertical, create, inPlan, inHeight, alignment);

                void Values(GH_Component component, string output, params double[] expected)
                {
                    var actual = Numbers(component, output);
                    Require(actual.Length == expected.Length, $"{output} has {actual.Length} items instead of {expected.Length}.");
                    for (int i = 0; i < expected.Length; i++) Near(actual[i], expected[i], 1e-6 * Math.Max(1, Math.Abs(expected[i])), $"{output} {i} from a curve");
                }
                void Types(GH_Component component, string expected)
                {
                    var actual = string.Join(", ", Goo(component, "Types").Select(t => t.ToString()));
                    Require(actual == expected, $"The curve gives {actual} instead of {expected}.");
                }

                Types(inPlan, "LINE, CIRCULARARC, LINE");
                Values(inPlan, "Lengths", 100 * scale, 100 * Math.PI * scale, 100 * scale);
                Values(inPlan, "Start Radii", 0, -200 * scale, 0);
                Types(inHeight, "CONSTANTGRADIENT, PARABOLICARC, CONSTANTGRADIENT, CIRCULARARC, CONSTANTGRADIENT");
                Values(inHeight, "Start Gradients", 0.02, 0.02, -0.02, -0.02, 0.02);
                Values(inHeight, "End Gradients", 0.02, -0.02, -0.02, 0.02, 0.02);
                var radii = Goo(inHeight, "Start Radii").Select(Value).ToArray();
                Near(radii[1] ?? 0, -2500 * scale, 0.01 * scale, "radius of the parabola");
                Near(radii[3] ?? 0, 20 / Math.Sin(angle) * scale, 0.01 * scale, "radius of the sag");

                var curve = Goo(alignment, "Curve").OfType<GH_Curve>().Single().Value;
                Require(curve.PointAtStart.DistanceTo(start + new Vector3d(0, 0, 10 * scale)) < 1e-6 * scale, $"The alignment starts at {curve.PointAtStart}.");
                var last = new Point3d(plan.PointAtEnd.X, plan.PointAtEnd.Y, profile.PointAtEnd.Y);
                Require(curve.PointAtEnd.DistanceTo(last) < 1e-6 * scale, $"The alignment ends at {curve.PointAtEnd} instead of {last}.");
            }
        }

        /// <summary>Adds an alignment to a file with Modify Project, next to the one it has.</summary>
        private static void CheckAddedToFile(string path, double scale)
        {
            var directory = Path.Combine(Path.GetTempPath(), "ifchopper-added-" + Guid.NewGuid().ToString("N"));
            try
            {
                var canvas = new Canvas();
                using (canvas.Document)
                {
                    GH_Component Place(string name) => (GH_Component)canvas.Ifc(name, 0, 0);
                    var existing = ReadAlignment(canvas, path, out var read);
                    var project = (GH_Component)Canvas.Input(existing, "Alignment").Sources.Single().Attributes.GetTopLevel.DocObject;
                    var layout = Place("Horizontal Layout");
                    Canvas.Set(layout, "Types", "LINE");
                    Canvas.Set(layout, "Lengths", 100 * scale);
                    var create = Place("Alignment");
                    canvas.Wire(layout, create, "Horizontal");
                    Canvas.Set(create, "Name", "Added");
                    var modify = Place("Modify Project");
                    Canvas.Input(modify, "Project").AddSource(Canvas.Input(project, "Project").Sources.Single());
                    canvas.Wire(project, modify, "Alignments", "Alignments");
                    canvas.Wire(create, modify, "Alignments");
                    // The two sources are in different branches, which would run Modify Project once for each.
                    Canvas.Input(modify, "Alignments").DataMapping = GH_DataMapping.Flatten;
                    var apply = Place("Apply Edits");
                    canvas.Wire(read, apply, "Model");
                    canvas.Wire(modify, apply, "Edits");
                    var write = Place("Write IFC");
                    canvas.Wire(apply, write, "Model");
                    Canvas.Set(write, "Name", "added");
                    Canvas.Set(write, "Directory", directory);
                    Canvas.Set(write, "Write", true);
                    Solve(canvas, layout, create, modify, apply, write);
                }

                canvas = new Canvas();
                using (canvas.Document)
                {
                    var alignments = ReadAlignment(canvas, Path.Combine(directory, "added.ifc"), out _);
                    Solve(canvas, alignments);
                    var lengths = Numbers(alignments, "Length");
                    Require(lengths.Length == 2, $"The file has {lengths.Length} alignments instead of 2.");
                    Near(lengths.Min(), 100 * scale, 1e-6 * scale, "length of the added alignment");
                    Near(lengths.Max(), Length * scale, 0.001 * scale, "length of the alignment of the file");
                }
            }
            finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
        }

        /// <summary>Places the components that give the position and geometry of a signal of the fixture, 353.1 m along the alignment and 3 m to the left.</summary>
        private static GH_Component Signal(Canvas canvas, GH_Component read)
        {
            var find = (GH_Component)canvas.Ifc("Find Objects", 0, 0);
            canvas.Wire(read, find, "Model");
            Canvas.Set(find, "Name", "^Route Indicator_01$");
            var signal = (GH_Component)canvas.Ifc("Deconstruct Object", 0, 0);
            canvas.Wire(find, signal, "Object", "Elements");
            return signal;
        }

        private static Plane PlaneOf(GH_Component component) => Goo(component, "Placement").OfType<GH_Plane>().Single().Value;

        /// <summary>The centre of the geometry of an object in its own coordinate system.</summary>
        private static Point3d LocalCentre(GH_Component component)
        {
            var mesh = new Mesh();
            foreach (var goo in Goo(component, "Geometry").OfType<GH_Mesh>()) mesh.Append(goo.Value);
            Require(mesh.Vertices.Count > 0, "The signal has no geometry.");
            mesh.Transform(Transform.PlaneToPlane(PlaneOf(component), Plane.WorldXY));
            return mesh.GetBoundingBox(true).Center;
        }

        private static GH_Component WriteFile(Canvas canvas, GH_Component read, GH_Component edit, string directory, string name)
        {
            var apply = (GH_Component)canvas.Ifc("Apply Edits", 0, 0);
            canvas.Wire(read, apply, "Model");
            canvas.Wire(edit, apply, "Edits");
            var write = (GH_Component)canvas.Ifc("Write IFC", 0, 0);
            canvas.Wire(apply, write, "Model");
            Canvas.Set(write, "Name", name);
            Canvas.Set(write, "Directory", directory);
            Canvas.Set(write, "Write", true);
            return write;
        }

        /// <summary>Gives the alignment of a file other heights and no cant. The written signal must be on the new line, with its geometry.</summary>
        private static void CheckModified(string path, double scale)
        {
            var directory = Path.Combine(Path.GetTempPath(), "ifchopper-modified-" + Guid.NewGuid().ToString("N"));
            try
            {
                Curve line;
                Plane target;
                Point3d centre;
                var canvas = new Canvas();
                using (canvas.Document)
                {
                    GH_Component Place(string name) => (GH_Component)canvas.Ifc(name, 0, 0);
                    var existing = ReadAlignment(canvas, path, out var read);
                    var signal = Signal(canvas, read);
                    var heights = Place("Vertical Layout");
                    Canvas.Set(heights, "Start Height", 50 * scale);
                    Canvas.Set(heights, "Types", "CONSTANTGRADIENT", "PARABOLICARC", "CONSTANTGRADIENT");
                    Canvas.Set(heights, "Lengths", 300 * scale, 200 * scale, (Length - 500) * scale);
                    Canvas.Set(heights, "Start Gradients", 0.01, 0.01, -0.02);
                    Canvas.Set(heights, "End Gradients", 0.01, -0.02, -0.02);
                    GH_Component Modify(string input, GH_Component from)
                    {
                        var component = Place("Modify Alignment");
                        Canvas.Input(component, "Alignment").AddSource(Canvas.Input(existing, "Alignment").Sources.Single());
                        canvas.Wire(from, component, input, "Layout");
                        return component;
                    }
                    var modify = Modify("Vertical", heights);
                    Canvas.Set(modify, "Name", "Modified");
                    Canvas.Set(modify, "Start Station", 500 * scale);
                    // Connected without data: no cant.
                    var nothing = canvas.Ifc("Alignment Layout", 0, 0, parameter: true);
                    Canvas.Input(modify, "Cant").AddSource((IGH_Param)nothing);
                    var wrong = Modify("Horizontal", heights);
                    var result = Place("Deconstruct Alignment");
                    canvas.Wire(modify, result, "Alignment");
                    var along = Place("Linear Placement");
                    canvas.Wire(modify, along, "Alignment");
                    Canvas.Set(along, "Distance", 353.1 * scale);
                    Canvas.Set(along, "Lateral", 3 * scale);
                    var position = Place("Deconstruct Linear Placement");
                    canvas.Wire(signal, position, "Placement", "Linear Placement");
                    canvas.Wire(position, along, "Vertical", "Vertical");
                    canvas.Wire(position, along, "Axes", "Axes");
                    var write = WriteFile(canvas, read, modify, directory, "modified");
                    Solve(canvas, heights, modify, result, along, write);
                    Require(string.Join("; ", wrong.RuntimeMessages(GH_RuntimeMessageLevel.Error)).Contains("needs a horizontal layout") && Goo(wrong, "Alignment").All(g => g == null),
                        "A vertical layout in the Horizontal input of Modify Alignment must be an error.");
                    Require(string.Join("; ", write.RuntimeMessages(GH_RuntimeMessageLevel.Remark)).Contains("2 object(s) placed along alignment 'Modified' moved"),
                        "Write IFC must tell that the signals moved: " + string.Join("; ", write.RuntimeMessages(GH_RuntimeMessageLevel.Remark)));
                    Require(Goo(result, "Cant").All(g => g == null) && Goo(result, "Referents").Length == 23, $"The modified alignment must have no cant and all its referents: {Goo(result, "Cant").Length}, {Goo(result, "Referents").Length}.");
                    line = Goo(result, "Curve").OfType<GH_Curve>().Single().Value;
                    target = Goo(along, "Placement").Single().CastTo(out GH_Plane plane) ? plane.Value : Plane.Unset;
                    centre = LocalCentre(signal);
                    Require(Math.Abs(target.OriginZ - PlaneOf(signal).OriginZ) > 1 * scale, "The heights of the modified alignment must differ from those of the file.");
                }

                canvas = new Canvas();
                using (canvas.Document)
                {
                    var alignment = ReadAlignment(canvas, Path.Combine(directory, "modified.ifc"), out var read);
                    var signal = Signal(canvas, read);
                    var referent = (GH_Component)canvas.Ifc("Deconstruct Referent", 0, 0);
                    canvas.Wire(alignment, referent, "Referent", "Referents");
                    Solve(canvas, alignment, referent, signal);
                    Require(Goo(alignment, "Name").Single().ToString() == "Modified", "The name of the alignment is not written.");
                    Same(Goo(alignment, "Curve").OfType<GH_Curve>().Single().Value, line, scale, "modified");
                    Near(Numbers(referent, "Station").First(), 500 * scale, 1e-6 * scale, "start station");
                    var plane = PlaneOf(signal);
                    Require(plane.Origin.DistanceTo(target.Origin) < 1e-5 * scale && plane.ZAxis.IsParallelTo(target.ZAxis, 1e-6) == 1, $"The signal is at {plane} instead of {target}.");
                    Require(LocalCentre(signal).DistanceTo(centre) < 1e-4 * scale, "The geometry of the signal did not move with it.");
                }
            }
            finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
        }

        /// <summary>Deletes the alignment of a file: the signals stay where they are, with a warning.</summary>
        private static void CheckDeleted(string path, double scale)
        {
            var directory = Path.Combine(Path.GetTempPath(), "ifchopper-deleted-" + Guid.NewGuid().ToString("N"));
            try
            {
                Plane expected;
                var canvas = new Canvas();
                using (canvas.Document)
                {
                    var existing = ReadAlignment(canvas, path, out var read);
                    var project = (GH_Component)Canvas.Input(existing, "Alignment").Sources.Single().Attributes.GetTopLevel.DocObject;
                    var signal = Signal(canvas, read);
                    var modify = (GH_Component)canvas.Ifc("Modify Project", 0, 0);
                    Canvas.Input(modify, "Project").AddSource(Canvas.Input(project, "Project").Sources.Single());
                    Canvas.Input(modify, "Alignments").AddSource((IGH_Param)canvas.Ifc("Alignment", 0, 0, parameter: true));
                    var write = WriteFile(canvas, read, modify, directory, "deleted");
                    Solve(canvas, modify, signal);
                    var warnings = write.RuntimeMessages(GH_RuntimeMessageLevel.Warning);
                    Require(write.RuntimeMessages(GH_RuntimeMessageLevel.Error).Count == 0 && warnings.Count == 1 && warnings[0].Contains("2 object(s)"),
                        "Deleting the alignment must give one warning about the signals: " + string.Join("; ", warnings.Concat(write.RuntimeMessages(GH_RuntimeMessageLevel.Error))));
                    expected = PlaneOf(signal);
                }

                canvas = new Canvas();
                using (canvas.Document)
                {
                    var alignment = ReadAlignment(canvas, Path.Combine(directory, "deleted.ifc"), out var read);
                    var signal = Signal(canvas, read);
                    Solve(canvas, signal);
                    Require(Goo(alignment, "Name").Length == 0, "The alignment is still in the file.");
                    Require(PlaneOf(signal).Origin.DistanceTo(expected.Origin) < 1e-6 * scale && Goo(signal, "Linear Placement").All(g => g == null), "The signal must stay in place without an alignment.");
                }
            }
            finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
        }

        /// <summary>Moves a file with Move Model: its line and a signal move once, stay linked, and are written like that.</summary>
        private static void CheckMoved(string path, double scale)
        {
            var directory = Path.Combine(Path.GetTempPath(), "ifchopper-moved-" + Guid.NewGuid().ToString("N"));
            var offset = new Vector3d(-1500 * scale, 700 * scale, 0);
            try
            {
                Curve line;
                Plane plane;
                Point3d centre;
                void Compare(GH_Component alignment, GH_Component signal, string what)
                {
                    Same(Goo(alignment, "Curve").OfType<GH_Curve>().Single().Value, line, scale, what);
                    var actual = PlaneOf(signal);
                    Require(actual.Origin.DistanceTo(plane.Origin) < 1e-5 * scale && actual.ZAxis.IsParallelTo(plane.ZAxis, 1e-6) == 1, $"The {what} signal is at {actual} instead of {plane}.");
                    Require(LocalCentre(signal).DistanceTo(centre) < 1e-4 * scale, $"The geometry of the {what} signal did not move with it.");
                    Require(Goo(signal, "Linear Placement").Count(g => g != null) == 1, $"The {what} signal is no longer placed along the alignment.");
                }
                var canvas = new Canvas();
                using (canvas.Document)
                {
                    var alignment = ReadAlignment(canvas, path, out var read);
                    var signal = Signal(canvas, read);
                    var move = (GH_Component)canvas.Ifc("Move Model", 0, 0);
                    canvas.Wire(read, move, "Model");
                    Canvas.Set(move, "X", offset.X);
                    Canvas.Set(move, "Y", offset.Y);
                    var movedAlignment = Deconstruct(canvas, move);
                    var movedSignal = Signal(canvas, move);
                    // Placing on the alignment of the moved signal again gives its position.
                    var position = (GH_Component)canvas.Ifc("Deconstruct Linear Placement", 0, 0);
                    canvas.Wire(movedSignal, position, "Placement", "Linear Placement");
                    var along = (GH_Component)canvas.Ifc("Linear Placement", 0, 0);
                    foreach (var name in new[] { "Alignment", "Distance", "Lateral", "Vertical", "Axes" }) canvas.Wire(position, along, name, name);
                    var write = (GH_Component)canvas.Ifc("Write IFC", 0, 0);
                    canvas.Wire(move, write, "Model");
                    Canvas.Set(write, "Name", "moved");
                    Canvas.Set(write, "Directory", directory);
                    Canvas.Set(write, "Write", true);
                    Solve(canvas, alignment, signal, move, movedAlignment, movedSignal, position, along, write);
                    line = Goo(alignment, "Curve").OfType<GH_Curve>().Single().Value.DuplicateCurve();
                    line.Translate(offset);
                    plane = PlaneOf(signal);
                    plane.Translate(offset);
                    centre = LocalCentre(signal);
                    Compare(movedAlignment, movedSignal, "moved");
                    Require(Goo(along, "Placement").Single().CastTo(out GH_Plane again) && again.Value.Origin.DistanceTo(plane.Origin) < 1e-5 * scale, "The moved signal is not linked to the moved alignment.");
                }

                canvas = new Canvas();
                using (canvas.Document)
                {
                    var alignment = ReadAlignment(canvas, Path.Combine(directory, "moved.ifc"), out var read);
                    var signal = Signal(canvas, read);
                    Solve(canvas, alignment, signal);
                    Compare(alignment, signal, "moved and written");
                }
            }
            finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
        }

        /// <summary>Move Model tells about objects without a preview and moves them in the file.</summary>
        private static void CheckUnmapped(double scale)
        {
            var directory = Path.Combine(Path.GetTempPath(), "ifchopper-unmapped-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            try
            {
                var source = Path.Combine(directory, "source.ifc");
                IfcHopper.Core.IO.IfcBackend.Writer.Write(IfcHopper.Core.Model.IfcHopperModel.CreateDefault(), source);
                File.WriteAllText(source, File.ReadAllText(source).Replace("ENDSEC;\nEND-ISO", "ENDSEC;\r\nEND-ISO").Replace("ENDSEC;\r\nEND-ISO",
                    "#9001=IFCCARTESIANPOINT((10.,20.,0.));\r\n#9002=IFCAXIS2PLACEMENT3D(#9001,$,$);\r\n#9003=IFCLOCALPLACEMENT($,#9002);\r\n" +
                    "#9004=IFCANNOTATION('0000000000000000000001',$,'Note',$,$,#9003,$,$);\r\nENDSEC;\r\nEND-ISO"));
                var canvas = new Canvas();
                using (canvas.Document)
                {
                    var read = (GH_Component)canvas.Ifc("Read IFC", 0, 0);
                    Canvas.Set(read, "Path", source);
                    var move = (GH_Component)canvas.Ifc("Move Model", 0, 0);
                    canvas.Wire(read, move, "Model");
                    Canvas.Set(move, "X", 5 * scale);
                    var write = (GH_Component)canvas.Ifc("Write IFC", 0, 0);
                    canvas.Wire(move, write, "Model");
                    Canvas.Set(write, "Name", "moved");
                    Canvas.Set(write, "Directory", directory);
                    Canvas.Set(write, "Write", true);
                    Solve(canvas, move, write);
                    var remarks = string.Join("; ", move.RuntimeMessages(GH_RuntimeMessageLevel.Remark));
                    Require(remarks.Contains("1 object(s)") && remarks.Contains("IfcAnnotation: 1"), $"Move Model must tell about the annotation: '{remarks}'.");
                }
                Require(File.ReadAllText(Path.Combine(directory, "moved.ifc")).Contains("((15.,20.,0.))"), "The annotation did not move with the model.");
            }
            finally { Directory.Delete(directory, true); }
        }

        /// <summary>Inputs that cannot give a layout or an alignment are errors that name the problem.</summary>
        private static void CheckUnusableInputs(double scale)
        {
            var canvas = new Canvas();
            using (canvas.Document)
            {
                GH_Component Layout(string name, string type, params (string Input, object Value)[] values)
                {
                    var component = (GH_Component)canvas.Ifc(name, 0, 0);
                    if (type != null) Canvas.Set(component, "Types", type);
                    foreach (var (input, value) in values) Canvas.Set(component, input, value);
                    return component;
                }
                GH_Component Alignment(GH_Component horizontal, string input, GH_Component other)
                {
                    var component = (GH_Component)canvas.Ifc("Alignment", 0, 0);
                    canvas.Wire(horizontal, component, "Horizontal");
                    if (other != null) canvas.Wire(other, component, input);
                    return component;
                }

                var spline = NurbsCurve.Create(false, 3, new[] { new Point3d(0, 0, 0), new Point3d(10 * scale, 0, 0), new Point3d(20 * scale, 5 * scale, 0), new Point3d(30 * scale, 20 * scale, 0) });
                var line = Layout("Horizontal Layout", "line", ("Lengths", 100 * scale));
                var height = Layout("Vertical Layout", "CONSTANTGRADIENT", ("Lengths", 50 * scale), ("Start Gradients", 0.01));
                var cant = Layout("Cant Layout", "CONSTANTCANT", ("Lengths", 100 * scale), ("Rail Head Distance", 1.5 * scale));
                var errors = new (GH_Component Component, string Text)[]
                {
                    (Layout("Horizontal Layout", null, ("Curve", spline)), "Span 0"),
                    (Layout("Horizontal Layout", "LINE", ("Curve", spline), ("Lengths", scale)), "not both"),
                    (Layout("Horizontal Layout", "SPIRAL", ("Lengths", scale)), "Segment 0"),
                    (Layout("Vertical Layout", "PARABOLICARC", ("Lengths", scale), ("Start Gradients", 0.01)), "end gradient or a radius"),
                    (Layout("Vertical Layout", null, ("Curve", new LineCurve(new Point3d(10 * scale, 0, 0), Point3d.Origin))), "larger distances"),
                    (Alignment(height, null, null), "needs a horizontal layout"),
                    (Alignment(line, "Cant", cant), "vertical"),
                };
                // Warnings: a station list that does not begin at the start, and a point beyond the end.
                var late = (GH_Component)canvas.Ifc("Referent", 0, 0);
                Canvas.Set(late, "Distance", 150 * scale);
                Canvas.Set(late, "Station", 1150 * scale);
                var warned = Alignment(line, "Referents", late);
                var tooShort = Alignment(line, "Vertical", height);
                canvas.Document.Enabled = true;
                canvas.Document.NewSolution(true, GH_SolutionMode.Silent);
                foreach (var (component, text) in errors)
                {
                    var messages = string.Join("; ", component.RuntimeMessages(GH_RuntimeMessageLevel.Error));
                    Require(messages.Contains(text), $"{component.Name} must give an error with '{text}', but gives '{messages}'.");
                    Require(Goo(component, component.Params.Output[0].Name).All(g => g == null), component.Name + " must give no output after an error.");
                }
                var warnings = string.Join("; ", warned.RuntimeMessages(GH_RuntimeMessageLevel.Warning));
                Require(warnings.Contains("beyond the ends") && warnings.Contains("connect Start Station") && Goo(warned, "Alignment").Length == 1, $"Wrong warnings about referents: '{warnings}'.");
                Require(tooShort.RuntimeMessages(GH_RuntimeMessageLevel.Warning).Count == 1 && Goo(tooShort, "Alignment").Length == 1, "A vertical layout that is too short must give one warning.");
            }
        }

        /// <summary>Places the components that read a file and deconstruct its alignment.</summary>
        private static GH_Component ReadAlignment(Canvas canvas, string path, out GH_Component read)
        {
            read = (GH_Component)canvas.Ifc("Read IFC", 0, 0);
            Canvas.Set(read, "Path", path);
            return Deconstruct(canvas, read);
        }

        /// <summary>Places the components that deconstruct the alignment of a model.</summary>
        private static GH_Component Deconstruct(Canvas canvas, GH_Component source)
        {
            var model = (GH_Component)canvas.Ifc("Deconstruct Model", 0, 0);
            canvas.Wire(source, model, "Model");
            var project = (GH_Component)canvas.Ifc("Deconstruct Project", 0, 0);
            canvas.Wire(model, project, "Project", "Project");
            var alignment = (GH_Component)canvas.Ifc("Deconstruct Alignment", 0, 0);
            canvas.Wire(project, alignment, "Alignment", "Alignments");
            return alignment;
        }

        /// <summary>Solves the document and requires that the components give no errors or warnings.</summary>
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

        /// <summary>Compares points at the same distances along: the parameters of alignment curves.</summary>
        private static void Same(Curve actual, Curve expected, double scale, string what)
        {
            var largest = Enumerable.Range(0, 1001).Select(i => i / 1000.0)
                .Max(t => actual.PointAt(actual.Domain.ParameterAt(t)).DistanceTo(expected.PointAt(expected.Domain.ParameterAt(t))));
            Console.WriteLine($"The {what} alignment deviates at most {largest / scale * 1000:0.#####} mm.");
            Require(largest < 0.001 * scale, $"The {what} alignment deviates {largest} from the original.");
        }

        private static IGH_Goo[] Goo(GH_Component component, string output) => Canvas.Output(component, output).VolatileData.AllData(false).ToArray();

        private static double[] Numbers(GH_Component component, string output) => Goo(component, output).Select(g => Value(g) ?? double.NaN).ToArray();

        private static double? Value(IGH_Goo goo) => (goo as GH_Number)?.Value;

        private static void Near(double actual, double expected, double tolerance, string what) =>
            Require(Math.Abs(actual - expected) <= tolerance, $"Wrong {what}: {actual} instead of {expected}.");
    }
}
