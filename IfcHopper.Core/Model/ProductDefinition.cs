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
        private LazyList<MeshGeometry> _geometry = new LazyList<MeshGeometry>();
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

        /// <summary>Body meshes in metres. Occurrence meshes are in world coordinates and type meshes in type-local coordinates.</summary>
        /// <remarks>Loads and facets the body on first access for values read from a file.</remarks>
        public List<MeshGeometry> Geometry => _geometry.Value;
        /// <remarks>Copies of geometry that was only looked at do not count: comparing geometry with the file is slow, and edits set the flag.</remarks>
        internal bool GeometryLoaded => _geometry.IsAccessed || _geometryEdited;

        /// <summary>Items skipped during faceting. Access can load and facet the body.</summary>
        /// <remarks>First access loads and facets the body geometry when it has not already been evaluated.</remarks>
        public IReadOnlyList<string> SkippedGeometry
        {
            get
            {
                _ = Geometry;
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

        internal void LoadGeometry(Func<ICollection<string>, IEnumerable<MeshGeometry>> loader)
        {
            var skipped = _skippedGeometry;
            _geometry.SetListLoader(() =>
            {
                var diagnostics = new List<string>();
                var meshes = loader(diagnostics).ToList();
                skipped.AddRange(diagnostics);
                return meshes;
            });
        }

        /// <summary>Replaces the body geometry. In-place writes compare the new body with the source.</summary>
        public virtual void ReplaceGeometry(IEnumerable<MeshGeometry> meshes)
        {
            var replacement = new LazyList<MeshGeometry>();
            replacement.Value.AddRange(meshes);
            _geometry = replacement;
            _skippedGeometry = new List<string>();
            _geometryEdited = true;
        }

        protected void ReplaceGeometryOnAccess(Func<IEnumerable<MeshGeometry>> loader)
        {
            _geometry = new LazyList<MeshGeometry>();
            _geometry.SetLoader(loader);
            _skippedGeometry = new List<string>();
            _geometryEdited = true;
        }

        /// <summary>Sets the surface colour of all meshes. Null removes it. Unloaded geometry remains lazy.</summary>
        public virtual void SetColour(Colour colour) => MapGeometry(mesh => mesh.WithColour(colour));

        protected void MapGeometry(Func<MeshGeometry, MeshGeometry> map)
        {
            var source = _geometry;
            _geometry = new LazyList<MeshGeometry>();
            _geometry.SetLoader(() => source.Value.Select(map));
            _geometryEdited = true;
        }

        protected override void CopyChildren()
        {
            base.CopyChildren();
            _geometry = LazyList<MeshGeometry>.CopyOf(_geometry);
            var attributes = _attributes;
            _copiedAttributesLoaded = AttributesLoaded;
            _attributes = new Lazy<Dictionary<string, object>>(() => new Dictionary<string, object>(attributes.Value));
        }
    }
}
