using System;

namespace IfcHopper.Core.Geometry
{
    internal static class Vector3
    {
        internal static bool Same(double[] a, double[] b, double tolerance = 1e-9) => Distance(a, b) <= tolerance;
        internal static double Dot(double[] a, double[] b) => a[0] * b[0] + a[1] * b[1] + a[2] * b[2];
        internal static double Distance(double[] a, double[] b)
        {
            var delta = Subtract(a, b);
            return Math.Sqrt(Dot(delta, delta));
        }
        internal static double[] Cross(double[] a, double[] b) => new[] { a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0] };
        internal static double[] Add(double[] a, double[] b) => new[] { a[0] + b[0], a[1] + b[1], a[2] + b[2] };
        internal static double[] Subtract(double[] a, double[] b) => new[] { a[0] - b[0], a[1] - b[1], a[2] - b[2] };
        internal static double[] Scale(double[] a, double s) => new[] { a[0] * s, a[1] * s, a[2] * s };
        internal static double[] Normalize(double[] a) => Scale(a, 1.0 / Math.Sqrt(Dot(a, a)));
    }
}
