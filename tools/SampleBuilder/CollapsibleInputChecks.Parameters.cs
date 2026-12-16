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
        private static void CheckIndividualControls(string output)
        {
            var definition = new Canvas(expandAdvancedInputs: false);
            using (definition.Document)
            {
                var component = (GH_Component)definition.Ifc("Object", 100, 100);
                var description = Canvas.Input(component, "Description");
                var ids = component.Params.Input.Concat(component.Params.Output).Select(p => p.InstanceGuid).ToArray();
                definition.Document.Enabled = true;
                definition.Document.NewSolution(true, GH_SolutionMode.Silent);
                var computed = Canvas.Output(component).VolatileData.AllData(true).Single();
                var solves = 0;
                definition.Document.SolutionEnd += (sender, args) => solves++;
                var plus = ParameterControls(component).Single(c => c.Parameter == description && c.Show);
                Require(plus.Center.X == ((GH_ComponentAttributes)component.Attributes).ContentBox.Left
                    && plus.Center.Y == Canvas.Input(component, "Name").Attributes.Bounds.Bottom,
                    "Plus must sit at the native gap after the previous visible row.");
                ClickParameter(component, "Description", true);
                Require(!description.Attributes.Bounds.IsEmpty && !Expanded(component), "Plus must reveal only the chosen input in compact mode.");
                Require(Canvas.Input(component, "GlobalId").Attributes.Bounds.IsEmpty, "Plus must not reveal unrelated inputs.");
                ClickPartialCollapse(component);
                Require(description.Attributes.Bounds.IsEmpty && !Expanded(component), "Top arrow must collapse a single plus-opened input without expanding other inputs.");
                definition.Document.UndoServer.PerformUndo();
                component.Attributes.PerformLayout();
                Require(!description.Attributes.Bounds.IsEmpty && !Expanded(component), "Undo must restore the individually opened input.");
                var control = ParameterControls(component).Single(c => c.Parameter == description && !c.Show);
                var body = ((GH_ComponentAttributes)component.Attributes).ContentBox;
                Require(control.Center.X == body.Left && control.Center.Y == description.Attributes.Bounds.Top + description.Attributes.Bounds.Height * .5f,
                    "Minus must sit on the content-box edge at the row centre, matching native dimension components.");
                ClickParameter(component, "Description", false);
                Require(description.Attributes.Bounds.IsEmpty, "Minus must hide the chosen unused input.");
                definition.Document.UndoServer.PerformUndo();
                component.Attributes.PerformLayout();
                Require(!description.Attributes.Bounds.IsEmpty, "Individual undo must restore the previous choice.");
                definition.Document.UndoServer.PerformRedo();
                component.Attributes.PerformLayout();
                Require(description.Attributes.Bounds.IsEmpty, "Individual redo must restore the hidden choice.");
                ClickParameter(component, "Description", true);
                ClickArrow(component);
                definition.Document.UndoServer.PerformUndo();
                component.Attributes.PerformLayout();
                Require(!description.Attributes.Bounds.IsEmpty && Canvas.Input(component, "GlobalId").Attributes.Bounds.IsEmpty,
                    "Undo of show-all must restore individual choices.");
                definition.Document.UndoServer.PerformRedo();
                component.Attributes.PerformLayout();
                ClickParameter(component, "Description", false);
                Require(Expanded(component) && description.Attributes.Bounds.IsEmpty, "An individual minus must work in expanded mode.");
                Require(solves == 0 && ReferenceEquals(computed, Canvas.Output(component).VolatileData.AllData(true).Single()),
                    "Individual controls/undo must retain computed data without solving.");
                Require(ids.SequenceEqual(component.Params.Input.Concat(component.Params.Output).Select(p => p.InstanceGuid)), "Individual controls changed parameter identities.");

                var file = Path.Combine(output, "individual-visibility.gh");
                Require(new GH_DocumentIO(definition.Document).SaveQuiet(file), "Could not save individual visibility.");
                var io = new GH_DocumentIO();
                Require(io.Open(file), "Could not reopen individual visibility.");
                using (io.Document)
                {
                    var read = (GH_Component)io.Document.Objects.Single(o => o.InstanceGuid == component.InstanceGuid);
                    read.Attributes.PerformLayout();
                    Require(Expanded(read) && Canvas.Input(read, "Description").Attributes.Bounds.IsEmpty,
                        "Individual hidden choice in expanded mode must survive save/reopen.");
                }
                var chunk = new GH_LooseChunk("Component");
                Require(component.Write(chunk), "Could not write individual options.");
                chunk.RemoveChunk("IndividualVisibility");
                var legacy = new Canvas(expandAdvancedInputs: false);
                using (legacy.Document)
                {
                    var read = (GH_Component)legacy.Ifc("Object", 0, 0);
                    Require(read.Read(chunk), "Could not read earlier compact definitions.");
                    read.Attributes.PerformLayout();
                    Require(!Canvas.Input(read, "Description").Attributes.Bounds.IsEmpty, "Missing per-parameter options must use the saved global mode.");
                }

                ClickArrow(component);
                ClickParameter(component, "Description", true);
                var shownFile = Path.Combine(output, "individual-shown-compact.gh");
                Require(new GH_DocumentIO(definition.Document).SaveQuiet(shownFile), "Could not save individual shown choice.");
                var shownIO = new GH_DocumentIO();
                Require(shownIO.Open(shownFile), "Could not reopen individual shown choice.");
                using (shownIO.Document)
                {
                    var read = (GH_Component)shownIO.Document.Objects.Single(o => o.InstanceGuid == component.InstanceGuid);
                    read.Attributes.PerformLayout();
                    Require(!Expanded(read) && !Canvas.Input(read, "Description").Attributes.Bounds.IsEmpty
                        && Canvas.Input(read, "GlobalId").Attributes.Bounds.IsEmpty, "Individual shown choice must survive in compact mode.");
                }

                Canvas.Set(component, "Description", "Keep me");
                component.Attributes.ExpireLayout();
                component.Attributes.PerformLayout();
                Require(!description.Attributes.Bounds.IsEmpty && !ParameterControls(component).Any(c => c.Parameter == description && !c.Show),
                    "Configured inputs must stay visible and have no minus.");
                var source = definition.Panel(0, 0, 100, 30, "Connected");
                definition.Wire(source, component, "GlobalId");
                component.Attributes.ExpireLayout();
                component.Attributes.PerformLayout();
                Require(!ParameterControls(component).Any(c => c.Parameter == Canvas.Input(component, "GlobalId") && !c.Show), "Wired inputs must have no minus.");
                var deconstruct = (GH_Component)definition.Ifc("Deconstruct Object", 400, 100);
                ClickParameter(deconstruct, "Description", true);
                ClickPartialCollapse(deconstruct);
                Require(Canvas.Output(deconstruct, "Description").Attributes.Bounds.IsEmpty, "Top arrow must collapse a single plus-opened output.");
                ClickParameter(deconstruct, "Description", true);
                ClickParameter(deconstruct, "Description", false);
                Require(Canvas.Output(deconstruct, "Description").Attributes.Bounds.IsEmpty, "Output minus must hide unused metadata.");
                ClickParameter(deconstruct, "Description", true);
                var recipient = definition.Panel(700, 0, 100, 30);
                definition.Wire(deconstruct, recipient, null, "Description");
                deconstruct.Attributes.ExpireLayout();
                deconstruct.Attributes.PerformLayout();
                Require(!ParameterControls(deconstruct).Any(c => c.Parameter == Canvas.Output(deconstruct, "Description") && !c.Show), "Wired outputs must have no minus.");
            }
            Console.WriteLine("Individual parameter controls: placement, reveal/hide, undo/redo, global reset undo, saved choices, legacy defaults and wired/configured protection passed.");
        }

        private static (IGH_Param Parameter, bool Show, PointF Center)[] ParameterControls(GH_Component component)
        {
            component.Attributes.PerformLayout();
            var controls = (System.Collections.IEnumerable)component.Attributes.GetType().GetField("_parameterControls",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).GetValue(component.Attributes);
            return controls.Cast<object>().Select(c => ((IGH_Param)c.GetType().GetProperty("Parameter").GetValue(c),
                (bool)c.GetType().GetProperty("Show").GetValue(c), (PointF)c.GetType().GetProperty("Center").GetValue(c))).ToArray();
        }

        private static void ClickParameter(GH_Component component, string name, bool show)
        {
            var control = ParameterControls(component).Single(c => c.Parameter.Name == name && c.Show == show);
            var e = new GH_CanvasMouseEvent(Point.Empty, control.Center, MouseButtons.Left, 1, 0);
            Require(component.Attributes.RespondToMouseDown(null, e) == GH_ObjectResponse.Handled, "Parameter control did not handle its click.");
            component.Attributes.PerformLayout();
        }

        private static void ClickPartialCollapse(GH_Component component)
        {
            component.Attributes.PerformLayout();
            var box = (RectangleF)component.Attributes.GetType().GetField("_collapseButton",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).GetValue(component.Attributes);
            var content = ((GH_ComponentAttributes)component.Attributes).ContentBox;
            Require(!box.IsEmpty && box.Top + box.Height * .5f == content.Top,
                "A top collapse arrow must appear when even one unused parameter is plus-opened.");
            var point = new PointF(box.Left + box.Width * .5f, box.Top + box.Height * .5f);
            var e = new GH_CanvasMouseEvent(Point.Empty, point, MouseButtons.Left, 1, 0);
            Require(component.Attributes.RespondToMouseDown(null, e) == GH_ObjectResponse.Handled, "Partial-layout top arrow must handle its click.");
            component.Attributes.PerformLayout();
        }

        private static void CheckDeconstructOutputs(string output)
        {
            var canvas = new Canvas(expandAdvancedInputs: false);
            using (canvas.Document)
            {
                var source = canvas.Ifc("Object", 0, 0);
                var component = (GH_Component)canvas.Ifc("Deconstruct Object", 300, 0);
                canvas.Wire(source, component, "Object");
                var ids = component.Params.Output.Select(p => (p.InstanceGuid, p.Name, p.Access, Type: p.GetType())).ToArray();
                var compactHeight = component.Attributes.Bounds.Height;
                Require(Canvas.Output(component, "Description").Attributes.Bounds.IsEmpty, "Deconstruct metadata must start collapsed.");
                Require(!Canvas.Output(component, "Geometry").Attributes.Bounds.IsEmpty, "Deconstruct geometry must remain visible.");
                canvas.Document.Enabled = true;
                canvas.Document.NewSolution(true, GH_SolutionMode.Silent);
                var name = Canvas.Output(component, "Name").VolatileData.AllData(true).Single();
                ClickArrow(component);
                component.Attributes.PerformLayout();
                Require(component.Attributes.Bounds.Height > compactHeight, $"Deconstruct expansion must increase height (compact {compactHeight}, expanded {component.Attributes.Bounds.Height}, metadata {Canvas.Output(component, "Description").Attributes.Bounds}).");
                var recipient = canvas.Panel(600, 0, 150, 30);
                canvas.Wire(component, recipient, null, "Description");
                var solves = 0;
                canvas.Document.SolutionEnd += (sender, args) => solves++;
                ClickArrow(component);
                component.Attributes.PerformLayout();
                Require(!Canvas.Output(component, "Description").Attributes.Bounds.IsEmpty, "Wired empty metadata output must remain visible.");
                Require(Canvas.Output(component, "GlobalId").Attributes.Bounds.IsEmpty, "Unwired metadata output must collapse.");
                Require(Canvas.Output(component, "GlobalId").VolatileDataCount == 1, "Hidden metadata must still be computed.");
                Require(solves == 0, "Output visibility must not solve the document.");
                canvas.Document.UndoServer.PerformUndo();
                Require(Expanded(component), "Output layout undo must expand.");
                canvas.Document.UndoServer.PerformRedo();
                Require(!Expanded(component), "Output layout redo must collapse.");
                Require(ReferenceEquals(name, Canvas.Output(component, "Name").VolatileData.AllData(true).Single()), "Output layout undo must retain computed data.");
                Require(ids.SequenceEqual(component.Params.Output.Select(p => (p.InstanceGuid, p.Name, p.Access, Type: p.GetType()))), "Output identities or contracts changed.");
                var file = Path.Combine(output, "deconstruct-collapsed.gh");
                Require(new GH_DocumentIO(canvas.Document).SaveQuiet(file), "Could not save compact deconstruct definition.");
                var io = new GH_DocumentIO();
                Require(io.Open(file), "Could not reopen compact deconstruct definition.");
                using (io.Document)
                {
                    var read = (GH_Component)io.Document.Objects.Single(o => o.InstanceGuid == component.InstanceGuid);
                    Require(!Expanded(read), "Deconstruct compact state must survive save/reopen.");
                    Require(ids.SequenceEqual(read.Params.Output.Select(p => (p.InstanceGuid, p.Name, p.Access, Type: p.GetType()))), "Saved output identities changed.");
                    Require(Canvas.Output(read, "Description").Recipients.Count == 1, "Output wire must survive save/reopen.");
                    read.Attributes.PerformLayout();
                    Require(!Canvas.Output(read, "Description").Attributes.Bounds.IsEmpty, "Reopened connected output must remain visible.");
                    for (int solve = 0; solve < 2; solve++)
                    {
                        io.Document.Enabled = true;
                        io.Document.NewSolution(true, GH_SolutionMode.Silent);
                        Require(Canvas.Output(read, "Name").VolatileDataCount == 1, "Reopened deconstruct must solve.");
                    }
                }
                var legacy = new GH_LooseChunk("Component");
                Require(component.Write(legacy), "Could not serialize deconstruct options.");
                legacy.RemoveItem("AdvancedInputsExpanded");
                var old = (GH_Component)canvas.Ifc("Deconstruct Object", 300, 300);
                Require(old.Read(legacy) && Expanded(old), "Legacy deconstruct definitions must open expanded.");
                // Modify Material hides only two rows, which stay visible; Modify Storey hides three.
                var modify = (GH_Component)canvas.Ifc("Modify Storey", 0, 300);
                Require(Canvas.Input(modify, "Description").Attributes.Bounds.IsEmpty, "Modify Storey must start compact.");
                ClickArrow(modify);
                modify.Attributes.PerformLayout();
                Require(!Canvas.Input(modify, "Description").Attributes.Bounds.IsEmpty, "Modify Storey metadata must expand.");
                // Creating an export canvas can service pending solutions from wire edits.
                // Capture only after assertions about layout-only actions and computed data.
                Capture(canvas.Document, Path.Combine(output, "deconstruct-collapsed.png"));
                ClickArrow(component);
                component.Attributes.PerformLayout();
                Capture(canvas.Document, Path.Combine(output, "deconstruct-expanded.png"));
            }
            Console.WriteLine("Deconstruct outputs and Modify Storey: compact layout, wired visibility, identities, undo, persistence and legacy defaults passed.");
        }
    }
}
