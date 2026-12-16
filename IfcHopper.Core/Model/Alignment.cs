using System;
using System.Collections.Generic;
using System.Linq;
using IfcHopper.Core.Geometry;
using IfcHopper.Core.IO;

namespace IfcHopper.Core.Model
{
    /// <summary>
    /// IfcAlignment: a reference line for linear positioning, given by its layouts, its curve, or both. Aggregated to the project or
    /// to a parent alignment, never contained in a spatial object. Read only: alignments cannot be created or edited yet.
    /// </summary>
    public class Alignment : TypedModelObject
    {
        public const string IfcClass = "IfcAlignment";

        public override IReadOnlyList<string> PredefinedTypes => IfcBackend.Schema.GetPredefinedTypes(IfcClass);

        /// <summary>Child alignments, which use the horizontal layout of this one.</summary>
        public ChildView<Alignment> Alignments => new ChildView<Alignment>(this);

        private Lazy<HorizontalLayout> _horizontal = new Lazy<HorizontalLayout>(() => null);
        private Lazy<VerticalLayout> _vertical = new Lazy<VerticalLayout>(() => null);
        private Lazy<CantLayout> _cant = new Lazy<CantLayout>(() => null);
        private Lazy<AlignmentEvaluation> _evaluation = new Lazy<AlignmentEvaluation>(() => new AlignmentEvaluation(null, new[] { AlignmentEvaluation.NothingToEvaluate }));
        private LazyList<Referent> _referents = new LazyList<Referent>();

        /// <summary>Layout in plan, the parent alignment's when it has none of its own; null when the file gives only a curve.</summary>
        /// <remarks>Read from the source model on first access, like the other layouts.</remarks>
        public HorizontalLayout Horizontal => _horizontal.Value;

        /// <summary>Height profile; null when there is none.</summary>
        public VerticalLayout Vertical => _vertical.Value;

        /// <summary>Cant; null when there is none.</summary>
        public CantLayout Cant => _cant.Value;

        /// <summary>Stations and other points of reference along the alignment, in file order.</summary>
        public List<Referent> Referents => _referents.Value;

        /// <summary>The alignment's line in world coordinates; null when it cannot be evaluated (see <see cref="PathWarnings"/>).</summary>
        /// <remarks>The curve in the file is used when there is one, since placements refer to it; otherwise the layouts.</remarks>
        public AlignmentPath Path => _evaluation.Value.Path;

        /// <summary>Why <see cref="Path"/> is missing, or how the curve in the file differs from the layouts.</summary>
        public IReadOnlyList<string> PathWarnings => _evaluation.Value.Warnings;

        public Alignment(string name = null) : base(name) { }

        internal void LoadLayouts(Func<HorizontalLayout> horizontal, Func<VerticalLayout> vertical, Func<CantLayout> cant)
        {
            _horizontal = new Lazy<HorizontalLayout>(horizontal);
            _vertical = new Lazy<VerticalLayout>(vertical);
            _cant = new Lazy<CantLayout>(cant);
        }

        internal void LoadPath(Func<AlignmentEvaluation> loader) => _evaluation = new Lazy<AlignmentEvaluation>(loader);

        internal void LoadReferents(Func<IEnumerable<Referent>> loader) => _referents.SetLoader(loader);

        protected override void CopyChildren() => _referents = LazyList<Referent>.CopyOf(_referents);
    }

    /// <summary>Result of evaluating the line of an alignment.</summary>
    internal sealed class AlignmentEvaluation
    {
        public const string NothingToEvaluate = "The alignment has no layouts and no curve.";

        public AlignmentPath Path { get; }
        public IReadOnlyList<string> Warnings { get; }

        public AlignmentEvaluation(AlignmentPath path, IReadOnlyList<string> warnings)
        {
            Path = path;
            Warnings = warnings;
        }
    }

    /// <summary>IfcReferent: a named point along an alignment, e.g. a station.</summary>
    public class Referent : TypedModelObject
    {
        public const string IfcClass = "IfcReferent";

        public override IReadOnlyList<string> PredefinedTypes => IfcBackend.Schema.GetPredefinedTypes(IfcClass);

        /// <summary>Distance along the horizontal curve in metres; null when the referent is not placed by distance.</summary>
        public double? DistanceAlong { get; internal set; }

        /// <summary>
        /// Station value in metres (Pset_Stationing.Station); null when not given. It can differ from <see cref="DistanceAlong"/>:
        /// stationing may start at another value and jump.
        /// </summary>
        /// <remarks>Loads the property sets on first access.</remarks>
        public double? Station =>
            PropertySets.OfType<PropertySet>().FirstOrDefault(s => s.Name == "Pset_Stationing")?["Station"]?.Value is double value ? value : (double?)null;

        public Referent(string name = null) : base(name) { }
    }
}
