using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using IfcHopper.Core.Geometry;

namespace IfcHopper.Core.Model
{
    /// <summary>
    /// Polygon mesh in world coordinates (metres), written as an IfcPolygonalFaceSet in the element's Body representation
    /// (IfcFacetedBrep or IfcFaceBasedSurfaceModel in IFC2X3).
    /// </summary>
    public sealed class MeshGeometry : BodyItem
    {
        private readonly ArrayCopies<double> _vertices;
        private readonly ArrayCopies<int> _faces;

        /// <summary>Copies of vertex coordinates (X, Y, Z) in metres. Editing a returned array cannot change this mesh.</summary>
        public IReadOnlyList<double[]> Vertices { get; }

        /// <summary>Copies of face indices, zero-based and counter-clockwise from outside, with at least three indices per face.</summary>
        public IReadOnlyList<int[]> Faces { get; }

        /// <summary>True when the mesh encloses a volume.</summary>
        public bool IsClosed { get; }

        /// <summary>Creates a mesh; throws when a vertex has no 3 coordinates or a face is too small or out of range.</summary>
        public MeshGeometry(IEnumerable<double[]> vertices, IEnumerable<int[]> faces, bool isClosed = false, Colour colour = null) : base(colour)
        {
            _vertices = new ArrayCopies<double>(vertices.Select(v => CopyVertex(v, nameof(vertices))).ToArray());
            _faces = new ArrayCopies<int>(faces.Select(f => f == null
                ? throw new ArgumentException("Faces cannot be null.", nameof(faces))
                : (int[])f.Clone()).ToArray());
            Vertices = _vertices;
            Faces = _faces;
            if (_faces.Count == 0) throw new ArgumentException("Mesh has no faces.", nameof(faces));
            foreach (var face in _faces.Storage)
            {
                if (face.Length < 3) throw new ArgumentException("Faces need at least 3 vertices.", nameof(faces));
                if (face.Any(i => i < 0 || i >= Vertices.Count)) throw new ArgumentException("Face index out of range.", nameof(faces));
            }
            IsClosed = isClosed;
        }

        private MeshGeometry(ArrayCopies<double> vertices, ArrayCopies<int> faces, bool isClosed, Colour colour) : base(colour)
        {
            Vertices = _vertices = vertices;
            Faces = _faces = faces;
            IsClosed = isClosed;
        }

        private static double[] CopyVertex(double[] vertex, string parameter) =>
            vertex != null && vertex.Length == 3 ? (double[])vertex.Clone() : throw new ArgumentException("Vertices need 3 coordinates.", parameter);

        /// <summary>A copy with every vertex mapped by <paramref name="map"/>; faces, closure and colour are kept.</summary>
        public MeshGeometry Transform(Func<double[], double[]> map) =>
            new MeshGeometry(new ArrayCopies<double>(Vertices.Select(v => CopyVertex(map(v), nameof(map))).ToArray()), _faces, IsClosed, Colour);

        /// <summary>A copy with every face reversed.</summary>
        public MeshGeometry Flip() =>
            new MeshGeometry(_vertices, new ArrayCopies<int>(_faces.Storage.Select(f => f.Reverse().ToArray()).ToArray()), IsClosed, Colour);

        /// <summary>A copy with another colour (null removes it).</summary>
        public new MeshGeometry WithColour(Colour colour) => new MeshGeometry(_vertices, _faces, IsClosed, colour);

        /// <summary>A copy moved by <paramref name="transform"/>, its faces reversed when the transform mirrors.</summary>
        /// <exception cref="ArgumentNullException"><paramref name="transform"/> is null.</exception>
        public new MeshGeometry Transform(Affine transform)
        {
            if (transform == null) throw new ArgumentNullException(nameof(transform));
            var placed = Transform(transform.Apply);
            return transform.IsMirrored ? placed.Flip() : placed;
        }

        private protected override MeshGeometry Facet() => this;
        private protected override BodyItem Recoloured(Colour colour) => WithColour(colour);
        private protected override BodyItem Transformed(Affine transform) => Transform(transform);

        internal override BodyItem Scaled(double factor) => Transform(Affine.Scaling(factor));

        /// <summary>Signed enclosed volume in m³ (divergence theorem): positive when the faces of a closed mesh point outwards.</summary>
        public double SignedVolume()
        {
            double volume = 0;
            foreach (var f in _faces.Storage)
            {
                var a = _vertices.Storage[f[0]];
                for (int i = 1; i < f.Length - 1; i++)
                {
                    double[] b = _vertices.Storage[f[i]], c = _vertices.Storage[f[i + 1]];
                    volume += a[0] * (b[1] * c[2] - b[2] * c[1]) - a[1] * (b[0] * c[2] - b[2] * c[0]) + a[2] * (b[0] * c[1] - b[1] * c[0]);
                }
            }
            return volume / 6;
        }

        private sealed class ArrayCopies<T> : IReadOnlyList<T[]>
        {
            public T[][] Storage { get; }

            public ArrayCopies(T[][] storage) => Storage = storage;
            public int Count => Storage.Length;
            public T[] this[int index] => (T[])Storage[index].Clone();
            public IEnumerator<T[]> GetEnumerator() => Storage.Select(item => (T[])item.Clone()).GetEnumerator();
            IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
        }
    }
}
