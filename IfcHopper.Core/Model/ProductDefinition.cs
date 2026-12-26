using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using IfcHopper.Core.IO;

namespace IfcHopper.Core.Model
{
    /// <summary>Geometry, material and IFC attribute data shared by an element and an element type.</summary>
    public abstract class ProductDefinition : TypedModelObject
    {
        private LazyList<BodyItem> _body = new LazyList<BodyItem>();
        // Guards the body list and its mesh view. A copy gets its own (see CopyChildren): MemberwiseClone shares this field.
        private object _viewLock = new object();
        private List<MeshGeometry> _meshView;
        private BodyItem[] _viewSource;
        private MeshGeometry[] _viewItems;
        private List<string> _skippedGeometry = new List<string>();
        private bool _geometryEdited;
        private Lazy<MaterialDefinition> _material = new Lazy<MaterialDefinition>(() => null);
        private bool _materialSet;
        private Lazy<Dictionary<string, object>> _attributes = new Lazy<Dictionary<string, object>>(() => new Dictionary<string, object>());
        private readonly ISchemaInfo _schema;

        protected ProductDefinition(string name, string ifcClass, ISchemaInfo schema) : base(name)
        {
            IfcClass = ifcClass;
            _schema = schema ?? throw new ArgumentNullException(nameof(schema));
        }

        /// <summary>IFC entity name, e.g. IfcWall for an occurrence or IfcWallType for a type.</summary>
        public string IfcClass { get; set; }

        /// <summary>Predefined types of the IFC class, from the active schema.</summary>
        public override IReadOnlyList<string> PredefinedTypes => _schema.GetPredefinedTypes(IfcClass);

        /// <summary>Identifier such as a mark or the ID in the authoring tool. Null when unset.</summary>
        public string Tag { get; set; }

        /// <summary>Class-specific attributes. Numeric lengths, areas and volumes use SI units.</summary>
        /// <remarks>Loads attributes on first access for values read from a file.</remarks>
        public Dictionary<string, object> Attributes => _attributes.Value;
        internal bool AttributesLoaded => _attributes.IsValueCreated || _copiedAttributesLoaded;
        private bool _copiedAttributesLoaded;
        internal void LoadAttributes(Func<Dictionary<string, object>> loader) =>
            _attributes = new Lazy<Dictionary<string, object>>(loader, LazyThreadSafetyMode.ExecutionAndPublication);

        /// <summary>
        /// Items of the Body representation, in metres: meshes and parametric solids. Occurrence items are in world coordinates and type
        /// items in type-local coordinates.
        /// </summary>
        /// <remarks>
        /// Loads the body on first access for values read from a file. Items are immutable; edit the body by changing the list or with
        /// <see cref="ReplaceBody"/>. Not thread-safe: change it from one thread.
        /// </remarks>
        public List<BodyItem> Body
        {
            get
            {
                lock (_viewLock)
                {
                    ApplyViewEdits();
                    return _body.Value;
                }
            }
        }

        /// <summary>The body as meshes in metres: <see cref="Body"/> with every item faceted (<see cref="BodyItem.ToMesh"/>).</summary>
        /// <remarks>
        /// Kept for scripts written before parametric geometry; use <see cref="Body"/>. The list stays the same while the body is unchanged.
        /// Changes to it replace the body with its meshes the next time the body is used, so solids edited this way become meshes. Do not
        /// change this list and <see cref="Body"/> between two uses of either: the changes to this list win. Loads and facets the body on
        /// first access for values read from a file.
        /// </remarks>
        [Obsolete("Use Body: Geometry is the body faceted into meshes, so solids edited through it become meshes.")]
        public List<MeshGeometry> Geometry
        {
            get
            {
                lock (_viewLock)
                {
                    ApplyViewEdits();
                    var body = _body.Value;
                    if (_meshView == null || !SameItems(body, _viewSource))
                    {
                        _viewSource = body.ToArray();
                        _meshView = _viewSource.Select(item => item.ToMesh()).ToList();
                        _viewItems = _meshView.ToArray();
                    }
                    return _meshView;
                }
            }
        }

        /// <summary>Puts changes made through <see cref="Geometry"/> into the body. Call under <see cref="_viewLock"/>.</summary>
        private void ApplyViewEdits()
        {
            if (_meshView == null || SameItems(_meshView, _viewItems)) return;
            var body = _body.Value;
            body.Clear();
            body.AddRange(_meshView);
            _viewSource = body.ToArray();
            _viewItems = _meshView.ToArray();
        }

        private static bool SameItems<T>(List<T> list, T[] items) where T : class
        {
            if (list.Count != items.Length) return false;
            for (int i = 0; i < items.Length; i++)
                if (!ReferenceEquals(list[i], items[i])) return false;
            return true;
        }

        /// <summary>The body list to replace: changes made through <see cref="Geometry"/> are applied first, and the mesh view is dropped.</summary>
        private LazyList<BodyItem> DetachBody()
        {
            lock (_viewLock)
            {
                ApplyViewEdits();
                _meshView = null;
                _viewSource = null;
                _viewItems = null;
                return _body;
            }
        }

        /// <remarks>Copies of geometry that was only looked at do not count: comparing geometry with the file is slow, and edits set the flag.</remarks>
        internal bool GeometryLoaded => _body.IsAccessed || _geometryEdited;

        /// <summary>Items skipped during faceting. Access can load and facet the body.</summary>
        /// <remarks>First access loads and facets the body geometry when it has not already been evaluated.</remarks>
        public IReadOnlyList<string> SkippedGeometry
        {
            get
            {
                _ = Body;
                return _skippedGeometry;
            }
        }

        /// <summary>Assigned material, if any. An occurrence can inherit its type's material.</summary>
        /// <remarks>Loads material data on first access for values read from a file.</remarks>
        public virtual MaterialDefinition Material => _material.Value;
        internal bool MaterialLoaded => _material.IsValueCreated || _materialSet;
        internal void LoadMaterial(Func<MaterialDefinition> loader) =>
            _material = new Lazy<MaterialDefinition>(loader, LazyThreadSafetyMode.ExecutionAndPublication);

        /// <summary>Sets the direct material assignment. Null removes the assignment.</summary>
        public void SetMaterial(MaterialDefinition material)
        {
            _material = new Lazy<MaterialDefinition>(() => material);
            _materialSet = true;
        }

        /// <summary>The mesh's own style or the material colour when the mesh has no style.</summary>
        /// <param name="mesh">Mesh whose explicit IFC colour takes precedence.</param>
        /// <returns>The colour to display, or null when neither the mesh nor the material supplies one.</returns>
        /// <remarks>A mesh without its own style may trigger lazy material and type loading.</remarks>
        public Colour DisplayColour(MeshGeometry mesh) => mesh.Colour ?? Material?.DisplayColour;

        internal void LoadGeometry(Func<ICollection<string>, IEnumerable<BodyItem>> loader)
        {
            var skipped = _skippedGeometry;
            DetachBody().SetListLoader(() =>
            {
                var diagnostics = new List<string>();
                var items = loader(diagnostics).ToList();
                skipped.AddRange(diagnostics);
                return items;
            });
        }

        /// <summary>Replaces the body geometry with meshes. In-place writes compare the new body with the source.</summary>
        public virtual void ReplaceGeometry(IEnumerable<MeshGeometry> meshes) => ReplaceBody(meshes);

        /// <summary>Replaces the body. In-place writes compare the new body with the source.</summary>
        /// <exception cref="ArgumentException">An item is null.</exception>
        public virtual void ReplaceBody(IEnumerable<BodyItem> items)
        {
            var replacement = new LazyList<BodyItem>();
            replacement.Value.AddRange((items ?? throw new ArgumentNullException(nameof(items)))
                .Select(i => i ?? throw new ArgumentException("Body items cannot be null.", nameof(items))));
            SetBody(replacement);
            _skippedGeometry = new List<string>();
            _geometryEdited = true;
        }

        /// <summary>Replaces the body with meshes computed on first access.</summary>
        protected void ReplaceGeometryOnAccess(Func<IEnumerable<MeshGeometry>> loader) => ReplaceBodyOnAccess(loader);

        /// <summary>Replaces the body with items computed on first access.</summary>
        protected void ReplaceBodyOnAccess(Func<IEnumerable<BodyItem>> loader)
        {
            var replacement = new LazyList<BodyItem>();
            replacement.SetLoader(loader);
            SetBody(replacement);
            _skippedGeometry = new List<string>();
            _geometryEdited = true;
        }

        /// <summary>Sets the surface colour of all body items. Null removes it. Unloaded geometry remains lazy.</summary>
        public virtual void SetColour(Colour colour) => MapBody(item => item.WithColour(colour));

        /// <summary>Maps every mesh of <see cref="Geometry"/>; solids are faceted first. Unloaded geometry remains lazy.</summary>
        protected void MapGeometry(Func<MeshGeometry, MeshGeometry> map) => MapBody(item => map(item.ToMesh()));

        /// <summary>Maps every body item. Unloaded geometry remains lazy.</summary>
        protected void MapBody(Func<BodyItem, BodyItem> map)
        {
            var source = DetachBody();
            var mapped = new LazyList<BodyItem>();
            mapped.SetLoader(() => source.Value.Select(map));
            SetBody(mapped);
            _geometryEdited = true;
        }

        private void SetBody(LazyList<BodyItem> body)
        {
            DetachBody();
            lock (_viewLock) _body = body;
        }

        protected override void CopyChildren()
        {
            base.CopyChildren();
            var source = DetachBody();
            _viewLock = new object();
            _body = LazyList<BodyItem>.CopyOf(source);
            var attributes = _attributes;
            _copiedAttributesLoaded = AttributesLoaded;
            _attributes = new Lazy<Dictionary<string, object>>(() => new Dictionary<string, object>(attributes.Value));
        }
    }
}
