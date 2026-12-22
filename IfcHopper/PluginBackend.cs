using IfcHopper.Core.Backends.Xbim;
using IfcHopper.Core.IO;

namespace IfcHopper
{
    /// <summary>Composes the backend services used by the Grasshopper plugin.</summary>
    internal static class PluginBackend
    {
        internal static ISchemaInfo Schema { get; } = new XbimSchemaInfo();
        internal static IIfcReader Reader { get; } = new XbimIfcReader(Schema);
        internal static IIfcWriter Writer { get; } = new XbimIfcWriter(Schema);
        internal static IProfileText ProfileText { get; } = new XbimProfileText(Schema);

        internal static ISolidText SolidText { get; } = new XbimSolidText(Schema);
    }
}
