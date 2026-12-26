using System;
using System.Diagnostics;
using System.Linq;
using Grasshopper.Kernel;
using Grasshopper.Kernel.Types;
using Rhino;
using Rhino.Geometry;

namespace SampleBuilder
{
    /// <summary>
    /// Cut element meshes are computed once per element and unit scale, during the solve, and shared (#55). The plugin's
    /// CutBodies.Computations counter (read by reflection: SampleBuilder does not reference the plugin) proves the reuse.
    /// </summary>
    internal static class CutBodyChecks
    {
        public static void Run()
        {
            var rhinoDoc = Builder.RhinoDocument();
            rhinoDoc.ModelUnitSystem = UnitSystem.Meters;
            var canvas = new Canvas();
            using (canvas.Document)
            {
                var hole = canvas.Ifc("Opening", 0, 0);
                Canvas.Set(hole, "Geometry", Brep.CreateFromBox(new BoundingBox(1, -0.1, 0, 2, 0.3, 2)));
                var wall = canvas.Ifc("Object", 200, 0);
                Canvas.Set(wall, "Geometry", Brep.CreateFromBox(new BoundingBox(0, 0, 0, 4, 0.2, 3)));
                canvas.Wire(hole, wall, "Openings");
                var first = canvas.Ifc("Element", 400, 0, parameter: true);
                var second = canvas.Ifc("Element", 400, 100, parameter: true);
                canvas.Wire(wall, first, null);
                canvas.Wire(wall, second, null);
                var deconstruct = (GH_Component)canvas.Ifc("Deconstruct Object", 400, 200);
                canvas.Wire(wall, deconstruct, "Object");
                canvas.Document.Enabled = true;

                var counter = Counter(wall);
                var before = counter();
                var solve = Stopwatch.StartNew();
                canvas.Document.NewSolution(true, GH_SolutionMode.Silent);
                solve.Stop();
                // The wall and its opening, each once, although five wrappers (two parameters, three outputs) hold them.
                var afterSolve = counter();
                if (afterSolve - before != 2)
                    throw new InvalidOperationException($"Cut bodies: expected 2 computations in the solve (wall, opening), got {afterSolve - before}.");

                // The first redraw only reads the shared meshes.
                var redraw = Stopwatch.StartNew();
                var boxes = new[] { wall, first, second, (IGH_DocumentObject)deconstruct }.Select(o => ((IGH_PreviewObject)o).ClippingBox).ToList();
                redraw.Stop();
                if (counter() != afterSolve || boxes.Any(b => !b.IsValid))
                    throw new InvalidOperationException($"Cut bodies: drawing computed {counter() - afterSolve} bodies, or a preview had no bounds.");

                var volume = Volume(deconstruct);
                deconstruct.ExpireSolution(false);
                canvas.Document.NewSolution(false, GH_SolutionMode.Silent);
                if (counter() != afterSolve || Math.Abs(Volume(deconstruct) - volume) > 1e-9)
                    throw new InvalidOperationException($"Cut bodies: a second Deconstruct Object solve recomputed {counter() - afterSolve} bodies or changed the result.");
                const double expected = 4 * 0.2 * 3 - 1 * 0.2 * 2;
                if (Math.Abs(volume - expected) > 1e-6)
                    throw new InvalidOperationException($"Cut bodies: cut wall volume {volume} m3, expected {expected} m3.");

                // A unit change prepares the visible previews in the new units when it happens, not on the next redraw:
                // the wall and its opening (shown by the Opening component and Deconstruct Object). The listener walks the
                // documents of Grasshopper's document server, so register this test document there.
                var previews = new[] { hole, wall, first, second, (IGH_DocumentObject)deconstruct };
                // Headless Rhino does not raise DocumentPropertiesChanged for a unit change (interactive Rhino 8 raises it
                // synchronously from the setter), so that part is reported as skipped when the event does not come.
                var unitEvents = 0;
                EventHandler<DocumentEventArgs> probe = (sender, e) => unitEvents++;
                RhinoDoc.DocumentPropertiesChanged += probe;
                Grasshopper.Instances.DocumentServer.AddDocument(canvas.Document);
                string unitResult;
                try
                {
                    var beforeUnits = counter();
                    rhinoDoc.ModelUnitSystem = UnitSystem.Millimeters;
                    if (unitEvents > 0 && counter() != beforeUnits + 2)
                        throw new InvalidOperationException($"Cut bodies: a unit change prepared {counter() - beforeUnits} bodies, expected 2.");
                    var afterUnits = counter();
                    previews.Select(o => ((IGH_PreviewObject)o).ClippingBox).ToList();
                    deconstruct.ExpireSolution(false);
                    canvas.Document.NewSolution(false, GH_SolutionMode.Silent);
                    // Without the event, the redraw computes both bodies as the fallback; the result is the same.
                    if (counter() != afterUnits + (unitEvents > 0 ? 0 : 2) || Math.Abs(Volume(deconstruct) / 1e9 - expected) > 1e-6)
                        throw new InvalidOperationException($"Cut bodies: after a unit change, drawing and solving computed {counter() - afterUnits} bodies; volume {Volume(deconstruct)} mm3.");
                    unitResult = unitEvents > 0 ? "prepared on a unit change"
                        : "unit change rebuilt on redraw (SKIPPED: headless Rhino raised no DocumentPropertiesChanged, so preparing on the event was not exercised)";
                }
                finally
                {
                    RhinoDoc.DocumentPropertiesChanged -= probe;
                    rhinoDoc.ModelUnitSystem = UnitSystem.Meters;
                }

                // A hidden component prepares nothing. Turning its preview on (as Grasshopper's Preview menu does: flag, then
                // the Preview object event) prepares it then, so the following redraw computes nothing.
                var hidden = canvas.Ifc("Object", 200, 400);
                Canvas.Set(hidden, "Geometry", Brep.CreateFromBox(new BoundingBox(0, 0, 0, 1, 1, 1)));
                ((IGH_PreviewObject)hidden).Hidden = true;
                var beforeHidden = counter();
                canvas.Document.NewSolution(false, GH_SolutionMode.Silent);
                if (counter() != beforeHidden)
                    throw new InvalidOperationException("Cut bodies: a hidden component prepared its meshes.");
                ((IGH_PreviewObject)hidden).Hidden = false;
                hidden.OnObjectChanged(GH_ObjectEventType.Preview);
                var shown = counter();
                var shownBox = ((IGH_PreviewObject)hidden).ClippingBox;
                if (shown != beforeHidden + 1 || counter() != shown || !shownBox.IsValid)
                    throw new InvalidOperationException($"Cut bodies: turning a preview on prepared {shown - beforeHidden} bodies and drawing {counter() - shown}.");

                // Removed only now: Grasshopper clears a removed document, which can then take no new objects.
                Grasshopper.Instances.DocumentServer.RemoveDocument(canvas.Document);

                Console.WriteLine($"Cut bodies: computed once per element in the solve ({solve.Elapsed.TotalMilliseconds:F0} ms), " +
                    $"first redraw bounds without computing ({redraw.Elapsed.TotalMilliseconds:F1} ms), reused by Deconstruct Object, prepared when a preview is turned on, {unitResult}; passed.");
            }
        }

        private static Func<long> Counter(IGH_DocumentObject plugin)
        {
            var property = plugin.GetType().Assembly.GetType("IfcHopper.CutBodies", true)
                .GetProperty("Computations", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public)
                ?? throw new InvalidOperationException("CutBodies.Computations is missing.");
            return () => (long)property.GetValue(null);
        }

        /// <summary>The volume of what Deconstruct Object gives, in document units: meshes, or the cut bodies of its 1.2 version cast to their meshes.</summary>
        private static double Volume(GH_Component deconstruct) =>
            Canvas.Output(deconstruct, "Geometry").VolatileData.AllData(true).Sum(g =>
            {
                if (g is GH_Mesh plain) return plain.Value.Volume();
                return g.CastTo(out Mesh mesh) && mesh != null ? mesh.Volume() : 0;
            });
    }
}
