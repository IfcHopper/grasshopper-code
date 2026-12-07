using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using Xbim.IO.Memory;

namespace IfcHopper.Core.Backends.Xbim
{
    /// <summary>
    /// Keeps opened IFC files in memory, keyed by full path, and reopens a file only when it changes on disk.
    /// Replaced models are not disposed: lazily loaded objects may still reference them.
    /// </summary>
    internal static class XbimDocumentCache
    {
        private static readonly Dictionary<string, Entry> Cache = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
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

            lock (Sync)
            {
                if (Cache.TryGetValue(info.FullName, out var entry) && entry.LastWrite == info.LastWriteTimeUtc && entry.Length == info.Length)
                    return entry.Model;

                var model = Parse(info);
                entry = new Entry(info.FullName, info.LastWriteTimeUtc, info.Length, model);
                // A freshly opened model is never already in the table; Add is also available on .NET Framework.
                Sources.Add(model, entry);
                Cache[info.FullName] = entry;
                return model;
            }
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
        /// Parses a file, turning parser failures into <see cref="InvalidDataException"/> that names the file. File access errors
        /// (locked, no permission) keep their own exception types.
        /// </summary>
        private static MemoryModel Parse(FileInfo info)
        {
            // xBIM reads a truncated STEP file without an error, as the entities before the cut (#54): an interrupted copy or
            // export would then look like a valid, smaller model. ISO 10303-21 files end with END-ISO-10303-21;, so check it first.
            if (!EndsWithStepTerminator(info.FullName))
                throw new InvalidDataException($"'{info.Name}' is incomplete: it does not end with END-ISO-10303-21; as an IFC file must. " +
                    "It was probably cut off by an interrupted export or copy; export or copy it again.");
            try
            {
                return MemoryModel.OpenRead(info.FullName);
            }
            catch (Exception e) when (!(e is IOException) && !(e is UnauthorizedAccessException))
            {
                throw new InvalidDataException($"'{info.Name}' is not a readable IFC file: {e.Message}", e);
            }
        }

        private const string StepTerminator = "END-ISO-10303-21;";

        /// <summary>Whether the file ends with the STEP terminator, allowing trailing white space and padding.</summary>
        private static bool EndsWithStepTerminator(string path)
        {
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                var tail = new byte[Math.Min(stream.Length, 1024)];
                stream.Seek(-tail.Length, SeekOrigin.End);
                var read = 0;
                while (read < tail.Length)
                {
                    var count = stream.Read(tail, read, tail.Length - read);
                    if (count == 0) break;
                    read += count;
                }
                var text = System.Text.Encoding.ASCII.GetString(tail, 0, read).TrimEnd(' ', '\t', '\r', '\n', '\0');
                return text.EndsWith(StepTerminator, StringComparison.Ordinal);
            }
        }

        private sealed class Entry
        {
            public string Path { get; }
            public DateTime LastWrite { get; }
            public long Length { get; }
            public MemoryModel Model { get; }

            public Entry(string path, DateTime lastWrite, long length, MemoryModel model)
            {
                Path = path;
                LastWrite = lastWrite;
                Length = length;
                Model = model;
            }
        }
    }
}
