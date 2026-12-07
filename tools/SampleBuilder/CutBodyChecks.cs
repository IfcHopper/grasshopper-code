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

                // A new unit scale rebuilds the entries, in the new units: the wall, and the opening its Openings output prepares.
                try
                {
                    rhinoDoc.ModelUnitSystem = UnitSystem.Millimeters;
                    deconstruct.ExpireSolution(false);
                    canvas.Document.NewSolution(false, GH_SolutionMode.Silent);
                    if (counter() != afterSolve + 2 || Math.Abs(Volume(deconstruct) / 1e9 - expected) > 1e-6)
                        throw new InvalidOperationException($"Cut bodies: a unit change gave {counter() - afterSolve} computations and volume {Volume(deconstruct)} mm3.");
                }
                finally
                {
                    rhinoDoc.ModelUnitSystem = UnitSystem.Meters;
                }

                // A hidden component prepares nothing; drawing it anyway computes the missing body as the documented fallback.
                var hidden = canvas.Ifc("Object", 200, 400);
                Canvas.Set(hidden, "Geometry", Brep.CreateFromBox(new BoundingBox(0, 0, 0, 1, 1, 1)));
                ((IGH_PreviewObject)hidden).Hidden = true;
                var beforeHidden = counter();
                canvas.Document.NewSolution(false, GH_SolutionMode.Silent);
                if (counter() != beforeHidden)
                    throw new InvalidOperationException("Cut bodies: a hidden component prepared its meshes.");

                Console.WriteLine($"Cut bodies: computed once per element in the solve ({solve.Elapsed.TotalMilliseconds:F0} ms), " +
                    $"first redraw bounds without computing ({redraw.Elapsed.TotalMilliseconds:F1} ms), reused by Deconstruct Object, rebuilt on a unit change; passed.");
            }
        }

        private static Func<long> Counter(IGH_DocumentObject plugin)
        {
            var property = plugin.GetType().Assembly.GetType("IfcHopper.Components.CutBodies", true)
                .GetProperty("Computations", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public)
                ?? throw new InvalidOperationException("CutBodies.Computations is missing.");
            return () => (long)property.GetValue(null);
        }

        private static double Volume(GH_Component deconstruct) =>
            Canvas.Output(deconstruct, "Geometry").VolatileData.AllData(true).OfType<GH_Mesh>().Sum(m => m.Value.Volume());
    }
}
