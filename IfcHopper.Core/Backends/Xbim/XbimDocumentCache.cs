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

        public static MemoryModel Open(string path)
        {
            var info = new FileInfo(Path.GetFullPath(path));
            if (!info.Exists) throw new FileNotFoundException("IFC file not found.", info.FullName);

            lock (Sync)
            {
                if (Cache.TryGetValue(info.FullName, out var entry) && entry.LastWrite == info.LastWriteTimeUtc && entry.Length == info.Length)
                    return entry.Model;

                var model = MemoryModel.OpenRead(info.FullName);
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
