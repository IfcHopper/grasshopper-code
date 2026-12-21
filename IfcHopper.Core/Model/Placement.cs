using System;
using IfcHopper.Core.Geometry;

using static IfcHopper.Core.Geometry.Vector3;

namespace IfcHopper.Core.Model
{
    /// <summary>
    /// Right-handed orthonormal coordinate system: origin in metres, unit X and Z axes (Y = Z × X).
    /// Used both for world placements (Core model) and for placements relative to a parent (IFC).
    /// </summary>
    public sealed class Placement
    {
        private const double Tolerance = 1e-9;

        public static readonly Placement World = new Placement(new[] { 0.0, 0.0, 0.0 }, new[] { 1.0, 0.0, 0.0 }, new[] { 0.0, 0.0, 1.0 });

        private readonly double[] _origin, _x, _y, _z;

        /// <summary>
        /// The position along an alignment this placement comes from; null for a free placement. Placements derived from this one
        /// (<see cref="RelativeTo"/>, <see cref="Compose"/>) are free.
        /// </summary>
        public LinearPlacement Linear { get; }

        /// <summary>A copy of the origin coordinates in metres.</summary>
        public double[] Origin => (double[])_origin.Clone();
        /// <summary>A copy of the unit X axis.</summary>
        public double[] XAxis => (double[])_x.Clone();
        /// <summary>A copy of the unit Y axis.</summary>
        public double[] YAxis => (double[])_y.Clone();
        /// <summary>A copy of the unit Z axis.</summary>
        public double[] ZAxis => (double[])_z.Clone();

        /// <summary>Creates a placement; X is made orthogonal to Z. Throws when the axes are zero or parallel.</summary>
        public Placement(double[] origin, double[] xAxis, double[] zAxis)
        {
            if (origin == null || origin.Length != 3) throw new ArgumentException("Origin needs 3 coordinates.", nameof(origin));
            var z = Normalize(zAxis, nameof(zAxis));
            var x = Normalize(Subtract(xAxis, Scale(z, Dot(xAxis, z))), nameof(xAxis));
            _origin = (double[])origin.Clone();
            _x = x;
            _y = Cross(z, x);
            _z = z;
        }

        private Placement(Placement source, LinearPlacement linear)
        {
            _origin = source._origin;
            _x = source._x;
            _y = source._y;
            _z = source._z;
            Linear = linear;
        }

        /// <summary>The same coordinate system with another link to an alignment; null removes the link.</summary>
        internal Placement WithLinear(LinearPlacement linear) => linear == Linear ? this : new Placement(this, linear);

        public static Placement Translation(double x, double y, double z) =>
            new Placement(new[] { x, y, z }, World._x, World._z);

        /// <summary>This placement expressed in the coordinate system of <paramref name="parent"/>.</summary>
        public Placement RelativeTo(Placement parent) =>
            new Placement(parent.ToLocal(Subtract(_origin, parent._origin)), parent.ToLocal(_x), parent.ToLocal(_z));

        /// <summary>The world placement of <paramref name="relative"/>, given in this coordinate system.</summary>
        public Placement Compose(Placement relative) =>
            new Placement(Add(_origin, ToWorld(relative._origin)), ToWorld(relative._x), ToWorld(relative._z));

        /// <summary>A world point expressed in this coordinate system.</summary>
        public double[] PointToLocal(double[] point) => ToLocal(Subtract(point, _origin));

        /// <summary>A point given in this coordinate system, expressed in world coordinates.</summary>
        public double[] PointToWorld(double[] point) => Add(_origin, ToWorld(point));

        /// <summary>The transform from this coordinate system to world.</summary>
        public Affine ToAffine() => new Affine(_origin, _x, _y, _z);

        public bool IsWorld => IsClose(_origin, World._origin) && IsClose(_x, World._x) && IsClose(_z, World._z);

        public bool HasDefaultAxes => IsClose(_x, World._x) && IsClose(_z, World._z);

        private double[] ToLocal(double[] v) => new[] { Dot(v, _x), Dot(v, _y), Dot(v, _z) };

        private double[] ToWorld(double[] v)
        {
            var y = _y;
            return new[]
            {
                v[0] * _x[0] + v[1] * y[0] + v[2] * _z[0],
                v[0] * _x[1] + v[1] * y[1] + v[2] * _z[1],
                v[0] * _x[2] + v[1] * y[2] + v[2] * _z[2],
            };
        }

        private static double[] Normalize(double[] v, string name)
        {
            if (v == null || v.Length != 3) throw new ArgumentException("Axis needs 3 components.", name);
            var length = Math.Sqrt(Dot(v, v));
            if (length < Tolerance) throw new ArgumentException("Axes must be non-zero and not parallel.", name);
            return Scale(v, 1.0 / length);
        }

        private static bool IsClose(double[] a, double[] b) =>
            Math.Abs(a[0] - b[0]) < Tolerance && Math.Abs(a[1] - b[1]) < Tolerance && Math.Abs(a[2] - b[2]) < Tolerance;

    }
}
