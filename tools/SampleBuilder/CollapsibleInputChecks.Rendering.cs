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
        private static void CheckCanvasHover()
        {
            var definition = new Canvas(expandAdvancedInputs: false);
            using (definition.Document)
            {
                var component = (GH_Component)definition.Ifc("Object", 180, 100);
                var attributes = component.Attributes;
                var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
                // Observe the same hover radius the renderer consumes, not just the distance formula.
                var radius = attributes.GetType().GetField("_hoverRadius", flags);
                var subscription = attributes.GetType().GetField("_hoverCanvas", flags);
                Require(radius != null && subscription != null, "Missing canvas-hover state.");
                var box = ((GH_ComponentAttributes)attributes).ContentBox;
                var center = new PointF(box.Left + box.Width * 0.5f, box.Bottom - 2);
                using (var canvas = new HoverProbeCanvas { Size = new Size(800, 650), Document = definition.Document })
                {
                    canvas.CreateControl();
                    canvas.Viewport.Zoom = 4;
                    canvas.Viewport.Focus(center);
                    DrawFrame();
                    Require(ReferenceEquals(subscription.GetValue(attributes), canvas), "Rendering must attach canvas-level hover tracking.");
                    CheckParameterHover(true);
                    using (var export = new GH_Canvas { Size = new Size(800, 650), Document = definition.Document })
                    {
                        export.CreateControl();
                        export.Viewport.Focus(center);
                        using (export.GetCanvasScreenBuffer(GH_CanvasMode.Export)) { }
                        Require(ReferenceEquals(subscription.GetValue(attributes), canvas), "An export must not replace the interactive canvas subscription.");
                        export.Document = null;
                    }
                    Require(ReferenceEquals(subscription.GetValue(attributes), canvas), "Export cleanup must not detach the interactive canvas.");
                    foreach (var sample in new[]
                    {
                        (12f, 0f, 1.5f), (-12f, 0f, 1.5f), (0f, 12f, 1.5f), (0f, -12f, 1.5f),
                        (6f, 0f, 2.25f), (-6f, 0f, 2.25f), (0f, 6f, 2.25f), (0f, -6f, 2.25f),
                        (3f, 4f, 2.5f), (-3f, 4f, 2.5f), (3f, -4f, 2.5f), (-3f, -4f, 2.5f), (0f, 3f, 3f), (0f, 0f, 3f)
                    })
                    {
                        var point = new PointF(center.X + sample.Item1, center.Y + sample.Item2);
                        canvas.MoveTo(point);
                        Require(Math.Abs((float)radius.GetValue(attributes) - sample.Item3) < 0.02f,
                            $"Canvas hover radius {(float)radius.GetValue(attributes)} is incorrect for approach offset ({sample.Item1}, {sample.Item2}); expected {sample.Item3}.");
                    }
                    var below = new PointF(center.X, center.Y + 6);
                    Require(!attributes.Bounds.Contains(below), "The hover regression must include a point outside the component.");
                    canvas.MoveTo(below);
                    Require(Math.Abs((float)radius.GetValue(attributes) - 2.25f) < 0.02f, "Approaching from below must grow the button outside component bounds.");
                    canvas.LeaveCanvas();
                    Require((float)radius.GetValue(attributes) == 1.5f, "Leaving the canvas must restore resting size.");

                    ClickArrow(component);
                    attributes.PerformLayout();
                    box = ((GH_ComponentAttributes)attributes).ContentBox;
                    center = new PointF(box.Left + box.Width * 0.5f, box.Top);
                    canvas.Viewport.Focus(center);
                    DrawFrame();
                    CheckParameterHover(false);
                    var above = new PointF(center.X, center.Y - 6);
                    Require(!attributes.Bounds.Contains(above), "The collapse-hover regression must approach from outside the top edge.");
                    canvas.MoveTo(above);
                    Require(Math.Abs((float)radius.GetValue(attributes) - 2.25f) < 0.02f, "The top collapse button must grow when approached from above.");

                    using (var other = new GH_Document())
                    {
                        canvas.Document = other;
                        Require(subscription.GetValue(attributes) == null, "Document switching must detach hover handlers.");
                        canvas.Document = definition.Document;
                    }
                    DrawFrame();
                    definition.Document.RemoveObject(component, false);
                    Require(subscription.GetValue(attributes) == null, "Removing a component must detach hover handlers.");
                    definition.Document.AddObject(component, false);
                    DrawFrame();
                    Require(ReferenceEquals(subscription.GetValue(attributes), canvas), "A rendered component must reattach after re-addition.");

                    void DrawFrame()
                    {
                        using (canvas.GetCanvasScreenBuffer(GH_CanvasMode.Control)) { }
                    }

                    void CheckParameterHover(bool show)
                    {
                        var controls = ParameterControls(component);
                        var index = Array.FindIndex(controls, control => control.Parameter.Name == "Description" && control.Show == show);
                        Require(index >= 0, "Missing native-position parameter control.");
                        var point = controls[index].Center;
                        var radii = attributes.GetType().GetField("_parameterRadii", flags);
                        foreach (var offset in new[] { (6f, 0f), (-6f, 0f), (0f, 6f), (0f, -6f) })
                        {
                            canvas.MoveTo(new PointF(point.X + offset.Item1, point.Y + offset.Item2));
                            Require(Math.Abs(((float[])radii.GetValue(attributes))[index] - 2.25f) < .02f,
                                "Parameter +/- hover sizing must match native controls from every direction.");
                        }
                        canvas.MoveTo(point);
                        Require(((float[])radii.GetValue(attributes))[index] == 3f, "Parameter +/- maximum radius must be 3.");
                        canvas.LeaveCanvas();
                        Require(((float[])radii.GetValue(attributes))[index] == 1.5f, "Parameter +/- must reset on mouse leave.");
                    }
                }
                Require(subscription.GetValue(attributes) == null, "Disposing the canvas must detach hover handlers.");
            }
            Console.WriteLine("Canvas hover: cardinal/diagonal approaches, outside bottom/top edge growth, mouse leave and subscription cleanup passed.");
        }

        private static void CheckZoomRendering(string output)
        {
            var sunglassesPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "Grasshopper", "Libraries", "sunglasses.gha");
            System.Reflection.MethodInfo richCapsules = null;
            if (File.Exists(sunglassesPath))
            {
                var assembly = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name.Equals("sunglasses", StringComparison.OrdinalIgnoreCase))
                    ?? System.Reflection.Assembly.Load(File.ReadAllBytes(sunglassesPath));
                richCapsules = assembly.GetType("Sunglasses.Drawing")?.GetMethod("PaintRichedCapsules");
                Require(richCapsules != null, "Installed Sunglasses has no rich-capsule rendering entry point.");
            }
            var definition = new Canvas(expandAdvancedInputs: false);
            using (definition.Document)
            {
                foreach (var name in new[] { "Object", "Deconstruct Object" })
                {
                    var component = (GH_Component)definition.Ifc(name, 180, 100);
                    foreach (var expanded in new[] { false, true })
                    {
                        if (expanded) ClickArrow(component);
                        var content = ((GH_ComponentAttributes)component.Attributes).ContentBox;
                        var control = expanded ? ParameterControls(component).Last(c => !c.Show) : ParameterControls(component).Last(c => c.Show);
                        using (var canvas = new HoverProbeCanvas { Size = new Size(1000, 700), Document = definition.Document })
                        {
                            canvas.CreateControl();
                            foreach (var zoom in new[] { 1f, 4f, 6f, 10f, 20f })
                            {
                                canvas.Viewport.Zoom = zoom;
                                canvas.Viewport.Focus(new PointF(control.Center.X * zoom, control.Center.Y * zoom));
                                canvas.MoveTo(new PointF(control.Center.X + 20, control.Center.Y + 20));
                                // GH fades interactive controls over successive frames. Compare
                                // settled frames, rather than two different animation alphas.
                                for (var frame = 0; frame < 64; frame++)
                                {
                                    using (canvas.GetCanvasScreenBuffer(GH_CanvasMode.Control)) { }
                                    if (GH_Canvas.ZoomFadeHigh == 255) break;
                                    System.Threading.Thread.Sleep(10);
                                    Application.DoEvents();
                                }
                                using (var baseline = canvas.GetCanvasScreenBuffer(GH_CanvasMode.Control))
                                {
                                    canvas.CanvasPostPaintObjects += PaintDecoration;
                                    if (richCapsules != null)
                                    {
                                        var fade = (GH_FadeAnimation)richCapsules.DeclaringType.GetProperty("Fade").GetValue(null);
                                        for (var frame = 0; zoom >= fade.Threshold && frame < 128; frame++)
                                        {
                                            using (canvas.GetCanvasScreenBuffer(GH_CanvasMode.Control)) { }
                                            if (fade.FadeAlpha == 255) break;
                                            System.Threading.Thread.Sleep(10);
                                            Application.DoEvents();
                                        }
                                        Require(zoom < fade.Threshold || fade.FadeAlpha == 255,
                                            $"Sunglasses high-zoom decoration must finish fading in: zoom={zoom}, threshold={fade.Threshold}, alpha={fade.FadeAlpha}, duration={fade.Duration}.");
                                    }
                                    using (var decorated = canvas.GetCanvasScreenBuffer(GH_CanvasMode.Control))
                                    {
                                        // The circle's two sides must survive the later decoration,
                                        // including a minus that lies on the edge of a parameter panel.
                                        foreach (var offset in new[] { -.9f, .9f })
                                        {
                                            var point = canvas.Viewport.ProjectPoint(new PointF(control.Center.X + offset, control.Center.Y));
                                            var x = (int)Math.Round(point.X);
                                            var y = (int)Math.Round(point.Y);
                                            Require(x >= 0 && x < baseline.Width && y >= 0 && y < baseline.Height,
                                                $"Zoom probe outside bitmap: {name}, expanded={expanded}, zoom={zoom}, point={point}, size={baseline.Size}, center={control.Center}.");
                                            Require(baseline.GetPixel(x, y).ToArgb() == decorated.GetPixel(x, y).ToArgb(),
                                                $"{name}: {(expanded ? "minus" : "plus")} is obscured at zoom {zoom}, at {point}, baseline={baseline.GetPixel(x, y)}, decorated={decorated.GetPixel(x, y)}.");
                                        }
                                        var border = canvas.Viewport.ProjectPoint(new PointF(control.Center.X + 4, component.Attributes.Bounds.Bottom));
                                        var borderX = (int)Math.Round(border.X);
                                        var borderY = (int)Math.Round(border.Y);
                                        if (borderX >= 0 && borderX < baseline.Width && borderY >= 0 && borderY < baseline.Height)
                                            Require(baseline.GetPixel(borderX, borderY).ToArgb() == decorated.GetPixel(borderX, borderY).ToArgb(),
                                                $"{name}: capsule bottom border is damaged at zoom {zoom}.");
                                        if (zoom == 20)
                                            decorated.Save(Path.Combine(output, $"zoom-{name.Replace(' ', '-')}-{expanded}.png"), System.Drawing.Imaging.ImageFormat.Png);
                                    }
                                    canvas.CanvasPostPaintObjects -= PaintDecoration;
                                }
                            }
                            canvas.Document = null;
                        }
                        if (expanded) ClickArrow(component);

                        void PaintDecoration(GH_Canvas canvas)
                        {
                            // Exercise the installed overlay without changing its user settings.
                            // A simple opaque repaint also guarantees coverage without Sunglasses.
                            if (richCapsules != null)
                                richCapsules.Invoke(null, new object[] { canvas, new IGH_DocumentObject[] { component } });
                            else
                                canvas.Graphics.FillRectangle(Brushes.LightGray, content);
                        }
                    }
                    definition.Document.RemoveObject(component, false);
                }
            }
            Console.WriteLine($"Zoom controls: input/output plus/minus survive post-object decoration at 100–2000% ({(richCapsules == null ? "synthetic overlay; Sunglasses unavailable" : "installed Sunglasses")}).");
        }

        private static void CheckOverlappingBorders()
        {
            var definition = new Canvas(expandAdvancedInputs: false);
            using (definition.Document)
            {
                var rear = (GH_Component)definition.Ifc("Deconstruct Object", 180, 100);
                var front = (GH_Component)definition.Ifc("Deconstruct Facility", 180, 100);
                foreach (var expanded in new[] { false, true })
                {
                    if (expanded) { ClickArrow(rear); ClickArrow(front); }
                    rear.Attributes.PerformLayout();
                    front.Attributes.PerformLayout();
                    // Cover the rear's right edge with a foreground object, as in issue #33.
                    var bounds = rear.Attributes.Bounds;
                    var frontBounds = front.Attributes.Bounds;
                    front.Attributes.Pivot = new PointF(front.Attributes.Pivot.X + bounds.Right - frontBounds.Left - 8,
                        front.Attributes.Pivot.Y + bounds.Top - frontBounds.Top);
                    front.Attributes.ExpireLayout();
                    front.Attributes.PerformLayout();
                    using (var canvas = new HoverProbeCanvas { Size = new Size(1000, 700), Document = definition.Document })
                    {
                        canvas.CreateControl();
                        foreach (var zoom in new[] { 1f, 4f, 10f })
                        {
                            var probe = new PointF(bounds.Right, bounds.Top + 8);
                            Require(front.Attributes.Bounds.Contains(probe), "Foreground must cover the rear border probe.");
                            canvas.Viewport.Zoom = zoom;
                            canvas.Viewport.Focus(new PointF(probe.X * zoom, probe.Y * zoom));
                            // A solid foreground decoration makes occlusion independent of native
                            // text caches, selection palette and optional Sunglasses installation.
                            canvas.CanvasPostPaintObjects += PaintForeground;
                            using (var capture = canvas.GetCanvasScreenBuffer(GH_CanvasMode.Control))
                            {
                                var pixel = canvas.Viewport.ProjectPoint(probe);
                                Require(capture.GetPixel((int)Math.Round(pixel.X), (int)Math.Round(pixel.Y)).ToArgb() == Color.Magenta.ToArgb(),
                                    $"Rear border repainted over foreground: expanded={expanded}, zoom={zoom}.");
                            }
                            canvas.CanvasPostPaintObjects -= PaintForeground;
                        }
                        canvas.Document = null;
                    }
                }
                void PaintForeground(GH_Canvas canvas) => canvas.Graphics.FillRectangle(Brushes.Magenta, front.Attributes.Bounds);
            }
            Console.WriteLine("Overlapping borders: foreground occlusion survives late outlines in compact/expanded layouts at 100–1000%.");
        }

        private sealed class HoverProbeCanvas : GH_Canvas
        {
            public void MoveTo(PointF point)
            {
                var projected = Viewport.ProjectPoint(point);
                OnMouseMove(new MouseEventArgs(MouseButtons.None, 0, (int)Math.Round(projected.X), (int)Math.Round(projected.Y), 0));
            }
            public void LeaveCanvas() => OnMouseLeave(EventArgs.Empty);
        }
    }
}
