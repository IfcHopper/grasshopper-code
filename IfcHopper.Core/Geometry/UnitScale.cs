using System;

namespace IfcHopper.Core.Geometry
{
    /// <summary>Converts a value from a length unit to SI or back, including derived areas and volumes.</summary>
    public static class UnitScale
    {
        /// <summary>Multiplies by the unit's metres-per-unit factor raised to the length dimension. Dimension zero is unchanged.</summary>
        public static double ToSi(double value, double metresPerUnit, int dimension) =>
            dimension == 0 ? value : value * Math.Pow(metresPerUnit, dimension);

        /// <summary>Divides by the unit's metres-per-unit factor raised to the length dimension. Dimension zero is unchanged.</summary>
        public static double FromSi(double value, double metresPerUnit, int dimension) =>
            dimension == 0 ? value : value / Math.Pow(metresPerUnit, dimension);
    }
}
