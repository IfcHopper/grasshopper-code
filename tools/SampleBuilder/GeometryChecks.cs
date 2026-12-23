using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Grasshopper;
using Grasshopper.Kernel;
using Grasshopper.Kernel.Parameters;
using Grasshopper.Kernel.Special;
using Grasshopper.Kernel.Types;
using IfcHopper.Core.Geometry;
using IfcHopper.Core.IO;
using IfcHopper.Core.Model;
using Rhino;
using Rhino.Geometry;

namespace SampleBuilder
{
    /// <summary>
    /// The 1.2 versions of the geometry components: each old version upgrades to its new one keeping values, shown inputs and wires;
    /// solids pass through Geometry inputs and outputs (the old versions facet them); Deconstruct Object gives an element cut by its openings
    /// as a cut body, which Deconstruct Solid splits, previews cut, and writes as an IfcBooleanResult when fed back into an Object.
    /// </summary>
    internal static class GeometryChecks
    {
        /// <summary>The upgrade objects of 1.2 step 4, by the class names of their new versions.</summary>
        private static readonly string[] Upgraded =
        {
            "ObjectComponent", "ModifyObjectComponent", "ElementTypeComponent", "ModifyElementTypeComponent", "OpeningComponent",
            "DeconstructObjectComponent", "DeconstructElementTypeComponent",
        };

        public static void Run(Assembly plugin)
        {
            var rhinoDoc = Builder.RhinoDocument();
            rhinoDoc.ModelUnitSystem = UnitSystem.Millimeters;
            CheckUpgrades(plugin);
            CheckSolidsAndCuts(plugin);
            Console.WriteLine("Geometry checks passed: the seven 1.2 components upgrade from their hidden old versions with values, shown inputs and wires; " +
                "solids pass through Object and Deconstruct Object (faceted by the old versions); an element cut by an opening deconstructs into a cut body " +
                "with a cut mesh and Brep, Deconstruct Solid splits it, and fed back into an Object it is written as an IfcBooleanResult.");
        }

        private static void CheckUpgrades(Assembly plugin)
        {
            var upgrades = plugin.GetTypes().Where(t => !t.IsAbstract && typeof(IGH_UpgradeObject).IsAssignableFrom(t)).ToList();
            foreach (var name in Upgraded)
            {
                var upgradeType = upgrades.SingleOrDefault(t => t.Name == name + "Upgrade") ?? throw new InvalidOperationException($"Upgrades: no upgrade for {name}.");
                var upgrade = (IGH_UpgradeObject)Activator.CreateInstance(upgradeType);
                var oldProxy = Instances.ComponentServer.ObjectProxies.Single(p => p.Guid == upgrade.UpgradeFrom);
                var newProxy = Instances.ComponentServer.ObjectProxies.Single(p => p.Guid == upgrade.UpgradeTo);
                if (oldProxy.Exposure != GH_Exposure.hidden || newProxy.Exposure == GH_Exposure.hidden || newProxy.Type.Name != name || oldProxy.Desc.Name != newProxy.Desc.Name)
                    throw new InvalidOperationException($"Upgrades: {name}: the old version must be hidden and the new one shown under the same name.");

                var canvas = new Canvas();
                using (canvas.Document)
                {
                    var old = canvas.Add((IGH_Component)oldProxy.CreateInstance(), 300, 0);
                    // A value on the first text input (the deconstruct components have none), a wire into the last input, a wire out of the first output.
                    var text = old.Params.Input.FirstOrDefault(p => p is Param_String);
                    if (text != null) Canvas.Set(old, text.Name, "Kept");
                    var panel = canvas.Panel(0, 0, text: "Wired");
                    old.Params.Input.Last().AddSource(panel);
                    var recipient = canvas.Add(new Param_GenericObject(), 700, 0);
                    recipient.AddSource(old.Params.Output[0]);
                    var inputs = old.Params.Input.Select(p => p.Name).ToList();
                    var outputs = old.Params.Output.Select(p => p.Name).ToList();

                    var upgraded = upgrade.Upgrade(old, canvas.Document) as IGH_Component
                        ?? throw new InvalidOperationException($"Upgrades: {name} did not upgrade.");
                    var problems = new List<string>();
                    if (upgraded.ComponentGuid != upgrade.UpgradeTo) problems.Add("wrong component");
                    if (canvas.Document.Objects.Contains(old) || !canvas.Document.Objects.Contains(upgraded)) problems.Add("the old component is still in the document");
                    // The new version may have parameters appended since (Axis and Footprint, step 9), which the compatibility rules allow.
                    if (!upgraded.Params.Input.Select(p => p.Name).Take(inputs.Count).SequenceEqual(inputs)) problems.Add($"inputs {string.Join("|", upgraded.Params.Input.Select(p => p.Name))} (was {string.Join("|", inputs)})");
                    if (!upgraded.Params.Output.Select(p => p.Name).Take(outputs.Count).SequenceEqual(outputs)) problems.Add("outputs changed");
                    if (text != null && !((Param_String)upgraded.Params.Input.First(p => p.Name == text.Name)).PersistentData.AllData(true).OfType<GH_String>().Any(s => s.Value == "Kept"))
                        problems.Add($"the value of {text.Name} was lost");
                    if (!upgraded.Params.Input[inputs.Count - 1].Sources.Contains(panel)) problems.Add("the input wire was lost");
                    if (upgraded.Params.Input.Skip(inputs.Count).Any(p => p.SourceCount > 0)) problems.Add("an appended input got a wire");
                    if (!recipient.Sources.Contains(upgraded.Params.Output[0]) || recipient.Sources.Count != 1) problems.Add("the output wire was lost");
                    if (problems.Count > 0) throw new InvalidOperationException($"Upgrades: {name}: {string.Join("; ", problems)}.");
                    canvas.Document.Enabled = true;
                    canvas.Document.NewSolution(true, GH_SolutionMode.Silent);
                }
            }
        }

        private static void CheckSolidsAndCuts(Assembly plugin)
        {
            var profileGoo = plugin.GetType("IfcHopper.Types.ProfileGoo", throwOnError: true);
            var canvas = new Canvas();
            using (canvas.Document)
            {
                // A 2 × 2 × 1 m box at (10.5, 20.5) cut by a 1 m cube from (10, 20, 0): 3 m³ left.
                var extrusion = (IGH_Component)canvas.Ifc("Extrusion", 0, 0);
                Canvas.Set(extrusion, "Profile", Activator.CreateInstance(profileGoo, new RectangleProfile(2, 2)));
                Canvas.Set(extrusion, "Position", new Plane(new Point3d(10500, 20500, 0), Vector3d.XAxis, Vector3d.YAxis));
                Canvas.Set(extrusion, "Depth", 1000.0);
                var opening = (IGH_Component)canvas.Ifc("Opening", 0, 300);
                Canvas.Set(opening, "Geometry", new GH_Mesh(Mesh.CreateFromBox(new BoundingBox(10000, 20000, 0, 11000, 21000, 1000), 1, 1, 1)));
                var wall = (IGH_Component)canvas.Ifc("Object", 400, 0);
                Canvas.Set(wall, "Name", "Wall");
                Canvas.Set(wall, "Class", "IfcWall");
                canvas.Wire(extrusion, wall, "Geometry", "Solid");
                canvas.Wire(opening, wall, "Openings");
                var deconstruct = (IGH_Component)canvas.Ifc("Deconstruct Object", 800, 0);
                canvas.Wire(wall, deconstruct, "Object");
                var split = (IGH_Component)canvas.Ifc("Deconstruct Solid", 1200, 0);
                canvas.Wire(deconstruct, split, "Solid", "Geometry");
                var brep = canvas.Add(new Param_Brep(), 1200, 400);
                canvas.Wire(deconstruct, brep, "Brep", "Geometry");
                var again = (IGH_Component)canvas.Ifc("Object", 1600, 0);
                Canvas.Set(again, "Name", "Again");
                canvas.Wire(deconstruct, again, "Geometry", "Geometry");
                var uncut = (IGH_Component)canvas.Ifc("Deconstruct Solid", 1600, 400);
                canvas.Wire(extrusion, uncut, "Solid", "Solid");

                // The old versions facet solids.
                var oldObject = canvas.Add((IGH_Component)Instances.ComponentServer.ObjectProxies.Single(p => p.Type?.Name == "ObjectComponentV1").CreateInstance(), 400, 800);
                Canvas.Set(oldObject, "Name", "Old");
                canvas.Wire(extrusion, oldObject, "Geometry", "Solid");

                canvas.Document.Enabled = true;
                canvas.Document.NewSolution(true, GH_SolutionMode.Silent);
                foreach (var c in new[] { extrusion, opening, wall, deconstruct, split, again, uncut, oldObject })
                {
                    var messages = c.RuntimeMessages(GH_RuntimeMessageLevel.Error).Concat(c.RuntimeMessages(GH_RuntimeMessageLevel.Warning)).ToList();
                    if (messages.Count > 0) throw new InvalidOperationException($"Geometry: {c.Name}: {string.Join(" ", messages)}");
                }

                var element = ElementOf(wall);
                if (!(element.Body.Single() is ExtrudedAreaSolid)) throw new InvalidOperationException($"Geometry: Object kept {element.Body.Single().GetType().Name}, not the solid.");
                if (!(ElementOf(oldObject).Body.Single() is MeshGeometry)) throw new InvalidOperationException("Geometry: the old Object must facet solids.");

                var geometry = Canvas.Output(deconstruct, "Geometry").VolatileData.AllData(true).ToList();
                var cut = geometry.Count == 1 ? geometry[0].ScriptVariable() as CutBody : null;
                if (cut == null) throw new InvalidOperationException($"Geometry: Deconstruct Object gave {string.Join(", ", geometry.Select(g => g.TypeName))}, not one cut body.");
                var meshVolume = cut.ToMesh().SignedVolume();
                if (cut.IsUncut || Math.Abs(meshVolume - 3) > 1e-6) throw new InvalidOperationException($"Geometry: the cut body facets to {meshVolume} m³ (uncut: {cut.IsUncut}), expected 3.");
                var b = brep.VolatileData.AllData(true).Select(g => ((GH_Brep)g).Value).SingleOrDefault();
                if (b == null || !b.IsSolid || Math.Abs(b.GetVolume() * 1e-9 - 3) > 1e-6)
                    throw new InvalidOperationException($"Geometry: the cut body's Brep is {(b == null ? "missing" : $"{b.GetVolume() * 1e-9} m³, solid: {b.IsSolid}")}, expected 3 m³ closed.");

                string Text(IGH_Component c, string output) => Canvas.Output(c, output).VolatileData.AllData(true).Select(g => g.ToString()).SingleOrDefault();
                int Count(IGH_Component c, string output) => Canvas.Output(c, output).VolatileData.AllData(true).Count();
                if (Text(split, "Kind") != "IfcBooleanResult" || !(Canvas.Output(split, "Body").VolatileData.AllData(true).Single().ScriptVariable() is ExtrudedAreaSolid)
                    || Count(split, "Cuts") != 1 || Count(split, "Profile") != 0)
                    throw new InvalidOperationException($"Geometry: Deconstruct Solid split the cut body into {Text(split, "Kind")}, {Count(split, "Body")} body and {Count(split, "Cuts")} cuts.");
                var depth = Canvas.Output(uncut, "Depth").VolatileData.AllData(true).Cast<GH_Number>().Single().Value;
                var position = Canvas.Output(uncut, "Position").VolatileData.AllData(true).Cast<GH_Plane>().Single().Value;
                if (Text(uncut, "Kind") != "IfcExtrudedAreaSolid" || Math.Abs(depth - 1000) > 1e-9 || position.Origin.DistanceTo(new Point3d(10500, 20500, 0)) > 1e-6
                    || Count(uncut, "Profile") != 1 || Count(uncut, "Axis") != 0 || Count(uncut, "Cuts") != 0)
                    throw new InvalidOperationException($"Geometry: Deconstruct Solid gave {Text(uncut, "Kind")} of depth {depth} mm at {position.Origin}.");

                var fed = ElementOf(again);
                if (!(fed.Body.Single() is CutBody)) throw new InvalidOperationException("Geometry: an Object fed the cut body did not keep it.");
                var model = IfcHopperModel.CreateDefault();
                ((Building)model.Project.Sites[0].Facilities[0]).Storeys[0].Elements.Add(fed);
                var path = Path.Combine(Path.GetTempPath(), "IfcHopper.GeometryChecks", Guid.NewGuid().ToString("N") + ".ifc");
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                try
                {
                    var warnings = IfcBackend.Writer.Write(model, path);
                    if (warnings.Count > 0) throw new InvalidOperationException($"Geometry: writing the cut body warned: {string.Join(" ", warnings)}");
                    var text = File.ReadAllText(path);
                    if (!text.Contains("IFCBOOLEANRESULT(.DIFFERENCE.") || !text.Contains("'CSG'"))
                        throw new InvalidOperationException("Geometry: the cut body was not written as a CSG IfcBooleanResult.");
                }
                finally
                {
                    File.Delete(path);
                }
            }
        }

        private static Element ElementOf(IGH_Component component) =>
            (Element)component.Params.Output[0].VolatileData.AllData(true).Single().ScriptVariable();
    }
}
