using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Threading;
using IfcHopper.Core.Model;
using Rhino.Geometry;

namespace IfcHopper
{
    /// <summary>
    /// Cut body meshes (<see cref="DocumentOpenings.CutBody"/>) computed once per Core element and document unit scale, and shared
    /// by every wrapper of the element: previews, bakes and Deconstruct Object (#55). Previews draw solid body items as Breps
    /// (<see cref="CutBody.Preview"/>), made on first use from the same cut.
    /// </summary>
    /// <remarks>
    /// <para>Computing a cut body loads lazy geometry from the source file and runs Rhino mesh booleans for openings, so it can
    /// take seconds on large models. Element parameters fill the cache at the end of a solve (<see cref="Types.ElementParam"/>
    /// PostProcessData) when their preview is on, and again when a preview is turned on or the document units change
    /// (<see cref="ElementPreviews"/>), so drawing reads finished meshes. Drawing computes a missing entry only as a fallback:
    /// after undoing a preview change (Grasshopper raises no event for it), after a unit change in a host that raises no
    /// DocumentPropertiesChanged (headless Rhino), or for elements previewed by a parameter that is not IfcHopper's.</para>
    /// <para>Keys are weak: an entry lives as long as its <see cref="Element"/> and holds no document or file handle. Elements
    /// are not changed once output (modify components edit copies), so the entry stays valid; a different document unit
    /// scale replaces it. Cached meshes are shared: callers must not change them and must duplicate a mesh they hand out
    /// as output data. Thread-safe; one element is computed by one thread at a time.</para>
    /// </remarks>
    internal static class CutBodies
    {
        private static readonly ConditionalWeakTable<Element, Slot> Cache = new ConditionalWeakTable<Element, Slot>();

        private static long _computations;

        /// <summary>Number of cut bodies computed since the plugin loaded; host checks use it to prove reuse.</summary>
        public static long Computations => Interlocked.Read(ref _computations);

        /// <summary>The element's cut body in the current document units, computed now when it is not cached yet.</summary>
        /// <exception cref="Exception">Whatever reading the geometry threw; the failure is cached as well and rethrown on later calls.</exception>
        public static CutBody Get(Element element, DocumentUnits units)
        {
            var scale = units.MetresPerUnit;
            var slot = Cache.GetValue(element, _ => new Slot());
            lock (slot)
            {
                if (slot.Value == null || slot.Value.MetresPerUnit != scale || slot.Value.ToleranceMetres != units.ToleranceMetres)
                {
                    Interlocked.Increment(ref _computations);
                    try
                    {
                        var body = DocumentOpenings.CutBody(element, units, out var failed, out var items);
                        slot.Value = new CutBody(units, body, failed, null, items);
                    }
                    catch (Exception e) when (IsReadFailure(e))
                    {
                        slot.Value = new CutBody(units, Array.Empty<(Mesh, Colour)>(), false, ExceptionDispatchInfo.Capture(e), new List<DocumentOpenings.ItemCut>());
                    }
                }
                slot.Value.Error?.Throw();
                return slot.Value;
            }
        }

        internal static bool IsReadFailure(Exception error) =>
            error is IOException || error is InvalidDataException || error is UnauthorizedAccessException ||
            error is ArgumentException || error is NotSupportedException;

        private sealed class Slot
        {
            public CutBody Value;
        }

        /// <summary>Body meshes of one element (document units) with openings subtracted, paired with their IFC colour data.</summary>
        internal sealed class CutBody
        {
            public double MetresPerUnit { get; }
            public double ToleranceMetres { get; }

            /// <summary>Shared meshes: do not change them; duplicate one before handing it out as data.</summary>
            public IReadOnlyList<(Mesh Mesh, Colour Colour)> Body { get; }

            /// <summary>Whether a boolean failed; that mesh is uncut.</summary>
            public bool Failed { get; }
            public BoundingBox Bounds { get; }

            internal ExceptionDispatchInfo Error { get; }

            private readonly DocumentUnits _units;
            private readonly IReadOnlyList<DocumentOpenings.ItemCut> _items;
            private IReadOnlyList<PreviewPart> _preview;
            private BoundingBox _previewBounds;

            /// <summary>
            /// What previews draw: each solid body item as its Brep (cut by the openings when Rhino can), other items as their cut meshes
            /// (<see cref="DocumentOpenings.Preview"/>). Made on first use, so bakes and the 1.0 Deconstruct Object do not pay for Breps;
            /// element parameters ask for it at the end of a solve. Shared: never change the parts. Thread-safe.
            /// </summary>
            public IReadOnlyList<PreviewPart> Preview
            {
                get
                {
                    lock (_items)
                    {
                        if (_preview == null)
                        {
                            var parts = _items.SelectMany(i => DocumentOpenings.Preview(i, _units)).ToList();
                            var bounds = Bounds;
                            foreach (var part in parts) bounds.Union(part.Bounds);
                            _previewBounds = bounds;
                            _preview = parts;
                        }
                        return _preview;
                    }
                }
            }

            /// <summary>The bounds of <see cref="Preview"/> and of the meshes: a Brep's curved faces reach beyond its facets.</summary>
            public BoundingBox PreviewBounds
            {
                get
                {
                    _ = Preview;
                    return _previewBounds;
                }
            }

            public CutBody(DocumentUnits units, IReadOnlyList<(Mesh Mesh, Colour Colour)> body, bool failed, ExceptionDispatchInfo error,
                IReadOnlyList<DocumentOpenings.ItemCut> items)
            {
                _units = units;
                _items = items;
                MetresPerUnit = units.MetresPerUnit;
                ToleranceMetres = units.ToleranceMetres;
                Body = body;
                Failed = failed;
                Error = error;
                var bounds = BoundingBox.Empty;
                foreach (var (mesh, _) in body) bounds.Union(mesh.GetBoundingBox(false));
                Bounds = bounds;
            }
        }
    }
}
