using System;
using System.Collections.Generic;
using IfcHopper.Core.Model;
using System.Linq;
using Grasshopper.Kernel;
using Grasshopper.Kernel.Types;
using IfcHopper.Types;

namespace IfcHopper.Components
{
    /// <summary>Shared rules for reading component inputs.</summary>
    internal static class ComponentInputs
    {
        internal static IEnumerable<FacilityPart> AcceptedParts(GH_Component component, string parentClass,
            Func<FacilityPart, bool> accepts, IEnumerable<FacilityPart> parts)
        {
            foreach (var part in parts)
            {
                if (accepts(part)) yield return part;
                else component.AddRuntimeMessage(GH_RuntimeMessageLevel.Warning,
                    $"{part.IfcClass} '{part.Name}' cannot be part of {parentClass} and was skipped.");
            }
        }

        internal static bool ReadUsage(GH_Component component, string text, ref FacilityUsage usage)
        {
            if (string.IsNullOrWhiteSpace(text)) return true;
            if (Enum.TryParse(text.Trim(), true, out FacilityUsage parsed) && Enum.IsDefined(typeof(FacilityUsage), parsed))
            {
                usage = parsed;
                return true;
            }

            component.AddRuntimeMessage(GH_RuntimeMessageLevel.Error,
                $"Unknown usage '{text}'. Use one of: {string.Join(", ", Enum.GetNames(typeof(FacilityUsage)))}.");
            return false;
        }

        internal static string NormalizeText(string value) => string.IsNullOrWhiteSpace(value) ? null : value;

        /// <summary>
        /// Whether the user supplied the input: it is wired, or it holds internalised (persistent) data. Modify components change
        /// a value only for supplied inputs and keep it otherwise ("Unconnected: unchanged"); a supplied input with an empty
        /// item clears the value where the input documents that.
        /// </summary>
        /// <remarks>
        /// <see cref="IGH_Param.SourceCount"/> alone misses internalised data, which Grasshopper keeps as persistent data with no
        /// sources, so internalised geometry, child lists or contexts were silently ignored (#50). Use this only for inputs
        /// registered without a default value: a default is persistent data too, and would count as supplied.
        /// </remarks>
        public static bool IsSupplied(IGH_Param parameter) =>
            parameter.SourceCount > 0 || parameter.DataType == GH_ParamData.local;

        /// <summary>Gets the item at <paramref name="index"/> when it is present and valid; otherwise sets <paramref name="goo"/> to null.</summary>
        /// <returns>True for a valid item; false for a missing, empty or invalid item.</returns>
        public static bool TryGetValid<T>(IGH_DataAccess DA, int index, ref T goo) where T : class, IGH_Goo
        {
            if (DA.GetData(index, ref goo) && goo != null && goo.IsValid) return true;
            goo = null;
            return false;
        }

        /// <summary>Reads an optional edit. A supplied empty input is a change to the default value of T.</summary>
        public static bool TryReadChange<T>(GH_Component component, IGH_DataAccess DA, int index, out T value)
        {
            value = default;
            var input = component.Params.Input[index];
            if (!IsSupplied(input) || input.RuntimeMessages(GH_RuntimeMessageLevel.Error).Count > 0) return false;
            if (!DA.GetData(index, ref value)) value = default;
            return !(value is IGH_Goo goo) || goo.IsValid;
        }

        public static IEnumerable<T> ValidItems<T>(IGH_DataAccess DA, int index) where T : class
        {
            var items = new List<IfcHopperGoo<T>>();
            DA.GetDataList(index, items);
            return items.Where(item => item != null && item.IsValid).Select(item => item.Value);
        }
    }
}
