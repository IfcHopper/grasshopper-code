using System;
using System.Collections.Generic;
using System.Linq;
using GH_IO.Serialization;
using Grasshopper;
using Grasshopper.Kernel;
using static SampleBuilder.HostCheck;

namespace SampleBuilder
{
    /// <summary>
    /// Definitions saved before a component got new parameters must open without archive errors and keep their wires and values.
    /// Such definitions are simulated by removing the last saved parameters.
    /// </summary>
    internal static class AddedParameterChecks
    {
        private const string InputChunk = "param_input";
        private const string OutputChunk = "param_output";

        public static void Run()
        {
            var count = 0;
            foreach (var proxy in Instances.ComponentServer.ObjectProxies.Where(p => p.Desc.Category == "IfcHopper"))
            {
                if (!(proxy.CreateInstance() is GH_Component)) continue;
                CheckComponent(proxy);
                count++;
            }
            Require(count > 0, "No IfcHopper components were found.");
            CheckDefinition();
            CheckCorruptComponent();
            Console.WriteLine($"Added parameter checks passed: {count} components, a wired definition and a corrupt component.");
        }

        private static void CheckComponent(IGH_ObjectProxy proxy)
        {
            var saved = Create(proxy);
            var archive = new GH_Archive();
            Require(archive.AppendObject(saved, "Component"), $"{proxy.Desc.Name}: could not be saved.");
            var chunk = archive.GetRootNode.FindChunk("Component");
            // A variable-parameter component (Profile) saves its parameters whole (ParameterData) and recreates them from the file, so
            // there are no appended parameters to drop: it must reopen with the same ones. ProfileChecks covers its type and wires.
            var variable = saved is IGH_VariableParameterComponent;
            int inputs = variable ? saved.Params.Input.Count : RemoveLast(chunk, InputChunk, saved.Params.Input.Count);
            int outputs = variable ? saved.Params.Output.Count : RemoveLast(chunk, OutputChunk, saved.Params.Output.Count);

            var read = Create(proxy);
            var reopened = Reopen(archive);
            Require(reopened.ExtractObject(read, "Component"), $"{proxy.Desc.Name}: could not be read.");
            RequireNoProblems(reopened, proxy.Desc.Name);
            CheckParameters(proxy.Desc.Name, saved.Params.Input, read.Params.Input, inputs);
            CheckParameters(proxy.Desc.Name, saved.Params.Output, read.Params.Output, outputs);
        }

        /// <summary>Saved parameters keep their identity; added ones are as on a new component.</summary>
        private static void CheckParameters(string name, List<IGH_Param> saved, List<IGH_Param> read, int savedCount)
        {
            Require(saved.Count == read.Count, $"{name}: the number of parameters changed.");
            for (int i = 0; i < saved.Count; i++)
            {
                Require(saved[i].InstanceGuid == read[i].InstanceGuid == i < savedCount, $"{name}: wrong identity of parameter '{read[i].Name}'.");
                Require(State(saved[i]) == State(read[i]), $"{name}: parameter '{read[i].Name}' does not have its default state.");
            }
        }

        private static string State(IGH_Param parameter)
        {
            var chunk = new GH_LooseChunk("Parameter");
            Require(parameter.Write(chunk), $"Parameter '{parameter.Name}' could not be saved.");
            return chunk.Serialize_Xml().Replace(parameter.InstanceGuid.ToString(), "id") + parameter.Optional + parameter.Access;
        }

        private static void CheckDefinition()
        {
            var canvas = new Canvas();
            using (canvas.Document)
            {
                var site = (GH_Component)canvas.Ifc("Site", 0, 0);
                var project = (GH_Component)canvas.Ifc("Project", 200, 0);
                var model = (GH_Component)canvas.Ifc("Model", 400, 0);
                Canvas.Set(project, "Description", "Kept");
                canvas.Wire(site, project, "Sites");
                canvas.Wire(project, model, "Project");

                var archive = new GH_Archive();
                Require(archive.AppendObject(canvas.Document, "Definition"), "The definition could not be saved.");
                var objects = archive.GetRootNode.FindChunk("Definition").FindChunk("DefinitionObjects");
                var container = Enumerable.Range(0, objects.GetInt32("ObjectCount")).Select(i => objects.FindChunk("Object", i).FindChunk("Container"))
                    .Single(c => c.GetGuid("InstanceGuid") == project.InstanceGuid);
                RemoveLast(container, InputChunk, project.Params.Input.Count);

                var reopened = Reopen(archive);
                using (var document = new GH_Document())
                {
                    Require(reopened.ExtractObject(document, "Definition"), "The definition could not be read.");
                    RequireNoProblems(reopened, "Definition");
                    GH_Component Find(GH_Component original) => (GH_Component)document.Objects.Single(o => o.InstanceGuid == original.InstanceGuid);
                    document.Enabled = true;
                    document.NewSolution(true, GH_SolutionMode.Silent);
                    var read = Find(project);
                    Require(Canvas.Input(read, "Sites").Sources.Single() == Canvas.Output(Find(site)), "The wire into the component was lost.");
                    Require(Canvas.Input(Find(model), "Project").Sources.Single() == Canvas.Output(read), "The wire out of the component was lost.");
                    Require(Canvas.Input(read, "Description").VolatileData.AllData(true).Single().ToString() == "Kept", "The internalised value was lost.");
                    Require(Canvas.Output(read).VolatileData.AllData(true).Single().IsValid, "The component did not solve.");
                }
            }
        }

        /// <summary>A gap before saved parameters is damage, not an older version, and must still be reported.</summary>
        private static void CheckCorruptComponent()
        {
            var proxy = Instances.ComponentServer.ObjectProxies.Single(p => p.Desc.Category == "IfcHopper" && p.Desc.Name == "Project" && p.CreateInstance() is GH_Component);
            var archive = new GH_Archive();
            Require(archive.AppendObject(Create(proxy), "Component"), "Project could not be saved.");
            ((GH_IWriter)archive.GetRootNode.FindChunk("Component")).RemoveChunk(InputChunk, 1);
            var reopened = Reopen(archive);
            reopened.ExtractObject(Create(proxy), "Component");
            Require(Problems(reopened).Count > 0, "A missing parameter before saved ones must be reported.");
        }

        private static GH_Component Create(IGH_ObjectProxy proxy)
        {
            var component = (GH_Component)proxy.CreateInstance();
            component.CreateAttributes();
            return component;
        }

        /// <summary>Removes the last parameter when others remain; returns the number of parameters left.</summary>
        private static int RemoveLast(GH_IReader component, string name, int count)
        {
            if (count < 2) return count;
            Require(component.FindChunk(name, count - 1) != null, $"The saved component has no {name} {count - 1}.");
            ((GH_IWriter)component).RemoveChunk(name, count - 1);
            return count - 1;
        }

        private static GH_Archive Reopen(GH_Archive archive)
        {
            var reopened = new GH_Archive();
            Require(reopened.Deserialize_Binary(archive.Serialize_Binary()), "The archive could not be reopened.");
            return reopened;
        }

        private static void RequireNoProblems(GH_Archive archive, string name)
        {
            var problems = Problems(archive);
            Require(problems.Count == 0, $"{name}: {string.Join(" ", problems)}");
        }

        /// <summary>Errors and warnings; reading a definition also records information messages.</summary>
        private static List<string> Problems(GH_Archive archive) =>
            (archive.Messages ?? Enumerable.Empty<GH_Message>()).Where(m => m.Type != GH_Message_Type.info).Select(m => m.Message).ToList();
    }
}
