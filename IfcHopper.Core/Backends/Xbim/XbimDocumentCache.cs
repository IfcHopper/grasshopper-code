using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using Xbim.Common;
using Xbim.Common.Step21;
using Xbim.IO;
using Xbim.IO.Memory;

namespace IfcHopper.Core.Backends.Xbim
{
    /// <summary>
    /// Retains the eight most recently used completed parses by path and file stamp.
    /// Concurrent callers for the same stamp share the parse. Different paths can parse independently.
    /// Evicted models are not disposed because lazily loaded objects may still reference them.
    /// </summary>
    internal static class XbimDocumentCache
    {
        internal const int Capacity = 8;
        private static readonly Dictionary<string, PendingEntry> Cache = new Dictionary<string, PendingEntry>(StringComparer.OrdinalIgnoreCase);
        private static readonly LinkedList<PendingEntry> Recent = new LinkedList<PendingEntry>();
        private static readonly object Sync = new object();

        // File each opened model came from, with its stamp when it was read; weak, so replaced models can still be collected.
        private static readonly ConditionalWeakTable<MemoryModel, Entry> Sources = new ConditionalWeakTable<MemoryModel, Entry>();

        /// <summary>Opens an IFC file, or returns the cached model when the file is unchanged since it was opened.</summary>
        /// <exception cref="FileNotFoundException">The file does not exist.</exception>
        /// <exception cref="InvalidDataException">The file is not an IFC STEP file, is truncated or cannot be parsed.</exception>
        public static MemoryModel Open(string path)
        {
            var info = new FileInfo(Path.GetFullPath(path));
            if (!info.Exists) throw new FileNotFoundException("IFC file not found.", info.FullName);

            PendingEntry pending;
            lock (Sync)
            {
                if (!Cache.TryGetValue(info.FullName, out pending) || pending.LastWrite != info.LastWriteTimeUtc || pending.Length != info.Length)
                {
                    if (pending?.RecentNode != null) Recent.Remove(pending.RecentNode);
                    pending = new PendingEntry(info);
                    Cache[info.FullName] = pending;
                }
            }

            MemoryModel model;
            try { model = pending.Model.Value; }
            catch
            {
                lock (Sync)
                    if (Cache.TryGetValue(info.FullName, out var current) && current == pending)
                        Cache.Remove(info.FullName);
                throw;
            }

            lock (Sync)
            {
                if (!Cache.TryGetValue(info.FullName, out var current) || current != pending) return model;
                if (pending.RecentNode != null) Recent.Remove(pending.RecentNode);
                pending.RecentNode = Recent.AddFirst(pending);
                if (Recent.Count > Capacity)
                {
                    Cache.Remove(Recent.Last.Value.Path);
                    Recent.RemoveLast();
                }
            }
            return model;
        }

        /// <summary>
        /// The file a cached model was opened from, checked to be unchanged since: same last-write time and length.
        /// </summary>
        /// <remarks>
        /// In-place writes reopen the file and map cached entities to the fresh copy by entity label (#48). Labels of a file
        /// rewritten since, by another tool or by an earlier IfcHopper write onto its own source, usually name other
        /// entities, so edits would silently attach to the wrong ones. The stamp cannot detect a rewrite that keeps both
        /// the time stamp and the length; that is accepted as unlikely.
        /// </remarks>
        /// <exception cref="InvalidOperationException">The model's source is unknown, missing or changed since it was read.</exception>
        public static string UnchangedPathOf(MemoryModel model)
        {
            if (!Sources.TryGetValue(model, out var entry))
                throw new InvalidOperationException("The source file of this model is no longer known; read it again.");
            var info = new FileInfo(entry.Path);
            if (!info.Exists)
                throw new InvalidOperationException($"The source file '{entry.Path}' no longer exists, so the model cannot be edited in place; nothing was written.");
            if (info.LastWriteTimeUtc != entry.LastWrite || info.Length != entry.Length)
                throw new InvalidOperationException($"The source file '{entry.Path}' changed since it was read (for example by an earlier write onto it); " +
                    "nothing was written. Read the file again (recompute Read IFC) and then write.");
            return entry.Path;
        }

        /// <summary>
        /// The point lists a cached model was parsed without, read from its source file on demand; null for a model that was not
        /// opened by this cache, such as the full copy that in-place writes parse, or a model whose schema has no 3D point lists.
        /// </summary>
        public static XbimRawEntities RawEntitiesOf(IModel model) =>
            model is MemoryModel memory && Sources.TryGetValue(memory, out var entry) ? entry.RawEntities : null;

        /// <summary>Runs read-time screening once per cached model, retrying on a later read if screening fails.</summary>
        public static IReadOnlyList<string> ReadWarnings(MemoryModel model, Func<string, string[]> screen)
        {
            if (!Sources.TryGetValue(model, out var entry))
                throw new InvalidOperationException("The IFC model was not opened by the document cache.");
            lock (entry)
            {
                if (entry.Warnings == null)
                {
                    var warnings = screen(UnchangedPathOf(model));
                    UnchangedPathOf(model);
                    entry.Warnings = Array.AsReadOnly(warnings);
                }
                return entry.Warnings;
            }
        }

        /// <summary>
        /// Parses a file without its 3D point lists (<see cref="XbimRawEntities.SkippedTypes"/>) and locates those in the file, turning
        /// parser failures into <see cref="InvalidDataException"/> that names the file. File access errors (locked, no permission)
        /// keep their own exception types.
        /// </summary>
        /// <remarks>
        /// Skipping the point lists is what lets large tessellated models fit in memory; the geometry reader reads each list from
        /// the file when its element's geometry is first asked for, so the file must stay unchanged until then. The arguments
        /// other than the skipped types are those of <see cref="MemoryModel.OpenRead(string)"/> for STEP files (Xbim.IO.MemoryModel
        /// 6.1.605). Skipping a type also clears every reference to it: owners are recorded by the scan, see
        /// <see cref="XbimRawEntities"/>.
        /// </remarks>
        private static (MemoryModel Model, XbimRawEntities Raw) Parse(FileInfo info)
        {
            // xBIM reads a truncated STEP file without an error, as the entities before the cut (#54): an interrupted copy or
            // export would then look like a valid, smaller model. ISO 10303-21 files end with END-ISO-10303-21;, so check it first.
            using (var stream = new FileStream(info.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                CheckStepTerminator(stream, info.Name);
            // As MemoryModel.OpenRead for a name without .ifc or .stp; .ifcxml and .ifczip have already failed the terminator check.
            if (!info.FullName.IsStepTextFile()) throw new FileLoadException($"File is an invalid model format: {info.FullName}");
            MemoryModel model;
            try
            {
                using (var stream = new FileStream(info.FullName, FileMode.Open, FileAccess.Read, FileShare.Read))
                    model = MemoryModel.OpenReadStep21(stream, null, XbimRawEntities.SkippedTypes, false, true);
            }
            catch (Exception e) when (!(e is IOException) && !(e is UnauthorizedAccessException))
            {
                throw new InvalidDataException($"'{info.Name}' is not a readable IFC file: {e.Message}", e);
            }

            try
            {
                // IFC2X3 has no point lists.
                var raw = model.SchemaVersion == XbimSchemaVersion.Ifc2X3 ? null : XbimRawEntities.Scan(info.FullName, info.LastWriteTimeUtc, info.Length);
                return (model, raw);
            }
            catch
            {
                model.Dispose();
                throw;
            }
        }

        private const string StepTerminator = "END-ISO-10303-21;";

        /// <summary>Whether the file ends with the STEP terminator, allowing trailing white space and padding.</summary>
        internal static void CheckStepTerminator(Stream stream, string name)
        {
            var start = stream.Position;
            var tail = new byte[Math.Min(stream.Length, 1024)];
            stream.Seek(-tail.Length, SeekOrigin.End);
            var read = 0;
            while (read < tail.Length)
            {
                var count = stream.Read(tail, read, tail.Length - read);
                if (count == 0) break;
                read += count;
            }
            stream.Position = start;
            var text = System.Text.Encoding.ASCII.GetString(tail, 0, read).TrimEnd(' ', '\t', '\r', '\n', '\0');
            if (!text.EndsWith(StepTerminator, StringComparison.Ordinal))
                throw new InvalidDataException($"'{name}' is incomplete: it does not end with END-ISO-10303-21; as an IFC file must. " +
                    "It was probably cut off by an interrupted export or copy; export or copy it again.");
        }

        private sealed class Entry
        {
            public string Path { get; }
            public DateTime LastWrite { get; }
            public long Length { get; }
            public IReadOnlyList<string> Warnings { get; set; }
            public XbimRawEntities RawEntities { get; }

            public Entry(string path, DateTime lastWrite, long length, XbimRawEntities rawEntities)
            {
                Path = path;
                LastWrite = lastWrite;
                Length = length;
                RawEntities = rawEntities;
            }
        }

        private sealed class PendingEntry
        {
            public string Path { get; }
            public DateTime LastWrite { get; }
            public long Length { get; }
            public Lazy<MemoryModel> Model { get; }
            public LinkedListNode<PendingEntry> RecentNode { get; set; }

            public PendingEntry(FileInfo info)
            {
                Path = info.FullName;
                LastWrite = info.LastWriteTimeUtc;
                Length = info.Length;
                Model = new Lazy<MemoryModel>(() =>
                {
                    var (model, raw) = Parse(info);
                    info.Refresh();
                    if (!info.Exists || info.LastWriteTimeUtc != LastWrite || info.Length != Length)
                    {
                        model.Dispose();
                        throw new IOException("The IFC file changed while it was being read. Read the file again.");
                    }
                    Sources.Add(model, new Entry(Path, LastWrite, Length, raw));
                    return model;
                });
            }
        }
    }
}
