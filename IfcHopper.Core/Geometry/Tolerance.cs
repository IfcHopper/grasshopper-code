using System;

namespace IfcHopper.Core.Geometry
{
    internal static class Tolerance
    {
        // Keep nine decimal digits at the caller's comparison scale. Matching targets,
        // symmetric edit comparisons and unit ratios use different scale conventions.
        internal static bool NearlyEqual(double actual, double expected, double scale) =>
            Math.Abs(actual - expected) <= 1e-9 * scale;
    }
}
