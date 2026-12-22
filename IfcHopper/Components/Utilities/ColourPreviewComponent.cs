using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Runtime.CompilerServices;
using Grasshopper.Kernel;
using Grasshopper.Kernel.Data;
using Grasshopper.Kernel.Types;
using IfcHopper.Core.Model;
using IfcHopper.Types;
using Rhino;
using Rhino.Display;
using Rhino.DocObjects;
using Rhino.Geometry;

namespace IfcHopper.Components
{
    /// <summary>
    /// Previews IFC objects in their IFC colours: each mesh in its surface style, else in its element's material colour. Draws the cut
    /// meshes that every element preview shares (<see cref="CutBodies"/>), so showing colours copies no geometry.
    /// </summary>
    /// <remarks>
    /// IfcHopper's own previews stay in Grasshopper's standard shading (beta.3, see docs/PREVIEW.md); this component is the explicit
    /// way to see the stored colours. Elements are collected during the solve and their cut bodies prepared at its end when the
    /// preview is visible, like element parameters (#55), so drawing only draws. Display materials are made once per distinct colour.
    /// </remarks>
    public class ColourPreviewComponent : IfcComponent
    {
        /// <summary>Elements given directly or found below spatial objects, each once: these are baked (with their parts).</summary>
        private readonly List<Element> _roots = new List<Element>();

        /// <summary>The roots and all their parts, each once: these are drawn.</summary>
        private readonly List<Element> _elements = new List<Element>();

        private Colour _fallback;
        private Prepared _prepared;

        public ColourPreviewComponent()
            : base("Colour Preview", "ColPreview",
                "Previews IFC objects in their IFC colours: each mesh in its own surface style, else in its element's material colour, " +
                "with transparency. Spatial objects and the project preview every element below them. Uses the meshes of the standard " +
                "previews, so it adds no geometry; hide the upstream previews to see the colours. Baking bakes the elements with their colours.",
                ComponentCategory.Tab, ComponentCategory.Utilities)
        {
            ObjectChanged += (sender, e) =>
            {
                if (e.Type == GH_ObjectEventType.Preview && !Hidden && !Locked) Prepare(DocumentUnits.For(this));
            };
        }

        protected override void RegisterInputParams(GH_InputParamManager pManager)
        {
            pManager.AddGenericParameter("Objects", "O",
                "IFC objects to preview, e.g. Find Objects' Elements or Deconstruct Model's Project. Elements show with their parts; spatial objects and " +
                "the project show every element below them (loading them). Each element is drawn once.", GH_ParamAccess.tree);
            pManager.AddColourParameter("Fallback", "F",
                "Colour of meshes that have neither a surface style nor a coloured material; alpha sets the transparency. " +
                "Empty: Grasshopper's standard preview colour.", GH_ParamAccess.list);
            pManager[1].Optional = true;
        }

        protected override void RegisterOutputParams(GH_OutputParamManager pManager) { }

        protected override bool HasSuccessfulResults => _elements.Count > 0;

        protected override void BeforeSolveInstance()
        {
            base.BeforeSolveInstance();
            _roots.Clear();
            _elements.Clear();
            _fallback = null;
            Release();
        }

        protected override void SolveInstance(IGH_DataAccess DA)
        {
            if (!DA.GetDataTree(0, out GH_Structure<IGH_Goo> objects)) return;
            var fallback = new List<GH_Colour>();
            DA.GetDataList(1, fallback);
            var colours = fallback.Where(c => c != null && c.IsValid && !c.Value.IsEmpty).ToList();
            if (colours.Count > 1) AddRuntimeMessage(GH_RuntimeMessageLevel.Warning, "Fallback takes one colour; the first is used.");
            _fallback = colours.Count > 0 ? DocumentGeometry.ToColour(colours[0].Value) : null;

            var roots = new HashSet<Element>(ReferenceComparer.Instance);
            var drawn = new HashSet<Element>(ReferenceComparer.Instance);
            var unsupported = new List<string>();
            for (int branch = 0; branch < objects.PathCount; branch++)
                for (int index = 0; index < objects.Branches[branch].Count; index++)
                {
                    switch (objects.Branches[branch][index]?.ScriptVariable())
                    {
                        case null:
                            break;
                        case Element element:
                            AddRoot(element, roots, drawn);
                            break;
                        case ElementType _:
                            unsupported.Add($"{objects.Paths[branch]}[{index}] is an element type; preview its occurrences instead");
                            break;
                        case ModelObject spatial:
                            foreach (var element in ElementsBelow(spatial)) AddRoot(element, roots, drawn);
                            break;
                        default:
                            unsupported.Add($"{objects.Paths[branch]}[{index}] is not an IFC object");
                            break;
                    }
                }
            foreach (var message in unsupported.Take(10))
                AddRuntimeMessage(GH_RuntimeMessageLevel.Warning, $"Objects {message}; it is not previewed.");
            if (unsupported.Count > 10)
                AddRuntimeMessage(GH_RuntimeMessageLevel.Warning, $"{unsupported.Count - 10} more Objects are not previewed.");

            var units = DocumentUnits.For(this);
            var definition = OnPingDocument();
            if (definition != null) ElementPreviews.TrackUnits(this, definition, units);
            if (!Hidden && !Locked) Prepare(units);
        }

        private void AddRoot(Element element, HashSet<Element> roots, HashSet<Element> drawn)
        {
            // An element already drawn as a part of another one is baked with it.
            if (drawn.Contains(element) || !roots.Add(element)) return;
            _roots.Add(element);
            AddWithParts(element, drawn);
        }

        private void AddWithParts(Element element, HashSet<Element> drawn)
        {
            if (!drawn.Add(element)) return;
            _elements.Add(element);
            foreach (var part in element.Parts) AddWithParts(part, drawn);
        }

        /// <summary>The elements below a spatial object (not their parts), depth first in child order.</summary>
        private static IEnumerable<Element> ElementsBelow(ModelObject spatial)
        {
            var pending = new Stack<ModelObject>();
            pending.Push(spatial);
            while (pending.Count > 0)
            {
                var current = pending.Pop();
                var children = current.Children.ToList();
                for (int i = children.Count - 1; i >= 0; i--)
                {
                    if (children[i] is Element element) continue;
                    pending.Push(children[i]);
                }
                foreach (var element in children.OfType<Element>()) yield return element;
            }
        }

        /// <summary>
        /// Computes or reuses the cut bodies of the elements in <paramref name="units"/> and sorts their previews (Breps of solids, else
        /// meshes) by colour. Reports
        /// elements whose geometry cannot be read, or whose openings could not be subtracted, as one warning each.
        /// </summary>
        private Prepared Prepare(DocumentUnits units)
        {
            if (_prepared != null && _prepared.MetresPerUnit == units.MetresPerUnit && _prepared.ToleranceMetres == units.ToleranceMetres) return _prepared;
            Release();
            var prepared = new Prepared(units);
            int unreadable = 0, uncut = 0;
            string firstUnreadable = null, firstUncut = null;
            foreach (var element in _elements)
            {
                CutBodies.CutBody cut;
                try { cut = CutBodies.Get(element, units); }
                catch (Exception error) when (CutBodies.IsReadFailure(error))
                {
                    if (unreadable++ == 0) firstUnreadable = $"{element.IfcClass} '{element.Name}': {error.Message}";
                    continue;
                }
                if (cut.Failed && uncut++ == 0) firstUncut = $"{element.IfcClass} '{element.Name}'";
                prepared.Bounds.Union(cut.PreviewBounds);
                foreach (var part in cut.Preview) prepared.Add(part, part.Colour ?? _fallback);
            }
            _prepared = prepared;

            if (unreadable > 0)
                AddRuntimeMessage(GH_RuntimeMessageLevel.Warning, unreadable == 1 ? $"Preview unavailable for {firstUnreadable}"
                    : $"Preview unavailable for {unreadable} elements, e.g. {firstUnreadable}");
            if (uncut > 0)
                AddRuntimeMessage(GH_RuntimeMessageLevel.Warning, $"Could not subtract openings from {(uncut == 1 ? firstUncut : $"{uncut} elements, e.g. {firstUncut}")}. " +
                    "The uncut body is displayed.");
            return prepared;
        }

        /// <summary>The prepared meshes for the document of the drawn viewport; prepares them only as a fallback (e.g. after undoing a preview change).</summary>
        private Prepared PreparedFor(RhinoViewport viewport)
        {
            if (_elements.Count == 0) return null;
            var document = viewport?.ParentView?.Document;
            return Prepare(document == null ? DocumentUnits.Fallback : DocumentUnits.ForRhino(document));
        }

        public override bool IsPreviewCapable => true;

        public override BoundingBox ClippingBox => _elements.Count == 0 ? BoundingBox.Empty : Prepare(DocumentUnits.For(this)).Bounds;

        public override void DrawViewportMeshes(IGH_PreviewArgs args)
        {
            var prepared = PreparedFor(args.Viewport);
            if (prepared == null) return;
            var selected = Attributes.Selected;
            // Opaque first, so that transparent meshes blend over them.
            foreach (var batch in prepared.Batches.Where(b => !b.Transparent).Concat(prepared.Batches.Where(b => b.Transparent)))
            {
                var material = selected ? args.ShadeMaterial_Selected : batch.Material ?? args.ShadeMaterial;
                foreach (var part in batch.Parts) part.DrawShaded(args.Display, material);
            }
        }

        public override void DrawViewportWires(IGH_PreviewArgs args)
        {
            var prepared = PreparedFor(args.Viewport);
            if (prepared == null) return;
            var colour = Attributes.Selected ? args.WireColour_Selected : args.WireColour;
            foreach (var batch in prepared.Batches)
                foreach (var part in batch.Parts) part.DrawWires(args.Display, colour, 1);
        }

        public override bool IsBakeCapable => _roots.Count > 0;

        public override void BakeGeometry(RhinoDoc doc, List<Guid> obj_ids) => BakeGeometry(doc, null, obj_ids);

        /// <summary>Bakes each element as Element parameters do: named after it, with its IFC colours, class and GlobalId.</summary>
        public override void BakeGeometry(RhinoDoc doc, ObjectAttributes att, List<Guid> obj_ids)
        {
            foreach (var element in _roots)
                if (new ElementGoo(element).BakeGeometry(doc, att, true, out var id)) obj_ids.Add(id);
        }

        public override void RemovedFromDocument(GH_Document document)
        {
            Release();
            base.RemovedFromDocument(document);
        }

        private void Release()
        {
            _prepared?.Dispose();
            _prepared = null;
        }

        /// <summary>Number of elements drawn and the colours of their meshes, for host checks (read through reflection).</summary>
        internal IReadOnlyList<(Color Colour, int Meshes)> PreviewColours() =>
            (_elements.Count == 0 ? new List<Batch>() : Prepare(DocumentUnits.For(this)).Batches).Select(b => (b.Material == null ? Color.Empty : Color.FromArgb((int)Math.Round((1 - b.Material.Transparency) * 255), b.Material.Diffuse), b.Parts.Count)).ToList();

        internal int PreviewElementCount => _elements.Count;

        protected override Bitmap Icon => Properties.Resources.ColourPreview;
        public override Guid ComponentGuid => new Guid("54c4e334-bacb-47fe-ad62-6d89ebba3795");

        /// <summary>Shared previews (Breps of solids, else cut meshes) grouped by display material, for one document unit scale. Owns its materials.</summary>
        private sealed class Prepared : IDisposable
        {
            private readonly Dictionary<int, Batch> _byColour = new Dictionary<int, Batch>();
            private Batch _standard;

            public Prepared(DocumentUnits units)
            {
                MetresPerUnit = units.MetresPerUnit;
                ToleranceMetres = units.ToleranceMetres;
            }

            public double MetresPerUnit { get; }
            public double ToleranceMetres { get; }
            public BoundingBox Bounds = BoundingBox.Empty;
            public List<Batch> Batches { get; } = new List<Batch>();

            /// <summary>Adds a shared preview part (never changed) with its display colour; null draws in Grasshopper's preview material.</summary>
            public void Add(PreviewPart part, Colour colour)
            {
                Batch batch;
                if (colour == null)
                {
                    if (_standard == null) Batches.Add(_standard = new Batch(null));
                    batch = _standard;
                }
                else
                {
                    var color = DocumentGeometry.ToColor(colour);
                    if (!_byColour.TryGetValue(color.ToArgb(), out batch))
                    {
                        batch = new Batch(new DisplayMaterial(Color.FromArgb(color.R, color.G, color.B), 1 - color.A / 255.0));
                        _byColour[color.ToArgb()] = batch;
                        Batches.Add(batch);
                    }
                }
                batch.Parts.Add(part);
            }

            public void Dispose()
            {
                foreach (var batch in Batches) batch.Material?.Dispose();
            }
        }

        private sealed class Batch
        {
            public Batch(DisplayMaterial material) => Material = material;
            public DisplayMaterial Material { get; }
            public bool Transparent => Material != null && Material.Transparency > 0;
            public List<PreviewPart> Parts { get; } = new List<PreviewPart>();
        }

        private sealed class ReferenceComparer : IEqualityComparer<Element>
        {
            public static readonly ReferenceComparer Instance = new ReferenceComparer();
            public bool Equals(Element a, Element b) => ReferenceEquals(a, b);
            public int GetHashCode(Element element) => RuntimeHelpers.GetHashCode(element);
        }
    }
}
