using System;
using System.Collections.Generic;
using System.Linq;
using GH_IO.Serialization;
using Grasshopper.Kernel;
using IfcHopper.Core.Model;

namespace IfcHopper.Components
{
    /// <summary>Shared solve diagnostics: partial results use warnings; total failures retain errors.</summary>
    public abstract class IfcComponent : GH_Component
    {
        /// <summary>Creates an IFC component with the supplied Grasshopper identity and category.</summary>
        protected IfcComponent(string name, string nickname, string description, string category, string subcategory)
            : base(name, nickname, description, category, subcategory)
        {
            // Turning the component preview on prepares its element outputs, not the next redraw (#55).
            ObjectChanged += ElementPreviews.OnObjectChanged;
        }

        /// <summary>The message of a refused value without the parameter name .NET appends to it, for runtime messages.</summary>
        internal static string MessageOf(ArgumentException e)
        {
            if (string.IsNullOrEmpty(e.ParamName)) return e.Message;
            // .NET: "Text (Parameter 'name')"; .NET Framework: "Text\r\nParameter name: name".
            return e.Message.Replace($" (Parameter '{e.ParamName}')", "").Replace($"{Environment.NewLine}Parameter name: {e.ParamName}", "");
        }

        /// <summary>Reads the component; parameters added since the definition was saved keep their defaults.</summary>
        public override bool Read(GH_IReader reader)
        {
            AddMissingParameters(reader, "param_input", Params.Input);
            AddMissingParameters(reader, "param_output", Params.Output);
            return base.Read(reader);
        }

        /// <summary>
        /// Adds the default state of the parameters after the last saved one to the archive in memory. Without it Grasshopper
        /// reports "parameter chunk is missing. Archive is corrupt." for every definition saved before they were added
        /// (Rhino 8.38 and 9.0). A gap before a saved parameter, or no saved parameters at all, is damage and stays reported.
        /// </summary>
        private static void AddMissingParameters(GH_IReader reader, string chunkName, List<IGH_Param> parameters)
        {
            // GH_IO chunks implement both interfaces; the reader interface alone cannot add chunks.
            if (!(reader is GH_IWriter writer)) return;
            var last = parameters.Count - 1;
            while (last >= 0 && reader.FindChunk(chunkName, last) == null) last--;
            if (last < 0) return;
            for (int i = last + 1; i < parameters.Count; i++) parameters[i].Write(writer.CreateChunk(chunkName, i));
        }

        /// <summary>Whether this solve produced a usable result; side-effect components must also verify their operation succeeded.</summary>
        protected virtual bool HasSuccessfulResults =>
            Params.Output.Any(p => p.VolatileData.AllData(true).Any(item => item != null && item.IsValid));

        protected bool TryReadName(IGH_DataAccess DA, int index, out string name)
        {
            name = null;
            if (!DA.GetData(index, ref name)) return false;
            if (string.IsNullOrWhiteSpace(name))
            {
                AddRuntimeMessage(GH_RuntimeMessageLevel.Error, "Name cannot be empty.");
                return false;
            }
            name = name.Trim();
            return true;
        }

        protected bool ApplyIdentityAndMetadata(IGH_DataAccess DA, ModelObject obj, int globalIdIndex, int propertySetsIndex, int? placementIndex = null)
        {
            var globalId = ComponentGlobalId.Resolve(this, DA, globalIdIndex);
            if (globalId == null) return false;
            obj.GlobalId = globalId;
            if (placementIndex.HasValue) obj.Placement = ComponentPlacement.Read(this, DA, placementIndex.Value);
            ComponentPropertySets.Apply(this, DA, propertySetsIndex, obj);
            ComponentClassifications.Apply(this, DA, obj);
            return true;
        }

        /// <summary>Classifies diagnostics after all iterations, without changing output data or solving again.</summary>
        protected override void AfterSolveInstance()
        {
            base.AfterSolveInstance();
            if (!HasSuccessfulResults) return;
            var errors = RuntimeMessages(GH_RuntimeMessageLevel.Error).ToArray();
            if (errors.Length == 0) return;
            var warnings = RuntimeMessages(GH_RuntimeMessageLevel.Warning).ToArray();
            var remarks = RuntimeMessages(GH_RuntimeMessageLevel.Remark).ToArray();
            // Include typed-input conversion failures, which Grasshopper records on parameters
            // rather than the component. Keep all diagnostic text and leave the data untouched (#20).
            ClearRuntimeMessages();
            foreach (var parameter in Params.Input.Concat(Params.Output)) parameter.ClearRuntimeMessages();
            foreach (var message in remarks) AddRuntimeMessage(GH_RuntimeMessageLevel.Remark, message);
            foreach (var message in warnings) AddRuntimeMessage(GH_RuntimeMessageLevel.Warning, message);
            foreach (var message in errors) AddRuntimeMessage(GH_RuntimeMessageLevel.Warning, message);
        }
    }
}
