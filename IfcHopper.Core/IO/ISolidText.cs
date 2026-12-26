using IfcHopper.Core.Model;

namespace IfcHopper.Core.IO
{
    /// <summary>
    /// Saves solids (swept area solids and swept disks) as text and reads them back, e.g. for values internalised in a Grasshopper
    /// definition. The text is versioned; a reader of a later version reads the text of earlier ones.
    /// </summary>
    public interface ISolidText
    {
        /// <summary>Whether <see cref="Write"/> takes items of this kind: <see cref="SweptAreaSolid"/>s, <see cref="SweptDiskSolid"/>s, <see cref="CsgPrimitive"/>s, and unions, intersections, cut bodies and clippings of such solids.</summary>
        bool CanWrite(BodyItem solid);

        /// <summary>The solid as text (with its profiles and colour), or null when it cannot be saved (see <paramref name="changes"/>).</summary>
        /// <param name="solid">The solid; lengths in metres, angles in radians.</param>
        /// <param name="changes">What the text cannot keep exactly; empty when the solid reads back as it is.</param>
        /// <exception cref="System.ArgumentException">The item is not of a kind <see cref="CanWrite"/> takes.</exception>
        string Write(BodyItem solid, out string[] changes);

        /// <summary>The solid saved by <see cref="Write"/>.</summary>
        /// <exception cref="System.FormatException">The text is not a saved solid, or of a later version.</exception>
        BodyItem Read(string text);
    }
}
