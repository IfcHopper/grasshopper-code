using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using GH_IO.Serialization;
using Grasshopper;
using Grasshopper.GUI;
using Grasshopper.GUI.Canvas;
using Grasshopper.Kernel;
using Grasshopper.Kernel.Attributes;
using Grasshopper.Kernel.Undo;

using static SampleBuilder.HostCheck;

namespace SampleBuilder
{
    /// <summary>Exercises compact input layout through actual component menus, arrow clicks and GH_IO.</summary>
    internal static partial class CollapsibleInputChecks
    {
        private static void CheckFacilityInputs()
        {
            var facilities = new[]
            {
                ("f1b8e4a7-6d29-4c3e-b5f0-93a2d6e8c715", false, "Storeys"),
                ("0e4a7c3b-d81f-4925-a6c2-b9f5e3d1a876", false, "Parts"),
                ("8a1f4d6e-27c9-4b53-a8d0-c3e5b9f2160d", true, "Parts"),
                ("3e9b5c72-a4d1-4f08-b6e3-58c2f1d7a094", true, "Parts"),
                ("d5c8e2a1-9f37-4064-bb1e-7a4d2c6f9e83", true, "Parts"),
                ("6b2d9f81-c5e4-4a7b-9e36-1f8a0d4c7b25", true, "Parts")
            };
            foreach (var (id, hasType, children) in facilities)
            {
                var proxy = Instances.ComponentServer.ObjectProxies.Single(p => p.Guid == new Guid(id));
                var component = (GH_Component)proxy.CreateInstance();
                var expected = new[] { "Name", "Description" };
                if (hasType) expected = expected.Append("Type").ToArray();
                expected = expected.Concat(new[] { children, "Spaces", "Elements", "Property Sets", "Classifications", "Placement", "GlobalId", "Alignments" }).ToArray();
                Require(component.Params.Input.Select(p => p.Name).SequenceEqual(expected), $"{component.Name} input layout changed.");
            }
        }

        public static int Run(string output)
        {
            CheckFacilityInputs();
            CheckSpatialContracts();
            Directory.CreateDirectory(output);
            var canvas = new Canvas(expandAdvancedInputs: false);
            using (canvas.Document)
            {
                var component = (GH_Component)canvas.Ifc("Object", 180, 100);
                // The runner loads the GHA dynamically, so inspect our internal calculation here.
                // These expectations were independently measured by executing Rhino 8.37's native
                // annotation renderer at the same distances; no private Rhino APIs are used by the plugin.
                var radiusMethod = component.Attributes.GetType().GetMethod("ButtonRadius",
                    System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)
                    ?? throw new InvalidOperationException("Missing input-arrow hover calculation.");
                foreach (var sample in new[] { (0f, 3f), (3f, 3f), (4.5f, 2.625f), (6f, 2.25f), (7.5f, 1.875f), (9f, 1.5f), (12f, 1.5f) })
                    Require(Math.Abs((float)radiusMethod.Invoke(null, new object[] { sample.Item1 }) - sample.Item2) < 1e-5,
                        "Arrow hover size differs from measured native behavior.");
                canvas.Ifc("Deconstruct Object", 460, 100);
                var id = component.InstanceGuid;
                var inputs = component.Params.Input.Select(p => (p.InstanceGuid, p.Name, p.Access, Type: p.GetType())).ToArray();
                var collapsedHeight = component.Attributes.Bounds.Height;
                Require(Canvas.Input(component, "Description").Attributes.Bounds.IsEmpty, "Unused Description must start collapsed.");
                Require(!Canvas.Input(component, "Geometry").Attributes.Bounds.IsEmpty, "Geometry must remain visible.");
                canvas.Document.Enabled = true;
                canvas.Document.NewSolution(true, GH_SolutionMode.Silent);
                var originalOutput = Canvas.Output(component).VolatileData.AllData(true).Single();
                var solves = 0;
                canvas.Document.SolutionEnd += (sender, args) => solves++;
                var undoBefore = canvas.Document.UndoServer.UndoCount;
                ClickArrow(component);
                component.Attributes.PerformLayout();
                Require(Expanded(component), "The bottom arrow must expand inputs.");
                Require(component.Attributes.Bounds.Height > collapsedHeight, "Expanding must increase canvas height.");
                Require(canvas.Document.UndoServer.UndoCount > undoBefore, "The arrow must record undo.");
                Require(solves == 0, "Changing input visibility must not solve the definition.");
                Capture(canvas.Document, Path.Combine(output, "expanded.png"));

                canvas.Document.UndoServer.PerformUndo();
                component = (GH_Component)canvas.Document.Objects.Single(o => o.InstanceGuid == id);
                Require(!Expanded(component), "Undo must restore compact mode.");
                canvas.Document.UndoServer.PerformRedo();
                component = (GH_Component)canvas.Document.Objects.Single(o => o.InstanceGuid == id);
                Require(Expanded(component), "Redo must restore expanded mode.");
                // Grasshopper's undo server may announce a solution cycle even for display-only
                // actions. Existing computed data must survive without recomputing this component.
                Require(ReferenceEquals(originalOutput, Canvas.Output(component).VolatileData.AllData(true).Single()),
                    "Undo/redo of visibility must not expire computed data or retrigger IO.");
                ClickArrow(component);
                component.Attributes.PerformLayout();
                Capture(canvas.Document, Path.Combine(output, "collapsed.png"));

                Canvas.Set(component, "Description", "Configured description");
                var source = canvas.Panel(0, 20, 100, 30, "0000000000000000000000");
                canvas.Wire(source, component, "GlobalId");
                component.Attributes.ExpireLayout();
                component.Attributes.PerformLayout();
                Require(!Canvas.Input(component, "Description").Attributes.Bounds.IsEmpty, "A persistent value must stay visible.");
                Require(!Canvas.Input(component, "GlobalId").Attributes.Bounds.IsEmpty, "A connected input must stay visible.");
                Canvas.Set(component, "Attribute Values", "Configured generic value");
                component.Attributes.ExpireLayout();
                component.Attributes.PerformLayout();
                Require(!Canvas.Input(component, "Attribute Values").Attributes.Bounds.IsEmpty, "Generic persistent data must stay visible.");
                Canvas.Set(component, "Attribute Values");
                Require(inputs.SequenceEqual(component.Params.Input.Select(p => (p.InstanceGuid, p.Name, p.Access, Type: p.GetType()))),
                    "Toggling must retain every parameter identity, index, name, type and access mode.");

                var legacy = new GH_LooseChunk("Component");
                Require(component.Write(legacy), "Could not serialize component options.");
                legacy.RemoveItem("AdvancedInputsExpanded");
                var legacyCanvas = new Canvas(expandAdvancedInputs: false);
                using (legacyCanvas.Document)
                {
                    var old = (GH_Component)legacyCanvas.Ifc("Object", 0, 0);
                    Require(old.Read(legacy), "Could not read a component without the new option.");
                    Require(Expanded(old), "An older definition must default to expanded.");
                }

                CheckSaved(false);
                ClickArrow(component);
                CheckSaved(true);
                Console.WriteLine("Compact inputs: arrow, height, persistent/connected visibility, identities, undo/redo, legacy defaults and GH_IO roundtrips passed.");

                void CheckSaved(bool expanded)
                {
                    var file = Path.Combine(output, expanded ? "expanded.gh" : "collapsed.gh");
                    Require(new GH_DocumentIO(canvas.Document).SaveQuiet(file), "Could not save compact-input test definition.");
                    var io = new GH_DocumentIO();
                    Require(io.Open(file), "Could not reopen compact-input test definition.");
                    using (io.Document)
                    {
                        var read = (GH_Component)io.Document.Objects.Single(o => o.InstanceGuid == id);
                        Require(Expanded(read) == expanded, "Saved expansion state was not restored.");
                        Require(inputs.SequenceEqual(read.Params.Input.Select(p => (p.InstanceGuid, p.Name, p.Access, Type: p.GetType()))), "Saved parameter identities changed.");
                        Require(Canvas.Input(read, "GlobalId").SourceCount == 1, "Saved wires were lost.");
                        io.Document.Enabled = true;
                        for (int solve = 0; solve < 2; solve++)
                        {
                            io.Document.NewSolution(true, GH_SolutionMode.Silent);
                            Require(Canvas.Output(read).VolatileDataCount == 1, "The restored component must solve normally.");
                        }
                        var description = Canvas.Input(read, "Description").VolatileData.AllData(true).Single();
                        Require(description.ToString() == "Configured description", "Saved persistent data changed.");
                        read.Attributes.PerformLayout();
                        Require(!Canvas.Input(read, "GlobalId").Attributes.Bounds.IsEmpty, "A restored wire must stay visible.");
                    }
                }
            }
            foreach (var proxy in Instances.ComponentServer.ObjectProxies.Where(p => !p.Obsolete && p.Desc.Category == "IfcHopper" && p.Desc.SubCategory != "9 - Params"))
            {
                var family = new Canvas(expandAdvancedInputs: false);
                using (family.Document)
                {
                    if (!(family.Ifc(proxy.Desc.Name, 100, 100) is GH_Component component)) continue;
                    using (var menu = new ContextMenuStrip())
                    {
                        component.AppendMenuItems(menu);
                        if (!menu.Items.OfType<ToolStripMenuItem>().Any(IsAdvancedMenu)) continue;
                    }
                    var ids = component.Params.Input.Select(p => p.InstanceGuid).ToArray();
                    ClickArrow(component);
                    component.Attributes.PerformLayout();
                    Require(component.Params.Input.All(p => !p.Attributes.Bounds.IsEmpty), $"{component.Name}: expanded inputs must have bounds.");
                    Require(component.Params.Output.All(p => !p.Attributes.Bounds.IsEmpty), $"{component.Name}: expanded outputs must have bounds.");
                    var inputAnchors = component.Params.Input.ToDictionary(p => p.InstanceGuid, p => p.Attributes.Bounds.Right);
                    var outputAnchors = component.Params.Output.ToDictionary(p => p.InstanceGuid, p => p.Attributes.Bounds.Left);
                    ClickArrow(component);
                    component.Attributes.PerformLayout();
                    Require(ids.SequenceEqual(component.Params.Input.Select(p => p.InstanceGuid)), $"{component.Name}: input identities changed.");
                    foreach (var parameter in component.Params.Input.Where(p => !p.Attributes.Bounds.IsEmpty))
                    {
                        Require(component.Attributes.Bounds.Contains(parameter.Attributes.Bounds), $"{component.Name}: input is outside component bounds.");
                        Require(parameter.Attributes.Bounds.Right == inputAnchors[parameter.InstanceGuid], $"{component.Name}: input label anchor moved.");
                    }
                    foreach (var parameter in component.Params.Output.Where(p => !p.Attributes.Bounds.IsEmpty))
                        Require(parameter.Attributes.Bounds.Left == outputAnchors[parameter.InstanceGuid], $"{component.Name}: output label anchor moved.");
                    CheckTrailingPlusAlignment(component);
                    CheckPlusOpenedCollapse(component, family.Document);
                }
            }
            CheckCanvasHover();
            CheckZoomRendering(output);
            CheckOverlappingBorders();
            CheckStateTags(output);
            CheckInputControlCollapse();
            CheckDeconstructOutputs(output);
            CheckFewParametersStayVisible();
            CheckIndividualControls(output);
            CheckVisibilityCompatibility();
            Console.WriteLine("All affected component families: arrow toggles, top collapse of all plus-opened inputs/outputs, undo/redo, registered identities and compact bounds passed.");
            return 0;
        }

        // A side never compacts when it has four parameters or fewer (Deconstruct Model used to show
        // only Project; Georeference hid its only output, named like project metadata) or when
        // compacting would hide only one or two rows (Material, Deconstruct Classification).
        private static void CheckFewParametersStayVisible()
        {
            foreach (var (name, input) in new[] { ("Deconstruct Model", false), ("Georeference", false), ("Material", true),
                ("Modify Material", true), ("Deconstruct Classification", false), ("Deconstruct Context", false),
                ("Deconstruct Pset", false), ("Deconstruct Material", false) })
            {
                var canvas = new Canvas(expandAdvancedInputs: false);
                using (canvas.Document)
                {
                    var component = (GH_Component)canvas.Ifc(name, 0, 0);
                    component.Attributes.PerformLayout();
                    Require((input ? component.Params.Input : component.Params.Output).All(p => !p.Attributes.Bounds.IsEmpty),
                        $"{name}: a side with few parameters, or only one or two to hide, must keep every row visible.");
                }
            }
        }

        private static void CheckVisibilityCompatibility()
        {
            var canvas = new Canvas(expandAdvancedInputs: false);
            using (canvas.Document)
            {
                var component = (GH_Component)canvas.Ifc("Object", 0, 0);
                ClickParameter(component, "Description", true);
                var chunk = new GH_LooseChunk("Component");
                Require(component.Write(chunk), "Could not write the visibility compatibility fixture.");
                var individual = (GH_IWriter)chunk.FindChunk("IndividualVisibility");
                individual.RemoveItem("Version");
                individual.SetInt32("Version", 2);

                var other = new Canvas(expandAdvancedInputs: false);
                using (other.Document)
                {
                    var read = (GH_Component)other.Ifc("Object", 0, 0);
                    Require(read.Read(chunk), "A future individual-visibility version must still load the component.");
                    read.Attributes.PerformLayout();
                    Require(Canvas.Input(read, "Description").Attributes.Bounds.IsEmpty,
                        "A future version must use the global mode and ignore the individual choice.");
                }

                var baseType = component.GetType().Assembly.GetType("IfcHopper.Components.CollapsibleComponent");
                var actionType = baseType.GetNestedType("AdvancedInputsUndoAction", System.Reflection.BindingFlags.NonPublic);
                var action = (IGH_UndoAction)Activator.CreateInstance(actionType);
                var legacy = new GH_LooseChunk("Undo");
                legacy.SetGuid("ComponentId", component.InstanceGuid);
                legacy.SetBoolean("Before", true);
                legacy.SetInt32("State", (int)GH_UndoState.undo);
                Require(action.Read(legacy), "Could not read the legacy Boolean Before undo record.");
                action.Undo(canvas.Document);
                Require(Expanded(component), "Legacy undo must restore the previous global mode.");
                action.Redo(canvas.Document);
                Require(!Expanded(component), "Legacy redo must restore the opposite global mode.");
            }
        }

        private static void Capture(GH_Document document, string path)
        {
            using (var canvas = new GH_Canvas { Size = new Size(800, 650), Document = document })
            {
                canvas.CreateControl();
                canvas.Viewport.Zoom = 1;
                canvas.Viewport.Focus(new PointF(250, 230));
                using (var image = canvas.GetCanvasScreenBuffer(GH_CanvasMode.Export))
                    image.Save(path, System.Drawing.Imaging.ImageFormat.Png);
                canvas.Document = null;
            }
        }

        private static void ClickArrow(GH_Component component)
        {
            component.Attributes.PerformLayout();
            var content = ((GH_ComponentAttributes)component.Attributes).ContentBox;
            var point = new PointF(content.Left + content.Width * 0.5f, Expanded(component) ? content.Top : content.Bottom - 2);
            var button = (RectangleF)component.Attributes.GetType().GetField("_button",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).GetValue(component.Attributes);
            Require(button.Left + button.Width * 0.5f == point.X && button.Top + button.Height * 0.5f == point.Y,
                "Expand must sit two canvas units above the content-box bottom; collapse must stay at its top.");
            var e = new GH_CanvasMouseEvent(Point.Empty, point, MouseButtons.Left, 1, 0);
            Require(component.Attributes.RespondToMouseDown(null, e) == GH_ObjectResponse.Handled, "The bottom arrow must handle the click.");
        }

        private static bool Expanded(GH_Component component)
        {
            using (var menu = new ContextMenuStrip())
            {
                component.AppendMenuItems(menu);
                return menu.Items.OfType<ToolStripMenuItem>().Single(IsAdvancedMenu).Checked;
            }
        }

        private static bool IsAdvancedMenu(ToolStripMenuItem item) =>
            item.Text == "Show advanced inputs" || item.Text == "Show advanced parameters";
    }
}
