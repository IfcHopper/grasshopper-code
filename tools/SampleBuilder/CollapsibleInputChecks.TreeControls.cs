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
        private static void CheckStateTags(string output)
        {
            var canvas = new Canvas(expandAdvancedInputs: false);
            using (canvas.Document)
            {
                var component = (GH_Component)canvas.Ifc("Object", 180, 100);
                var input = Canvas.Input(component, "Geometry");
                var outputParameter = Canvas.Output(component);
                foreach (var mapping in new[] { GH_DataMapping.Flatten, GH_DataMapping.Graft })
                {
                    input.DataMapping = mapping;
                    outputParameter.DataMapping = mapping;
                    input.Simplify = outputParameter.Simplify = true;
                    for (var i = 0; i < 4; i++)
                    {
                        component.Attributes.ExpireLayout();
                        component.Attributes.PerformLayout();
                        foreach (var parameter in new[] { input, outputParameter })
                        {
                            var field = typeof(GH_LinkedParamAttributes).GetField("m_renderTags",
                                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                            var tags = (GH_StateTagList)field.GetValue(parameter.Attributes);
                            Require(tags != null && tags.Count > 0, "Configured parameters must have state tags.");
                            var bounds = tags.BoundingBox;
                            var row = parameter.Attributes.Bounds;
                            Require(Math.Abs(bounds.Top + bounds.Height * .5f - (row.Top + row.Height * .5f)) <= 1,
                                $"{parameter.Name}: mapping/simplify icons must follow the parameter row. Tags={bounds}, row={row}, expanded={Expanded(component)}");
                        }
                        ClickArrow(component);
                    }
                }
                component.Attributes.PerformLayout();
                Capture(canvas.Document, Path.Combine(output, "state-tags.png"));
            }
            Console.WriteLine("Input/output flatten, graft and simplify state tags follow repeated compact/expanded layout changes.");
        }

        private static void CheckPlusOpenedCollapse(GH_Component component, GH_Document document)
        {
            var parameters = component.Params.Input.Concat(component.Params.Output).ToArray();
            var hidden = parameters.Where(p => p.Attributes.Bounds.IsEmpty).ToArray();
            if (hidden.Length == 0) return;
            // Reveal every available row via real plus clicks, including the last row that
            // removes the compact layout. The global expanded flag must still remain false.
            while (true)
            {
                var plus = ParameterControls(component).FirstOrDefault(c => c.Show);
                if (plus.Parameter == null) break;
                var visibleCount = parameters.Count(p => !p.Attributes.Bounds.IsEmpty);
                var e = new GH_CanvasMouseEvent(Point.Empty, plus.Center, MouseButtons.Left, 1, 0);
                Require(component.Attributes.RespondToMouseDown(null, e) == GH_ObjectResponse.Handled,
                    $"{component.Name}: plus did not reveal its parameter.");
                component.Attributes.PerformLayout();
                Require(parameters.Count(p => !p.Attributes.Bounds.IsEmpty) == visibleCount + 1,
                    $"{component.Name}: each plus click must reveal exactly one parameter.");
            }
            Require(!Expanded(component) && hidden.All(p => !p.Attributes.Bounds.IsEmpty),
                $"{component.Name}: plus must reveal all hidden input/output rows without changing the global flag.");
            foreach (var parameter in hidden)
            {
                parameter.DataMapping = GH_DataMapping.Graft;
                parameter.Reverse = parameter.Simplify = true;
            }
            var identities = parameters.Select(p => p.InstanceGuid).ToArray();
            ClickPartialCollapse(component);
            Require(!Expanded(component) && hidden.All(p => p.Attributes.Bounds.IsEmpty),
                $"{component.Name}: top arrow must collapse all plus-opened inputs and outputs, including rows with tree controls.");
            Require(hidden.All(p => p.DataMapping == GH_DataMapping.None && !p.Reverse && !p.Simplify),
                $"{component.Name}: collapsing must reset tree controls on both hidden inputs and outputs.");
            Require(identities.SequenceEqual(component.Params.Input.Concat(component.Params.Output).Select(p => p.InstanceGuid)),
                $"{component.Name}: collapsing plus-opened rows must preserve parameter identities.");
            document.UndoServer.PerformUndo();
            component.Attributes.PerformLayout();
            Require(!Expanded(component) && hidden.All(p => !p.Attributes.Bounds.IsEmpty),
                $"{component.Name}: undo must restore every plus-opened input/output row.");
            Require(hidden.All(p => p.DataMapping == GH_DataMapping.Graft && p.Reverse && p.Simplify),
                $"{component.Name}: undo must restore input and output tree controls.");
            document.UndoServer.PerformRedo();
            component.Attributes.PerformLayout();
            Require(hidden.All(p => p.Attributes.Bounds.IsEmpty),
                $"{component.Name}: redo must collapse every plus-opened input/output row.");
            Require(hidden.All(p => p.DataMapping == GH_DataMapping.None && !p.Reverse && !p.Simplify),
                $"{component.Name}: redo must reset input and output tree controls.");
        }

        private static void CheckTrailingPlusAlignment(GH_Component component)
        {
            var controls = ParameterControls(component);
            var body = ((GH_ComponentAttributes)component.Attributes).ContentBox;
            foreach (var column in new[] { component.Params.Input, component.Params.Output })
            {
                var lastVisible = column.FindLastIndex(p => !p.Attributes.Bounds.IsEmpty);
                foreach (var control in controls.Where(c => c.Show && column.Contains(c.Parameter) && column.IndexOf(c.Parameter) > lastVisible))
                    Require(control.Center.Y == body.Bottom - 2,
                        $"{component.Name}/{control.Parameter.Name}: trailing plus must align with the bottom expand arrow.");
            }
        }

        private static void CheckInputControlCollapse()
        {
            CheckControlCollapse(true);
            CheckControlCollapse(false);
        }

        private static void CheckControlCollapse(bool inputSide)
        {
            var canvas = new Canvas(expandAdvancedInputs: false);
            using (canvas.Document)
            {
                var component = (GH_Component)canvas.Ifc(inputSide ? "Object" : "Deconstruct Object", 180, 100);
                var name = inputSide ? "Tag" : "Description";
                var input = inputSide ? Canvas.Input(component, name) : Canvas.Output(component, name);
                var wired = inputSide ? Canvas.Input(component, "GlobalId") : Canvas.Output(component, "GlobalId");
                var source = canvas.Panel(0, 0, 100, 30, "Connected");
                if (inputSide) canvas.Wire(source, component, "GlobalId");
                else canvas.Wire(component, source, null, "GlobalId");
                foreach (var mapping in new[] { GH_DataMapping.Flatten, GH_DataMapping.Graft, GH_DataMapping.None })
                {
                    ClickArrow(component);
                    foreach (var parameter in new[] { input, wired })
                    {
                        parameter.DataMapping = mapping;
                        parameter.Reverse = parameter.Simplify = true;
                    }
                    ClickArrow(component);
                    component.Attributes.PerformLayout();
                    Require(input.Attributes.Bounds.IsEmpty && input.DataMapping == GH_DataMapping.None && !input.Reverse && !input.Simplify,
                        "Collapsing an unused input must hide it and clear its tree controls.");
                    Require(!wired.Attributes.Bounds.IsEmpty && wired.DataMapping == mapping && wired.Reverse && wired.Simplify,
                        "Connected input tree controls must survive collapse.");
                    canvas.Document.UndoServer.PerformUndo();
                    component.Attributes.PerformLayout();
                    Require(Expanded(component) && !input.Attributes.Bounds.IsEmpty
                        && input.DataMapping == mapping && input.Reverse && input.Simplify,
                        "Undo must restore the input and its original tree controls.");
                    canvas.Document.UndoServer.PerformRedo();
                    component.Attributes.PerformLayout();
                    Require(input.Attributes.Bounds.IsEmpty && input.DataMapping == GH_DataMapping.None && !input.Reverse && !input.Simplify,
                        "Redo must hide the input and clear its controls again.");
                    ClickParameter(component, name, true);
                    input.DataMapping = mapping;
                    input.Reverse = input.Simplify = true;
                    ClickParameter(component, name, false);
                    component.Attributes.PerformLayout();
                    Require(input.Attributes.Bounds.IsEmpty && input.DataMapping == GH_DataMapping.None && !input.Reverse && !input.Simplify,
                        "The individual minus control must also clear unused input tree controls.");
                }
            }
            Console.WriteLine($"Unused {(inputSide ? "input" : "output")} tree controls: global/individual collapse resets controls, undo/redo restores them, connected parameters retain controls.");
        }
    }
}
