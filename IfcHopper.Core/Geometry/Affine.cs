using System;
using static IfcHopper.Core.Geometry.Vector3;

namespace IfcHopper.Core.Geometry
{
    /// <summary>Affine 3D transform: p' = Origin + X·p.x + Y·p.y + Z·p.z. Axes may be scaled, non-orthogonal or mirrored.</summary>
    public sealed class Affine
    {
        /// <summary>Transform with zero translation and unchanged axes.</summary>
        public static readonly Affine Identity = new Affine(new[] { 0.0, 0, 0 }, new[] { 1.0, 0, 0 }, new[] { 0, 1.0, 0 }, new[] { 0, 0, 1.0 });

        private readonly double[] _origin, _x, _y, _z;

        /// <summary>A copy of the translation coordinates.</summary>
        public double[] Origin => (double[])_origin.Clone();
        /// <summary>A copy of the transformed X axis.</summary>
        public double[] X => (double[])_x.Clone();
        /// <summary>A copy of the transformed Y axis.</summary>
        public double[] Y => (double[])_y.Clone();
        /// <summary>A copy of the transformed Z axis.</summary>
        public double[] Z => (double[])_z.Clone();

        /// <summary>Creates a transform using private copies of the origin and axis arrays.</summary>
        public Affine(double[] origin, double[] x, double[] y, double[] z)
        {
            _origin = (double[])origin.Clone();
            _x = (double[])x.Clone();
            _y = (double[])y.Clone();
            _z = (double[])z.Clone();
        }

        /// <summary>Transforms a point, including translation.</summary>
        /// <param name="p">Point coordinates in the source frame.</param>
        /// <returns>New point coordinates in the destination frame.</returns>
        public double[] Apply(double[] p) => Add(_origin, ApplyVector(p));

        /// <summary>Transforms a direction or displacement without translation.</summary>
        /// <param name="v">Vector coordinates in the source frame.</param>
        /// <returns>New vector coordinates in the destination frame.</returns>
        public double[] ApplyVector(double[] v) => new[]
        {
            _x[0] * v[0] + _y[0] * v[1] + _z[0] * v[2],
            _x[1] * v[0] + _y[1] * v[1] + _z[1] * v[2],
            _x[2] * v[0] + _y[2] * v[1] + _z[2] * v[2],
        };

        /// <summary>The transform that applies <paramref name="inner"/> first, then this one.</summary>
        public Affine Compose(Affine inner) => new Affine(Apply(inner._origin), ApplyVector(inner._x), ApplyVector(inner._y), ApplyVector(inner._z));

        /// <summary>True when the transform flips handedness, so face windings must be reversed.</summary>
        /// <summary>The inverse transform.</summary>
        /// <exception cref="InvalidOperationException">The axes do not span 3D space, so there is no inverse.</exception>
        public Affine Inverse()
        {
            // Rows of the inverse of the column matrix [x y z]: cross products divided by the determinant.
            double[] a = Cross(_y, _z), b = Cross(_z, _x), c = Cross(_x, _y);
            var determinant = Dot(_x, a);
            if (!(Math.Abs(determinant) > 1e-300)) throw new InvalidOperationException("The transform has no inverse.");
            double[] Column(int i) => new[] { a[i] / determinant, b[i] / determinant, c[i] / determinant };
            var inverse = new Affine(new[] { 0.0, 0, 0 }, Column(0), Column(1), Column(2));
            return new Affine(Scale(inverse.ApplyVector(_origin), -1), inverse._x, inverse._y, inverse._z);
        }

        /// <summary>The uniform scale of a rotation times a positive scale (a similarity, not mirrored); null for other transforms.</summary>
        internal double? UniformScale
        {
            get
            {
                var s = Math.Sqrt(Dot(_x, _x));
                const double tolerance = 1e-9;
                if (!(s > 0) || IsMirrored) return null;
                return Math.Abs(Dot(_y, _y) - s * s) <= tolerance * s * s && Math.Abs(Dot(_z, _z) - s * s) <= tolerance * s * s &&
                    Math.Abs(Dot(_x, _y)) <= tolerance * s * s && Math.Abs(Dot(_y, _z)) <= tolerance * s * s && Math.Abs(Dot(_z, _x)) <= tolerance * s * s
                    ? s : (double?)null;
            }
        }

        /// <summary>A uniform scale about the origin.</summary>
        internal static Affine Scaling(double factor) => new Affine(new[] { 0.0, 0, 0 }, new[] { factor, 0, 0 }, new[] { 0, factor, 0 }, new[] { 0, 0, factor });

        public bool IsMirrored =>
            _x[0] * (_y[1] * _z[2] - _y[2] * _z[1]) - _x[1] * (_y[0] * _z[2] - _y[2] * _z[0]) + _x[2] * (_y[0] * _z[1] - _y[1] * _z[0]) < 0;

    }
}
