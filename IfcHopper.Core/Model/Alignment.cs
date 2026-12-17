using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using IfcHopper.Core.Geometry;
using IfcHopper.Core.IO;

namespace IfcHopper.Core.Model
{
    /// <summary>
    /// IfcAlignment: a reference line for linear positioning, given by its layouts, its curve, or both. Aggregated to the project or
    /// to a parent alignment, never contained in a spatial object. Alignments in a file cannot be edited or removed yet.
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

        /// <summary>Evaluates the line of an alignment made from layouts in a placement; null when the alignment was read.</summary>
        private readonly Func<Placement, AlignmentEvaluation> _evaluate;
        private Placement _evaluatedIn;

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
        public AlignmentPath Path => Evaluation.Path;

        /// <summary>Why <see cref="Path"/> is missing, or how the curve in the file differs from the layouts.</summary>
        public IReadOnlyList<string> PathWarnings => Evaluation.Warnings;

        private AlignmentEvaluation Evaluation
        {
            get
            {
                // The placement can change after the line was evaluated, also in a copy.
                var world = Placement ?? Placement.World;
                if (_evaluate != null && world != _evaluatedIn)
                {
                    var result = _evaluate(world);
                    _evaluation = new Lazy<AlignmentEvaluation>(() => result);
                    _evaluatedIn = world;
                }
                return _evaluation.Value;
            }
        }

        public Alignment(string name = null) : base(name) { }

        /// <summary>A new alignment given by its layouts. It gets a GlobalId, by which objects placed along it find it on write.</summary>
        /// <param name="vertical">Heights; null for an alignment in plan only.</param>
        /// <param name="cant">Cant; null when there is none. Needs a vertical layout.</param>
        public Alignment(string name, HorizontalLayout horizontal, VerticalLayout vertical = null, CantLayout cant = null) : base(name)
        {
            if (horizontal == null) throw new ArgumentNullException(nameof(horizontal));
            if (cant != null && vertical == null) throw new ArgumentException("An alignment with cant needs a vertical layout.");
            GlobalId = GlobalIds.New();
            LoadLayouts(() => horizontal, () => vertical, () => cant);
            _evaluate = world => AlignmentEvaluation.OfLayouts(horizontal, vertical, cant, world);
        }

        /// <summary>
        /// Adds a referent of type STATION at the start, as first of the <see cref="Referents"/>. It gives the station value there, in metres.
        /// </summary>
        /// <remarks>Set the GlobalId and placement of the alignment first: the referent is placed along it.</remarks>
        public Referent AddStartStation(double station)
        {
            if (double.IsNaN(station) || double.IsInfinity(station)) throw new ArgumentException("The station must be a finite number.");
            var referent = new Referent("Start") { DistanceAlong = 0, Placement = LinearPlacement.Place(this, 0) };
            referent.SetType("STATION");
            var set = new PropertySet(Referent.StationingSet);
            set.Add("Station", station, "IfcLengthMeasure");
            referent.PropertySets.Add(set);
            Referents.Insert(0, referent);
            return referent;
        }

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

        public static AlignmentEvaluation OfLayouts(HorizontalLayout horizontal, VerticalLayout vertical, CantLayout cant, Placement world)
        {
            if (horizontal == null || horizontal.Segments.Count == 0) return new AlignmentEvaluation(null, new[] { NothingToEvaluate });
            var warnings = new List<string>();
            var path = Try(() => new AlignmentPath(LayoutCurves.Build(horizontal, vertical, cant), 1, world), "The layouts cannot be evaluated", warnings);
            return new AlignmentEvaluation(path, warnings);
        }

        /// <summary>The path, or null with a warning when its parameters cannot be used.</summary>
        public static AlignmentPath Try(Func<AlignmentPath> create, string problem, List<string> warnings)
        {
            try
            {
                var path = create();
                // Points are computed on demand: evaluate both ends here, so unusable parameters are reported.
                if (new[] { path.PlacementAt(0), path.PlacementAt(path.Length) }.SelectMany(p => p.Origin).All(v => !double.IsNaN(v) && !double.IsInfinity(v))) return path;
                warnings.Add(problem + ": it has non-finite coordinates.");
            }
            catch (Exception error) when (error is NotSupportedException || error is InvalidDataException || error is ArgumentException)
            {
                warnings.Add($"{problem}: {error.Message}");
            }
            return null;
        }
    }

    /// <summary>IfcReferent: a named point along an alignment, e.g. a station.</summary>
    public class Referent : TypedModelObject
    {
        public const string IfcClass = "IfcReferent";

        /// <summary>Property set with the station value.</summary>
        internal const string StationingSet = "Pset_Stationing";

        public override IReadOnlyList<string> PredefinedTypes => IfcBackend.Schema.GetPredefinedTypes(IfcClass);

        /// <summary>Distance along the horizontal curve in metres; null when the referent is not placed by distance.</summary>
        public double? DistanceAlong { get; internal set; }

        /// <summary>
        /// Station value in metres (Pset_Stationing.Station); null when not given. It can differ from <see cref="DistanceAlong"/>:
        /// stationing may start at another value and jump.
        /// </summary>
        /// <remarks>Loads the property sets on first access.</remarks>
        public double? Station =>
            PropertySets.OfType<PropertySet>().FirstOrDefault(s => s.Name == StationingSet)?["Station"]?.Value is double value ? value : (double?)null;

        public Referent(string name = null) : base(name) { }
    }
}
