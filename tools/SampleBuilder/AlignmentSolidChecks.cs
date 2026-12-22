using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Grasshopper.Kernel;
using Grasshopper.Kernel.Parameters;
using Grasshopper.Kernel.Types;
using IfcHopper.Core.Geometry;
using IfcHopper.Core.IO;
using IfcHopper.Core.Model;
using Rhino;
using Rhino.Geometry;

namespace SampleBuilder
{
    /// <summary>
    /// The Sectioned Solid and Alignment Sweep components (step 7) in a millimetre document: solids of the IFC kinds along a straight alignment
    /// and along a curved one with gradient and cant, Breps of the exact volumes (or of the faceted solid's), Deconstruct Solid's new outputs,
    /// errors for values IFC refuses, and the solids written in IFC4X3 as their entities and in IFC4 faceted, and read back.
    /// </summary>
    internal static class AlignmentSolidChecks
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
            var alignmentGoo = plugin.GetType("IfcHopper.Types.AlignmentGoo", throwOnError: true);
            object Goo(Profile p) => Activator.CreateInstance(profileGoo, p);
            object AlignmentGoo(Alignment a) => Activator.CreateInstance(alignmentGoo, a);

            // A level line of 100 m; a line and a left-turning arc of radius 200 m, rising at 2 %, with 0.15 m of cant on the arc.
            var straight = new Alignment("Straight", HorizontalLayout.Create(0, 0, 0, new[] { ("LINE", 100.0, 0.0, 0.0) }),
                VerticalLayout.Create(0, 10, new[] { ("CONSTANTGRADIENT", 100.0, 0.0, 0.0) }));
            var curved = new Alignment("Curved",
                HorizontalLayout.Create(0, 0, 0, new[] { ("LINE", 100.0, 0.0, 0.0), ("CIRCULARARC", 100, 200, 200) }),
                VerticalLayout.Create(0, 10, new[] { ("CONSTANTGRADIENT", 200.0, 0.02, 0.02) }),
                CantLayout.Create(0, 1.5, new[] { ("CONSTANTCANT", 80.0, 0.0, 0.0, 0.0, 0.0), ("LINEARTRANSITION", 20, 0, 0, 0, 0.15), ("CONSTANTCANT", 100, 0, 0, 0.15, 0.15) }));
            RectangleProfile Rectangle(double x, double y, double offsetX = 0) =>
                new RectangleProfile(x, y, new Affine(new[] { offsetX, 0, 0 }, new[] { 1.0, 0, 0 }, new[] { 0, 1.0, 0 }, new[] { 0, 0, 1.0 }));

            var cases = new List<Case>();
            var canvas = new Canvas();
            using (canvas.Document)
            {
                // The alignment param holds no internalised values: a generic param holding the goo feeds it.
                IGH_Param Source(Alignment alignment)
                {
                    var source = new Param_GenericObject();
                    source.SetPersistentData(AlignmentGoo(alignment));
                    return canvas.Add(source, -300, cases.Count * 200);
                }
                IGH_Component Sectioned(Alignment alignment, Profile[] profiles, double[] distances, double[] lateral = null, double[] vertical = null, bool cant = false, bool verticalSections = false)
                {
                    var c = (IGH_Component)canvas.Ifc("Sectioned Solid", 0, cases.Count * 200);
                    canvas.Wire(Source(alignment), c, "Alignment");
                    Canvas.Set(c, "Profiles", profiles.Select(Goo).ToArray());
                    Canvas.Set(c, "Distances", distances.Cast<object>().ToArray());
                    if (lateral != null) Canvas.Set(c, "Lateral", lateral.Cast<object>().ToArray());
                    if (vertical != null) Canvas.Set(c, "Vertical", vertical.Cast<object>().ToArray());
                    Canvas.Set(c, "Follow Cant", cant);
                    Canvas.Set(c, "Vertical Sections", verticalSections);
                    return c;
                }
                IGH_Component Sweep(Alignment alignment, Profile profile, double? start = null, double? end = null, bool cant = false)
                {
                    var c = (IGH_Component)canvas.Ifc("Alignment Sweep", 0, cases.Count * 200);
                    canvas.Wire(Source(alignment), c, "Alignment");
                    Canvas.Set(c, "Profile", Goo(profile));
                    if (start.HasValue) Canvas.Set(c, "Start", start.Value);
                    if (end.HasValue) Canvas.Set(c, "End", end.Value);
                    Canvas.Set(c, "Follow Cant", cant);
                    return c;
                }
                void Add(string name, IGH_Component c, Type kind, double volume, double brepTolerance) =>
                    cases.Add(new Case { Name = name, Component = c, Kind = kind, Volume = volume, BrepTolerance = brepTolerance });

                // On the straight line the sections are ruled exactly: a rectangle growing from 2 × 0.5 to 3 × 0.5 m over 80 m holds 100 m³.
                // On the curved line the Brep is compared with the faceted solid.
                Add("Straight sections", Sectioned(straight, new Profile[] { Rectangle(2, 0.5), Rectangle(3, 0.5) }, new[] { 10000.0, 90000 }),
                    typeof(SectionedSolidHorizontal), 100, 1e-3);
                Add("Curved sections", Sectioned(curved, new Profile[] { Rectangle(2, 0.5, 1), Rectangle(3, 0.5, 1), Rectangle(2, 1, 1) }, new[] { 20000.0, 120000, 190000 },
                    new[] { 500.0, 0, -1000 }, new[] { 1000.0, 0, 0 }, cant: true), typeof(SectionedSolidHorizontal), double.NaN, 0.01);
                Add("Straight sweep", Sweep(straight, Rectangle(2, 0.5)), typeof(AlignmentSweptAreaSolid), 100, 1e-3);
                Add("Curved sweep", Sweep(curved, new CircleProfile(0.3), 30000, 170000, cant: true), typeof(AlignmentSweptAreaSolid), double.NaN, 0.02);
                Add("Curved vertical sections", Sectioned(curved, new Profile[] { Rectangle(2, 0.5, 1), Rectangle(3, 0.5, 1), Rectangle(2, 1, 1) }, new[] { 20000.0, 120000, 190000 },
                    new[] { 500.0, 0, -1000 }, new[] { 1000.0, 0, 0 }, cant: true, verticalSections: true), typeof(SectionedSolidHorizontal), double.NaN, 0.01);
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
                var oneSection = Sectioned(straight, new Profile[] { Rectangle(2, 0.5) }, new[] { 10000.0 });
                var backwards = Sectioned(straight, new Profile[] { Rectangle(2, 0.5), Rectangle(3, 0.5) }, new[] { 90000.0, 10000 });
                var mixed = Sectioned(straight, new Profile[] { Rectangle(2, 0.5), new CircleProfile(0.3) }, new[] { 10000.0, 90000 });
                var counts = Sectioned(straight, new Profile[] { Rectangle(2, 0.5), Rectangle(3, 0.5) }, new[] { 10000.0, 50000, 90000 });
                var beyond = Sweep(straight, Rectangle(2, 0.5), 10000, 120000);
                var reversed = Sweep(straight, Rectangle(2, 0.5), 60000, 40000);
                var level = Sweep(new Alignment("Plan", HorizontalLayout.Create(0, 0, 0, new[] { ("LINE", 100.0, 0.0, 0.0) })), Rectangle(2, 0.5));

                canvas.Document.Enabled = true;
                canvas.Document.NewSolution(true, GH_SolutionMode.Silent);

                for (int i = 0; i < cases.Count; i++)
                {
                    var c = cases[i];
                    foreach (var component in new[] { c.Component, deconstructs[i] })
                    {
                        var messages = component.RuntimeMessages(GH_RuntimeMessageLevel.Error).Concat(component.RuntimeMessages(GH_RuntimeMessageLevel.Warning)).ToList();
                        if (messages.Count > 0) throw new InvalidOperationException($"Alignment solids: {c.Name}: {component.Name}: {string.Join(" ", messages)}");
                    }
                    var solid = c.Solid = Single(c.Component);
                    if (solid.GetType() != c.Kind) throw new InvalidOperationException($"Alignment solids: {c.Name} gave {solid.GetType().Name}, expected {c.Kind.Name}.");
                    var faceted = solid.ToMesh().SignedVolume();
                    var brep = c.Brep.VolatileData.AllData(true).Select(g => ((GH_Brep)g).Value).SingleOrDefault();
                    if (brep == null || !brep.IsSolid) throw new InvalidOperationException($"Alignment solids: {c.Name} gave no closed Brep.");
                    var volume = brep.GetVolume() * 1e-9;
                    var exact = double.IsNaN(c.Volume) ? faceted : c.Volume;
                    Console.WriteLine($"Alignment solids: {c.Name}: Brep {volume:G6} m³, faceted {faceted:G6} m³, exact {c.Volume:G6} m³, {brep.Faces.Count} faces.");
                    if (Math.Abs(volume / exact - 1) > c.BrepTolerance)
                        throw new InvalidOperationException($"Alignment solids: the Brep of {c.Name} has volume {volume} m³, expected {exact}.");
                    if (!double.IsNaN(c.Volume) && Math.Abs(faceted / c.Volume - 1) > 1e-6)
                        throw new InvalidOperationException($"Alignment solids: {c.Name} is faceted to {faceted} m³, expected {c.Volume}.");
                    var mesh = solid.ToMesh();
                    var meshBox = new BoundingBox(mesh.Vertices.Select(v => new Point3d(v[0] * 1000, v[1] * 1000, v[2] * 1000)));
                    var brepBox = brep.GetBoundingBox(true);
                    if (meshBox.Min.DistanceTo(brepBox.Min) > 20 || meshBox.Max.DistanceTo(brepBox.Max) > 20)
                        throw new InvalidOperationException($"Alignment solids: the Brep of {c.Name} spans {brepBox.Min} – {brepBox.Max}, its mesh {meshBox.Min} – {meshBox.Max}.");
                }

                // Deconstruct Solid.
                List<object> Values(int i, string output) => Canvas.Output(deconstructs[i], output).VolatileData.AllData(true).Select(g => g.ScriptVariable()).ToList();
                var kinds = new[] { "IfcSectionedSolidHorizontal", "IfcSectionedSolidHorizontal", "IfcDirectrixDerivedReferenceSweptAreaSolid", "IfcDirectrixDerivedReferenceSweptAreaSolid",
                    "IfcSectionedSolidHorizontal" };
                var distances = new[] { new[] { 10000.0, 90000 }, new[] { 20000.0, 120000, 190000 }, new[] { 0.0, 100000 }, new[] { 30000.0, 170000 }, new[] { 20000.0, 120000, 190000 } };
                var cants = new[] { false, true, false, true, true };
                var names = new[] { "Straight", "Curved", "Straight", "Curved", "Curved" };
                for (int i = 0; i < cases.Count; i++)
                {
                    var kind = Values(i, "Kind").Cast<string>().SingleOrDefault();
                    var read = Values(i, "Distances").Cast<double>().ToList();
                    var alignment = Values(i, "Alignment").Cast<Alignment>().SingleOrDefault();
                    var cant = Values(i, "Follows Cant").Cast<bool>().SingleOrDefault();
                    var verticalSections = Values(i, "Vertical Sections").Cast<bool>().SingleOrDefault();
                    if (kind != kinds[i] || !read.SequenceEqual(distances[i], new Close()) || alignment?.Name != names[i] || cant != cants[i] || verticalSections != (i == 4))
                        throw new InvalidOperationException($"Alignment solids: Deconstruct Solid gave {kind}, distances {string.Join(", ", read)}, alignment {alignment?.Name}, " +
                            $"follows cant {cant} and vertical sections {verticalSections} for {cases[i].Name}.");
                }
                var lateral = Values(1, "Lateral").Cast<double>().ToList();
                var vertical = Values(1, "Vertical").Cast<double>().ToList();
                if (Values(1, "Profiles").Count != 3 || !lateral.SequenceEqual(new[] { 500.0, 0, -1000 }, new Close()) || !vertical.SequenceEqual(new[] { 1000.0, 0, 0 }, new Close())
                    || Values(1, "Profile").Count != 0 || Values(3, "Profile").Count != 1 || Values(3, "Profiles").Count != 0 || !Values(1, "Capped").Cast<bool>().Single())
                    throw new InvalidOperationException("Alignment solids: Deconstruct Solid gave the wrong profiles or offsets of the curved sections.");

                Expect(oneSection, "at least two");
                Expect(backwards, "increasing");
                Expect(mixed, "one type");
                Expect(counts, "one distance per profile");
                Expect(beyond, "on the line");
                Expect(reversed, "after its start");
                Expect(level, "vertical layout");
            }

            // Write in IFC4X3 as the entities, and in IFC4 faceted, and read back.
            var model = IfcHopperModel.CreateDefault();
            model.Project.Alignments.Add(straight);
            model.Project.Alignments.Add(curved);
            var storey = ((Building)model.Project.Sites[0].Facilities[0]).Storeys[0];
            foreach (var c in cases)
            {
                var element = new Element(c.Name, "IfcBuildingElementProxy");
                element.ReplaceBody(new[] { c.Solid });
                storey.Elements.Add(element);
            }
            var folder = Path.Combine(Path.GetTempPath(), "IfcHopper.AlignmentSolidChecks", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            try
            {
                var keep = Environment.GetEnvironmentVariable("IFCHOPPER_ALIGNMENT_SOLID_OUTPUT");
                foreach (var schema in new[] { IfcSchema.Ifc4x3, IfcSchema.Ifc4 })
                {
                    var path = Path.Combine(folder, $"alignment-solids-{schema.ToString().ToLowerInvariant()}.ifc");
                    var warnings = IfcBackend.Writer.Write(model, path, schema);
                    Console.WriteLine($"Alignment solids: {schema}: {warnings.Count} warnings{(warnings.Count > 0 ? ": " + string.Join(" | ", warnings.Distinct()) : "")}");
                    if (schema == IfcSchema.Ifc4x3 && warnings.Count > 0) throw new InvalidOperationException($"Alignment solids: IFC4X3 must write without warnings: {string.Join(" ", warnings)}");
                    if (schema == IfcSchema.Ifc4 && !warnings.Any(w => w.Contains("faceted")))
                        throw new InvalidOperationException("Alignment solids: IFC4 must warn that the solids are written faceted.");
                    if (!string.IsNullOrEmpty(keep))
                    {
                        Directory.CreateDirectory(keep);
                        File.Copy(path, Path.Combine(keep, Path.GetFileName(path)), true);
                    }
                    var text = File.ReadAllText(path);
                    if (schema == IfcSchema.Ifc4x3)
                        foreach (var entity in new[] { "IFCSECTIONEDSOLIDHORIZONTAL(", "IFCDIRECTRIXDERIVEDREFERENCESWEPTAREASOLID(", "IFCSEGMENTEDREFERENCECURVE(", "'AdvancedSweptSolid'" })
                            if (!text.Contains(entity)) throw new InvalidOperationException($"Alignment solids: the IFC4X3 file has no {entity}.");

                    var read = IfcBackend.Reader.Read(path);
                    var readElements = ((Building)read.Project.Sites[0].Facilities[0]).Storeys[0].Elements.ToList();
                    foreach (var c in cases)
                    {
                        var element = readElements.Single(e => e.Name == c.Name);
                        if (element.SkippedGeometry.Count > 0)
                            throw new InvalidOperationException($"Alignment solids: {schema}: {c.Name}: reading skipped {string.Join(", ", element.SkippedGeometry)}.");
                        var item = element.Body.Single();
                        var expected = schema == IfcSchema.Ifc4x3 ? c.Kind : typeof(MeshGeometry);
                        if (item.GetType() != expected)
                            throw new InvalidOperationException($"Alignment solids: {schema}: {c.Name} read back as {item.GetType().Name}, expected {expected.Name}.");
                        if (item is AlignmentSolid along && along.VerticalSections != ((AlignmentSolid)c.Solid).VerticalSections)
                            throw new InvalidOperationException($"Alignment solids: {schema}: {c.Name} read back with vertical sections {along.VerticalSections}.");
                        var written = c.Solid.ToMesh().SignedVolume();
                        var back = item.ToMesh().SignedVolume();
                        Console.WriteLine($"Alignment solids: {schema}: {c.Name}: read as {item.GetType().Name}, {back:G6} m³ (written {written:G6}).");
                        if (Math.Abs(back / written - 1) > 1e-6)
                            throw new InvalidOperationException($"Alignment solids: {schema}: {c.Name} read back with volume {back} m³, written {written} m³.");
                    }
                }
            }
            finally
            {
                Directory.Delete(folder, true);
            }
            Console.WriteLine($"Alignment solid checks passed ({cases.Count} solids, 7 refusals, 2 schemas).");
        }

        private sealed class Close : IEqualityComparer<double>
        {
            public bool Equals(double a, double b) => Math.Abs(a - b) < 1e-6;
            public int GetHashCode(double value) => 0;
        }

        private static void Expect(IGH_Component component, string text)
        {
            var errors = component.RuntimeMessages(GH_RuntimeMessageLevel.Error);
            if (!errors.Any(m => m.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0) || Canvas.Output(component, "Solid").VolatileData.AllData(true).Any())
                throw new InvalidOperationException($"Alignment solids: {component.Name} must refuse with an error about '{text}'; it gave: {string.Join(" ", errors)}");
        }

        private static BodyItem Single(IGH_Component component)
        {
            var data = component.Params.Output[0].VolatileData.AllData(true).ToList();
            if (data.Count != 1) throw new InvalidOperationException($"Alignment solids: {component.Name} gave {data.Count} values: " +
                string.Join(" ", component.RuntimeMessages(GH_RuntimeMessageLevel.Error)));
            return (BodyItem)data[0].ScriptVariable();
        }
    }
}
