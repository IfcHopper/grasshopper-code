using System.Collections.Generic;
using IfcHopper.Core.Model;

namespace IfcHopper.Core.IO
{
    /// <summary>Backend-neutral IFC reader.</summary>
    public interface IIfcReader
    {
        /// <summary>Reads the STEP header and project name without constructing the model.</summary>
        /// <param name="path">Path to a readable IFC STEP file.</param>
        /// <returns>Header values and the project name when present.</returns>
        /// <exception cref="System.IO.FileNotFoundException">The file does not exist.</exception>
        /// <exception cref="System.IO.IOException">The file cannot be opened or read.</exception>
        /// <exception cref="System.UnauthorizedAccessException">Access to the path is denied.</exception>
        /// <exception cref="System.IO.InvalidDataException">The file lacks a required STEP header declaration.</exception>
        IfcHeader ReadHeader(string path);

        /// <summary>
        /// Reads a model. Only the project is converted; children are loaded on first access,
        /// and each object keeps a link to its source entity for in-place writing.
        /// </summary>
        /// <remarks>Use the resulting model and lazy values from the same source on one thread at a time.
        /// Read again for a fresh object graph after a lazy loader reports a failure.
        /// Loading geometry may read the file again: when it changed, moved or was deleted since this read, that loading throws
        /// an <see cref="System.IO.IOException"/> asking to read the file again.</remarks>
        IfcHopperModel Read(string path);

        /// <summary>
        /// GlobalIds of the ancestors of an object read from a file, from the project down to its parent,
        /// or null when the object was not read from a file.
        /// </summary>
        IReadOnlyList<string> GetAncestorIds(ModelObject obj);

        /// <summary>Explains source-file features that prevent translating every product safely in place.</summary>
        /// <param name="model">Model whose source is inspected; authored models need no source validation.</param>
        /// <returns>Empty when supported, otherwise actionable limitations. No objects or geometry are converted or changed.</returns>
        /// <remarks>
        /// Backends must opt into source translation; this prevents silently moving only the mapped portion of a file.
        /// Every backend implements this member: .NET Framework 4.8, which the plugin also targets, does not support
        /// default interface implementations. A backend without whole-model validation returns a limitation whenever
        /// the project has a source.
        /// </remarks>
        IReadOnlyList<string> GetTranslationLimitations(IfcHopperModel model);

        /// <summary>
        /// Number of products by IFC class in the source file that have no object in the model. Writing to the source format keeps them, and
        /// moves them with a translated model.
        /// </summary>
        /// <returns>Empty when there are none or the model was not read from a file.</returns>
        IReadOnlyDictionary<string, int> GetUnmappedProducts(IfcHopperModel model);
    }
}
