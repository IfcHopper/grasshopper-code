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
        public static ISchemaInfo Schema { get; } = new XbimSchemaInfo();
        public static IIfcReader Reader { get; } = new XbimIfcReader(Schema);
        public static IIfcWriter Writer { get; } = new XbimIfcWriter(Schema);
    }
}
