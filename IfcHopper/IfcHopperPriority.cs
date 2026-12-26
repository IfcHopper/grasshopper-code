using Grasshopper;
using Grasshopper.Kernel;

namespace IfcHopper
{
    /// <summary>
    /// The plugin's only load hook: Grasshopper calls it before it creates IfcHopper's components and icons.
    /// </summary>
    /// <remarks>
    /// Everything that must happen at load time goes here rather than in a second <see cref="GH_AssemblyPriority"/>,
    /// so the order is explicit and does not depend on how Grasshopper treats several priority types in one assembly.
    /// </remarks>
    public sealed class IfcHopperPriority : GH_AssemblyPriority
    {
        /// <summary>Binds Rhino's shared libraries (.NET Framework only) and sets the tab icon (#142).</summary>
        public override GH_LoadingInstruction PriorityLoad()
        {
#if NETFRAMEWORK
            RhinoFrameworkAssemblies.Register();
#endif
            // Grasshopper draws tab icons at 16x16; IfcHopperTab.png is rendered from the plugin SVG at that size
            // (see docs/ICONS.md). The tab shows it when tab icons are enabled in Grasshopper's display settings.
            Instances.ComponentServer.AddCategoryIcon(ComponentCategory.Tab, Properties.Resources.IfcHopperTab);
            // Core cannot subtract meshes; cut bodies facet with Rhino's mesh booleans.
            Core.Model.CutBody.MeshDifference = DocumentOpenings.Difference;
            // Core cannot unite or intersect meshes; unions and intersections facet with Rhino's mesh booleans.
            Core.Model.BooleanResult.MeshBoolean = DocumentOpenings.Boolean;
            // Core cannot facet trimmed surfaces; Breps facet with Rhino.
            Core.Model.BrepGeometry.Mesher = DocumentBreps.Facet;
            return GH_LoadingInstruction.Proceed;
        }
    }
}
