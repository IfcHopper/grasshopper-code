using System;
using System.Collections.Generic;
using IfcHopper.Core.IO;

namespace IfcHopper.Core.Model
{
    /// <summary>IFC 4.3 facility kinds (IfcFacility and its subtypes).</summary>
    public enum FacilityType
    {
        Facility,
        Building,
        Bridge,
        Road,
        Railway,
        MarineFacility,
    }

    /// <summary>A facility on a site, written as IfcFacility or one of its subtypes.</summary>
    public class Facility : TypedModelObject, IReferencesAlignments
    {
        private LazyList<Alignment> _referencedAlignments = new LazyList<Alignment>();

        /// <inheritdoc/>
        /// <remarks>E.g. the alignments of the tracks of a railway. Writing fails when one is not in the model; one that is not written, e.g. to IFC4, is left out with a warning.</remarks>
        public List<Alignment> ReferencedAlignments => _referencedAlignments.Value;

        /// <inheritdoc/>
        public bool ReferencedAlignmentsLoaded => _referencedAlignments.IsLoaded;

        internal void LoadReferencedAlignments(Func<IEnumerable<Alignment>> loader) => _referencedAlignments.SetLoader(loader);

        protected override void CopyChildren()
        {
            base.CopyChildren();
            _referencedAlignments = LazyList<Alignment>.CopyOf(_referencedAlignments);
        }

        public FacilityType Type { get; }

        /// <summary>IFC entity name, e.g. "IfcRoad".</summary>
        public string IfcClass => "Ifc" + Type;

        public ChildView<FacilityPart> Parts => new ChildView<FacilityPart>(this);
        public ChildView<Space> Spaces => new ChildView<Space>(this);

        /// <summary>Elements contained directly in the facility.</summary>
        public ChildView<Element> Elements => new ChildView<Element>(this);

        /// <summary>Facilities of the same kind making up this one (complex facilities).</summary>
        public ChildView<Facility> Facilities => new ChildView<Facility>(this);

        public override IReadOnlyList<string> PredefinedTypes => GetPredefinedTypes(Type);

        public Facility(FacilityType type = FacilityType.Facility, string name = null) : base(name ?? GetDefaultName(type))
        {
            Type = type;
        }

        /// <summary>A facility accepts parts of its own kind and common facility parts.</summary>
        public bool Accepts(FacilityPart part) => SpatialRules.Accepts(this, part);

        /// <summary>Predefined types of a facility kind, or null when its IFC entity has no PredefinedType.</summary>
        public static IReadOnlyList<string> GetPredefinedTypes(FacilityType type) =>
            IfcBackend.Schema.GetPredefinedTypes("Ifc" + type);

        public static string GetDefaultName(FacilityType type) =>
            type == FacilityType.MarineFacility ? "Hopper Marine Facility" : "Hopper " + type;
    }
}
