using System;
using System.Linq;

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

        /// <summary>
        /// Frame of a cross section along the curve: <see cref="Frame"/>, and when <paramref name="perpendicular"/> is set, its axes pitched up
        /// by the gradient around the horizontal left direction, so that X is the tangent of the curve in 3D and the section (Y and Z) lies
        /// across it, as IFC 4.3 places a profile on an IfcAxis2PlacementLinear without axes and along a swept directrix. Otherwise the section
        /// lies in the vertical plane across the horizontal tangent.
        /// </summary>
        public Affine SectionFrame(double distance, double lateral, double vertical, bool perpendicular)
        {
            var frame = Frame(distance, lateral, vertical);
            if (!perpendicular) return frame;
            var gradient = Gradient(distance);
            if (gradient == 0) return frame;
            var x = frame.X;
            var left = new[] { -x[1], x[0], 0 };
            var norm = Math.Sqrt(x[0] * x[0] + x[1] * x[1]);
            left[0] /= norm;
            left[1] /= norm;
            // Turning around the left direction by minus the pitch lifts the tangent: left × forward is down.
            var angle = -Math.Atan(gradient);
            return new Affine(frame.Origin, Rotate(frame.X, left, angle), Rotate(frame.Y, left, angle), Rotate(frame.Z, left, angle));
        }

        /// <summary>A vector turned around a unit axis (Rodrigues).</summary>
        private static double[] Rotate(double[] v, double[] axis, double angle)
        {
            double cos = Math.Cos(angle), sin = Math.Sin(angle);
            var dot = v[0] * axis[0] + v[1] * axis[1] + v[2] * axis[2];
            var cross = new[] { axis[1] * v[2] - axis[2] * v[1], axis[2] * v[0] - axis[0] * v[2], axis[0] * v[1] - axis[1] * v[0] };
            return Enumerable.Range(0, 3).Select(i => v[i] * cos + cross[i] * sin + axis[i] * dot * (1 - cos)).ToArray();
        }
    }
}
