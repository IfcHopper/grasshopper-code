using static IfcHopper.Core.Geometry.Vector3;

namespace IfcHopper.Core.Geometry
{
    /// <summary>Affine 3D transform: p' = Origin + X·p.x + Y·p.y + Z·p.z. Axes may be scaled, non-orthogonal or mirrored.</summary>
    public sealed class Affine
    {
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

        public double[] Apply(double[] p) => Add(_origin, ApplyVector(p));

        public double[] ApplyVector(double[] v) => new[]
        {
            _x[0] * v[0] + _y[0] * v[1] + _z[0] * v[2],
            _x[1] * v[0] + _y[1] * v[1] + _z[1] * v[2],
            _x[2] * v[0] + _y[2] * v[1] + _z[2] * v[2],
        };

        /// <summary>The transform that applies <paramref name="inner"/> first, then this one.</summary>
        public Affine Compose(Affine inner) => new Affine(Apply(inner._origin), ApplyVector(inner._x), ApplyVector(inner._y), ApplyVector(inner._z));

        /// <summary>True when the transform flips handedness, so face windings must be reversed.</summary>
        public bool IsMirrored =>
            _x[0] * (_y[1] * _z[2] - _y[2] * _z[1]) - _x[1] * (_y[0] * _z[2] - _y[2] * _z[0]) + _x[2] * (_y[0] * _z[1] - _y[1] * _z[0]) < 0;

    }
}
