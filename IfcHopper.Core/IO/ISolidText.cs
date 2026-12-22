using IfcHopper.Core.Model;

namespace IfcHopper.Core.IO
{
    /// <summary>
    /// Saves extruded and revolved solids as text and reads them back, e.g. for values internalised in a Grasshopper definition. The text
    /// is versioned; a reader of a later version reads the text of earlier ones.
    /// </summary>
    public interface ISolidText
    {
        /// <summary>The solid as text (with its profiles and colour), or null when it cannot be saved (see <paramref name="changes"/>).</summary>
        /// <param name="solid">The solid; lengths in metres, angles in radians.</param>
        /// <param name="changes">What the text cannot keep exactly; empty when the solid reads back as it is.</param>
        string Write(SweptAreaSolid solid, out string[] changes);

        /// <summary>The solid saved by <see cref="Write"/>.</summary>
        /// <exception cref="System.FormatException">The text is not a saved solid, or of a later version.</exception>
        SweptAreaSolid Read(string text);
    }
}
