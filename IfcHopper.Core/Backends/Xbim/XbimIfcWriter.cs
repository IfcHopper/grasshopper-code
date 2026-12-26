using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using IfcHopper.Core.Geometry;
using IfcHopper.Core.IO;
using IfcHopper.Core.Model;
using Xbim.Common;
using Xbim.Common.Step21;
using Xbim.Ifc4.Interfaces;
using Xbim.Ifc4.MeasureResource;
using Xbim.IO.Memory;

namespace IfcHopper.Core.Backends.Xbim
{
    /// <summary>
    /// Writes an <see cref="IfcHopperModel"/> using xBIM: models read from a file are written from their source file (in its schema),
    /// other models are built as new IFC4X3_ADD2, IFC4 or IFC2X3 files.
    /// </summary>
    public class XbimIfcWriter : IIfcWriter
    {
        private readonly ISchemaInfo _schema;

        public XbimIfcWriter() : this(new XbimSchemaInfo()) { }

        public XbimIfcWriter(ISchemaInfo schema) => _schema = schema ?? throw new ArgumentNullException(nameof(schema));

        public const string OriginatingSystem = "IfcHopper";

        public IReadOnlyList<string> Write(IfcHopperModel model, string path, IfcSchema? schema = null, ICollection<string> remarks = null)
        {
            if (model?.Project == null) throw new ArgumentException("Model has no project.", nameof(model));

            if (model.Project.Source is IPersistEntity source && source.Model is MemoryModel sourceModel)
            {
                var sourceSchema = SchemaOf(sourceModel);
                if (schema == null || schema == sourceSchema) return WriteInPlace(sourceModel, model, path, remarks);

                var warnings = new List<string>
                {
                    $"The model was read from an {sourceSchema.Name()} file and is rebuilt as a new {schema.Value.Name()} file: data IfcHopper does not model " +
                    "(e.g. other representations, unmapped objects and relationships) is not carried over.",
                };
                warnings.AddRange(WriteNew(model, path, schema.Value));
                return warnings;
            }
            return WriteNew(model, path, schema ?? IfcSchema.Ifc4x3);
        }

        internal static IfcSchema SchemaOf(IModel model) =>
            model.SchemaVersion == XbimSchemaVersion.Ifc2X3 ? IfcSchema.Ifc2x3 : model.SchemaVersion == XbimSchemaVersion.Ifc4 ? IfcSchema.Ifc4 : IfcSchema.Ifc4x3;

        /// <summary>
        /// Writes a model read from a file: a fresh copy of the source file is opened, the edits are applied to it
        /// (<see cref="XbimInPlaceEditor"/>) and it is saved, so data IfcHopper does not map is preserved.
        /// The cached source model is never modified.
        /// </summary>
        private IReadOnlyList<string> WriteInPlace(MemoryModel source, IfcHopperModel model, string path, ICollection<string> remarks)
        {
            var sourcePath = XbimDocumentCache.UnchangedPathOf(source);
            using (var ifc = MemoryModel.OpenRead(sourcePath))
            {
                var editor = new XbimInPlaceEditor(ifc, _schema, model.Author, model.Organization) { MeshesOnly = model.MeshesOnly };
                using (var txn = ifc.BeginTransaction("IfcHopper edit"))
                {
                    editor.Apply(model.Project, model.Types, model.Materials);
                    txn.Commit();
                }

                var fileName = ifc.Header.FileName;
                fileName.Name = Path.GetFileName(path);
                if (!string.IsNullOrWhiteSpace(model.Author)) fileName.AuthorName = new List<string> { model.Author };
                if (!string.IsNullOrWhiteSpace(model.Organization)) fileName.Organization = new List<string> { model.Organization };
                Save(ifc, path);
                if (remarks != null) foreach (var remark in editor.Remarks) remarks.Add(remark);
                return editor.Warnings;
            }
        }

        /// <summary>Replacements of one destination, by full path, are made one at a time.</summary>
        private static readonly ConcurrentDictionary<string, object> ReplaceLocks =
            new ConcurrentDictionary<string, object>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Attempts to replace a destination that another program holds for a moment.</summary>
        private const int ReplaceAttempts = 5;

        /// <summary>
        /// Saves through a temporary file so a failed write never leaves a truncated file, e.g. when overwriting the source.
        /// On failure the destination is unchanged and the temporary file is deleted (#54).
        /// Windows refuses to replace a file that is still being replaced, so saves to one path in this process replace it
        /// in turn, and a destination held by another program (an indexer or a virus scanner) is retried a few times.
        /// </summary>
        private static void Save(MemoryModel ifc, string path)
        {
            path = Path.GetFullPath(path);
            var directory = Path.GetDirectoryName(path);
            if (string.IsNullOrEmpty(directory)) throw new ArgumentException("An IFC file path is required.", nameof(path));
            Directory.CreateDirectory(directory);
            var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var stream = File.Create(temp))
                    ifc.SaveAsStep21(stream);
                lock (ReplaceLocks.GetOrAdd(path, _ => new object()))
                {
                    for (var attempt = 1; ; attempt++)
                    {
                        try
                        {
                            Replace(temp, path);
                            break;
                        }
                        catch (Exception error) when (attempt < ReplaceAttempts && Held(error, path))
                        {
                            Thread.Sleep(20 * attempt);
                        }
                    }
                }
            }
            finally
            {
                // Present only when saving or replacing failed; never hide the original exception.
                try { if (File.Exists(temp)) File.Delete(temp); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        private static void Replace(string temp, string path)
        {
#if NETFRAMEWORK
            // .NET Framework has no overwriting File.Move. File.Replace swaps an existing destination in one step
            // on the same volume, which the sibling temporary file guarantees; a new destination is a plain move.
            try { File.Move(temp, path); }
            catch (IOException) when (File.Exists(path))
            {
                File.Replace(temp, path, null);
            }
#else
            File.Move(temp, path, true);
#endif
        }

        /// <summary>
        /// Whether a failed replacement may succeed when tried again: the destination is a file that something holds,
        /// not a folder or a path that cannot be written.
        /// </summary>
        private static bool Held(Exception error, string path) =>
            (error is IOException || error is UnauthorizedAccessException) && !Directory.Exists(path)
            && !(error is FileNotFoundException) && !(error is DirectoryNotFoundException) && !(error is PathTooLongException);

        private IReadOnlyList<string> WriteNew(IfcHopperModel model, string path, IfcSchema schema)
        {
            using (var ifc = new MemoryModel(Factory(schema)))
            {
                var builder = new XbimEntityBuilder(ifc, _schema) { Author = model.Author, Organization = model.Organization, MeshesOnly = model.MeshesOnly };
                using (var txn = ifc.BeginTransaction("IfcHopper write"))
                {
                    builder.AddProject(model.Project);
                    txn.Commit();
                }

                ifc.Header.FileName.Name = Path.GetFileName(path);
                ifc.Header.FileName.OriginatingSystem = OriginatingSystem;
                if (!string.IsNullOrWhiteSpace(model.Author)) ifc.Header.FileName.AuthorName = new List<string> { model.Author };
                if (!string.IsNullOrWhiteSpace(model.Organization)) ifc.Header.FileName.Organization = new List<string> { model.Organization };
                Save(ifc, path);
                return builder.Warnings;
            }
        }

        internal static IEntityFactory Factory(IfcSchema schema)
        {
            switch (schema)
            {
                case IfcSchema.Ifc2x3: return new global::Xbim.Ifc2x3.EntityFactoryIfc2x3();
                case IfcSchema.Ifc4: return new global::Xbim.Ifc4.EntityFactoryIfc4();
                default: return new global::Xbim.Ifc4x3.EntityFactoryIfc4x3Add2();
            }
        }
    }
}
