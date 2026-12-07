using System;
using System.Diagnostics;
using System.Drawing;
using Grasshopper.GUI.Canvas;

namespace SampleBuilder
{
    internal static partial class CollapsibleInputChecks
    {
        internal static void Profile()
        {
            var definition = new Canvas(expandAdvancedInputs: false);
            using (definition.Document)
            using (var canvas = new HoverProbeCanvas { Size = new Size(1280, 900), Document = definition.Document })
            {
                for (int i = 0; i < 500; i++) definition.Ifc("Object", i % 25 * 110, i / 25 * 65);
                canvas.CreateControl();
                canvas.Viewport.Zoom = 0.6f;
                canvas.Viewport.Focus(new PointF(1320, 610));
                for (int i = 0; i < 5; i++)
                    using (canvas.GetCanvasScreenBuffer(GH_CanvasMode.Control)) { }

                var elapsed = new double[41];
                for (int i = 0; i < elapsed.Length; i++)
                {
                    var watch = Stopwatch.StartNew();
                    canvas.MoveTo(new PointF(800 + (i % 7) * 110, 475 + (i % 5) * 65));
                    using (canvas.GetCanvasScreenBuffer(GH_CanvasMode.Control)) { }
                    elapsed[i] = watch.Elapsed.TotalMilliseconds;
                }
                Array.Sort(elapsed);
                Console.WriteLine($"500-component canvas, mouse move and frame: median {elapsed[20]:F2} ms, 95th percentile {elapsed[38]:F2} ms.");
            }
        }
    }
}
