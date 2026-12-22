using System;
using System.Threading;
using IfcHopper.Core.Geometry;

namespace IfcHopper.Core.Model
{
    /// <summary>
    /// One item of the body of an element, element type or opening (<see cref="ProductDefinition.Body"/>): a mesh or a parametric solid.
    /// </summary>
    /// <remarks>
    /// Items are immutable: edits return new items, so items can be shared between bodies and copies of objects. In a body, lengths are
    /// in metres, in world coordinates for elements and openings and in type coordinates for element types. Only IfcHopper.Core defines
    /// item kinds. See the <a href="https://github.com/IfcHopper/grasshopper-code/blob/main/docs/PARAMETRIC_GEOMETRY.md">design draft</a>.
    /// </remarks>
    public abstract class BodyItem
    {
        private readonly Lazy<MeshGeometry> _mesh;

        private protected BodyItem(Colour colour)
        {
            Colour = colour;
            _mesh = new Lazy<MeshGeometry>(Facet, LazyThreadSafetyMode.ExecutionAndPublication);
        }

        /// <summary>Surface colour, written as an IfcStyledItem; null when not styled.</summary>
        public Colour Colour { get; }

        /// <summary>The item as a mesh in the same coordinates: a mesh is itself, a solid is faceted (closed, faces pointing outwards).</summary>
        /// <remarks>Faceted once on first call and cached with the item; thread-safe.</remarks>
        /// <exception cref="InvalidOperationException">The item cannot be faceted in IfcHopper.Core.</exception>
        public MeshGeometry ToMesh() => _mesh.Value;

        /// <summary>A copy with another colour (null removes it).</summary>
        public BodyItem WithColour(Colour colour) => Recoloured(colour);

        /// <summary>
        /// A copy moved by <paramref name="transform"/>. Solids stay solids when the transform is rigid (rotation and translation);
        /// otherwise they are faceted first. Faces of meshes are reversed when the transform mirrors.
        /// </summary>
        /// <exception cref="ArgumentNullException"><paramref name="transform"/> is null.</exception>
        public BodyItem Transform(Affine transform) =>
            Transformed(transform ?? throw new ArgumentNullException(nameof(transform)));

        private protected abstract MeshGeometry Facet();
        private protected abstract BodyItem Recoloured(Colour colour);
        private protected abstract BodyItem Transformed(Affine transform);
    }
}
