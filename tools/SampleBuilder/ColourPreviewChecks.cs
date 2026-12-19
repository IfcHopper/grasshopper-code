using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using Grasshopper.Kernel;
using Grasshopper.Kernel.Data;
using Grasshopper.Kernel.Parameters;
using Grasshopper.Kernel.Types;
using IfcHopper.Core.Model;
using Rhino;
using Rhino.DocObjects;

using static SampleBuilder.HostCheck;

namespace SampleBuilder
{
    /// <summary>
    /// Colour Preview draws the shared cut meshes of IFC objects in their IFC colours: mesh style, else material colour, else the
    /// Fallback input or the standard preview. Read through reflection, since SampleBuilder does not reference the plugin.
    /// </summary>
    internal static class ColourPreviewChecks
    {
        private static readonly Colour Styled = new Colour(.8, .1, .1, .5);
        private static readonly Colour MaterialColour = new Colour(.1, .6, .2);
        private static readonly Colour PartColour = new Colour(.1, .2, .9);

        public static void Run()
        {
            var rhinoDoc = Builder.RhinoDocument();
            rhinoDoc.ModelUnitSystem = UnitSystem.Meters;
            var canvas = new Canvas();
            using (canvas.Document)
            {
                // A wall with a styled mesh and an unstyled one that takes its material colour, an unstyled slab, and an assembly
                // without geometry whose part is styled. The slab and the assembly are reached through their storey.
                var wall = new Element("Wall", "IfcWall");
                wall.SetMaterial(new IfcHopper.Core.Model.Material("Concrete") { Colour = MaterialColour });
                wall.Geometry.Add(Triangle(0, Styled));
                wall.Geometry.Add(Triangle(2, null));
                var slab = new Element("Slab", "IfcSlab");
                slab.Geometry.Add(Triangle(4, null));
                var plate = new Element("Plate", "IfcPlate");
                plate.Geometry.Add(Triangle(6, PartColour));
                var assembly = new Element("Stand", "IfcElementAssembly");
                assembly.Parts.Add(plate);
                var storey = new Storey("Level 0");
                storey.Elements.Add(slab);
                storey.Elements.Add(assembly);

                var source = canvas.Add(new Param_GenericObject(), 0, 0);
                source.PersistentData.Append(new GH_ObjectWrapper(wall), new GH_Path(0));
                source.PersistentData.Append(null, new GH_Path(0));
                source.PersistentData.Append(new GH_ObjectWrapper(wall), new GH_Path(1));
                source.PersistentData.Append(new GH_ObjectWrapper(storey), new GH_Path(1));
                source.PersistentData.Append(new GH_ObjectWrapper(new ElementType("Type", "IfcWallType")), new GH_Path(2));
                source.PersistentData.Append(new GH_String("Not an object"), new GH_Path(2));
                var preview = (GH_Component)canvas.Ifc("Colour Preview", 300, 0);
                canvas.Wire(source, preview, "Objects");
                canvas.Document.Enabled = true;

                var counter = Counter(preview);
                for (int solve = 0; solve < 2; solve++)
                {
                    canvas.Document.NewSolution(true, GH_SolutionMode.Silent);
                    Require(Count(preview) == 4, $"Colour Preview: expected 4 elements (wall, slab, stand, plate; the wall once), got {Count(preview)}.");
                    var colours = Colours(preview);
                    Require(colours.Count == 4 && colours.All(c => c.Meshes == 1), "Colour Preview: expected one mesh in each of four colours: " + Describe(colours));
                    Require(colours.Any(c => c.Colour.ToArgb() == Color.FromArgb(128, 204, 26, 26).ToArgb()), "Colour Preview lost the styled colour or its transparency: " + Describe(colours));
                    Require(colours.Any(c => c.Colour.ToArgb() == Color.FromArgb(255, 26, 153, 51).ToArgb()), "Colour Preview did not use the material colour for an unstyled mesh: " + Describe(colours));
                    Require(colours.Any(c => c.Colour.ToArgb() == Color.FromArgb(255, 26, 51, 230).ToArgb()), "Colour Preview did not draw the part of an assembly: " + Describe(colours));
                    Require(colours.Any(c => c.Colour.IsEmpty), "Colour Preview did not leave the unstyled slab to the standard preview: " + Describe(colours));
                    var warnings = preview.RuntimeMessages(GH_RuntimeMessageLevel.Warning).ToList();
                    Require(warnings.Count == 2 && warnings.Any(w => w.Contains("element type")) && warnings.Any(w => w.Contains("not an IFC object")),
                        "Colour Preview: expected warnings for the element type and the text: " + string.Join(" | ", warnings));
                    Require(preview.ClippingBox.IsValid, "Colour Preview has no clipping box.");
                }

                Canvas.Set(preview, "Fallback", Color.FromArgb(255, 250, 200, 0));
                canvas.Document.NewSolution(true, GH_SolutionMode.Silent);
                var withFallback = Colours(preview);
                Require(withFallback.Count == 4 && !withFallback.Any(c => c.Colour.IsEmpty) && withFallback.Any(c => c.Colour.ToArgb() == Color.FromArgb(255, 250, 200, 0).ToArgb()),
                    "Colour Preview did not draw unstyled meshes in the Fallback colour: " + Describe(withFallback));

                // Baking bakes the wall, the slab and the stand (with its plate), with their IFC colours.
                var baked = new List<Guid>();
                ((IGH_BakeAwareObject)preview).BakeGeometry(rhinoDoc, baked);
                Require(baked.Count == 3, $"Colour Preview baked {baked.Count} objects instead of 3.");
                var bakedWall = rhinoDoc.Objects.FindId(baked[0]);
                Require(bakedWall.Attributes.Name == "Wall" && bakedWall.Attributes.ColorSource == ObjectColorSource.ColorFromObject
                    && bakedWall.Attributes.ObjectColor.R == 204 && bakedWall.Attributes.ObjectColor.G == 26 && bakedWall.Attributes.ObjectColor.B == 26, "Colour Preview baked the wall without its IFC colour.");
                foreach (var id in baked) rhinoDoc.Objects.Delete(id, true);

                // A hidden preview prepares nothing; turning it on prepares the new elements before the next redraw.
                var hiddenWall = new Element("Hidden wall", "IfcWall");
                hiddenWall.Geometry.Add(Triangle(8, Styled));
                source.PersistentData.Clear();
                source.PersistentData.Append(new GH_ObjectWrapper(hiddenWall));
                preview.Hidden = true;
                var before = counter();
                source.ExpireSolution(false);
                canvas.Document.NewSolution(false, GH_SolutionMode.Silent);
                Require(counter() == before, "A hidden Colour Preview computed cut bodies.");
                preview.Hidden = false;
                preview.OnObjectChanged(GH_ObjectEventType.Preview);
                Require(counter() == before + 1, $"Turning Colour Preview on computed {counter() - before} cut bodies instead of 1.");
            }
            Console.WriteLine("Colour Preview checks passed.");
        }

        private static MeshGeometry Triangle(double x, Colour colour) => new MeshGeometry(
            new[] { new[] { x, 0.0, 0.0 }, new[] { x + 1, 0.0, 0.0 }, new[] { x, 1.0, 0.0 } }, new[] { new[] { 0, 1, 2 } }, colour: colour);

        private static int Count(GH_Component preview) =>
            (int)preview.GetType().GetProperty("PreviewElementCount", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).GetValue(preview);

        private static List<(Color Colour, int Meshes)> Colours(GH_Component preview) =>
            ((IEnumerable<(Color, int)>)preview.GetType().GetMethod("PreviewColours", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                .Invoke(preview, null)).ToList();

        private static string Describe(IEnumerable<(Color Colour, int Meshes)> colours) =>
            string.Join(", ", colours.Select(c => (c.Colour.IsEmpty ? "standard" : $"ARGB({c.Colour.A},{c.Colour.R},{c.Colour.G},{c.Colour.B})") + $" x{c.Meshes}"));

        private static Func<long> Counter(IGH_DocumentObject plugin)
        {
            var property = plugin.GetType().Assembly.GetType("IfcHopper.CutBodies", true)
                .GetProperty("Computations", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public)
                ?? throw new InvalidOperationException("CutBodies.Computations is missing.");
            return () => (long)property.GetValue(null);
        }
    }
}
