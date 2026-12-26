using IfcHopper.Core.Backends.Xbim;

namespace IfcHopper.Core.IO
{
    /// <summary>
    /// Default xBIM services for standalone Core callers. Hosts can supply their own services to the model operations.
    /// </summary>
    /// <remarks>References are immutable and shared for the lifetime of the process. The schema supports concurrent reads.
    /// Work on lazy model values from the same source on a single thread, following the reader's model lifetime contract.</remarks>
    public static class IfcBackend
    {
        /// <summary>Schema metadata for IFC classes and value types.</summary>
        public static ISchemaInfo Schema { get; } = new XbimSchemaInfo();
        /// <summary>Reader for STEP headers and lazy IFC models.</summary>
        public static IIfcReader Reader { get; } = new XbimIfcReader(Schema);
        /// <summary>Writer for new IFC files and supported edits to existing files.</summary>
        public static IIfcWriter Writer { get; } = new XbimIfcWriter(Schema);
        /// <summary>Profiles saved as text and read back.</summary>
        public static IProfileText ProfileText { get; } = new XbimProfileText(Schema);
        /// <summary>Extruded and revolved solids saved as text and read back.</summary>
        public static ISolidText SolidText { get; } = new XbimSolidText(Schema);
    }
}
