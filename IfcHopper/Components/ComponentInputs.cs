using Grasshopper.Kernel;
using Grasshopper.Kernel.Types;

namespace IfcHopper.Components
{
    /// <summary>Shared rules for reading component inputs.</summary>
    internal static class ComponentInputs
    {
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
    }
}
