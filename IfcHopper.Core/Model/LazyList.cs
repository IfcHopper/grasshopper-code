using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace IfcHopper.Core.Model
{
    /// <summary>Child list that is filled on first access. Used to load models read from a file on demand.</summary>
    internal sealed class LazyList<T>
    {
        private Lazy<List<T>> _items = new Lazy<List<T>>(() => new List<T>());

        public List<T> Value => _items.Value;

        private bool _copiedLoaded;

        /// <summary>
        /// True once the list, or the list it was copied from before that, has been accessed; unloaded lists are unchanged by definition.
        /// </summary>
        public bool IsLoaded => _items.IsValueCreated || _copiedLoaded;

        /// <summary>True once this list itself has been accessed.</summary>
        public bool IsAccessed => _items.IsValueCreated;

        public void SetLoader(Func<IEnumerable<T>> loader) => SetListLoader(() => loader().ToList());

        // Publish a complete list or retain the factory exception until a fresh object graph is read.
        // This protects this value, not other loaders, mutation, or SetLoader on the same object.
        public void SetListLoader(Func<List<T>> loader) =>
            _items = new Lazy<List<T>>(loader, LazyThreadSafetyMode.ExecutionAndPublication);

        /// <summary>A list holding the same items as <paramref name="original"/>, copied (and loaded) on first access.</summary>
        public static LazyList<T> CopyOf(LazyList<T> original)
        {
            var copy = new LazyList<T> { _copiedLoaded = original.IsLoaded };
            copy.SetLoader(() => original.Value);
            return copy;
        }

        /// <summary>A list holding the items of <paramref name="original"/> mapped by <paramref name="map"/>, on first access; loaded when the original is.</summary>
        public static LazyList<T> Mapped(LazyList<T> original, Func<T, T> map)
        {
            var copy = new LazyList<T> { _copiedLoaded = original.IsLoaded };
            copy.SetLoader(() => original.Value.Select(map));
            return copy;
        }
    }
}
