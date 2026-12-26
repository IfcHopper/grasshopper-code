using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using Grasshopper;
using Grasshopper.Kernel;
using Rhino;
using Rhino.Runtime.InProcess;

namespace SampleBuilder
{
    internal static class Builder
    {
        private static bool Verbose;

        /// <summary>Every sample, in order.</summary>
        private static IEnumerable<Sample> Samples => typeof(Sample).Assembly.GetTypes()
            .Where(t => t.IsSubclassOf(typeof(Sample)) && !t.IsAbstract).Select(t => (Sample)Activator.CreateInstance(t)).OrderBy(s => s.Number);

        public static int Run(string[] args)
        {
            var root = FindRepositoryRoot();
            var output = Path.GetFullPath(Environment.GetEnvironmentVariable("IFCHOPPER_SAMPLE_OUTPUT") ?? Path.Combine(root, "samples"));
            args = TakeConfiguration(args, out var configuration);
            // IfcHopper is loaded as a package from its build output, like the matching Rhino launch profile of the plugin.
            // --configuration selects the build (Debug by default, Release before a release); IFCHOPPER_PLUGIN_DIR
            // validates an extracted distribution instead and takes precedence.
            var pluginDirectory = Environment.GetEnvironmentVariable("IFCHOPPER_PLUGIN_DIR")
                ?? Path.Combine(root, "IfcHopper", "bin", configuration, Program.PluginFramework);
            // The module check below only proves that the loaded GHA is this file, not that it is current;
            // print it so a run shows which build it validated.
            Console.WriteLine($"IfcHopper plugin: {Path.GetFullPath(Path.Combine(pluginDirectory, "IfcHopper.gha"))}"
                + $" ({File.GetLastWriteTime(Path.Combine(pluginDirectory, "IfcHopper.gha")):yyyy-MM-dd HH:mm:ss})");
            Environment.SetEnvironmentVariable("RHINO_PACKAGE_DIRS", pluginDirectory);
            // Bind this assembly before Rhino discovers installed packages with the same identity.
            // The module check below still rejects any session that registers a different build.
            var pluginPath = Path.Combine(pluginDirectory, "IfcHopper.gha");
            System.Reflection.Assembly.LoadFrom(pluginPath);

            using (new RhinoCore(new[] { "/netcore", "/nosplash" }, WindowStyle.NoWindow))
            {
                var grasshopper = RhinoApp.GetPlugInObject("Grasshopper") as Grasshopper.Plugin.GH_RhinoScriptInterface
                    ?? throw new InvalidOperationException("Grasshopper could not be loaded.");
                grasshopper.RunHeadless();
                if (!Instances.ComponentServer.ObjectProxies.Any(p => p.Desc.Category == "IfcHopper"))
                {
                    // Rhino 8 headless package discovery can omit RHINO_PACKAGE_DIRS. The explicit
                    // loader is internal in the Grasshopper SDK, so this integration requires
                    // a signature-checked reflection call. Remove when a public explicit loader exists.
                    var loader = typeof(GH_ComponentServer).GetMethod("LoadExternalFile",
                        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic,
                        null, new[] { typeof(GH_ExternalFile), typeof(bool) }, null)
                        ?? throw new NotSupportedException("This Grasshopper version has no supported headless loader signature.");
                    if (!(bool)loader.Invoke(Instances.ComponentServer, new object[] { new GH_ExternalFile(pluginPath), false }))
                        throw new InvalidOperationException("Grasshopper could not load the selected plugin.");
                }
                var objectProxy = Instances.ComponentServer.ObjectProxies.FirstOrDefault(p => p.Desc.Category == "IfcHopper" && p.Desc.Name == "Object");
                if (objectProxy == null)
                    throw new InvalidOperationException("The selected plugin was not discovered by headless Grasshopper.");
                // Grasshopper may load GHA bytes into memory, leaving Assembly.Location empty.
                // Compare module IDs from metadata instead of relying on a physical load path.
                using (var file = File.OpenRead(pluginPath))
                using (var pe = new PEReader(file))
                {
                    var metadata = pe.GetMetadataReader();
                    if (objectProxy.CreateInstance().GetType().Module.ModuleVersionId != metadata.GetGuid(metadata.GetModuleDefinition().Mvid))
                        throw new InvalidOperationException("SampleBuilder loaded a different IfcHopper build; remove other installed copies from this session.");
                }
                // The plugin's GH_AssemblyPriority registers the 16x16 tab icon (#142).
                var tabIcon = Instances.ComponentServer.GetCategoryIcon("IfcHopper");
                if (tabIcon == null || tabIcon.Width != 16 || tabIcon.Height != 16)
                    throw new InvalidOperationException("The IfcHopper tab icon was not registered at 16x16 when the plugin loaded.");

                if (args.Contains("--check-class-colours"))
                {
                    ClassColourChecks.Run();
                    return 0;
                }

                if (args.Contains("--check-colour-preview"))
                {
                    ColourPreviewChecks.Run();
                    return 0;
                }

                if (args.Contains("--check-runtime-messages"))
                {
                    RuntimeMessageChecks.Run();
                    return 0;
                }

                if (args.Contains("--check-cut-bodies"))
                {
                    CutBodyChecks.Run();
                    PreviewChecks.OutputsOnly("Object");
                    PreviewChecks.OutputsOnly("Modify Object");
                    return 0;
                }

                var profile = Array.IndexOf(args, "--profile");
                if (profile >= 0)
                {
                    var mode = Array.IndexOf(args, "--mode");
                    if (profile + 1 >= args.Length) throw new ArgumentException("--profile needs an IFC path or synthetic:N.");
                    return PreviewProfile.Run(args[profile + 1], mode >= 0 && mode + 1 < args.Length ? args[mode + 1] : "solve",
                        Path.Combine(root, "artifacts", "profile"));
                }

                var faceting = Array.IndexOf(args, "--profile-faceting");
                if (faceting >= 0)
                {
                    if (faceting + 1 >= args.Length || !int.TryParse(args[faceting + 1], out var solids) || solids < 1)
                        throw new ArgumentException("--profile-faceting needs a positive number of solids.");
                    return FacetingProfile.Run(solids, objectProxy.CreateInstance().GetType().Assembly);
                }

                if (args.Contains("--check-goo"))
                {
                    GooChecks.Run(objectProxy.CreateInstance().GetType().Assembly);
                    return 0;
                }

                if (args.Contains("--check-geometry"))
                {
                    GeometryChecks.Run(objectProxy.CreateInstance().GetType().Assembly);
                    return 0;
                }

                if (args.Contains("--check-breps"))
                {
                    BrepChecks.Run(objectProxy.CreateInstance().GetType().Assembly);
                    return 0;
                }

                if (args.Contains("--check-sweeps"))
                {
                    SweepChecks.Run(objectProxy.CreateInstance().GetType().Assembly);
                    return 0;
                }

                if (args.Contains("--check-axis-footprint"))
                {
                    AxisFootprintChecks.Run();
                    return 0;
                }

                if (args.Contains("--check-csg"))
                {
                    CsgChecks.Run(objectProxy.CreateInstance().GetType().Assembly);
                    return 0;
                }

                if (args.Contains("--check-alignment-solids"))
                {
                    AlignmentSolidChecks.Run(objectProxy.CreateInstance().GetType().Assembly);
                    return 0;
                }

                if (args.Contains("--check-solids"))
                {
                    SolidChecks.Run(objectProxy.CreateInstance().GetType().Assembly);
                    return 0;
                }

                if (args.Contains("--check-profiles"))
                {
                    ProfileChecks.Run(objectProxy.CreateInstance().GetType().Assembly);
                    return 0;
                }

                if (args.Contains("--check-added-parameters"))
                {
                    AddedParameterChecks.Run();
                    return 0;
                }

                if (args.Contains("--check-alignments"))
                {
                    AlignmentChecks.Run(root);
                    return 0;
                }

                if (args.Contains("--check-alignment-views"))
                {
                    AlignmentViewChecks.Run(root);
                    return 0;
                }

                if (args.Contains("--check-saved-samples"))
                {
                    CheckSavedSamples(Path.Combine(root, "samples"));
                    return 0;
                }

                if (args.Contains("--profile-canvas"))
                {
                    CollapsibleInputChecks.Profile();
                    return 0;
                }

                if (args.Contains("--check-inputs"))
                    return CollapsibleInputChecks.Run(Path.Combine(root, "artifacts", "input-checks"));

                if (args.Contains("--check-large-coordinates"))
                    return LargeCoordinateChecks.Run(Path.Combine(root, "artifacts", "large-coordinate-checks"));

                if (args.Contains("--check-custom-preview"))
                {
                    CustomPreviewChecks.Run();
                    MaterialPreviewChecks.Run();
                    return 0;
                }

                Verbose = args.Contains("--verbose");
                var filters = args.Where(a => !a.StartsWith("--")).ToList();
                var selected = Samples.Where(s => filters.Count == 0 || filters.Any(f => s.Number.ToString() == f.TrimStart('0') || s.Title.IndexOf(f, StringComparison.OrdinalIgnoreCase) >= 0)).ToList();
                var find = Array.IndexOf(args, "--find");
                if (find >= 0 && find + 1 < args.Length)
                {
                    foreach (var proxy in Instances.ComponentServer.ObjectProxies.Where(p => !p.Obsolete && p.Desc.Name.IndexOf(args[find + 1], StringComparison.OrdinalIgnoreCase) >= 0))
                    {
                        var component = proxy.CreateInstance() as IGH_Component;
                        Console.WriteLine($"{proxy.Desc.Category}/{proxy.Desc.SubCategory}/{proxy.Desc.Name}" + (component == null ? "" :
                            $": {string.Join(", ", component.Params.Input.Select(p => p.Name))} -> {string.Join(", ", component.Params.Output.Select(p => p.Name))}"));
                    }
                    return 0;
                }
                if (args.Contains("--describe"))
                {
                    foreach (var proxy in Instances.ComponentServer.ObjectProxies.Where(p => p.Desc.Category == "IfcHopper").OrderBy(p => p.Desc.SubCategory))
                        if (proxy.CreateInstance() is IGH_Component component)
                            Console.WriteLine($"{proxy.Desc.Name}: {string.Join(", ", component.Params.Input.Select(p => p.Name))} -> {string.Join(", ", component.Params.Output.Select(p => p.Name))}");
                    return 0;
                }
                var guide = Array.IndexOf(args, "--guide-images");
                if (guide >= 0 && guide + 1 < args.Length) return GuideImages.Run(Path.GetFullPath(args[guide + 1]));
                var guideFiles = Array.IndexOf(args, "--guide-files");
                if (guideFiles >= 0 && guideFiles + 1 < args.Length) return GuideFiles.Run(Path.GetFullPath(args[guideFiles + 1]));
                var docs = Array.IndexOf(args, "--docs");
                if (docs >= 0)
                {
                    if (docs + 1 >= args.Length || args[docs + 1].StartsWith("--", StringComparison.Ordinal))
                    {
                        Console.Error.WriteLine("--docs requires the path to the documentation site.");
                        return 2;
                    }

                    // Path of a clone of the documentation site; pages go to docs/components, icons to static/img/components.
                    var site = Path.GetFullPath(args[docs + 1]);
                    return Docs.Write(site);
                }
                if (args.Contains("--list"))
                {
                    foreach (var sample in selected) Console.WriteLine(sample.FileName);
                    return 0;
                }

                Directory.CreateDirectory(output);
                var failed = 0;
                foreach (var sample in selected)
                {
                    try
                    {
                        if (!Build(sample, Path.Combine(output, sample.FileName))) failed++;
                    }
                    catch (Exception ex)
                    {
                        failed++;
                        Console.WriteLine($"FAILED {sample.FileName}: {ex}");
                    }
                }
                Console.WriteLine(failed == 0 ? $"Built {selected.Count} samples in {output}." : $"{failed} of {selected.Count} samples failed.");
                return failed == 0 ? 0 : 1;
            }
        }

        private static void CheckSavedSamples(string directory)
        {
            var files = Directory.GetFiles(directory, "*.gh");
            foreach (var file in files)
            {
                var archive = new GH_IO.Serialization.GH_Archive();
                if (!archive.ReadFromFile(file)) throw new IOException($"Could not read '{file}'.");
                var expected = archive.GetRootNode.FindChunk("Definition").FindChunk("DefinitionObjects").GetInt32("ObjectCount");
                var io = new GH_DocumentIO();
                if (!io.Open(file)) throw new IOException($"Could not open '{file}'.");
                using (io.Document)
                    if (io.Document.ObjectCount != expected)
                        throw new InvalidDataException($"'{file}' contains {expected} archived objects but opened with {io.Document.ObjectCount}.");
            }
            Console.WriteLine($"All {files.Length} saved sample definitions opened with their registered objects.");
        }

        /// <summary>
        /// Removes <c>--configuration &lt;Debug|Release&gt;</c> from <paramref name="args"/> so its value is not read as a sample filter.
        /// </summary>
        private static string[] TakeConfiguration(string[] args, out string configuration)
        {
            configuration = "Debug";
            var index = Array.IndexOf(args, "--configuration");
            if (index < 0) return args;
            if (index + 1 >= args.Length || args[index + 1].StartsWith("--"))
                throw new ArgumentException("--configuration needs a value: Debug or Release.");
            configuration = args[index + 1];
            if (configuration != "Debug" && configuration != "Release")
                throw new ArgumentException($"Unknown configuration '{configuration}'; use Debug or Release.");
            return args.Where((_, i) => i != index && i != index + 1).ToArray();
        }

        /// <summary>Builds, solves and saves a sample; false when a component reports an error or an unexpected warning.</summary>
        private static bool Build(Sample sample, string path)
        {
            // Each sample is solved with an emptied Rhino document in metres (one headless document: only the first can become active).
            var rhinoDoc = RhinoDocument();
            if (sample.PrepareRhino(rhinoDoc, Path.GetDirectoryName(path)))
            {
                var model = Path.ChangeExtension(path, ".3dm");
                if (!WriteAnonymous(rhinoDoc, model)) throw new IOException($"Could not save '{model}'.");
            }

            var canvas = new Canvas(sampleNumber: sample.Number);
            sample.Build(canvas);
            var document = canvas.Document;
            // Relative paths in the sample resolve against its folder.
            document.FilePath = path;
            document.Enabled = true;
            document.NewSolution(true, GH_SolutionMode.Silent);

            var ok = true;
            Console.WriteLine($"{sample.FileName}: {document.ObjectCount} objects");
            foreach (var obj in document.ActiveObjects())
                foreach (var level in new[] { GH_RuntimeMessageLevel.Error, GH_RuntimeMessageLevel.Warning, GH_RuntimeMessageLevel.Remark })
                    foreach (var message in obj.RuntimeMessages(level))
                    {
                        var expected = sample.ExpectedMessages.Any(m => message.Contains(m));
                        // Remarks fail too unless expected, except the time stamp of Write IFC.
                        if (level == GH_RuntimeMessageLevel.Error || !expected && !message.StartsWith("Written ")) ok = false;
                        Console.WriteLine($"  {(expected ? "expected " : "")}{level} {obj.NickName}: {message}");
                    }

            if (Verbose)
                foreach (var component in document.Objects.OfType<IGH_Component>())
                    Console.WriteLine($"  {component.Name} '{component.NickName}': " +
                        string.Join(", ", component.Params.Output.Select(p => $"{p.Name}={p.VolatileDataCount}")));

            // Layout check: objects (not groups) must not overlap.
            var placed = document.Objects.Where(o => !(o is Grasshopper.Kernel.Special.GH_Group)).ToList();
            foreach (var obj in placed) obj.Attributes.PerformLayout();
            for (int i = 0; i < placed.Count; i++)
                for (int j = i + 1; j < placed.Count; j++)
                {
                    var a = placed[i].Attributes.Bounds;
                    var b = placed[j].Attributes.Bounds;
                    a.Inflate(-1, -1);
                    if (!a.IntersectsWith(b)) continue;
                    ok = false;
                    Console.WriteLine($"  Overlap: {placed[i].NickName} {Rect(placed[i])} and {placed[j].NickName} {Rect(placed[j])}");
                }

            foreach (var action in canvas.BeforeSave) action();
            var io = new GH_DocumentIO(document);
            if (!io.SaveQuiet(path)) throw new IOException($"Could not save '{path}'.");
            VerifySavedObjects(path, document, sample.Number);
            document.Enabled = false;
            document.Dispose();
            return ok;
        }

        /// <summary>
        /// Fails when a saved definition lacks an object chunk it declares. SaveQuiet can report success for such a
        /// file, which then opens with "Missing object chunk in archive" and loses the object (#40).
        /// </summary>
        private static void VerifySavedObjects(string path, GH_Document document, int sampleNumber)
        {
            var archive = new GH_IO.Serialization.GH_Archive();
            if (!archive.ReadFromFile(path)) throw new IOException($"Could not read back '{path}'.");
            var definition = archive.GetRootNode.FindChunk("Definition");
            var objects = definition?.FindChunk("DefinitionObjects")
                ?? throw new InvalidDataException($"'{path}' has no definition objects.");
            var count = objects.GetInt32("ObjectCount");
            var missing = Enumerable.Range(0, count).Where(i => objects.FindChunk("Object", i) == null).ToList();
            if (missing.Count == 0)
            {
                var header = (GH_IO.Serialization.GH_IWriter)definition.FindChunk("DocumentHeader");
                header.RemoveItem("DocumentID");
                header.SetGuid("DocumentID", Canvas.SampleId(sampleNumber, "document"));
                if (!archive.WriteToFile(path, overwrite: true, rememberPath: false))
                    throw new IOException($"Could not save the stable document ID in '{path}'.");
                return;
            }
            // Name the failing objects: write each one into its own archive and report its messages or exception.
            foreach (var obj in document.Objects)
            {
                var probe = new GH_IO.Serialization.GH_Archive();
                try
                {
                    var messages = probe.AppendObject(obj, "Probe") ? probe.Messages : null;
                    if (messages != null && messages.Count == 0) continue;
                    Console.WriteLine($"  Cannot write {obj.Name} '{obj.NickName}': " + string.Join("; ", (messages ?? probe.Messages ?? new List<GH_IO.Serialization.GH_Message>()).Select(m => m.Message)));
                }
                catch (Exception e)
                {
                    Console.WriteLine($"  Cannot write {obj.Name} '{obj.NickName}': {e}");
                }
            }
            throw new InvalidDataException($"'{path}' declares {count} objects but lacks object chunk(s) {string.Join(", ", missing)}.");
        }

        private static RhinoDoc _rhinoDoc;

        /// <summary>
        /// Saves the units, block definitions and objects of a document as a new 3dm file. Rhino stamps the Windows user
        /// on documents it saves, and openNURBS on files without a revision history; a new file with a revision carries none.
        /// </summary>
        private static bool WriteAnonymous(RhinoDoc doc, string path)
        {
            using (var file = new Rhino.FileIO.File3dm())
            {
                file.Settings.ModelUnitSystem = doc.ModelUnitSystem;
                file.Revision = 1;
                foreach (var definition in doc.InstanceDefinitions.Where(d => d != null && !d.IsDeleted))
                {
                    var objects = definition.GetObjects();
                    file.AllInstanceDefinitions.Add(definition.Name, definition.Description, Rhino.Geometry.Point3d.Origin,
                        objects.Select(o => o.Geometry), objects.Select(o => o.Attributes));
                }
                foreach (var obj in doc.Objects) file.Objects.Add(obj.Geometry, obj.Attributes);
                if (File.Exists(path))
                {
                    using var previous = Rhino.FileIO.File3dm.Read(path);
                    if (previous != null && SameRhinoSample(previous, file)) return true;
                }
                return file.Write(path, 8);
            }
        }

        private static bool SameRhinoSample(Rhino.FileIO.File3dm previous, Rhino.FileIO.File3dm current)
        {
            if (previous.Settings.ModelUnitSystem != current.Settings.ModelUnitSystem) return false;
            var oldDefinitions = previous.AllInstanceDefinitions.ToArray();
            var newDefinitions = current.AllInstanceDefinitions.ToArray();
            if (oldDefinitions.Length != newDefinitions.Length) return false;
            if (!oldDefinitions.Zip(newDefinitions).All(pair => pair.First.Name == pair.Second.Name &&
                pair.First.Description == pair.Second.Description && pair.First.GetObjectIds().Length == pair.Second.GetObjectIds().Length))
                return false;

            var oldObjects = previous.Objects.Where(obj => obj != null).ToArray();
            var newObjects = current.Objects.Where(obj => obj != null).ToArray();
            if (oldObjects.Length != newObjects.Length) return false;
            var options = new Rhino.FileIO.SerializationOptions();
            return oldObjects.Zip(newObjects).All(pair =>
            {
                if (!Rhino.Geometry.GeometryBase.GeometryEquals(pair.First.Geometry, pair.Second.Geometry)) return false;
                using var oldAttributes = pair.First.Attributes.Duplicate();
                using var newAttributes = pair.Second.Attributes.Duplicate();
                oldAttributes.ObjectId = newAttributes.ObjectId = Guid.Empty;
                return oldAttributes.ToJSON(options) == newAttributes.ToJSON(options);
            });
        }

        /// <summary>The headless Rhino document, emptied of objects and block definitions, in metres.</summary>
        internal static RhinoDoc RhinoDocument()
        {
            if (_rhinoDoc == null)
            {
                _rhinoDoc = RhinoDoc.CreateHeadless(null);
                RhinoDoc.ActiveDoc = _rhinoDoc;
            }
            foreach (var obj in _rhinoDoc.Objects.ToList()) _rhinoDoc.Objects.Delete(obj, true);
            foreach (var definition in _rhinoDoc.InstanceDefinitions.Where(d => d != null && !d.IsDeleted).ToList())
                _rhinoDoc.InstanceDefinitions.Delete(definition.Index, true, true);
            _rhinoDoc.InstanceDefinitions.Compact(true);
            _rhinoDoc.ModelUnitSystem = UnitSystem.Meters;
            return _rhinoDoc;
        }
        private static string Rect(IGH_DocumentObject obj)
        {
            var b = obj.Attributes.Bounds;
            return $"[{b.X:0},{b.Y:0} {b.Width:0}×{b.Height:0}]";
        }

        private static string FindRepositoryRoot()
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory != null && !File.Exists(Path.Combine(directory.FullName, "IfcHopper.sln"))) directory = directory.Parent;
            return directory?.FullName ?? throw new InvalidOperationException("IfcHopper.sln not found above the builder.");
        }
    }
}
