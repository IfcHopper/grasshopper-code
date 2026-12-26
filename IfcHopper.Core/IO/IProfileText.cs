using IfcHopper.Core.Model;

namespace IfcHopper.Core.IO
{
    /// <summary>
    /// Saves profiles as text and reads them back, e.g. for values internalised in a Grasshopper definition. The text is versioned; a
    /// reader of a later version reads the text of earlier ones.
    /// </summary>
    public interface IProfileText
    {
        /// <summary>The profile as text.</summary>
        /// <param name="profile">The profile; lengths in metres, angles in radians.</param>
        /// <param name="changes">
        /// What the text cannot keep exactly, e.g. a sheared derived profile saved as its faceted outline; empty when the profile reads
        /// back as it is.
        /// </param>
        string Write(Profile profile, out string[] changes);

        /// <summary>The profile saved by <see cref="Write"/>.</summary>
        /// <exception cref="System.FormatException">The text is not a saved profile, or of a later version.</exception>
        Profile Read(string text);
    }
}
