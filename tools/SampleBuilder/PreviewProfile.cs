using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Grasshopper.Kernel;
using Rhino;

namespace SampleBuilder
{
    /// <summary>
    /// Times element previews on a large model (#55): Read IFC → Find Objects with all elements output, in one of three
    /// scenarios, each in its own process so no cut body is cached:
    /// <list type="bullet">
    /// <item><c>solve</c>: preview on during the solve, then the first redraw.</item>
    /// <item><c>toggle</c>: preview off during the solve, then turned on through Grasshopper's Preview event.</item>
    /// <item><c>draw</c>: preview off during the solve, then turned on without the event, so the first redraw computes
    /// everything (the behaviour before #55, and the fallback for non-IfcHopper parameters).</item>
    /// </list>
    /// The model is an IFC file, or <c>synthetic:N</c> for N generated walls with two openings each.
    /// </summary>
    internal static class PreviewProfile
    {
        public static int Run(string source, string mode, string artifacts)
        {
            if (!new[] { "solve", "toggle", "draw" }.Contains(mode))
                throw new ArgumentException($"--mode must be solve, toggle or draw, not '{mode}'.");
            var path = source;
            if (source.StartsWith("synthetic:", StringComparison.OrdinalIgnoreCase))
            {
                var walls = int.Parse(source.Substring("synthetic:".Length), CultureInfo.InvariantCulture);
                Directory.CreateDirectory(artifacts);
                path = Path.Combine(artifacts, $"synthetic-{walls}.ifc");
                WriteSynthetic(path, walls);
            }
            if (!File.Exists(path)) throw new FileNotFoundException("IFC file not found.", path);

            Builder.RhinoDocument().ModelUnitSystem = UnitSystem.Meters;
            var canvas = new Canvas();
            using (canvas.Document)
            {
                var read = canvas.Ifc("Read IFC", 0, 0);
                Canvas.Set(read, "Path", path);
                var find = canvas.Ifc("Find Objects", 200, 0);
                canvas.Wire(read, find, "Model");
                var preview = (IGH_PreviewObject)find;
                preview.Hidden = mode != "solve";
                canvas.Document.Enabled = true;

                var counter = Counter(find);
                var start = counter();
                var solve = Stopwatch.StartNew();
                canvas.Document.NewSolution(true, GH_SolutionMode.Silent);
                solve.Stop();
                var solved = counter();
                var elements = Canvas.Output(find, "Elements").VolatileData.DataCount;
                var errors = string.Join("; ", ((GH_Component)find).RuntimeMessages(GH_RuntimeMessageLevel.Error)
                    .Concat(((GH_Component)read).RuntimeMessages(GH_RuntimeMessageLevel.Error)));
                if (errors.Length > 0) throw new InvalidOperationException("Profile solve failed: " + errors);

                var toggle = TimeSpan.Zero;
                if (mode != "solve")
                {
                    preview.Hidden = false;
                    var watch = Stopwatch.StartNew();
                    if (mode == "toggle") find.OnObjectChanged(GH_ObjectEventType.Preview);
                    watch.Stop();
                    toggle = watch.Elapsed;
                }
                var toggled = counter();

                var redraw = Stopwatch.StartNew();
                var box = preview.ClippingBox;
                redraw.Stop();
                var drawn = counter();

                // Elements without preview bounds, and the first cached failure among them (rethrown by CutBodies.Get).
                var get = find.GetType().Assembly.GetType("IfcHopper.Components.CutBodies", true).GetMethod("Get");
                var empty = 0;
                string firstError = null;
                foreach (var goo in Canvas.Output(find, "Elements").VolatileData.AllData(true))
                {
                    if (((IGH_PreviewData)goo).ClippingBox.IsValid) continue;
                    empty++;
                    if (firstError != null) continue;
                    try { get.Invoke(null, new[] { goo.ScriptVariable() }); }
                    catch (System.Reflection.TargetInvocationException e) { firstError = e.InnerException?.GetType().Name + ": " + e.InnerException?.Message; }
                }

                var size = new FileInfo(path).Length / 1048576.0;
                Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                    "Profile [{0}] {1} ({2:F1} MB), {3} elements: solve {4:F2} s ({5} bodies), preview event {6:F2} s ({7} bodies), " +
                    "first redraw bounds {8:F2} s ({9} bodies){10}{11}. Read IFC {12:F2} s, Find Objects {13:F2} s (Grasshopper processor time).",
                    mode, Path.GetFileName(path), size, elements, solve.Elapsed.TotalSeconds, solved - start, toggle.TotalSeconds,
                    toggled - solved, redraw.Elapsed.TotalSeconds, drawn - toggled, box.IsValid ? "" : ", no bounds",
                    empty == 0 ? "" : $"; {empty} elements without geometry" + (firstError == null ? "" : $" (first error: {firstError})"),
                    ((GH_Component)read).ProcessorTime.TotalSeconds, ((GH_Component)find).ProcessorTime.TotalSeconds));
            }
            return 0;
        }

        private static Func<long> Counter(IGH_DocumentObject plugin)
        {
            var property = plugin.GetType().Assembly.GetType("IfcHopper.Components.CutBodies", true)
                .GetProperty("Computations", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public)
                ?? throw new InvalidOperationException("CutBodies.Computations is missing.");
            return () => (long)property.GetValue(null);
        }

        /// <summary>
        /// An IFC4 file of <paramref name="walls"/> 4 x 0.2 x 3 m extruded walls in a grid, each voided by two 0.6 x 2 m openings,
        /// written as STEP text so it reads like an authored file (lazy geometry, IfcRelVoidsElement).
        /// </summary>
        private static void WriteSynthetic(string path, int walls)
        {
            var id = 100;
            var guid = 0L;
            string Guid() => "0" + Encode(++guid).PadLeft(21, '0');
            var body = new StringBuilder();
            string Add(string entity) { body.Append('#').Append(++id).Append('=').Append(entity).Append(";\n"); return "#" + id; }
            string F(double v) => v.ToString("0.0###", CultureInfo.InvariantCulture);

            var contained = new StringBuilder();
            for (var i = 0; i < walls; i++)
            {
                var x = (i % 50) * 5.0;
                var y = (i / 50) * 3.0;
                var placement = Add($"IFCLOCALPLACEMENT(#31,{Add($"IFCAXIS2PLACEMENT3D({Add($"IFCCARTESIANPOINT(({F(x)},{F(y)},0.))")},$,$)")})");
                var wall = Add($"IFCWALL('{Guid()}',$,'Wall {i + 1}',$,$,{placement},{Shape(4, 0.2, 3, Add)},$,.STANDARD.)");
                contained.Append(i == 0 ? "" : ",").Append(wall);
                foreach (var dx in new[] { -1.0, 1.0 })
                {
                    var local = Add($"IFCLOCALPLACEMENT({placement},{Add($"IFCAXIS2PLACEMENT3D({Add($"IFCCARTESIANPOINT(({F(dx)},0.,0.5))")},$,$)")})");
                    var opening = Add($"IFCOPENINGELEMENT('{Guid()}',$,'Opening',$,$,{local},{Shape(0.6, 0.6, 2, Add)},$,.OPENING.)");
                    Add($"IFCRELVOIDSELEMENT('{Guid()}',$,$,$,{wall},{opening})");
                }
            }

            var text = new StringBuilder();
            text.Append("ISO-10303-21;\nHEADER;\nFILE_DESCRIPTION(('ViewDefinition [ReferenceView]'),'2;1');\n")
                .Append("FILE_NAME('synthetic.ifc','2026-01-01T00:00:00',(''),(''),'IfcHopper SampleBuilder','IfcHopper SampleBuilder','');\n")
                .Append("FILE_SCHEMA(('IFC4'));\nENDSEC;\nDATA;\n")
                .Append($"#1=IFCPROJECT('{Guid()}',$,'Synthetic',$,$,$,$,(#20),#10);\n")
                .Append("#10=IFCUNITASSIGNMENT((#11));\n#11=IFCSIUNIT(*,.LENGTHUNIT.,$,.METRE.);\n")
                .Append("#20=IFCGEOMETRICREPRESENTATIONCONTEXT($,'Model',3,1.E-05,#21,$);\n")
                .Append("#21=IFCAXIS2PLACEMENT3D(#22,$,$);\n#22=IFCCARTESIANPOINT((0.,0.,0.));\n#23=IFCDIRECTION((0.,0.,1.));\n")
                .Append($"#30=IFCSITE('{Guid()}',$,'Site',$,$,#31,$,$,.ELEMENT.,$,$,$,$,$);\n#31=IFCLOCALPLACEMENT($,#21);\n")
                .Append($"#32=IFCRELAGGREGATES('{Guid()}',$,$,$,#1,(#30));\n")
                .Append($"#33=IFCRELCONTAINEDINSPATIALSTRUCTURE('{Guid()}',$,$,$,({contained}),#30);\n")
                .Append(body)
                .Append("ENDSEC;\nEND-ISO-10303-21;\n");
            File.WriteAllText(path, text.ToString(), new UTF8Encoding(false));
        }

        /// <summary>A body representation extruding an x by y rectangle (centred on the placement) along z.</summary>
        private static string Shape(double x, double y, double z, Func<string, string> add)
        {
            string F(double v) => v.ToString("0.0###", CultureInfo.InvariantCulture);
            var profile = add($"IFCRECTANGLEPROFILEDEF(.AREA.,$,$,{F(x)},{F(y)})");
            var solid = add($"IFCEXTRUDEDAREASOLID({profile},$,#23,{F(z)})");
            var representation = add($"IFCSHAPEREPRESENTATION(#20,'Body','SweptSolid',({solid}))");
            return add($"IFCPRODUCTDEFINITIONSHAPE($,$,({representation}))");
        }

        private static string Encode(long value)
        {
            const string digits = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz_$";
            var text = new StringBuilder();
            do { text.Insert(0, digits[(int)(value % 64)]); value /= 64; } while (value > 0);
            return text.ToString();
        }
    }
}
