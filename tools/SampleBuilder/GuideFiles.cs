using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Grasshopper;
using Grasshopper.Kernel;
using static SampleBuilder.HostCheck;

namespace SampleBuilder
{
    /// <summary>
    /// Brings the definitions of the Create, Edit and Delete guides of the documentation site up to date, and writes the IFC files whose text the
    /// guides show. Run with --guide-files and the path of a clone of the site.
    /// </summary>
    /// <remarks>
    /// The definitions were laid out by hand and their canvas images taken in Rhino, so they are opened rather than rebuilt: components that have
    /// a newer version are upgraded as Grasshopper's Upgrade Components does, which keeps their place, values and wires (and so the images).
    /// The Create guide writes the file after each of its steps: each step is the definition without the objects of the later steps.
    /// </remarks>
    internal static class GuideFiles
    {
        private const string CreateName = "getting-started-create";
        private const string IfcFile = "Getting started.ifc";

        /// <summary>The step of the Create guide that adds each component, by name; other objects come with what they feed.</summary>
        private static readonly Dictionary<string, int> CreateSteps = new Dictionary<string, int>
        {
            ["Project"] = 1, ["Model"] = 1, ["Write IFC"] = 1, ["Site"] = 2, ["Context"] = 3, ["Building"] = 4, ["Storey"] = 5,
            ["Object"] = 6, ["Center Box"] = 6, ["Colour Swatch"] = 7, ["Pset"] = 8, ["Qto"] = 9, ["Area"] = 9,
        };

        public static int Run(string site)
        {
            if (!File.Exists(Path.Combine(site, "docusaurus.config.js")))
            {
                Console.Error.WriteLine("The --guide-files path must contain docusaurus.config.js.");
                return 2;
            }
            var files = Path.Combine(site, "static", "files");
            var text = Path.Combine(Path.GetTempPath(), "ifchopper-guide-files");
            if (Directory.Exists(text)) Directory.Delete(text, true);
            Directory.CreateDirectory(text);
            var work = Path.Combine(Path.GetTempPath(), "ifchopper-guide-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(work);
            try
            {
                Builder.RhinoDocument();
                var create = Path.Combine(work, CreateName + ".gh");
                var upgraded = new List<string>();
                if (Upgrade(Path.Combine(files, CreateName + ".gh"), create)) upgraded.Add(CreateName);
                for (var step = 1; step <= CreateSteps.Values.Max(); step++)
                {
                    var document = Open(create);
                    var later = document.Objects.Where(o => Step(o) > step).ToList();
                    document.RemoveObjects(later, false);
                    // Empty, the Directory writes to the user's folder: write into the work folder instead (not saved).
                    var write = document.Objects.Single(o => o.Name == "Write IFC");
                    Canvas.Set(write, "Directory", work);
                    Solve(document, create);
                    File.Copy(Path.Combine(work, IfcFile), Path.Combine(text, $"create-{step}.ifc"), true);
                    document.Enabled = false;
                    document.Dispose();
                }

                foreach (var (name, written) in new[] { ("getting-started-edit", "Getting started - edited.ifc"), ("getting-started-delete", "Getting started - deleted.ifc") })
                {
                    var path = Path.Combine(work, name + ".gh");
                    if (Upgrade(Path.Combine(files, name + ".gh"), path)) upgraded.Add(name);
                    var document = Open(path);
                    // Both read the file of the Create guide next to them and write theirs there (Directory ".").
                    Solve(document, path);
                    File.Copy(Path.Combine(work, written), Path.Combine(text, name.Substring("getting-started-".Length) + ".ifc"), true);
                    document.Enabled = false;
                    document.Dispose();
                }

                // Only upgraded definitions are replaced: saving again changes the file but nothing in it.
                foreach (var name in upgraded)
                    File.Copy(Path.Combine(work, name + ".gh"), Path.Combine(files, name + ".gh"), true);
                File.Copy(Path.Combine(text, "create-9.ifc"), Path.Combine(files, "getting-started.ifc"), true);
                Console.WriteLine($"Guide definitions and file written to {files}; the IFC text of each step is in {text}.");
                return 0;
            }
            finally { Directory.Delete(work, true); }
        }

        /// <summary>
        /// Opens a definition, replaces its outdated components by their new versions and saves it to <paramref name="target"/>. True when
        /// a component was upgraded.
        /// </summary>
        private static bool Upgrade(string source, string target)
        {
            var document = Open(source);
            var upgraded = 0;
            foreach (var old in document.Objects.OfType<IGH_Component>().ToList())
            {
                var upgrade = PluginUpgrades().SingleOrDefault(u => u.UpgradeFrom == old.ComponentGuid);
                if (upgrade == null) continue;
                Require(upgrade.Upgrade(old, document) != null, $"{Path.GetFileName(source)}: {old.Name} did not upgrade.");
                upgraded++;
            }
            Console.WriteLine($"{Path.GetFileName(source)}: {upgraded} components upgraded.");
            document.FilePath = target;
            Require(new GH_DocumentIO(document).SaveQuiet(target), $"Could not save '{target}'.");
            document.Dispose();
            return upgraded > 0;
        }

        private static List<IGH_UpgradeObject> _upgrades;

        private static IEnumerable<IGH_UpgradeObject> PluginUpgrades() =>
            _upgrades ?? (_upgrades = Instances.ComponentServer.ObjectProxies.First(p => p.Desc.Category == "IfcHopper").Type.Assembly.GetTypes()
                .Where(t => !t.IsAbstract && typeof(IGH_UpgradeObject).IsAssignableFrom(t) && t.GetConstructor(Type.EmptyTypes) != null)
                .Select(t => (IGH_UpgradeObject)Activator.CreateInstance(t)).ToList());

        private static GH_Document Open(string path)
        {
            var io = new GH_DocumentIO();
            Require(io.Open(path), $"Could not open '{path}'.");
            io.Document.FilePath = path;
            return io.Document;
        }

        /// <summary>The step of the Create guide an object belongs to: its own, or for panels, toggles and swatches the step of what they feed.</summary>
        private static int Step(IGH_DocumentObject obj)
        {
            if (CreateSteps.TryGetValue(obj.Name, out var step)) return step;
            var recipients = obj is IGH_Param param ? param.Recipients.Select(r => r.Attributes.GetTopLevel.DocObject).ToList() : new List<IGH_DocumentObject>();
            Require(recipients.Count > 0, $"{CreateName}: no step for {obj.Name} '{obj.NickName}'.");
            return recipients.Min(Step);
        }

        private static void Solve(GH_Document document, string path)
        {
            document.FilePath = path;
            document.Enabled = true;
            document.NewSolution(true, GH_SolutionMode.Silent);
            foreach (var obj in document.ActiveObjects())
                foreach (var level in new[] { GH_RuntimeMessageLevel.Error, GH_RuntimeMessageLevel.Warning })
                    foreach (var message in obj.RuntimeMessages(level))
                        Require(false, $"{Path.GetFileName(path)}: {level} {obj.Name}: {message}");
        }
    }
}
