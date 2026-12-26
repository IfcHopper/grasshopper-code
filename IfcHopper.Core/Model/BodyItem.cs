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

        /// <summary>
        /// An item whose mesh is <paramref name="source"/>'s mesh moved by <paramref name="transform"/>: copies of one solid (moved elements,
        /// type instances) facet it once and share that work.
        /// </summary>
        private protected BodyItem(Colour colour, BodyItem source, Affine transform)
        {
            Colour = colour;
            Source = source.Source;
            _mesh = new Lazy<MeshGeometry>(() => source.ToMesh().Transform(transform).WithColour(colour), LazyThreadSafetyMode.ExecutionAndPublication);
        }

        /// <summary>
        /// The file entity the item was read from, set by the reader (opaque to Core); kept by copies, so an in-place edit can keep the
        /// entity of an item that is unchanged relative to its element. Null for items made in Grasshopper.
        /// </summary>
        internal object Source { get; set; }

        /// <summary>Surface colour, written as an IfcStyledItem; null when not styled.</summary>
        public Colour Colour { get; }

        /// <summary>The item as a mesh in the same coordinates: a mesh is itself, a solid is faceted (closed, faces pointing outwards).</summary>
        /// <remarks>Faceted once on first call and cached with the item; thread-safe.</remarks>
        /// <exception cref="InvalidOperationException">The item cannot be faceted in IfcHopper.Core.</exception>
        public MeshGeometry ToMesh() => _mesh.Value;

        /// <summary>A copy with another colour (null removes it).</summary>
        public BodyItem WithColour(Colour colour) => Recoloured(colour);

        /// <summary>
        /// A copy moved by <paramref name="transform"/>. Solids stay solids when the transform is rigid (rotation and translation) or
        /// scales uniformly as well; otherwise they are faceted first. Faces of meshes are reversed when the transform mirrors.
        /// </summary>
        /// <exception cref="ArgumentNullException"><paramref name="transform"/> is null.</exception>
        public BodyItem Transform(Affine transform)
        {
            if (transform == null) throw new ArgumentNullException(nameof(transform));
            // A similarity is a scale about the origin followed by a rigid transform.
            if (!(this is MeshGeometry) && transform.UniformScale is double s && Math.Abs(s - 1) > 1e-12)
                return Scaled(s).Transformed(new Affine(transform.Origin, Divided(transform.X, s), Divided(transform.Y, s), Divided(transform.Z, s)));
            return Transformed(transform);
        }

        private static double[] Divided(double[] v, double s) => new[] { v[0] / s, v[1] / s, v[2] / s };

        /// <summary>The same item with every length multiplied by <paramref name="factor"/> (positive): unit conversion; solids stay solids.</summary>
        internal abstract BodyItem Scaled(double factor);

        private protected abstract MeshGeometry Facet();
        private protected abstract BodyItem Recoloured(Colour colour);
        private protected abstract BodyItem Transformed(Affine transform);
    }
}
