using System;
using System.Linq;
using System.IO;
using Grasshopper.Kernel;
using Grasshopper.Kernel.Parameters;
using IfcHopper.Core.Model;

namespace SampleBuilder
{
    internal static class RuntimeMessageChecks
    {
        public static void Run()
        {
            var canvas = new Canvas();
            using (canvas.Document)
            {
                var element = canvas.Ifc("Object", 0, 0);
                var site = canvas.Ifc("Site", 0, 0);
                var project = canvas.Ifc("Project", 0, 0);
                var source = canvas.Add(new Param_GenericObject(), 0, 0);
                var deconstruct = (GH_Component)canvas.Ifc("Deconstruct Object", 300, 0);
                canvas.Wire(source, deconstruct, "Object");
                var material = (GH_Component)canvas.Ifc("Material", 300, 200);
                canvas.Document.Enabled = true;

                for (int pass = 0; pass < 4; pass++)
                {
                    source.RemoveAllSources();
                    if (pass != 2) source.AddSource(Canvas.Output(element));
                    if (pass == 1 || pass == 2)
                    {
                        source.AddSource(Canvas.Output(site));
                        source.AddSource(Canvas.Output(project));
                    }
                    Canvas.Set(material, "Name", pass == 1 ? new object[] { "Valid material", " " }
                        : pass == 2 ? new object[] { " " } : new object[] { "Valid material" });
                    canvas.Document.NewSolution(true, GH_SolutionMode.Silent);
                    Check(deconstruct, pass, "typed conversion");
                    Check(material, pass, "iteration validation");
                }

                CheckNullChildItems(canvas);
                CheckUnitsPerItem(canvas);
                CheckInternalisedInputs(canvas);
                CheckEmptyEdits(canvas);

                // A path is published before writing. It must not downgrade a failed file operation.
                var model = canvas.Ifc("Model", 0, 0);
                canvas.Wire(project, model, "Project");
                var write = (GH_Component)canvas.Ifc("Write IFC", 0, 0);
                canvas.Wire(model, write, "Model");
                var blockedDirectory = Path.GetTempFileName();
                try
                {
                    Canvas.Set(write, "Directory", blockedDirectory);
                    Canvas.Set(write, "Write", true);
                    canvas.Document.NewSolution(true, GH_SolutionMode.Silent);
                    if (write.RuntimeMessageLevel != GH_RuntimeMessageLevel.Error
                        || write.RuntimeMessages(GH_RuntimeMessageLevel.Error).Count == 0)
                        throw new InvalidOperationException("Failed IFC write must retain its error despite its Path output.");
                }
                finally { File.Delete(blockedDirectory); }

                var clean = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".ifc");
                var invalid = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".ifc");
                try
                {
                    IfcHopper.Core.IO.IfcBackend.Writer.Write(
                        new IfcHopper.Core.Model.IfcHopperModel(new IfcHopper.Core.Model.Project()), clean);
                    var text = File.ReadAllText(clean);
                    File.WriteAllText(invalid, text.Insert(text.LastIndexOf("ENDSEC;", StringComparison.Ordinal),
                        "#900001=IFCSTRUCTURALMEMBER('0000000000000000000001',$,'Invalid',$,$,$,$);\n"));
                    var read = (GH_Component)canvas.Ifc("Read IFC", 0, 0);
                    for (int pass = 0; pass < 3; pass++)
                    {
                        Canvas.Set(read, "Path", pass < 2 ? invalid : clean);
                        canvas.Document.NewSolution(true, GH_SolutionMode.Silent);
                        var warnings = read.RuntimeMessages(GH_RuntimeMessageLevel.Warning);
                        if (!read.Params.Output[0].VolatileData.AllData(true).Any(v => v != null && v.IsValid)
                            || (pass < 2 ? !warnings.Any(w => w.Contains("IfcStructuralMember: 1")) : warnings.Count != 0)
                            || read.RuntimeMessages(GH_RuntimeMessageLevel.Error).Count != 0)
                            throw new InvalidOperationException($"Read IFC omission warning or recovery failed on pass {pass}.");
                    }
                }
                finally { File.Delete(clean); File.Delete(invalid); }
            }
            Console.WriteLine("Runtime message checks passed: valid/mixed/invalid/recovered input conversions, solve iterations and null child items.");
        }

        private static void CheckEmptyEdits(Canvas canvas)
        {
            var project = canvas.Ifc("Project", 0, 0);
            var geo = canvas.Ifc("Georeference", 0, 0);
            Canvas.Set(project, "Description", "Existing description");
            Canvas.Set(geo, "CRS", "EPSG:32632");
            canvas.Wire(geo, project, "Georeference");
            var modify = (GH_Component)canvas.Ifc("Modify Project", 0, 0);
            canvas.Wire(project, modify, "Project");
            canvas.Document.NewSolution(true, GH_SolutionMode.Silent);
            var unchanged = Canvas.Output(modify).VolatileData.AllData(true).Single().ScriptVariable() as Project;
            if (unchanged?.Georeference == null || unchanged.Description != "Existing description")
                throw new InvalidOperationException("Unwired Modify Project inputs must preserve Description and Georeference.");

            var empty = canvas.Add(new Param_GenericObject(), 0, 0);
            canvas.Wire(empty, modify, "Description");
            canvas.Wire(empty, modify, "Georeference");
            canvas.Document.NewSolution(true, GH_SolutionMode.Silent);
            var cleared = Canvas.Output(modify).VolatileData.AllData(true).Single().ScriptVariable() as Project;
            if (cleared == null || cleared.Description != null || cleared.Georeference != null)
                throw new InvalidOperationException("Supplied empty inputs must remove Description and Georeference.");

            canvas.Wire(empty, modify, "Name");
            canvas.Document.NewSolution(true, GH_SolutionMode.Silent);
            if (!modify.RuntimeMessages(GH_RuntimeMessageLevel.Error).Any(message => message.Contains("Name cannot be empty.")))
                throw new InvalidOperationException("An empty required Name edit must report an error.");
        }

        /// <summary>
        /// A modify component must not replace a child list that contains an empty item (#44): on write-back the children left
        /// out would be deleted. A failed Space yields a null item; merged with a valid one, Modify Storey must error and output
        /// nothing, recover once the failed source is removed, and error again when it returns (no stale output).
        /// </summary>
        private static void CheckNullChildItems(Canvas canvas)
        {
            var storey = canvas.Ifc("Storey", 0, 400);
            var valid = canvas.Ifc("Space", 0, 400);
            Canvas.Set(valid, "Name", "Room A");
            var failed = (GH_Component)canvas.Ifc("Space", 0, 400);
            Canvas.Set(failed, "Name", " ");
            var spaces = canvas.Add(new Param_GenericObject(), 0, 400);
            var modify = (GH_Component)canvas.Ifc("Modify Storey", 300, 400);
            canvas.Wire(storey, modify, "Storey");
            canvas.Wire(spaces, modify, "Spaces");

            for (int pass = 0; pass < 3; pass++)
            {
                bool withFailed = pass != 1;
                spaces.RemoveAllSources();
                spaces.AddSource(Canvas.Output(valid));
                if (withFailed) spaces.AddSource(Canvas.Output(failed));
                canvas.Document.NewSolution(true, GH_SolutionMode.Silent);

                if (withFailed && failed.RuntimeMessages(GH_RuntimeMessageLevel.Error).Count == 0)
                    throw new InvalidOperationException("Null child items: the failing Space no longer fails, so the check tests nothing.");
                var outputs = Canvas.Output(modify).VolatileData.AllData(true)
                    .Where(g => g != null && g.IsValid).Select(g => g.ScriptVariable()).OfType<IfcHopper.Core.Model.Storey>().ToList();
                var errors = modify.RuntimeMessages(GH_RuntimeMessageLevel.Error);
                bool ok = withFailed
                    ? outputs.Count == 0 && errors.Any(e => e.StartsWith("Spaces: item 1 is empty or invalid", StringComparison.Ordinal))
                    : errors.Count == 0 && outputs.Count == 1 && outputs[0].Spaces.Count == 1;
                if (!ok)
                    throw new InvalidOperationException($"Null child items, pass {pass}: outputs={outputs.Count}, errors={string.Join("; ", errors)}.");
            }
        }

        /// <summary>
        /// Units must decide validity per iteration (#45): Length = [mm, xx, m] outputs units for items 0 and 2, an empty
        /// item 1 and one message for 'xx'. The error becomes a warning because other items succeeded (partial failure, #20).
        /// </summary>
        private static void CheckUnitsPerItem(Canvas canvas)
        {
            var units = (GH_Component)canvas.Ifc("Units", 0, 600);
            Canvas.Set(units, "Length", "mm", "xx", "m");
            canvas.Document.NewSolution(true, GH_SolutionMode.Silent);

            var items = Canvas.Output(units).VolatileData.AllData(false).ToList();
            var lengths = items.Select(g => g != null && g.IsValid ? (g.ScriptVariable() as IfcHopper.Core.Model.Units)?.Length?.Symbol : null).ToList();
            var messages = units.RuntimeMessages(GH_RuntimeMessageLevel.Warning).Concat(units.RuntimeMessages(GH_RuntimeMessageLevel.Error)).ToList();
            bool ok = lengths.Count == 3 && lengths[0] == "mm" && lengths[1] == null && lengths[2] == "m"
                && messages.Count == 1 && messages[0].Contains("'xx'");
            if (!ok)
                throw new InvalidOperationException($"Units per item: lengths=[{string.Join(", ", lengths)}], messages={string.Join("; ", messages)}.");
        }

        /// <summary>
        /// Internalised data counts as supplied on modify inputs (#50): internalised geometry on Modify Object replaces the body,
        /// and an internalised context on Modify Project replaces the context list.
        /// </summary>
        private static void CheckInternalisedInputs(Canvas canvas)
        {
            var unit = new Rhino.Geometry.Interval(0, 1);
            var big = new Rhino.Geometry.Interval(0, 3);
            var element = canvas.Ifc("Object", 0, 800);
            Canvas.Set(element, "Geometry", new Rhino.Geometry.Box(Rhino.Geometry.Plane.WorldXY, unit, unit, unit).ToBrep());
            var modify = (GH_Component)canvas.Ifc("Modify Object", 300, 800);
            canvas.Wire(element, modify, "Object");
            Canvas.Set(modify, "Geometry", new Rhino.Geometry.Box(Rhino.Geometry.Plane.WorldXY, big, big, big).ToBrep());

            var project = canvas.Ifc("Project", 0, 1000);
            var context = canvas.Ifc("Context", 0, 1000);
            Canvas.Set(context, "Identifiers", "Axis");
            canvas.Document.NewSolution(true, GH_SolutionMode.Silent);
            var contextGoo = Canvas.Output(context).VolatileData.AllData(true).Single();
            var modifyProject = (GH_Component)canvas.Ifc("Modify Project", 300, 1000);
            canvas.Wire(project, modifyProject, "Project");
            Canvas.Set(modifyProject, "Contexts", contextGoo);
            canvas.Document.NewSolution(true, GH_SolutionMode.Silent);

            double Extent(IGH_DocumentObject obj)
            {
                var edited = (IfcHopper.Core.Model.Element)Canvas.Output(obj).VolatileData.AllData(true).Single().ScriptVariable();
                var x = edited.Body.SelectMany(g => g.ToMesh().Vertices).Select(v => v[0]).ToList();
                return x.Max() - x.Min();
            }
            double original = Extent(element), replaced = Extent(modify);
            if (Math.Abs(replaced - 3 * original) > 1e-6 * replaced)
                throw new InvalidOperationException($"Internalised geometry on Modify Object was ignored: extent {replaced} instead of {3 * original}.");

            var contexts = ((IfcHopper.Core.Model.Project)Canvas.Output(modifyProject).VolatileData.AllData(true).Single().ScriptVariable()).Contexts;
            if (contexts.Count != 1 || contexts[0].SubContexts.Select(s => s.Identifier).SingleOrDefault() != "Axis")
                throw new InvalidOperationException($"Internalised contexts on Modify Project were ignored: {contexts.Count} contexts, " +
                    string.Join(", ", contexts.SelectMany(c => c.SubContexts).Select(s => s.Identifier)) + ".");
        }

        private static void Check(GH_Component component, int pass, string scenario)
        {
            bool output = component.Params.Output.Any(p => p.VolatileData.AllData(true).Any(item => item != null && item.IsValid));
            bool errors = component.RuntimeMessages(GH_RuntimeMessageLevel.Error).Count > 0;
            bool warnings = component.RuntimeMessages(GH_RuntimeMessageLevel.Warning).Count > 0;
            var expectedLevel = pass == 1 ? GH_RuntimeMessageLevel.Warning
                : pass == 2 ? GH_RuntimeMessageLevel.Error : GH_RuntimeMessageLevel.Blank;
            if (output != (pass != 2) || errors != (pass == 2) || warnings != (pass == 1)
                || component.RuntimeMessageLevel != expectedLevel)
                throw new InvalidOperationException($"{scenario}, pass {pass}: output={output}, errors={errors}, warnings={warnings}. " +
                    string.Join("; ", component.RuntimeMessages(GH_RuntimeMessageLevel.Error)));
        }
    }
}
