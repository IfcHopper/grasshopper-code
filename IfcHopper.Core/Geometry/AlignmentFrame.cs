using System;

namespace IfcHopper.Core.Geometry
{
    internal sealed partial class AlignmentCurve
    {
        /// <summary>
        /// Curve-aligned frame at <paramref name="distance"/>, moved as IfcPointByDistanceExpression says: by the lateral offset horizontally to
        /// the left, the vertical one perpendicular to the curve in its vertical plane (tilted by the gradient, not by the cant) and the
        /// longitudinal one along its tangent. Cant tilts the axes but not the offsets. All in the unit of the curve.
        /// </summary>
        public Affine Frame(double distance, double lateral = 0, double vertical = 0, double longitudinal = 0)
        {
            var (point, angle, tilt) = At(distance);
            var axes = Axes(angle, tilt);
            var gradient = vertical != 0 || longitudinal != 0 ? Gradient(distance) : 0;
            Displace(point, angle, gradient, lateral, vertical);
            if (longitudinal != 0)
            {
                var along = longitudinal / Math.Sqrt(1 + gradient * gradient);
                point[0] += along * Math.Cos(angle);
                point[1] += along * Math.Sin(angle);
                point[2] += along * gradient;
            }
            return new Affine(point, axes.X, axes.Y, axes.Z);
        }
    }
}
