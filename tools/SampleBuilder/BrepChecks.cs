using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Grasshopper.Kernel;
using Grasshopper.Kernel.Types;
using IfcHopper.Core.Geometry;
using IfcHopper.Core.IO;
using IfcHopper.Core.Model;
using Rhino;
using Rhino.Geometry;

namespace SampleBuilder
{
    /// <summary>
    /// Rhino Breps through the 1.2 Object in a millimetre document (step 5): kept as Breps, written as IfcAdvancedBrep (voids subtracted by an IfcBooleanResult) or as
    /// IfcShellBasedSurfaceModels when open, read back and rebuilt as Breps of the same volume or area and position, mirrored copies included;
    /// faceted with a warning in IFC2X3.
    /// </summary>
    internal static class BrepChecks
    {
        private sealed class Case
        {
            public string Name;
            public Brep Brep;
            public bool Solid;
        }

        public static void Run(Assembly plugin)
        {
            var rhinoDoc = Builder.RhinoDocument();
            rhinoDoc.ModelUnitSystem = UnitSystem.Millimeters;
            var units = plugin.GetType("IfcHopper.DocumentUnits", throwOnError: true).GetMethod("ForRhino", BindingFlags.Public | BindingFlags.Static).Invoke(null, new object[] { rhinoDoc });
            var toGoo = plugin.GetType("IfcHopper.Components.ComponentGeometry", throwOnError: true).GetMethod("ToGoo", BindingFlags.Public | BindingFlags.Static);
            IGH_Goo Goo(BodyItem item) => (IGH_Goo)toGoo.Invoke(null, new[] { item, units });

            var cases = Cases();
            var canvas = new Canvas();
            var elements = new List<Element>();
            using (canvas.Document)
            {
                var objects = cases.Select((c, i) =>
                {
                    var o = (IGH_Component)canvas.Ifc("Object", 0, i * 200);
                    Canvas.Set(o, "Name", c.Name);
                    Canvas.Set(o, "Geometry", new GH_Brep(c.Brep));
                    return o;
                }).ToList();
                var deconstructs = objects.Select((o, i) =>
                {
                    var d = (IGH_Component)canvas.Ifc("Deconstruct Object", 400, i * 200);
                    canvas.Wire(o, d, "Object");
                    return d;
                }).ToList();
                canvas.Document.Enabled = true;
                canvas.Document.NewSolution(true, GH_SolutionMode.Silent);

                for (int i = 0; i < cases.Count; i++)
                {
                    foreach (var c in new[] { objects[i], deconstructs[i] })
                    {
                        var messages = c.RuntimeMessages(GH_RuntimeMessageLevel.Error).Concat(c.RuntimeMessages(GH_RuntimeMessageLevel.Warning)).ToList();
                        if (messages.Count > 0) throw new InvalidOperationException($"Breps: {cases[i].Name}: {c.Name}: {string.Join(" ", messages)}");
                    }
                    var element = (Element)objects[i].Params.Output[0].VolatileData.AllData(true).Single().ScriptVariable();
                    var item = element.Body.SingleOrDefault() as BrepGeometry
                        ?? throw new InvalidOperationException($"Breps: {cases[i].Name}: Object kept {string.Join(", ", element.Body.Select(b => b.GetType().Name))}, not one Brep.");
                    if (item.IsSolid != cases[i].Solid) throw new InvalidOperationException($"Breps: {cases[i].Name}: solid {item.IsSolid}, expected {cases[i].Solid}.");
                    var output = Canvas.Output(deconstructs[i], "Geometry").VolatileData.AllData(true).SingleOrDefault() as GH_Brep;
                    Same(cases[i], output?.Value, "Deconstruct Object");
                    // The same faces, edges and vertices as a new item have no Rhino Brep to start from: Rhino rebuilds it, as for files.
                    var fresh = new BrepGeometry(item.Vertices, item.Edges, item.Faces, item.Shells);
                    var rebuilt = (Goo(fresh) as GH_Brep)?.Value;
                    if (rebuilt == null)
                    {
                        var reason = plugin.GetType("IfcHopper.DocumentBreps", throwOnError: true).GetField("LastFailure", BindingFlags.NonPublic | BindingFlags.Static).GetValue(null);
                        throw new InvalidOperationException($"Breps: {cases[i].Name}: Rhino could not rebuild the Brep: {reason}");
                    }
                    Same(cases[i], rebuilt, "the rebuilt Brep");
                    elements.Add(element);
                }
            }

            // Mirrored copies of the solid with a void and of the sphere: Core reverses their loops and the sense of their B-spline faces.
            var mirror = new Affine(new[] { 0.0, 0, 0 }, new[] { -1.0, 0, 0 }, new[] { 0, 1.0, 0 }, new[] { 0, 0, 1.0 });
            foreach (var name in new[] { "Hollow box", "Sphere" })
            {
                var source = elements.Single(e => e.Name == name);
                var copy = new Element(name + " mirrored", "IfcBuildingElementProxy");
                copy.ReplaceBody(source.Body.Select(b => b.Transform(mirror)));
                elements.Add(copy);
                var original = cases.Single(c => c.Name == name);
                var mirrored = original.Brep.DuplicateBrep();
                mirrored.Transform(Transform.Mirror(Plane.WorldYZ));
                // Rhino keeps face orientations through a mirror, so a mirrored solid points inwards until flipped.
                mirrored.Flip();
                cases.Add(new Case { Name = copy.Name, Brep = mirrored, Solid = original.Solid });
                Same(cases[cases.Count - 1], (Goo(copy.Body.Single()) as GH_Brep)?.Value, "a mirrored copy");
            }

            var model = IfcHopperModel.CreateDefault();
            var storey = ((Building)model.Project.Sites[0].Facilities[0]).Storeys[0];
            foreach (var e in elements) storey.Elements.Add(e);
            var folder = Path.Combine(Path.GetTempPath(), "IfcHopper.BrepChecks", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            try
            {
                var path = Path.Combine(folder, "breps.ifc");
                var warnings = IfcBackend.Writer.Write(model, path);
                if (warnings.Count > 0) throw new InvalidOperationException($"Breps: writing warned: {string.Join(" ", warnings)}");
                var ifc4 = Path.Combine(folder, "breps-ifc4.ifc");
                var ifc4Warnings = IfcBackend.Writer.Write(model, ifc4, IfcSchema.Ifc4);
                if (ifc4Warnings.Count > 0 || !File.ReadAllText(ifc4).Contains("IFCADVANCEDBREP("))
                    throw new InvalidOperationException($"Breps: IFC4 must keep advanced Breps without warnings; warnings: {string.Join(" ", ifc4Warnings)}");
                // For checks in other software (IfcOpenShell, viewers): set IFCHOPPER_BREP_OUTPUT to a folder to keep the files.
                var keep = Environment.GetEnvironmentVariable("IFCHOPPER_BREP_OUTPUT");
                if (!string.IsNullOrEmpty(keep))
                {
                    Directory.CreateDirectory(keep);
                    File.Copy(path, Path.Combine(keep, "breps-ifc4x3.ifc"), true);
                    File.Copy(ifc4, Path.Combine(keep, "breps-ifc4.ifc"), true);
                }
                var text = File.ReadAllText(path);
                foreach (var expected in new[] { "IFCADVANCEDBREP(", "IFCBOOLEANRESULT(.DIFFERENCE.", "IFCSHELLBASEDSURFACEMODEL(", "IFCOPENSHELL(", "IFCADVANCEDFACE(",
                    "BSPLINESURFACEWITHKNOTS(", "IFCPLANE(", "'AdvancedBrep'", "'SurfaceModel'" })
                    if (!text.Contains(expected)) throw new InvalidOperationException($"Breps: the IFC4X3 file has no {expected}.");

                var read = IfcBackend.Reader.Read(path);
                var readElements = ((Building)read.Project.Sites[0].Facilities[0]).Storeys[0].Elements.ToList();
                foreach (var c in cases)
                {
                    var element = readElements.Single(e => e.Name == c.Name);
                    if (element.SkippedGeometry.Count > 0) throw new InvalidOperationException($"Breps: {c.Name}: reading skipped {string.Join(", ", element.SkippedGeometry)}.");
                    // A solid with a void is written as the outer Brep minus the void, so it reads back as a cut body of two Breps.
                    var item = element.Body.SingleOrDefault();
                    var hollow = c.Name.StartsWith("Hollow box");
                    if (!(hollow ? item is CutBody cut && cut.Body is BrepGeometry && cut.Cuts.Single() is BrepGeometry : item is BrepGeometry))
                        throw new InvalidOperationException($"Breps: {c.Name}: read back as {string.Join(", ", element.Body.Select(b => b.GetType().Name))}, not one {(hollow ? "cut body of Breps" : "Brep")}.");
                    Brep readBrep = null;
                    var goo = Goo(item);
                    if (!(goo is GH_Brep ghBrep ? (readBrep = ghBrep.Value) != null : goo.CastTo(out readBrep))) readBrep = null;
                    if (readBrep == null && item is CutBody parts)
                    {
                        string Describe(BodyItem part) => (Goo(part) as GH_Brep)?.Value is Brep b ? $"{b.GetVolume() * 1e-9} m³ {b.SolidOrientation} valid {b.IsValid}" : "no Brep";
                        throw new InvalidOperationException($"Breps: {c.Name}: the cut body read back has no Brep; body {Describe(parts.Body)}, cut {Describe(parts.Cuts[0])}.");
                    }
                    Same(c, readBrep, "the Brep read back");
                    // The faceted mesh of a solid is closed and encloses about the same volume (chords cut the curved faces a little).
                    var mesh = item.ToMesh();
                    if (c.Solid && (!mesh.IsClosed || Math.Abs(mesh.SignedVolume() / Volume(c.Brep) - 1) > 0.02))
                        throw new InvalidOperationException($"Breps: {c.Name}: the mesh read back is {(mesh.IsClosed ? "closed" : "open")} with {mesh.SignedVolume()} m³, expected {Volume(c.Brep)} m³.");
                }

                // IFC2X3 has no advanced Breps: they are faceted, with a warning.
                var old = Path.Combine(folder, "breps-2x3.ifc");
                var oldWarnings = IfcBackend.Writer.Write(model, old, IfcSchema.Ifc2x3);
                if (!oldWarnings.Any(w => w.Contains("faceted in IFC2X3")) || File.ReadAllText(old).Contains("IFCADVANCEDBREP"))
                    throw new InvalidOperationException($"Breps: IFC2X3 must facet Breps with a warning; warnings: {string.Join(" ", oldWarnings)}");
            }
            finally
            {
                Directory.Delete(folder, true);
            }
            Console.WriteLine($"Brep checks passed: {cases.Count} Breps (a box far from the origin, a sphere, a capped cylinder, a box with a void (written as a difference), a curved open " +
                "surface, a plane with a hole, two mirrored copies) are kept by Object, given back by Deconstruct Object, written as advanced Breps or " +
                "surface models, read back with the same volume or area, and faceted with a warning in IFC2X3.");
        }

        private static List<Case> Cases()
        {
            var far = new Vector3d(600_000_000, 5_000_000_000, 0);
            var box = new BoundingBox(0, 0, 0, 2000, 1000, 500).ToBrep();
            box.Translate(far);

            var sphere = Brep.CreateFromSphere(new Sphere(new Point3d(5000, 0, 0), 500));
            var cylinder = Brep.CreateFromCylinder(new Cylinder(new Circle(new Plane(new Point3d(8000, 0, 0), Vector3d.ZAxis), 300), 1000), true, true);

            var hollow = new BoundingBox(10000, 0, 0, 12000, 2000, 2000).ToBrep();
            var hole = new BoundingBox(10500, 500, 500, 11500, 1500, 1500).ToBrep();
            hole.Flip();
            hollow.Append(hole);

            var curved = Brep.CreateFromLoft(new Curve[]
            {
                new LineCurve(new Point3d(14000, 0, 0), new Point3d(16000, 0, 0)),
                new Arc(new Point3d(14000, 1000, 0), new Point3d(15000, 1000, 600), new Point3d(16000, 1000, 0)).ToNurbsCurve(),
                new LineCurve(new Point3d(14000, 2000, 0), new Point3d(16000, 2000, 0)),
            }, Point3d.Unset, Point3d.Unset, LoftType.Normal, false)[0];

            var plate = Brep.CreatePlanarBreps(new Curve[]
            {
                new Rectangle3d(Plane.WorldXY, new Interval(18000, 20000), new Interval(0, 1000)).ToNurbsCurve(),
                new Circle(new Point3d(19000, 500, 0), 200).ToNurbsCurve(),
            }, 0.001)[0];

            return new List<Case>
            {
                new Case { Name = "Far box", Brep = box, Solid = true },
                new Case { Name = "Sphere", Brep = sphere, Solid = true },
                new Case { Name = "Cylinder", Brep = cylinder, Solid = true },
                new Case { Name = "Hollow box", Brep = hollow, Solid = true },
                new Case { Name = "Curved surface", Brep = curved, Solid = false },
                new Case { Name = "Plate with hole", Brep = plate, Solid = false },
            };
        }

        /// <summary>Volume of a closed Brep or area of an open one, in m³ or m².</summary>
        private static double Volume(Brep brep) => brep.IsSolid ? brep.GetVolume() * 1e-9 : brep.GetArea() * 1e-6;

        private static void Same(Case expected, Brep actual, string what)
        {
            if (actual == null || !actual.IsValid) throw new InvalidOperationException($"Breps: {expected.Name}: {what} is {(actual == null ? "missing" : "invalid")}.");
            if (actual.IsSolid != expected.Solid) throw new InvalidOperationException($"Breps: {expected.Name}: {what} is {(actual.IsSolid ? "closed" : "open")}.");
            double a = Volume(expected.Brep), b = Volume(actual);
            if (Math.Abs(b / a - 1) > 1e-6) throw new InvalidOperationException($"Breps: {expected.Name}: {what} measures {b}, expected {a}.");
            if (expected.Solid && actual.SolidOrientation != BrepSolidOrientation.Outward)
                throw new InvalidOperationException($"Breps: {expected.Name}: {what} points {actual.SolidOrientation}.");
            BoundingBox p = expected.Brep.GetBoundingBox(true), q = actual.GetBoundingBox(true);
            if (p.Min.DistanceTo(q.Min) > 0.01 || p.Max.DistanceTo(q.Max) > 0.01)
                throw new InvalidOperationException($"Breps: {expected.Name}: {what} spans {q.Min} to {q.Max}, expected {p.Min} to {p.Max}.");
        }
    }
}
