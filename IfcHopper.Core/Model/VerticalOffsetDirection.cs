namespace IfcHopper.Core.Model
{
    /// <summary>The direction in which a vertical offset from the line of an alignment is measured.</summary>
    /// <remarks>
    /// The two differ by the gradient of the line: an offset v perpendicular to a line rising at angle θ lies v·sin θ back along the line, and
    /// v·(1 - cos θ) lower, than one straight up. Lateral offsets are horizontal in both.
    /// </remarks>
    public enum VerticalOffsetDirection
    {
        /// <summary>
        /// Perpendicular to the line, in its vertical plane: tilted back by the gradient, but not by the cant. This is OffsetVertical of
        /// IfcPointByDistanceExpression in IFC 4.3.
        /// </summary>
        Perpendicular = 0,

        /// <summary>
        /// Straight up, whatever the gradient: for heights such as those from a cross slope. Written to IFC as an OffsetVertical perpendicular
        /// to the line and an OffsetLongitudinal along it, which add up to the offset straight up.
        /// </summary>
        StraightUp = 1,
    }
}
