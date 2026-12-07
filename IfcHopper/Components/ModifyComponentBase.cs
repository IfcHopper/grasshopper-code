using System.Collections.Generic;
using System.Linq;
using Grasshopper.Kernel;
using Grasshopper.Kernel.Types;
using IfcHopper.Core.Model;
using IfcHopper.Types;

namespace IfcHopper.Components
{
    /// <summary>
    /// Base for modify components: they output an edited copy that keeps the GlobalId and source of the input object.
    /// Unconnected inputs keep the original value. A connected child list replaces the children; children left out are
    /// deleted when the model is written back to its source file. "Connected" includes internalised data: see
    /// <see cref="ComponentInputs.IsSupplied"/>.
    /// </summary>
    public abstract class ModifyComponentBase : CollapsibleComponent
    {
        private const int NameInput = 1;
        private const int DescriptionInput = 2;
        protected const string ChildListNote = " Connected: replaces the list, including clearing it when empty; objects left out are deleted on write. Unconnected: unchanged."
            + " An empty or invalid item is an error and nothing is replaced.";

        protected ModifyComponentBase(string name, string nickname, string description, string subCategory)
          : base(name, nickname, description, ComponentCategory.Tab, subCategory)
        {
        }

        protected static void RegisterCommonInputs(GH_InputParamManager pManager)
        {
            pManager[pManager.AddTextParameter("Name", "N", "New name. Unconnected: unchanged. Connected but empty: error.", GH_ParamAccess.item)].Optional = true;
            pManager[pManager.AddTextParameter("Description", "D", "New description. Unconnected: unchanged. Connected but empty or blank: removes the description.", GH_ParamAccess.item)].Optional = true;
        }

        /// <summary>Applies Name and Description from inputs 1 and 2. Returns false (with an error) for an empty name.</summary>
        protected bool ApplyCommon(IGH_DataAccess DA, ModelObject obj)
        {
            if (ComponentInputs.TryReadChange(this, DA, NameInput, out string name))
            {
                if (string.IsNullOrWhiteSpace(name))
                {
                    AddRuntimeMessage(GH_RuntimeMessageLevel.Error, "Name cannot be empty.");
                    return false;
                }
                obj.Name = name.Trim();
            }
            if (ComponentInputs.TryReadChange(this, DA, DescriptionInput, out string description))
                obj.Description = string.IsNullOrWhiteSpace(description) ? null : description;
            return true;
        }

        protected void ApplyType(IGH_DataAccess DA, int index, TypedModelObject obj)
        {
            if (!ComponentInputs.TryReadChange(this, DA, index, out string type)) return;
            if (!obj.HasPredefinedType)
                AddRuntimeMessage(GH_RuntimeMessageLevel.Warning, "This object has no predefined type; Type is ignored.");
            else if (!obj.SetType(type))
                AddRuntimeMessage(GH_RuntimeMessageLevel.Remark, $"'{type}' is not a predefined type; written as USERDEFINED.");
        }

        protected void ApplyPlacement(IGH_DataAccess DA, int index, ModelObject obj)
        {
            var placement = ComponentPlacement.Read(this, DA, index);
            if (placement != null) obj.Placement = placement;
        }

        /// <summary>
        /// Whether every connected child-list input at <paramref name="indices"/> holds only valid items; otherwise adds an error naming
        /// the input and the items and returns false. Call before editing and output nothing when it fails: children left out of a
        /// replaced list are deleted with everything under them on write back, so silently skipping one empty or invalid item (e.g. a
        /// failed upstream object) would delete that object from the file. Items that failed to convert to the parameter type count
        /// as invalid (Grasshopper reports them as errors on the parameter).
        /// </summary>
        protected bool ChildListsValid(IGH_DataAccess DA, params int[] indices)
        {
            var valid = true;
            foreach (var index in indices)
            {
                var input = Params.Input[index];
                if (!ComponentInputs.IsSupplied(input)) continue;
                var items = new List<IGH_Goo>();
                DA.GetDataList(index, items);
                var bad = items.Select((item, i) => item == null || !item.IsValid ? i : -1).Where(i => i >= 0).ToList();
                var notConverted = input.RuntimeMessages(GH_RuntimeMessageLevel.Error).Count > 0;
                if (bad.Count == 0 && !notConverted) continue;

                valid = false;
                var what = bad.Count == 0 ? "some items could not be converted"
                    : bad.Count == 1 ? $"item {bad[0]} is empty or invalid"
                    : $"items {string.Join(", ", bad.Take(10))}{(bad.Count > 10 ? ", …" : "")} are empty or invalid";
                AddRuntimeMessage(GH_RuntimeMessageLevel.Error,
                    $"{input.Name}: {what}. The children were not replaced, so nothing is deleted on write; remove the empty items or fix the component that produced them.");
            }
            return valid;
        }

        /// <summary>
        /// Replaces <paramref name="target"/> (e.g. a typed view of the children) with the input list when the input is connected.
        /// Check the input with <see cref="ChildListsValid"/> first: this method assumes every item is valid.
        /// </summary>
        protected bool ReplaceList<TModel>(IGH_DataAccess DA, int index, IList<TModel> target) where TModel : class
        {
            if (!ComponentInputs.IsSupplied(Params.Input[index])) return false;
            var items = ComponentInputs.ValidItems<TModel>(DA, index);
            target.Clear();
            foreach (var item in items) target.Add(item);
            return true;
        }
    }

    /// <summary>Copies and publishes edited spatial objects while sharing the common metadata workflow.</summary>
    public abstract class ModifyComponentBase<TModel, TGoo> : ModifyComponentBase
        where TModel : ModelObject
        where TGoo : IfcHopperGoo<TModel>, new()
    {
        private const int ObjectInput = 0;
        private const int ObjectOutput = 0;

        protected ModifyComponentBase(string name, string nickname, string description, string subCategory)
            : base(name, nickname, description, subCategory) { }

        protected sealed override void SolveInstance(IGH_DataAccess DA)
        {
            TGoo goo = null;
            if (!ComponentInputs.TryGetValid(DA, ObjectInput, ref goo)) return;
            var copy = (TModel)goo.Value.Copy();
            if (!ApplyCommon(DA, copy) || !Edit(DA, copy)) return;

            var propertySetsIndex = Params.IndexOfInputParam(ComponentPropertySets.Name);
            if (propertySetsIndex >= 0) ComponentPropertySets.Apply(this, DA, propertySetsIndex, copy);
            ComponentClassifications.Apply(this, DA, copy);
            var placementIndex = Params.IndexOfInputParam(ComponentPlacement.Name);
            if (placementIndex >= 0) ApplyPlacement(DA, placementIndex, copy);
            DA.SetData(ObjectOutput, new TGoo { Value = copy });
        }

        protected abstract bool Edit(IGH_DataAccess DA, TModel copy);
    }
}
