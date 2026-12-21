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
    /// to a parent alignment, never contained in a spatial object. Objects placed along an alignment of a file move with it when its layouts are edited.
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
        private Lazy<AlignmentOffsets> _offsets = new Lazy<AlignmentOffsets>(() => null);

        /// <summary>Evaluates the line of an alignment made from layouts in a placement; null when the line is that of the file.</summary>
        private Func<Placement, AlignmentEvaluation> _evaluate;
        private Placement _evaluatedIn;

        /// <summary>Layout in plan, the parent alignment's when it has none of its own; null when the file gives only a curve.</summary>
        /// <remarks>Read from the source model on first access, like the other layouts.</remarks>
        public HorizontalLayout Horizontal => _horizontal.Value;

        /// <summary>Height profile; null when there is none.</summary>
        public VerticalLayout Vertical => _vertical.Value;

        /// <summary>Cant; null when there is none.</summary>
        public CantLayout Cant => _cant.Value;

        /// <summary>
        /// The offsets of an offset alignment from the line of its parent (IfcOffsetCurveByDistances); null for other alignments. An offset alignment
        /// has no layouts of its own, and the distances along it are those along its parent.
        /// </summary>
        public AlignmentOffsets Offsets => _offsets.Value;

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
                if ((_evaluate != null || _evaluatedIn != null) && world != _evaluatedIn)
                {
                    // The line of the file moves with the placement; its warnings stay the same.
                    var read = _evaluation;
                    var result = _evaluate != null ? _evaluate(world) : new AlignmentEvaluation(read.Value.Path?.In(world), read.Value.Warnings);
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
            // Segments after Viennese bends are placed with the cant, which turns these bends.
            UseLayouts(horizontal.WithCant(cant), vertical, cant);
        }

        /// <summary>
        /// A new child alignment: other heights, and optionally cant, along the horizontal layout of a parent. It has no line until
        /// <see cref="AddChild"/> gives it that of its parent. Referents keep their distance and are placed then.
        /// </summary>
        /// <exception cref="ArgumentException">There is no vertical layout, which is what a child alignment adds.</exception>
        public Alignment(string name, VerticalLayout vertical, CantLayout cant = null) : base(name)
        {
            if (!(vertical?.Segments.Count > 0)) throw new ArgumentException("A child alignment needs a vertical layout: it gives heights to the horizontal layout of its parent.");
            GlobalId = GlobalIds.New();
            LoadLayouts(() => null, () => vertical, () => cant);
            _evaluation = new Lazy<AlignmentEvaluation>(() => new AlignmentEvaluation(null, new[] { WaitsForParent }));
            LayoutsEdited = true;
        }

        /// <summary>
        /// A new offset alignment: a line at offsets from that of a parent alignment, such as the edge of a road or a rail of a track. It has no line
        /// until <see cref="AddChild"/> gives it that of its parent. Referents keep their distance and are placed then.
        /// </summary>
        public Alignment(string name, AlignmentOffsets offsets) : base(name)
        {
            GlobalId = GlobalIds.New();
            LoadLayouts(() => null, () => null, () => null);
            _offsets = new Lazy<AlignmentOffsets>(() => offsets ?? throw new ArgumentNullException(nameof(offsets)));
            _evaluation = new Lazy<AlignmentEvaluation>(() => new AlignmentEvaluation(null, new[] { OffsetWaitsForParent }));
            OffsetsEdited = true;
        }

        /// <summary>Why a child alignment made without a horizontal layout has no line yet.</summary>
        public const string WaitsForParent = "It has no horizontal layout: connect it to the Alignments input of an alignment, whose horizontal layout it uses.";

        /// <summary>Why an offset alignment has no line yet.</summary>
        public const string OffsetWaitsForParent = "It is an offset alignment: connect it to the Alignments input of the alignment it follows.";

        /// <summary>True when the offsets were given, not read: writing to the source file compares them with those of the file.</summary>
        internal bool OffsetsEdited { get; private set; }

        /// <summary>
        /// Adds a copy of an alignment as a child of this one (IfcRelAggregates): it keeps its vertical and cant layouts, referents and identity, and
        /// takes the horizontal layout and placement of this one. A horizontal layout of its own is not used. Returns the copy.
        /// </summary>
        /// <remarks>A child read from a file is added as it is: its line already follows this alignment.</remarks>
        /// <exception cref="ArgumentException">
        /// This alignment has no horizontal layout, the child has no vertical layout, or a referent of the child cannot be placed.
        /// </exception>
        public Alignment AddChild(Alignment child)
        {
            if (child == null) throw new ArgumentNullException(nameof(child));
            if (child.Source != null)
            {
                Alignments.Add(child);
                return child;
            }
            if (child.Offsets != null)
            {
                var offset = Follow(child);
                Alignments.Add(offset);
                return offset;
            }
            if (!(Horizontal?.Segments.Count > 0)) throw new ArgumentException($"Alignment {Name} has no horizontal layout, which its child alignments would use.");
            if (!(child.Vertical?.Segments.Count > 0))
                throw new ArgumentException($"Child alignment {child.Name} has no vertical layout: a child gives other heights to the horizontal layout of its parent.");
            var copy = (Alignment)child.Copy();
            copy.Placement = Placement;
            copy.UseLayouts(Horizontal.TurnedBy(Cant), child.Vertical, child.Cant);
            if (copy.Path == null) throw new ArgumentException($"Child alignment {child.Name} cannot be evaluated on the horizontal layout of {Name}. {string.Join(" ", copy.PathWarnings)}");
            for (int i = 0; i < copy.Referents.Count; i++)
                if (copy.Referents[i].DistanceAlong.HasValue) copy.Referents[i] = copy.Along(copy.Referents[i]);
            Alignments.Add(copy);
            return copy;
        }

        /// <summary>A copy of an offset alignment on the line of this one, with its referents placed along it.</summary>
        /// <exception cref="ArgumentException">This alignment has no line, is an offset alignment itself, or the offsets do not fit its line.</exception>
        private Alignment Follow(Alignment child)
        {
            if (Offsets != null)
                throw new ArgumentException($"Offset alignment {child.Name} cannot follow offset alignment {Name}: connect it to the alignment {Name} follows, with the offsets added.");
            var basis = Path ?? throw new ArgumentException($"Alignment {Name} has no line for offset alignment {child.Name} to follow. {string.Join(" ", PathWarnings)}");
            var copy = (Alignment)child.Copy();
            copy.Placement = Placement;
            var offsets = child.Offsets;
            copy._evaluate = world =>
            {
                var warnings = new List<string>();
                return new AlignmentEvaluation(AlignmentEvaluation.Try(() => basis.In(world).Offset(offsets), "The offsets do not fit the line of the parent", warnings), warnings);
            };
            copy._evaluatedIn = null;
            if (copy.Path == null) throw new ArgumentException($"Offset alignment {child.Name} cannot follow {Name}. {string.Join(" ", copy.PathWarnings)}");
            for (int i = 0; i < copy.Referents.Count; i++)
                if (copy.Referents[i].DistanceAlong.HasValue) copy.Referents[i] = copy.Along(copy.Referents[i]);
            return copy;
        }

        /// <summary>True when the layouts were given, not read: writing to the source file compares them with those of the file.</summary>
        internal bool LayoutsEdited { get; private set; }

        internal bool ReferentsLoaded => _referents.IsLoaded;

        private void UseLayouts(HorizontalLayout horizontal, VerticalLayout vertical, CantLayout cant)
        {
            LoadLayouts(() => horizontal, () => vertical, () => cant);
            _evaluate = world => AlignmentEvaluation.OfLayouts(horizontal, vertical, cant, world);
            _evaluatedIn = null;
            LayoutsEdited = true;
        }

        /// <summary>
        /// Gives the alignment other layouts. The line is then that of the layouts, also when it was read from a curve, and the
        /// <see cref="Referents"/> keep their distance along it.
        /// </summary>
        /// <param name="vertical">Heights; null removes them.</param>
        /// <param name="cant">Cant; null removes it. Needs a vertical layout.</param>
        /// <exception cref="ArgumentException">
        /// There is no horizontal layout, cant without a vertical layout, this is an offset alignment, or the offsets of a new offset alignment of this one
        /// do not fit the new line.
        /// </exception>
        public void SetLayouts(HorizontalLayout horizontal, VerticalLayout vertical, CantLayout cant)
        {
            if (Offsets != null)
                throw new ArgumentException($"Alignment '{Name}' is an offset alignment: its line follows its parent. Give the parent a new Offset Alignment with the GlobalId of this one to change its offsets.");
            if (horizontal == null || horizontal.Segments.Count == 0) throw new ArgumentException($"Alignment '{Name}' has no horizontal layout. Give it one to change its line.");
            if (cant?.Segments.Count > 0 && !(vertical?.Segments.Count > 0)) throw new ArgumentException("An alignment with cant needs a vertical layout.");
            UseLayouts(horizontal.WithCant(cant), vertical, cant);
            if (Path == null) return;
            for (int i = 0; i < Referents.Count; i++)
                if (Referents[i].Placement?.Linear != null) Referents[i] = Along(Referents[i]);
            // New offset alignments follow the new line; those of a file follow it when written.
            for (int i = 0; i < Alignments.Count; i++)
                if (Alignments[i].Offsets != null && Alignments[i].Source == null) Alignments[i] = Follow(Alignments[i]);
        }

        /// <summary>A copy of a referent at its distance and offsets along this alignment; not placed while the alignment has no line yet.</summary>
        private Referent Along(Referent source)
        {
            var referent = (Referent)source.Copy();
            if (Path == null && (PathWarnings.Contains(WaitsForParent) || PathWarnings.Contains(OffsetWaitsForParent)))
            {
                referent.Placement = null;
                return referent;
            }
            var linear = source.Placement?.Linear;
            referent.Placement = LinearPlacement.Place(this, linear?.DistanceAlong ?? source.DistanceAlong.Value, linear?.OffsetLateral ?? 0, linear?.OffsetVertical ?? 0, linear?.Axes, linear?.FollowsCant ?? false,
                linear?.VerticalDirection ?? VerticalOffsetDirection.Perpendicular);
            return referent;
        }

        /// <summary>
        /// Adds a referent of type STATION at the start, as first of the <see cref="Referents"/>. It gives the station value there, in metres.
        /// </summary>
        /// <remarks>Set the GlobalId and placement of the alignment first: the referent is placed along it.</remarks>
        public Referent AddStartStation(double station)
        {
            var waits = Path == null && (PathWarnings.Contains(WaitsForParent) || PathWarnings.Contains(OffsetWaitsForParent));
            var referent = new Referent("Start", 0) { Placement = waits ? null : LinearPlacement.Place(this, 0) };
            referent.SetType(Referent.StationType);
            referent.SetStation(station);
            referent.GlobalId = GlobalIds.FromSeed($"{GlobalId}/referent/start");
            Referents.Insert(0, referent);
            return referent;
        }

        /// <summary>Changes the station value of the station at the start in metres, or adds one when there is none.</summary>
        public void SetStartStation(double station)
        {
            const double tolerance = 1e-6;
            var index = Referents.FindIndex(r => r.DistanceAlong.HasValue && Math.Abs(r.DistanceAlong.Value) <= tolerance && (r.Station.HasValue || r.PredefinedType == Referent.StationType));
            if (index < 0)
            {
                AddStartStation(station);
                return;
            }
            var referent = (Referent)Referents[index].Copy();
            referent.SetStation(station);
            Referents[index] = referent;
        }

        /// <summary>
        /// Places copies of referents along this alignment and adds them in the order of their distance: IFC takes the first referent of an
        /// alignment as its starting station. Referents of another alignment keep their offsets and get another GlobalId.
        /// </summary>
        /// <remarks>Set the GlobalId and placement of the alignment first. Add the start station last, so that it comes first.</remarks>
        /// <exception cref="ArgumentException">A referent has no distance along, or the same GlobalId as another one.</exception>
        public void AddReferents(IEnumerable<Referent> referents) => AddReferents(Referents, referents);

        /// <summary>
        /// Replaces the referents, in the order of their distance. Those with the GlobalId of a present one keep it, so the referents that are in a
        /// file are edited and not replaced; others are added as by <see cref="AddReferents"/>. Referents left out are deleted on write.
        /// </summary>
        public void SetReferents(IEnumerable<Referent> referents) => AddReferents(new List<Referent>(), referents);

        private void AddReferents(List<Referent> present, IEnumerable<Referent> referents)
        {
            var own = new HashSet<string>(Referents.Select(r => r.GlobalId).Where(id => id != null), StringComparer.Ordinal);
            var ids = new HashSet<string>(present.Select(r => r.GlobalId).Where(id => id != null), StringComparer.Ordinal);
            var added = new List<Referent>();
            foreach (var source in referents)
            {
                var kept = source.GlobalId != null && own.Contains(source.GlobalId);
                if (!source.DistanceAlong.HasValue && !kept) throw new ArgumentException($"Referent '{source.Name}' has no distance along an alignment.");
                var referent = source.DistanceAlong.HasValue ? Along(source) : source;
                var seed = kept ? null : source.Source != null ? source.GlobalId : source.IdSeed;
                if (seed != null) referent.GlobalId = GlobalIds.FromSeed($"{GlobalId}/referent/{seed}");
                if (referent.GlobalId != null && !ids.Add(referent.GlobalId))
                    throw new ArgumentException($"Referent '{source.Name}' is used twice, or has the GlobalId of another referent ({referent.GlobalId}).");
                added.Add(referent);
            }
            var sorted = present.Concat(added).OrderBy(r => r.DistanceAlong ?? double.PositiveInfinity).ToList();
            Referents.Clear();
            Referents.AddRange(sorted);
        }

        internal void LoadLayouts(Func<HorizontalLayout> horizontal, Func<VerticalLayout> vertical, Func<CantLayout> cant)
        {
            _horizontal = new Lazy<HorizontalLayout>(horizontal);
            _vertical = new Lazy<VerticalLayout>(vertical);
            _cant = new Lazy<CantLayout>(cant);
        }

        /// <remarks>Set the placement first: the loader evaluates the line in it.</remarks>
        internal void LoadPath(Func<AlignmentEvaluation> loader)
        {
            _evaluation = new Lazy<AlignmentEvaluation>(loader);
            _evaluatedIn = Placement ?? Placement.World;
        }

        internal void LoadReferents(Func<IEnumerable<Referent>> loader) => _referents.SetLoader(loader);

        internal void LoadOffsets(Func<AlignmentOffsets> loader) => _offsets = new Lazy<AlignmentOffsets>(loader);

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
    public partial class Referent : TypedModelObject
    {
        public const string IfcClass = "IfcReferent";

        /// <summary>Property set with the station value.</summary>
        internal const string StationingSet = "Pset_Stationing";

        /// <summary>Predefined type of a station.</summary>
        public const string StationType = "STATION";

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

        /// <summary>
        /// Text that tells a new referent without a GlobalId from others. With the alignment it is added to
        /// (<see cref="Alignment.AddReferents"/>) it gives a stable GlobalId, so one referent can be used in several alignments.
        /// </summary>
        public string IdSeed { get; set; }

        public Referent(string name = null) : base(name) { }

        /// <summary>A new referent at a distance along an alignment in metres. <see cref="Alignment.AddReferents"/> places it.</summary>
        public Referent(string name, double distanceAlong) : base(name)
        {
            if (double.IsNaN(distanceAlong) || double.IsInfinity(distanceAlong)) throw new ArgumentException("The distance must be a finite number.");
            DistanceAlong = distanceAlong;
        }

        /// <summary>Sets the station value in metres. Other properties of Pset_Stationing are kept.</summary>
        public void SetStation(double station)
        {
            if (double.IsNaN(station) || double.IsInfinity(station)) throw new ArgumentException("The station must be a finite number.");
            var set = (PropertySet)PropertySets.OfType<PropertySet>().FirstOrDefault(s => s.Name == StationingSet)?.Copy() ?? new PropertySet(StationingSet);
            set.Add("Station", station, "IfcLengthMeasure");
            MergePropertySets(new[] { set });
        }
    }
}
