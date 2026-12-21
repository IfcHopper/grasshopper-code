using System.Collections.Generic;

namespace IfcHopper.Core.Model
{
    /// <summary>
    /// A spatial object that references alignments (IfcRelReferencedInSpatialStructure), e.g. a railway and the alignments of its tracks.
    /// </summary>
    /// <remarks>
    /// IFC 4.3 aggregates every alignment to the project or to a parent alignment and does not allow it to be contained in a spatial object
    /// (concept "Alignment Aggregation To Project"); a spatial object can only reference it (concept "Alignment Spatial Reference"). The
    /// references are therefore not children: the alignments must also be in the project for the references to be written.
    /// </remarks>
    public interface IReferencesAlignments
    {
        /// <summary>Name of the object, for messages.</summary>
        string Name { get; }

        /// <summary>Alignments referenced by this object, in file order. Read from the source model on first access.</summary>
        List<Alignment> ReferencedAlignments { get; }

        /// <summary>
        /// True once <see cref="ReferencedAlignments"/> has been accessed here or in the object this one was copied from. Unaccessed references
        /// are unchanged by definition, so writing in place keeps those of the file as they are.
        /// </summary>
        bool ReferencedAlignmentsLoaded { get; }
    }
}
