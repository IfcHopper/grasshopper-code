using System;

namespace IfcHopper.Core.Geometry
{
    /// <summary>
    /// A rotation as a unit quaternion, in double precision (System.Numerics has only single precision): for blending the orientation of cross
    /// sections between their positions. Immutable.
    /// </summary>
    internal readonly struct Turn
    {
        private readonly double _w, _x, _y, _z;

        private Turn(double w, double x, double y, double z)
        {
            var n = Math.Sqrt(w * w + x * x + y * y + z * z);
            _w = w / n;
            _x = x / n;
            _y = y / n;
            _z = z / n;
        }

        /// <summary>No rotation.</summary>
        public static Turn None => new Turn(1, 0, 0, 0);

        /// <summary>
        /// The rotation that takes the unit X, Y and Z axes to <paramref name="x"/>, <paramref name="y"/> and <paramref name="z"/>: orthonormal and
        /// right-handed (Shepperd's method, which stays accurate for every rotation).
        /// </summary>
        public static Turn FromAxes(double[] x, double[] y, double[] z)
        {
            // Matrix columns are the axes: m[row, column].
            double m00 = x[0], m10 = x[1], m20 = x[2], m01 = y[0], m11 = y[1], m21 = y[2], m02 = z[0], m12 = z[1], m22 = z[2];
            var trace = m00 + m11 + m22;
            if (trace > 0)
            {
                var s = 2 * Math.Sqrt(1 + trace);
                return new Turn(s / 4, (m21 - m12) / s, (m02 - m20) / s, (m10 - m01) / s);
            }
            if (m00 > m11 && m00 > m22)
            {
                var s = 2 * Math.Sqrt(1 + m00 - m11 - m22);
                return new Turn((m21 - m12) / s, s / 4, (m01 + m10) / s, (m02 + m20) / s);
            }
            if (m11 > m22)
            {
                var s = 2 * Math.Sqrt(1 + m11 - m00 - m22);
                return new Turn((m02 - m20) / s, (m01 + m10) / s, s / 4, (m12 + m21) / s);
            }
            {
                var s = 2 * Math.Sqrt(1 + m22 - m00 - m11);
                return new Turn((m10 - m01) / s, (m02 + m20) / s, (m12 + m21) / s, s / 4);
            }
        }

        /// <summary>The rotation a fraction <paramref name="t"/> of the way from <paramref name="a"/> to <paramref name="b"/>, by the shorter way round (slerp).</summary>
        public static Turn Blend(Turn a, Turn b, double t)
        {
            if (t <= 0) return a;
            if (t >= 1) return b;
            double bw = b._w, bx = b._x, by = b._y, bz = b._z;
            var dot = a._w * bw + a._x * bx + a._y * by + a._z * bz;
            if (dot < 0)
            {
                dot = -dot;
                bw = -bw; bx = -bx; by = -by; bz = -bz;
            }
            double ka, kb;
            if (dot > 1 - 1e-12)
            {
                ka = 1 - t;
                kb = t;
            }
            else
            {
                var angle = Math.Acos(dot);
                var sin = Math.Sin(angle);
                ka = Math.Sin((1 - t) * angle) / sin;
                kb = Math.Sin(t * angle) / sin;
            }
            return new Turn(ka * a._w + kb * bw, ka * a._x + kb * bx, ka * a._y + kb * by, ka * a._z + kb * bz);
        }

        /// <summary>The angle in radians of the rotation from this turn to <paramref name="other"/>, 0 to π.</summary>
        public double AngleTo(Turn other)
        {
            var dot = Math.Abs(_w * other._w + _x * other._x + _y * other._y + _z * other._z);
            return 2 * Math.Acos(Math.Min(1, dot));
        }

        /// <summary>The vector turned.</summary>
        public double[] Apply(double[] v)
        {
            // v + 2w (q × v) + 2 q × (q × v), with q the vector part.
            double cx = _y * v[2] - _z * v[1], cy = _z * v[0] - _x * v[2], cz = _x * v[1] - _y * v[0];
            double dx = _y * cz - _z * cy, dy = _z * cx - _x * cz, dz = _x * cy - _y * cx;
            return new[] { v[0] + 2 * (_w * cx + dx), v[1] + 2 * (_w * cy + dy), v[2] + 2 * (_w * cz + dz) };
        }
    }
}
