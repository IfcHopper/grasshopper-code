using System.Collections.Generic;
using IfcHopper.Core.Model;

namespace IfcHopper.Core.IO
{
    /// <summary>Backend-neutral IFC writer.</summary>
    public interface IIfcWriter
    {
        /// <summary>
        /// Writes the model. <paramref name="schema"/> defaults to IFC4X3 for new models and to the source schema for models read
        /// from a file; a read model written in another schema is rebuilt as a new file.
        /// Returns warnings about data that was downgraded or not saved because the schema does not support it, and edits not applied.
        /// </summary>
        /// <param name="remarks">Receives status notes when given, e.g. what deleting objects in place removed.</param>
        IReadOnlyList<string> Write(IfcHopperModel model, string path, IfcSchema? schema = null, ICollection<string> remarks = null);
    }
}
