using System;
using System.Collections.Generic;
using IfcHopper.Core.IO;

namespace IfcHopper.Core.Model
{
    /// <summary>IfcFacilityUsageEnum: how a facility part divides its facility.</summary>
    public enum FacilityUsage
    {
        NotDefined,
        Lateral,
        Longitudinal,
        Region,
        Vertical,
    }

    /// <summary>
    /// A part of a facility, written as IfcRoadPart, IfcBridgePart, IfcRailwayPart, IfcMarinePart
    /// or IfcFacilityPartCommon depending on <see cref="Kind"/>.
    /// </summary>
    public class FacilityPart : TypedModelObject, IReferencesAlignments
    {
        private LazyList<Alignment> _referencedAlignments = new LazyList<Alignment>();

        /// <inheritdoc/>
        /// <remarks>E.g. the alignment of the track of a railway part. Writing fails when one is not in the model; one that is not written, e.g. to IFC4, is left out with a warning.</remarks>
        public List<Alignment> ReferencedAlignments => _referencedAlignments.Value;

        /// <inheritdoc/>
        public bool ReferencedAlignmentsLoaded => _referencedAlignments.IsLoaded;

        internal void LoadReferencedAlignments(Func<IEnumerable<Alignment>> loader) => _referencedAlignments.SetLoader(loader);

        protected override void CopyChildren()
        {
            base.CopyChildren();
            _referencedAlignments = LazyList<Alignment>.CopyOf(_referencedAlignments);
        }

        /// <summary>Facility kind this part belongs to. <see cref="FacilityType.Facility"/> means IfcFacilityPartCommon.</summary>
        public FacilityType Kind { get; }

        public FacilityUsage Usage { get; set; }

        public ChildView<Element> Elements => new ChildView<Element>(this);

        /// <summary>Nested parts, e.g. piers inside a substructure.</summary>
        public ChildView<FacilityPart> Parts => new ChildView<FacilityPart>(this);
        public ChildView<Space> Spaces => new ChildView<Space>(this);

        public string IfcClass => GetIfcClass(Kind);

        /// <summary>A part accepts nested parts of its own kind and common facility parts.</summary>
        public bool Accepts(FacilityPart part) => SpatialRules.Accepts(this, part);

        public override IReadOnlyList<string> PredefinedTypes => GetPredefinedTypes(Kind);

        public FacilityPart(FacilityType kind, string name = null) : base(name ?? GetDefaultName(kind))
        {
            _ = GetIfcClass(kind);
            Kind = kind;
        }

        public static IReadOnlyList<string> GetPredefinedTypes(FacilityType kind) => IfcBackend.Schema.GetPredefinedTypes(GetIfcClass(kind));

        public static string GetIfcClass(FacilityType kind)
        {
            switch (kind)
            {
                case FacilityType.Road: return "IfcRoadPart";
                case FacilityType.Bridge: return "IfcBridgePart";
                case FacilityType.Railway: return "IfcRailwayPart";
                case FacilityType.MarineFacility: return "IfcMarinePart";
                case FacilityType.Facility: return "IfcFacilityPartCommon";
                default: throw new ArgumentException($"{kind} has no facility parts.", nameof(kind));
            }
        }

        public static string GetDefaultName(FacilityType kind) =>
            kind == FacilityType.MarineFacility ? "Hopper Marine Part" : $"Hopper {kind} Part";
    }
}
