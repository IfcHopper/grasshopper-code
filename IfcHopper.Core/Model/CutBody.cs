using System;
using System.Collections.Generic;
using System.Linq;
using IfcHopper.Core.Geometry;

namespace IfcHopper.Core.Model
{
    /// <summary>
    /// A body item with solids subtracted from it (IfcBooleanResult with DIFFERENCE): what Deconstruct Object gives for an element with
    /// openings, one per item of its body, and what a Geometry input writes as a boolean difference.
    /// </summary>
    /// <remarks>
    /// IfcHopper.Core cannot subtract meshes: <see cref="BodyItem.ToMesh"/> uses <see cref="MeshDifference"/>, which the Grasshopper plugin
    /// sets to Rhino's mesh booleans. Without it the mesh is the uncut body.
    /// </remarks>
    public sealed class CutBody : BodyItem
    {
        /// <summary>
        /// Subtracts closed meshes from a closed mesh, in the same coordinates; set by the host (the plugin uses Rhino), null in Core alone.
        /// Returns null when the difference fails.
        /// </summary>
        public static Func<MeshGeometry, IReadOnlyList<MeshGeometry>, MeshGeometry> MeshDifference { get; set; }

        /// <summary>Creates a cut body.</summary>
        /// <param name="body">The item that is cut: a solid, a mesh or another cut body. Its colour is the colour of the cut body.</param>
        /// <param name="cuts">The items subtracted from it, in the same coordinates; at least one.</param>
        /// <exception cref="ArgumentException">No cuts, or an empty item.</exception>
        public CutBody(BodyItem body, IEnumerable<BodyItem> cuts) : base(body?.Colour)
        {
            Body = body ?? throw new ArgumentNullException(nameof(body));
            Cuts = (cuts ?? throw new ArgumentNullException(nameof(cuts))).ToList().AsReadOnly();
            if (Cuts.Count == 0) throw new ArgumentException("A cut body needs at least one solid that cuts it.", nameof(cuts));
            if (Cuts.Any(c => c == null)) throw new ArgumentException("A cut cannot be empty.", nameof(cuts));
        }

        /// <summary>The item that is cut, uncut.</summary>
        public BodyItem Body { get; }

        /// <summary>The items subtracted from <see cref="Body"/>.</summary>
        public IReadOnlyList<BodyItem> Cuts { get; }

        /// <summary>Whether the last faceting could not subtract the cuts (no host, or a failed boolean), so <see cref="BodyItem.ToMesh"/> is uncut.</summary>
        public bool IsUncut => ToMesh() != null && _uncut;

        private bool _uncut;

        private protected override MeshGeometry Facet()
        {
            var body = Body.ToMesh();
            var difference = MeshDifference?.Invoke(body, Cuts.Select(c => c.ToMesh()).ToList());
            _uncut = difference == null;
            return (difference ?? body).WithColour(Colour);
        }

        private protected override BodyItem Recoloured(Colour colour) => new CutBody(Body.WithColour(colour), Cuts) { Source = Source };

        private protected override BodyItem Transformed(Affine transform) =>
            new CutBody(Body.Transform(transform), Cuts.Select(c => c.Transform(transform))) { Source = Source };

        internal override BodyItem Scaled(double factor) => new CutBody(Body.Scaled(factor), Cuts.Select(c => c.Scaled(factor))) { Source = Source };
    }
}
