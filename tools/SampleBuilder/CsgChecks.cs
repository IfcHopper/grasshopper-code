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
    /// The CSG components (step 8) in a millimetre document: Block, Pyramid, Cone, Cylinder and Sphere, Solid Boolean (union, difference,
    /// intersection), Half Space (plain, boxed, polygonal bounded) and Clip. Checks the solids' kinds, Breps of the exact volumes, faceting
    /// with Rhino's mesh booleans, Deconstruct Solid's new outputs, refusals, and the solids written in IFC4X3, IFC4 and IFC2X3 and read back
    /// with the same kinds and volumes.
    /// </summary>
    internal static class CsgChecks
    {
        private sealed class Case
        {
            public string Name;
            public IGH_Component Component;
            public Type Kind;
            public double Volume;
            public double FacetTolerance;
            public IGH_Param Brep;
            public IGH_Component Deconstruct;
            public BodyItem Solid;
        }

        public static void Run(Assembly plugin)
        {
            var rhinoDoc = Builder.RhinoDocument();
            rhinoDoc.ModelUnitSystem = UnitSystem.Millimeters;
            var cases = new List<Case>();
            var canvas = new Canvas();
            var sphere = 4 / 3.0 * Math.PI;
            using (canvas.Document)
            {
                float Y() => cases.Count * 200;
                IGH_Component Primitive(string name, Plane position, params (string Input, object Value)[] values)
                {
                    var c = (IGH_Component)canvas.Ifc(name, 0, Y());
                    Canvas.Set(c, "Position", position);
                    foreach (var (input, value) in values) Canvas.Set(c, input, value);
                    return c;
                }
                IGH_Component Boolean(IGH_Component a, IGH_Component b, int operation)
                {
                    var c = (IGH_Component)canvas.Ifc("Solid Boolean", 300, Y());
                    canvas.Wire(a, c, "A", "Solid");
                    canvas.Wire(b, c, "B", "Solid");
                    Canvas.Set(c, "Operation", operation);
                    return c;
                }
                IGH_Component HalfSpace(Plane plane, bool flip, Curve boundary = null, Box? box = null)
                {
                    var h = (IGH_Component)canvas.Ifc("Half Space", 0, Y() + 100);
                    Canvas.Set(h, "Plane", plane);
                    Canvas.Set(h, "Flip", flip);
                    if (boundary != null) Canvas.Set(h, "Boundary", boundary);
                    if (box.HasValue) Canvas.Set(h, "Box", new GH_Box(box.Value));
                    return h;
                }
                IGH_Component Clip(IGH_Component solid, IGH_Component halfSpace)
                {
                    var c = (IGH_Component)canvas.Ifc("Clip", 300, Y());
                    canvas.Wire(solid, c, "Solid", "Solid");
                    canvas.Wire(halfSpace, c, "Half Spaces", "Half Space");
                    return c;
                }
                void Add(string name, IGH_Component c, Type kind, double volume, double facetTolerance) =>
                    cases.Add(new Case { Name = name, Component = c, Kind = kind, Volume = volume, FacetTolerance = facetTolerance });

                var cube = Primitive("Block", Plane.WorldXY, ("X", new Interval(0, 2000)), ("Y", new Interval(0, 2000)), ("Z", new Interval(0, 2000)));
                var unit = Primitive("Block", Plane.WorldXY, ("X", new Interval(0, 1000)), ("Y", new Interval(0, 1000)), ("Z", new Interval(0, 1000)));
                var ball = Primitive("Sphere", new Plane(new Point3d(2000, 2000, 2000), Vector3d.ZAxis), ("Radius", 1000));
                var cornerBall = Primitive("Sphere", Plane.WorldXY, ("Radius", 1000));
                var slab = Primitive("Block", Plane.WorldXY, ("X", new Interval(0, 2000)), ("Y", new Interval(0, 2000)), ("Z", new Interval(0, 1000)));
                var hole = Primitive("Cylinder", new Plane(new Point3d(1000, 1000, 0), Vector3d.ZAxis), ("Height", 1000), ("Radius", 500));
                var turned = new Plane(new Point3d(5000, 0, 0), Vector3d.YAxis, -Vector3d.XAxis);

                // Exact volumes in m³; faceting within 3 % (a 24-gon has 1.1 % less area than its circle; a faceted sphere 2.8 % less volume).
                Add("Block", Primitive("Block", turned, ("X", new Interval(0, 1000)), ("Y", new Interval(0, 2000)), ("Z", new Interval(0, 3000))), typeof(Block), 6, 1e-9);
                Add("Pyramid", Primitive("Pyramid", Plane.WorldXY, ("X", new Interval(0, 1000)), ("Y", new Interval(0, 2000)), ("Height", 3000)), typeof(RectangularPyramid), 2, 1e-9);
                Add("Cone", Primitive("Cone", Plane.WorldXY, ("Height", 3000), ("Bottom Radius", 1000)), typeof(RightCircularCone), Math.PI, 0.03);
                Add("Cylinder", Primitive("Cylinder", turned, ("Height", 2000), ("Radius", 500)), typeof(RightCircularCylinder), Math.PI * 0.5, 0.03);
                Add("Sphere", Primitive("Sphere", Plane.WorldXY, ("Radius", 1000)), typeof(CsgSphere), sphere, 0.03);
                Add("Union", Boolean(cube, ball, 0), typeof(BooleanResult), 8 + sphere * 7 / 8, 0.03);
                Add("Difference", Boolean(slab, hole, 1), typeof(CutBody), 4 - Math.PI * 0.25, 0.03);
                Add("Intersection", Boolean(cube, cornerBall, 2), typeof(BooleanResult), sphere / 8, 0.04);
                Add("Clip", Clip(unit, HalfSpace(new Plane(new Point3d(0, 0, 250), Vector3d.ZAxis), false)), typeof(ClippedSolid), 0.25, 1e-9);
                Add("Clip boxed", Clip(unit, HalfSpace(new Plane(new Point3d(0, 0, 250), Vector3d.ZAxis), true, box: new Box(new BoundingBox(-500, -500, -500, 1500, 1500, 1500)))),
                    typeof(ClippedSolid), 0.75, 1e-9);
                var square = new PolylineCurve(new[] { new Point3d(100, 100, 0), new Point3d(600, 100, 0), new Point3d(600, 600, 0), new Point3d(100, 600, 0), new Point3d(100, 100, 0) });
                Add("Clip polygonal", Clip(unit, HalfSpace(new Plane(new Point3d(0, 0, 250), Vector3d.ZAxis), true, square)), typeof(ClippedSolid), 1 - 0.0625, 1e-6);
                // A notch at the corner: the prism shares two faces with the block, where Rhino's Brep booleans fail and the faceted solid is used.
                var corner = new PolylineCurve(new[] { new Point3d(0, 0, 0), new Point3d(500, 0, 0), new Point3d(500, 500, 0), new Point3d(0, 500, 0), new Point3d(0, 0, 0) });
                Add("Clip at a corner", Clip(unit, HalfSpace(new Plane(new Point3d(0, 0, 250), Vector3d.ZAxis), true, corner)), typeof(ClippedSolid), 1 - 0.0625, 1e-6);
                // A boundary of a line and a half circle of radius 0.3 m, kept exact: a D-shaped pocket 0.25 m deep.
                var d = new PolyCurve();
                d.Append(new Line(new Point3d(200, 300, 0), new Point3d(800, 300, 0)));
                d.Append(new Arc(new Point3d(800, 300, 0), new Point3d(500, 600, 0), new Point3d(200, 300, 0)));
                Add("Clip arc", Clip(unit, HalfSpace(new Plane(new Point3d(0, 0, 250), Vector3d.ZAxis), true, d)), typeof(ClippedSolid), 1 - Math.PI * 0.09 / 2 * 0.25, 0.03);
                foreach (var c in cases)
                {
                    c.Brep = canvas.Add(new Param_Brep(), 600, c.Component.Attributes.Pivot.Y);
                    canvas.Wire(c.Component, c.Brep, "Brep", "Brep");
                    c.Deconstruct = (IGH_Component)canvas.Ifc("Deconstruct Solid", 800, c.Component.Attributes.Pivot.Y);
                    canvas.Wire(c.Component, c.Deconstruct, "Solid", "Solid");
                }

                // Values IFC refuses, and inputs that do not fit.
                var flat = Primitive("Block", Plane.WorldXY, ("X", new Interval(0, 1000)), ("Y", new Interval(0, 0)), ("Z", new Interval(0, 1000)));
                var noRadius = Primitive("Sphere", Plane.WorldXY, ("Radius", -1));
                var both = HalfSpace(Plane.WorldXY, false, square, new Box(new BoundingBox(0, 0, 0, 1, 1, 1)));
                var squareToPlane = HalfSpace(new Plane(Point3d.Origin, Vector3d.XAxis), false, square);
                var badOperation = Boolean(cube, ball, 5);
                var defaults = new[] { "Block", "Pyramid", "Cone", "Cylinder", "Sphere" }.ToDictionary(n => n, n => (IGH_Component)canvas.Ifc(n, 1200, 200 * Array.IndexOf(new[] { "Block", "Pyramid", "Cone", "Cylinder", "Sphere" }, n)));

                canvas.Document.Enabled = true;
                canvas.Document.NewSolution(true, GH_SolutionMode.Silent);

                foreach (var c in cases)
                {
                    foreach (var component in new[] { c.Component, c.Deconstruct })
                    {
                        var messages = component.RuntimeMessages(GH_RuntimeMessageLevel.Error).Concat(component.RuntimeMessages(GH_RuntimeMessageLevel.Warning))
                            .Concat(component.RuntimeMessages(GH_RuntimeMessageLevel.Remark)).ToList();
                        if (messages.Count > 0) throw new InvalidOperationException($"CSG: {c.Name}: {component.Name}: {string.Join(" ", messages)}");
                    }
                    var solid = c.Solid = Single(c.Component);
                    if (solid.GetType() != c.Kind) throw new InvalidOperationException($"CSG: {c.Name} gave {solid.GetType().Name}, expected {c.Kind.Name}.");
                    var faceted = solid.ToMesh().SignedVolume();
                    var brep = c.Brep.VolatileData.AllData(true).Select(g => ((GH_Brep)g).Value).SingleOrDefault();
                    if (brep == null || !brep.IsSolid) throw new InvalidOperationException($"CSG: {c.Name} gave no closed Brep.");
                    var volume = brep.GetVolume() * 1e-9;
                    Console.WriteLine($"CSG: {c.Name}: Brep {volume:G6} m³, faceted {faceted:G6} m³, exact {c.Volume:G6} m³.");
                    if (Math.Abs(volume / c.Volume - 1) > 1e-3) throw new InvalidOperationException($"CSG: the Brep of {c.Name} has volume {volume} m³, expected {c.Volume}.");
                    if (Math.Abs(faceted / c.Volume - 1) > c.FacetTolerance) throw new InvalidOperationException($"CSG: {c.Name} is faceted to {faceted} m³, expected {c.Volume}.");
                    if (solid is BooleanResult b && b.IsUnresolved || solid is CutBody u && u.IsUncut)
                        throw new InvalidOperationException($"CSG: {c.Name} was not resolved by Rhino's mesh booleans.");
                    var mesh = solid.ToMesh();
                    var meshBox = new BoundingBox(mesh.Vertices.Select(v => new Point3d(v[0] * 1000, v[1] * 1000, v[2] * 1000)));
                    var brepBox = brep.GetBoundingBox(true);
                    if (meshBox.Min.DistanceTo(brepBox.Min) > 60 || meshBox.Max.DistanceTo(brepBox.Max) > 60)
                        throw new InvalidOperationException($"CSG: the Brep of {c.Name} spans {brepBox.Min} – {brepBox.Max}, its mesh {meshBox.Min} – {meshBox.Max}.");
                }

                // Deconstruct Solid.
                List<object> Values(Case c, string output) => Canvas.Output(c.Deconstruct, output).VolatileData.AllData(true).Select(g => g.ScriptVariable()).ToList();
                string Text(Case c, string output) => Values(c, output).SingleOrDefault() as string;
                var kinds = new[] { "IfcBlock", "IfcRectangularPyramid", "IfcRightCircularCone", "IfcRightCircularCylinder", "IfcSphere", "IfcBooleanResult", "IfcBooleanResult",
                    "IfcBooleanResult", "IfcBooleanResult", "IfcBooleanResult", "IfcBooleanResult", "IfcBooleanResult", "IfcBooleanResult" };
                for (int i = 0; i < cases.Count; i++)
                    if (Text(cases[i], "Kind") != kinds[i]) throw new InvalidOperationException($"CSG: Deconstruct Solid gave kind {Text(cases[i], "Kind")} for {cases[i].Name}, expected {kinds[i]}.");
                var blockDimensions = Values(cases[0], "Dimensions").Cast<double>().ToList();
                if (!blockDimensions.SequenceEqual(new[] { 1000.0, 2000, 3000 })) throw new InvalidOperationException($"CSG: Deconstruct Solid gave block dimensions {string.Join(", ", blockDimensions)}.");
                var blockPosition = (Plane)Values(cases[0], "Position").Single();
                if (blockPosition.Origin.DistanceTo(turned.Origin) > 1e-6 || (blockPosition.XAxis - turned.XAxis).Length > 1e-9)
                    throw new InvalidOperationException($"CSG: Deconstruct Solid placed the block at {blockPosition}.");
                if (Text(cases[5], "Operation") != "UNION" || Values(cases[5], "Operands").Count != 2 || Text(cases[7], "Operation") != "INTERSECTION"
                    || Text(cases[6], "Operation") != "DIFFERENCE" || Values(cases[6], "Operands").Count != 2)
                    throw new InvalidOperationException("CSG: Deconstruct Solid gave the wrong operations or operands of the booleans.");
                if (Text(cases[8], "Operation") != "DIFFERENCE" || Values(cases[8], "Half Spaces").Count != 1 || Values(cases[8], "Body").Count != 1)
                    throw new InvalidOperationException("CSG: Deconstruct Solid gave the wrong body or half spaces of the clipping.");

                var arcCase = cases.Single(c => c.Name == "Clip arc");
                if (!(((ClippedSolid)arcCase.Solid).HalfSpaces[0] is PolygonalBoundedHalfSpace arcBound) || arcBound.BoundaryCurve == null
                    || !arcBound.BoundaryCurve.Segments.Any(s => s is ArcSegment))
                    throw new InvalidOperationException("CSG: Half Space did not keep the arc of its boundary.");

                // Half spaces internalised: saved and read back as the same values.
                var halfSpaceGoo = plugin.GetType("IfcHopper.Types.HalfSpaceGoo", throwOnError: true);
                foreach (var c in cases.Where(c => c.Solid is ClippedSolid))
                {
                    var original = ((ClippedSolid)c.Solid).HalfSpaces[0];
                    var goo = (GH_IO.GH_ISerializable)Activator.CreateInstance(halfSpaceGoo, original);
                    var chunk = new GH_IO.Serialization.GH_LooseChunk("HalfSpace");
                    goo.Write(chunk);
                    var restored = (GH_IO.GH_ISerializable)Activator.CreateInstance(halfSpaceGoo);
                    var reread = new GH_IO.Serialization.GH_LooseChunk("HalfSpace");
                    reread.Deserialize_Binary(chunk.Serialize_Binary());
                    if (!restored.Read(reread)) throw new InvalidOperationException($"CSG: the half space of {c.Name} could not be read back.");
                    var back = (HalfSpace)((IGH_Goo)restored).ScriptVariable();
                    if (back.GetType() != original.GetType() || back.AgreementFlag != original.AgreementFlag || back.Plane.Origin.Zip(original.Plane.Origin, (x, y) => Math.Abs(x - y)).Max() > 1e-12
                        || back is PolygonalBoundedHalfSpace pb && pb.Boundary.Count != ((PolygonalBoundedHalfSpace)original).Boundary.Count
                        || back is BoxedHalfSpace bb && !bb.Size.SequenceEqual(((BoxedHalfSpace)original).Size))
                        throw new InvalidOperationException($"CSG: the half space of {c.Name} read back as {back.Kind} with other values.");
                }

                Expect(flat, "y length");

                // With their defaults, a new component of each primitive gives a solid at once: about a metre across, here in millimetres,
                // the block and the pyramid centred on the origin in X and Y and standing on the XY plane.
                foreach (var (name, kind, min, max) in new[]
                {
                    ("Block", typeof(Block), new[] { -0.5, -0.5, 0 }, new[] { 0.5, 0.5, 1.0 }),
                    ("Pyramid", typeof(RectangularPyramid), new[] { -0.5, -0.5, 0 }, new[] { 0.5, 0.5, 1.0 }),
                    ("Cone", typeof(RightCircularCone), new[] { -0.5, -0.5, 0 }, new[] { 0.5, 0.5, 1.0 }),
                    ("Cylinder", typeof(RightCircularCylinder), new[] { -0.5, -0.5, 0 }, new[] { 0.5, 0.5, 1.0 }),
                    ("Sphere", typeof(CsgSphere), new[] { -0.5, -0.5, -0.5 }, new[] { 0.5, 0.5, 0.5 }),
                })
                {
                    var solid = Single(defaults[name]);
                    var mesh = solid.ToMesh();
                    var low = Enumerable.Range(0, 3).Select(i => mesh.Vertices.Min(v => v[i])).ToArray();
                    var high = Enumerable.Range(0, 3).Select(i => mesh.Vertices.Max(v => v[i])).ToArray();
                    if (solid.GetType() != kind || low.Zip(min, (a, b) => Math.Abs(a - b)).Concat(high.Zip(max, (a, b) => Math.Abs(a - b))).Max() > 1e-9)
                        throw new InvalidOperationException($"CSG: a new {name} gave {solid.GetType().Name} from {string.Join(", ", low)} to {string.Join(", ", high)} m.");
                }
                Expect(noRadius, "radius");
                Expect(both, "not both", "Half Space");
                Expect(squareToPlane, "parallel", "Half Space");
                Expect(badOperation, "Operation");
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
            var folder = Path.Combine(Path.GetTempPath(), "IfcHopper.CsgChecks", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            try
            {
                var keep = Environment.GetEnvironmentVariable("IFCHOPPER_CSG_OUTPUT");
                foreach (var schema in new[] { IfcSchema.Ifc4x3, IfcSchema.Ifc4, IfcSchema.Ifc2x3 })
                {
                    var path = Path.Combine(folder, $"csg-{schema.ToString().ToLowerInvariant()}.ifc");
                    var warnings = IfcBackend.Writer.Write(model, path, schema);
                    if (warnings.Count > 0) throw new InvalidOperationException($"CSG: {schema} must write without warnings: {string.Join(" ", warnings)}");
                    if (!string.IsNullOrEmpty(keep))
                    {
                        Directory.CreateDirectory(keep);
                        File.Copy(path, Path.Combine(keep, Path.GetFileName(path)), true);
                    }
                    var text = File.ReadAllText(path);
                    foreach (var entity in new[] { "IFCBLOCK(", "IFCRECTANGULARPYRAMID(", "IFCRIGHTCIRCULARCONE(", "IFCRIGHTCIRCULARCYLINDER(", "IFCSPHERE(", ".UNION.", ".INTERSECTION.",
                        "IFCHALFSPACESOLID(", "IFCBOXEDHALFSPACE(", "IFCPOLYGONALBOUNDEDHALFSPACE(" })
                        if (!text.Contains(entity)) throw new InvalidOperationException($"CSG: the {schema} file has no {entity}.");

                    var read = IfcBackend.Reader.Read(path);
                    var readElements = ((Building)read.Project.Sites[0].Facilities[0]).Storeys[0].Elements.ToList();
                    foreach (var c in cases)
                    {
                        var element = readElements.Single(e => e.Name == c.Name);
                        if (element.SkippedGeometry.Count > 0) throw new InvalidOperationException($"CSG: {schema}: {c.Name}: reading skipped {string.Join(", ", element.SkippedGeometry)}.");
                        var item = element.Body.Single();
                        if (item.GetType() != c.Kind) throw new InvalidOperationException($"CSG: {schema}: {c.Name} read back as {item.GetType().Name}, expected {c.Kind.Name}.");
                        if (c.Name == "Clip arc" && !(((ClippedSolid)item).HalfSpaces[0] is PolygonalBoundedHalfSpace { BoundaryCurve: { } curve } && curve.Segments.Any(s => s is ArcSegment)))
                            throw new InvalidOperationException($"CSG: {schema}: the arc of the boundary did not read back.");
                        var written = c.Solid.ToMesh().SignedVolume();
                        var back = item.ToMesh().SignedVolume();
                        Console.WriteLine($"CSG: {schema}: {c.Name}: read as {item.GetType().Name}, {back:G6} m³ (written {written:G6}).");
                        if (Math.Abs(back / written - 1) > 1e-6) throw new InvalidOperationException($"CSG: {schema}: {c.Name} read back with volume {back} m³, written {written} m³.");
                    }
                }
            }
            finally
            {
                Directory.Delete(folder, true);
            }
            Console.WriteLine($"CSG checks passed ({cases.Count} solids, 5 refusals, internalised half spaces, 3 schemas).");
        }

        private static void Expect(IGH_Component component, string text, string output = "Solid")
        {
            var errors = component.RuntimeMessages(GH_RuntimeMessageLevel.Error);
            if (!errors.Any(m => m.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0) || Canvas.Output(component, output).VolatileData.AllData(true).Any())
                throw new InvalidOperationException($"CSG: {component.Name} must refuse with an error about '{text}'; it gave: {string.Join(" ", errors)}");
        }

        private static BodyItem Single(IGH_Component component)
        {
            var data = component.Params.Output[0].VolatileData.AllData(true).ToList();
            if (data.Count != 1) throw new InvalidOperationException($"CSG: {component.Name} gave {data.Count} values: " +
                string.Join(" ", component.RuntimeMessages(GH_RuntimeMessageLevel.Error)));
            return (BodyItem)data[0].ScriptVariable();
        }
    }
}
