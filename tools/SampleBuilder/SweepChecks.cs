using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Grasshopper.Kernel;
using Grasshopper.Kernel.Parameters;
using Grasshopper.Kernel.Types;
using IfcHopper.Core.IO;
using IfcHopper.Core.Model;
using Rhino;
using Rhino.Geometry;

namespace SampleBuilder
{
    /// <summary>
    /// The Sweep and Swept Disk components (step 6) in a millimetre document: solids of the IFC kinds, Breps of the exact volumes (or, along a
    /// B-spline, of the faceted solid's), Deconstruct Solid's new outputs, errors for values IFC refuses, and the solids written in IFC4X3, IFC4
    /// and IFC2X3 and read back with the same volumes.
    /// </summary>
    internal static class SweepChecks
    {
        private sealed class Case
        {
            public string Name;
            public IGH_Component Component;
            public Type Kind;
            public double Volume;
            public double BrepTolerance;
            public IGH_Param Brep;
            public BodyItem Solid;
        }

        public static void Run(Assembly plugin)
        {
            var rhinoDoc = Builder.RhinoDocument();
            rhinoDoc.ModelUnitSystem = UnitSystem.Millimeters;
            var profileGoo = plugin.GetType("IfcHopper.Types.ProfileGoo", throwOnError: true);
            object Goo(Profile p) => Activator.CreateInstance(profileGoo, p);

            var rectangle = new RectangleProfile(0.2, 0.1);
            var circle = new CircleProfile(0.1);
            var corner = new PolylineCurve(new[] { new Point3d(0, 0, 0), new Point3d(3000, 0, 0), new Point3d(3000, 2000, 0) });
            var quarter = new ArcCurve(new Arc(Plane.WorldXY, 2000, Math.PI / 2));
            var raised = new ArcCurve(new Arc(new Plane(new Point3d(0, 0, 500), Vector3d.ZAxis), 2000, Math.PI / 2));
            var spline = Curve.CreateInterpolatedCurve(new[] { new Point3d(0, 0, 0), new Point3d(1000, 500, 200), new Point3d(2000, 0, 400), new Point3d(3000, 800, 300) }, 3);
            var cylinder = new Cylinder(new Circle(Plane.WorldXY, 2000), 1000).ToRevSurface();
            var cases = new List<Case>();
            var canvas = new Canvas();
            using (canvas.Document)
            {
                IGH_Component Sweep(Profile profile, Curve directrix, Surface surface = null)
                {
                    var c = (IGH_Component)canvas.Ifc("Sweep", 0, cases.Count * 200);
                    Canvas.Set(c, "Profile", Goo(profile));
                    Canvas.Set(c, "Directrix", directrix);
                    if (surface != null) Canvas.Set(c, "Surface", new GH_Surface(surface));
                    return c;
                }
                IGH_Component Disk(Curve directrix, double radius, double? inner = null, double? fillet = null)
                {
                    var c = (IGH_Component)canvas.Ifc("Swept Disk", 0, cases.Count * 200);
                    Canvas.Set(c, "Directrix", directrix);
                    Canvas.Set(c, "Radius", radius);
                    if (inner.HasValue) Canvas.Set(c, "Inner Radius", inner.Value);
                    if (fillet.HasValue) Canvas.Set(c, "Fillet Radius", fillet.Value);
                    return c;
                }
                void Add(string name, IGH_Component c, Type kind, double volume, double brepTolerance) =>
                    cases.Add(new Case { Name = name, Component = c, Kind = kind, Volume = volume, BrepTolerance = brepTolerance });

                // Exact volumes: a profile symmetric about the directrix sweeps its area times the length (Pappus; a mitred corner loses
                // on its inside what it gains on its outside). Along the B-spline the Brep is compared with the faceted solid.
                Add("Mitred corner", Sweep(rectangle, corner), typeof(FixedReferenceSweptAreaSolid), 0.02 * 5, 1e-3);
                Add("Quarter circle", Sweep(circle, quarter), typeof(FixedReferenceSweptAreaSolid), Math.PI * 0.01 * Math.PI, 1e-3);
                Add("On a cylinder", Sweep(rectangle, raised, cylinder), typeof(SurfaceCurveSweptAreaSolid), 0.02 * Math.PI, 1e-3);
                Add("B-spline", Sweep(circle, spline), typeof(FixedReferenceSweptAreaSolid), double.NaN, 0.02);
                Add("Pipe", Disk(quarter, 50, 30), typeof(SweptDiskSolid), Math.PI * (0.0025 - 0.0009) * Math.PI, 1e-3);
                Add("Filleted bar", Disk(corner, 50, fillet: 500), typeof(SweptDiskSolidPolygonal), Math.PI * 0.0025 * (4 + Math.PI / 4), 1e-3);
                Add("Sharp bar", Disk(corner, 50), typeof(SweptDiskSolidPolygonal), Math.PI * 0.0025 * 5, 1e-3);
                foreach (var c in cases)
                {
                    c.Brep = canvas.Add(new Param_Brep(), 400, c.Component.Attributes.Pivot.Y);
                    canvas.Wire(c.Component, c.Brep, "Brep", "Brep");
                }
                var deconstructs = cases.Select(c =>
                {
                    var d = (IGH_Component)canvas.Ifc("Deconstruct Solid", 600, c.Component.Attributes.Pivot.Y);
                    canvas.Wire(c.Component, d, "Solid", "Solid");
                    return d;
                }).ToList();

                // Values IFC refuses.
                var alongReference = Sweep(rectangle, new LineCurve(new Point3d(0, 0, 0), new Point3d(0, 0, 1000)));
                var offSurface = Sweep(rectangle, quarter, new Cylinder(new Circle(Plane.WorldXY, 1000), 1000).ToRevSurface());
                var freeform = Sweep(rectangle, quarter, Rhino.Geometry.NurbsSurface.CreateFromCorners(new Point3d(0, 0, 0), new Point3d(1000, 0, 100), new Point3d(1000, 1000, 0), new Point3d(0, 1000, 300)));
                var filletedArc = Disk(quarter, 50, fillet: 500);
                var smallFillet = Disk(corner, 50, fillet: 20);
                var bigHole = Disk(quarter, 50, 60);

                canvas.Document.Enabled = true;
                canvas.Document.NewSolution(true, GH_SolutionMode.Silent);

                for (int i = 0; i < cases.Count; i++)
                {
                    var c = cases[i];
                    foreach (var component in new[] { c.Component, deconstructs[i] })
                    {
                        var messages = component.RuntimeMessages(GH_RuntimeMessageLevel.Error).Concat(component.RuntimeMessages(GH_RuntimeMessageLevel.Warning)).ToList();
                        if (messages.Count > 0) throw new InvalidOperationException($"Sweeps: {c.Name}: {component.Name}: {string.Join(" ", messages)}");
                    }
                    var solid = c.Solid = Single(c.Component);
                    if (solid.GetType() != c.Kind) throw new InvalidOperationException($"Sweeps: {c.Name} gave {solid.GetType().Name}, expected {c.Kind.Name}.");
                    var faceted = solid.ToMesh().SignedVolume();
                    var brep = c.Brep.VolatileData.AllData(true).Select(g => ((GH_Brep)g).Value).SingleOrDefault();
                    if (brep == null || !brep.IsSolid) throw new InvalidOperationException($"Sweeps: {c.Name} gave no closed Brep.");
                    var volume = brep.GetVolume() * 1e-9;
                    var exact = double.IsNaN(c.Volume) ? faceted : c.Volume;
                    Console.WriteLine($"Sweeps: {c.Name}: Brep {volume:G6} m³, faceted {faceted:G6} m³, exact {c.Volume:G6} m³.");
                    if (Math.Abs(volume / exact - 1) > c.BrepTolerance)
                        throw new InvalidOperationException($"Sweeps: the Brep of {c.Name} has volume {volume} m³, expected {exact}.");
                    // The faceting within 3 % of the exact volume: a 24-gon has 1.1 % less area than its circle, and chords shorten arcs.
                    if (!double.IsNaN(c.Volume) && Math.Abs(faceted / c.Volume - 1) > 0.03)
                        throw new InvalidOperationException($"Sweeps: {c.Name} is faceted to {faceted} m³, expected {c.Volume}.");
                    var mesh = solid.ToMesh();
                    var meshBox = new BoundingBox(mesh.Vertices.Select(v => new Point3d(v[0] * 1000, v[1] * 1000, v[2] * 1000)));
                    var brepBox = brep.GetBoundingBox(true);
                    if (meshBox.Min.DistanceTo(brepBox.Min) > 20 || meshBox.Max.DistanceTo(brepBox.Max) > 20)
                        throw new InvalidOperationException($"Sweeps: the Brep of {c.Name} spans {brepBox.Min} – {brepBox.Max}, its mesh {meshBox.Min} – {meshBox.Max}.");
                }

                // Deconstruct Solid.
                string Text(int i, string output) => (Canvas.Output(deconstructs[i], output).VolatileData.AllData(true).SingleOrDefault() as GH_String)?.Value;
                T Value<T>(int i, string output) => Canvas.Output(deconstructs[i], output).VolatileData.AllData(true).Select(g => (T)g.ScriptVariable()).SingleOrDefault();
                bool Empty(int i, string output) => !Canvas.Output(deconstructs[i], output).VolatileData.AllData(true).Any();
                var kinds = new[] { "IfcFixedReferenceSweptAreaSolid", "IfcFixedReferenceSweptAreaSolid", "IfcSurfaceCurveSweptAreaSolid", "IfcFixedReferenceSweptAreaSolid",
                    "IfcSweptDiskSolid", "IfcSweptDiskSolidPolygonal", "IfcSweptDiskSolidPolygonal" };
                for (int i = 0; i < cases.Count; i++)
                {
                    if (Text(i, "Kind") != kinds[i]) throw new InvalidOperationException($"Sweeps: Deconstruct Solid gave kind {Text(i, "Kind")} for {cases[i].Name}, expected {kinds[i]}.");
                    var directrix = Value<Curve>(i, "Directrix");
                    var source = Canvas.Input(cases[i].Component, "Directrix").VolatileData.AllData(true).Select(g => (Curve)g.ScriptVariable()).Single();
                    if (directrix == null || Math.Abs(directrix.GetLength() - source.GetLength()) > 1e-3 || directrix.PointAtStart.DistanceTo(source.PointAtStart) > 1e-6
                        || directrix.PointAtEnd.DistanceTo(source.PointAtEnd) > 1e-6)
                        throw new InvalidOperationException($"Sweeps: Deconstruct Solid gave a directrix of {directrix?.GetLength()} mm for {cases[i].Name}, expected {source.GetLength()} mm.");
                }
                var position = Value<Plane>(0, "Position");
                if (position.Origin.DistanceTo(Point3d.Origin) > 1e-9 || (position.XAxis - Vector3d.ZAxis).Length > 1e-9 || (position.YAxis + Vector3d.YAxis).Length > 1e-9)
                    throw new InvalidOperationException($"Sweeps: Deconstruct Solid placed the profile of the mitred corner at {position}.");
                if ((Value<Vector3d>(0, "Reference") - Vector3d.ZAxis).Length > 1e-12 || !Empty(0, "Surface") || !Empty(0, "Radius"))
                    throw new InvalidOperationException("Sweeps: Deconstruct Solid must give the reference Z, and no surface or radius, for the mitred corner.");
                var surface = Value<Brep>(2, "Surface") ?? (Canvas.Output(deconstructs[2], "Surface").VolatileData.AllData(true).SingleOrDefault() as GH_Surface)?.Value;
                if (surface == null || !surface.Faces[0].TryGetCylinder(out var readCylinder, 1e-3) || Math.Abs(readCylinder.Radius - 2000) > 1e-3 || !Empty(2, "Reference"))
                    throw new InvalidOperationException("Sweeps: Deconstruct Solid must give the cylinder of radius 2000 mm, and no reference, for the sweep on a cylinder.");
                var onCylinder = Value<Plane>(2, "Position");
                if (onCylinder.Origin.DistanceTo(new Point3d(2000, 0, 500)) > 1e-6 || (onCylinder.XAxis - Vector3d.XAxis).Length > 1e-9)
                    throw new InvalidOperationException($"Sweeps: Deconstruct Solid placed the profile on the cylinder at {onCylinder}, expected X outwards at (2000, 0, 500).");
                if (Value<double>(4, "Radius") != 50 || Value<double>(4, "Inner Radius") != 30 || !Empty(4, "Fillet Radius")
                    || Value<double>(5, "Radius") != 50 || !Empty(5, "Inner Radius") || Value<double>(5, "Fillet Radius") != 500 || !Empty(6, "Fillet Radius"))
                    throw new InvalidOperationException("Sweeps: Deconstruct Solid gave the wrong radii of the swept disks.");

                Expect(alongReference, "parallel");
                Expect(offSurface, "surface");
                Expect(freeform, "plane, cylinder, sphere or torus");
                Expect(filletedArc, "polyline");
                Expect(smallFillet, "radius");
                Expect(bigHole, "radius");
            }

            // Write in the three schemas and read back.
            var model = IfcHopperModel.CreateDefault();
            var storey = ((Building)model.Project.Sites[0].Facilities[0]).Storeys[0];
            foreach (var c in cases)
            {
                var element = new Element(c.Name, "IfcBuildingElementProxy");
                element.ReplaceBody(new[] { c.Solid });
                storey.Elements.Add(element);
            }
            var folder = Path.Combine(Path.GetTempPath(), "IfcHopper.SweepChecks", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            try
            {
                var keep = Environment.GetEnvironmentVariable("IFCHOPPER_SWEEP_OUTPUT");
                foreach (var schema in new[] { IfcSchema.Ifc4x3, IfcSchema.Ifc4, IfcSchema.Ifc2x3 })
                {
                    var path = Path.Combine(folder, $"sweeps-{schema.ToString().ToLowerInvariant()}.ifc");
                    var warnings = IfcBackend.Writer.Write(model, path, schema);
                    Console.WriteLine($"Sweeps: {schema}: {warnings.Count} warnings{(warnings.Count > 0 ? ": " + string.Join(" | ", warnings) : "")}");
                    if (schema != IfcSchema.Ifc2x3 && warnings.Count > 0) throw new InvalidOperationException($"Sweeps: {schema} must write without warnings: {string.Join(" ", warnings)}");
                    if (!string.IsNullOrEmpty(keep))
                    {
                        Directory.CreateDirectory(keep);
                        File.Copy(path, Path.Combine(keep, Path.GetFileName(path)), true);
                    }
                    var text = File.ReadAllText(path);
                    var expected = schema == IfcSchema.Ifc2x3
                        ? new[] { "IFCSURFACECURVESWEPTAREASOLID(", "IFCSWEPTDISKSOLID(" }
                        : new[] { "IFCFIXEDREFERENCESWEPTAREASOLID(", "IFCSURFACECURVESWEPTAREASOLID(", "IFCCYLINDRICALSURFACE(", "IFCSWEPTDISKSOLID(", "IFCSWEPTDISKSOLIDPOLYGONAL(", "'AdvancedSweptSolid'" };
                    foreach (var entity in expected)
                        if (!text.Contains(entity)) throw new InvalidOperationException($"Sweeps: the {schema} file has no {entity}.");

                    var read = IfcBackend.Reader.Read(path);
                    var readElements = ((Building)read.Project.Sites[0].Facilities[0]).Storeys[0].Elements.ToList();
                    foreach (var c in cases)
                    {
                        var element = readElements.Single(e => e.Name == c.Name);
                        if (element.SkippedGeometry.Count > 0) throw new InvalidOperationException($"Sweeps: {schema}: {c.Name}: reading skipped {string.Join(", ", element.SkippedGeometry)}.");
                        var item = element.Body.Single();
                        if (schema != IfcSchema.Ifc2x3 && item.GetType() != c.Kind)
                            throw new InvalidOperationException($"Sweeps: {schema}: {c.Name} read back as {item.GetType().Name}, expected {c.Kind.Name}.");
                        var written = c.Solid.ToMesh().SignedVolume();
                        var back = item.ToMesh().SignedVolume();
                        Console.WriteLine($"Sweeps: {schema}: {c.Name}: read as {item.GetType().Name}, {back:G6} m³ (written {written:G6}).");
                        if (Math.Abs(back / written - 1) > (schema == IfcSchema.Ifc2x3 ? 0.02 : 1e-6))
                            throw new InvalidOperationException($"Sweeps: {schema}: {c.Name} read back with volume {back} m³, written {written} m³.");
                    }
                }
            }
            finally
            {
                Directory.Delete(folder, true);
            }
            Console.WriteLine($"Sweep checks passed ({cases.Count} sweeps, 6 refusals, 3 schemas).");
        }

        private static void Expect(IGH_Component component, string text)
        {
            var errors = component.RuntimeMessages(GH_RuntimeMessageLevel.Error);
            if (!errors.Any(m => m.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0) || Canvas.Output(component, "Solid").VolatileData.AllData(true).Any())
                throw new InvalidOperationException($"Sweeps: {component.Name} must refuse with an error about '{text}'; it gave: {string.Join(" ", errors)}");
        }

        private static BodyItem Single(IGH_Component component)
        {
            var data = component.Params.Output[0].VolatileData.AllData(true).ToList();
            if (data.Count != 1) throw new InvalidOperationException($"Sweeps: {component.Name} gave {data.Count} values: " +
                string.Join(" ", component.RuntimeMessages(GH_RuntimeMessageLevel.Error)));
            return (BodyItem)data[0].ScriptVariable();
        }
    }
}
