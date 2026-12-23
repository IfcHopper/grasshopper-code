using System;
using System.IO;
using System.Linq;
using Grasshopper.Kernel;
using Grasshopper.Kernel.Types;
using IfcHopper.Core.IO;
using IfcHopper.Core.Model;
using Rhino;
using Rhino.Geometry;

namespace SampleBuilder
{
    /// <summary>
    /// Axis, Footprint and Meshes Only (step 9) in a millimetre document: Object takes Axis and Footprint curves, Deconstruct Object gives
    /// them back in world coordinates, Modify Object moves them with a new placement and replaces them, a footprint out of the placement
    /// plane is refused, and the model is written with and without Meshes Only, with the Box, Axis and FootPrint representations.
    /// </summary>
    internal static class AxisFootprintChecks
    {
        public static void Run()
        {
            var rhinoDoc = Builder.RhinoDocument();
            rhinoDoc.ModelUnitSystem = UnitSystem.Millimeters;
            var placement = new Plane(new Point3d(10000, 20000, 0), Vector3d.YAxis, -Vector3d.XAxis);
            Point3d At(double x, double y, double z) => placement.PointAt(x, y, z);
            var axis = new LineCurve(At(0, 0, 0), At(4000, 0, 0));
            var outline = new PolylineCurve(new[] { At(0, -100, 0), At(4000, -100, 0), At(4000, 100, 0), At(0, 100, 0), At(0, -100, 0) });
            var arc = new ArcCurve(new Arc(At(0, 0, 0), At(2000, 1000, 1000), At(4000, 0, 0)));
            var moved = new Plane(new Point3d(0, 0, 3000), Vector3d.XAxis, Vector3d.YAxis);

            Element element, modified, replaced;
            Curve[] axisOut, footprintOut;
            var canvas = new Canvas();
            using (canvas.Document)
            {
                var block = (IGH_Component)canvas.Ifc("Block", 0, 0);
                Canvas.Set(block, "Position", placement);
                Canvas.Set(block, "X", new Interval(0, 4000));
                Canvas.Set(block, "Y", new Interval(-100, 100));
                Canvas.Set(block, "Z", new Interval(0, 3000));
                var o = (IGH_Component)canvas.Ifc("Object", 300, 0);
                Canvas.Set(o, "Class", "IfcWall");
                Canvas.Set(o, "Name", "Wall");
                Canvas.Set(o, "Placement", placement);
                Canvas.Set(o, "Axis", axis);
                Canvas.Set(o, "Footprint", outline);
                canvas.Wire(block, o, "Geometry", "Solid");
                var deconstruct = (IGH_Component)canvas.Ifc("Deconstruct Object", 600, 0);
                canvas.Wire(o, deconstruct, "Object");
                var modify = (IGH_Component)canvas.Ifc("Modify Object", 600, 300);
                canvas.Wire(o, modify, "Object");
                Canvas.Set(modify, "Placement", moved);
                var replace = (IGH_Component)canvas.Ifc("Modify Object", 600, 600);
                canvas.Wire(o, replace, "Object");
                Canvas.Set(replace, "Axis", arc);
                Canvas.Set(replace, "Footprint", outline, new ArcCurve(new Circle(placement, 500)));
                var tilted = (IGH_Component)canvas.Ifc("Object", 300, 900);
                Canvas.Set(tilted, "Placement", placement);
                Canvas.Set(tilted, "Footprint", arc);
                var write = (IGH_Component)canvas.Ifc("Write IFC", 900, 0);

                canvas.Document.Enabled = true;
                canvas.Document.NewSolution(true, GH_SolutionMode.Silent);

                foreach (var c in new[] { block, o, deconstruct, modify, replace })
                {
                    var messages = c.RuntimeMessages(GH_RuntimeMessageLevel.Error).Concat(c.RuntimeMessages(GH_RuntimeMessageLevel.Warning)).ToList();
                    if (messages.Count > 0) throw new InvalidOperationException($"Axis and footprint: {c.Name}: {string.Join(" ", messages)}");
                }
                Element Out(IGH_Component c) => (Element)c.Params.Output[0].VolatileData.AllData(true).Single().ScriptVariable();
                element = Out(o);
                modified = Out(modify);
                replaced = Out(replace);
                axisOut = Canvas.Output(deconstruct, "Axis").VolatileData.AllData(true).Select(g => ((GH_Curve)g).Value).ToArray();
                footprintOut = Canvas.Output(deconstruct, "Footprint").VolatileData.AllData(true).Select(g => ((GH_Curve)g).Value).ToArray();

                if (!tilted.RuntimeMessages(GH_RuntimeMessageLevel.Error).Any(m => m.Contains("Footprint")) || Canvas.Output(tilted, "Object").VolatileData.AllData(true).Any())
                    throw new InvalidOperationException("Axis and footprint: Object must refuse a footprint out of the placement plane.");
                var meshesOnly = Canvas.Input(write, "Meshes Only");
                if (write.Params.Input.Last() != meshesOnly || !(meshesOnly.VolatileData.AllData(true).Single() is GH_Boolean off) || off.Value)
                    throw new InvalidOperationException("Axis and footprint: Write IFC must end with Meshes Only, false by default.");
            }

            // Object and Deconstruct Object: the same curves, in world coordinates.
            void Near(Point3d a, Point3d b, string what)
            {
                if (a.DistanceTo(b) > 1e-6) throw new InvalidOperationException($"Axis and footprint: {what} is at {a}, expected {b}.");
            }
            if (element.Axis.Count != 1 || element.Footprint.Count != 1 || axisOut.Length != 1 || footprintOut.Length != 1)
                throw new InvalidOperationException($"Axis and footprint: Object kept {element.Axis.Count} axis and {element.Footprint.Count} footprint curves; Deconstruct gave {axisOut.Length} and {footprintOut.Length}.");
            Near(axisOut[0].PointAtStart, axis.PointAtStart, "the axis start");
            Near(axisOut[0].PointAtEnd, axis.PointAtEnd, "the axis end");
            if (Math.Abs(footprintOut[0].GetLength() - outline.GetLength()) > 1e-6) throw new InvalidOperationException("Axis and footprint: the footprint came back with another length.");
            var start = element.Axis[0].Segments[0].StartPoint;
            Near(new Point3d(start[0] * 1000, start[1] * 1000, start[2] * 1000), axis.PointAtStart, "the axis start in metres");

            // Modify Object: a new placement moves the curves with the body; new curves replace them.
            var movedStart = modified.Axis[0].Segments[0].StartPoint;
            Near(new Point3d(movedStart[0] * 1000, movedStart[1] * 1000, movedStart[2] * 1000), moved.Origin, "the moved axis start");
            if (!(replaced.Axis.Single().Segments.Single() is ArcSegment) || replaced.Footprint.Count != 2 || element.Axis[0].Segments[0] is ArcSegment)
                throw new InvalidOperationException("Axis and footprint: Modify Object did not replace the curves of its copy alone.");

            // Written with and without Meshes Only; the copy Modify Object made keeps the GlobalId, so it gets its own here.
            replaced = (Element)replaced.Copy();
            replaced.GlobalId = null;
            var folder = Path.Combine(Path.GetTempPath(), "IfcHopper.AxisFootprintChecks", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            try
            {
                foreach (var schema in new[] { IfcSchema.Ifc4x3, IfcSchema.Ifc4, IfcSchema.Ifc2x3 })
                {
                    foreach (var meshes in new[] { false, true })
                    {
                        var model = IfcHopperModel.CreateDefault();
                        model.MeshesOnly = meshes;
                        ((Building)model.Project.Sites[0].Facilities[0]).Storeys[0].Elements.AddRange(new[] { element, replaced });
                        var path = Path.Combine(folder, $"axis-{schema}-{meshes}.ifc");
                        var warnings = IfcBackend.Writer.Write(model, path, schema);
                        if (warnings.Count > 0) throw new InvalidOperationException($"Axis and footprint: {schema} must write without warnings: {string.Join(" ", warnings)}");
                        var keep = Environment.GetEnvironmentVariable("IFCHOPPER_AXIS_OUTPUT");
                        if (!string.IsNullOrEmpty(keep))
                        {
                            Directory.CreateDirectory(keep);
                            File.Copy(path, Path.Combine(keep, Path.GetFileName(path)), true);
                        }
                        var text = File.ReadAllText(path);
                        foreach (var entity in new[] { "'Axis','Curve2D'", "'Axis','Curve3D'", "'FootPrint','Curve2D'", "'FootPrint','GeometricCurveSet'", "'Box','BoundingBox'" })
                            if (!text.Contains(entity)) throw new InvalidOperationException($"Axis and footprint: the {schema} file has no {entity} representation.");
                        if (text.Contains("IFCBLOCK(") == meshes) throw new InvalidOperationException($"Axis and footprint: the {schema} file with Meshes Only {meshes} {(meshes ? "has" : "has no")} IfcBlock.");

                        var read = ((Building)IfcBackend.Reader.Read(path).Project.Sites[0].Facilities[0]).Storeys[0].Elements;
                        if (read.Count != 2 || read.Any(e => e.Axis.Count != 1) || read.Sum(e => e.Footprint.Count) != 3)
                            throw new InvalidOperationException($"Axis and footprint: {schema} read back {string.Join(", ", read.Select(e => $"{e.Axis.Count} axis and {e.Footprint.Count} footprint curves"))}.");
                    }
                    Console.WriteLine($"Axis and footprint: {schema} written with and without Meshes Only and read back.");
                }
            }
            finally
            {
                Directory.Delete(folder, true);
            }
            Console.WriteLine("Axis and footprint checks passed (Object, Deconstruct Object, Modify Object, a refused footprint, Write IFC's Meshes Only input, 3 schemas).");
        }
    }
}
