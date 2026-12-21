using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using Grasshopper.Kernel;
using IfcHopper.Core.Geometry;
using IfcHopper.Core.Model;
using IfcHopper.Types;
using Rhino;
using Rhino.DocObjects;
using Rhino.Geometry;

namespace IfcHopper.Components
{
    /// <summary>
    /// Components that draw an alignment in the viewport: the line coloured by segment type, stations, referents and annotations. They draw
    /// only their drawing, not their outputs, and bake it with its text on an explicit Bake. Lengths are in document units.
    /// </summary>
    public abstract class AlignmentViewComponentBase : IfcComponent
    {
        protected static class Input
        {
            public const int Alignment = 0;
            public const int Interval = 1;
            public const int TextSize = 2;
        }

        protected static class Output
        {
            public const int Distances = 0;
            public const int Stations = 1;
        }

        /// <summary>About this many labelled stations along the line when the interval is not given.</summary>
        private const int AutomaticStations = 10;

        /// <summary>Unlabelled ticks between two labelled stations.</summary>
        protected const int MinorTicks = 5;

        // One colour per kind of segment, from the IFC colours of the icons (docs/ICONS.md).
        protected static readonly Color StraightColour = Color.FromArgb(14, 81, 156);
        protected static readonly Color CircularColour = Color.FromArgb(222, 38, 51);
        protected static readonly Color TransitionColour = Color.FromArgb(154, 59, 137);
        protected static readonly Color ReferentColour = Color.FromArgb(42, 157, 174);
        protected static readonly Color InkColour = Color.FromArgb(25, 25, 25);
        protected static readonly Color GridColour = Color.FromArgb(150, 150, 150);

        private readonly List<AlignmentDrawing> _drawings = new List<AlignmentDrawing>();

        protected AlignmentViewComponentBase(string name, string nickname, string description)
            : base(name, nickname, description + " Draws only in the Rhino viewport; Bake adds the drawing, with its text, to the Rhino document.",
                  ComponentCategory.Tab, ComponentCategory.Alignment)
        {
        }

        public override GH_Exposure Exposure => GH_Exposure.quarternary;

        protected override void RegisterInputParams(GH_InputParamManager pManager)
        {
            pManager.AddParameter(new AlignmentParam(), "Alignment", "Al", "IfcHopper alignment to draw.", GH_ParamAccess.item);
            pManager[pManager.AddNumberParameter("Interval", "I",
                $"Station interval between labelled ticks, in document units; there are {MinorTicks} ticks per interval. Stations follow the referents with a station value (Pset_Stationing), " +
                $"including jumps, and otherwise the distance along. Empty: a round interval for about {AutomaticStations} labels.", GH_ParamAccess.item)].Optional = true;
            pManager[pManager.AddNumberParameter("Text Size", "TS", "Height of the text in document units. Empty: a tenth of the interval.", GH_ParamAccess.item)].Optional = true;
            RegisterViewInputs(pManager);
        }

        protected override void RegisterOutputParams(GH_OutputParamManager pManager)
        {
            pManager.AddNumberParameter("Distances", "Di", "Distance along the alignment of each labelled station, in document units. Connect to Linear Placement to place objects at the stations.", GH_ParamAccess.list);
            pManager.AddNumberParameter("Stations", "St", "Station value of each labelled station, in document units.", GH_ParamAccess.list);
            RegisterViewOutputs(pManager);
        }

        /// <summary>Inputs after Alignment, Interval and Text Size.</summary>
        protected virtual void RegisterViewInputs(GH_InputParamManager pManager) { }

        /// <summary>Outputs after Distances and Stations.</summary>
        protected virtual void RegisterViewOutputs(GH_OutputParamManager pManager) { }

        /// <summary>Scale, ticks and text of one solve, in document units.</summary>
        internal sealed class ViewSettings
        {
            public DocumentUnits Units;
            public Alignment Alignment;
            public AlignmentPath Path;
            public Stationing Stationing;
            public double Interval;
            public double TextSize;
            /// <summary>Labelled stations: distance and station, in document units.</summary>
            public IReadOnlyList<(double Distance, double Station)> Major;
            /// <summary>Distances of the ticks between them, in document units.</summary>
            public IReadOnlyList<double> Minor;
            public int Decimals;

            public double Length => Units.FromMetres(Path.Length);

            public string Station(double station) => FormatStation(station, Decimals, Units.System);

            /// <summary>Station at a distance, both in document units, with up to three decimals.</summary>
            public string StationAt(double distance) => FormatStation(Units.FromMetres(Stationing.StationAt(Units.ToMetres(distance))), 3, Units.System);
        }

        protected sealed override void SolveInstance(IGH_DataAccess DA)
        {
            AlignmentGoo goo = null;
            if (!ComponentInputs.TryGetValid(DA, Input.Alignment, ref goo)) return;
            var alignment = goo.Value;
            if (alignment.Path == null)
            {
                AddRuntimeMessage(GH_RuntimeMessageLevel.Error, $"Alignment '{alignment.Name}' has no line to draw. {string.Join(" ", alignment.PathWarnings)}");
                return;
            }
            foreach (var warning in alignment.PathWarnings) AddRuntimeMessage(GH_RuntimeMessageLevel.Warning, $"{alignment.Name}: {warning}");

            var settings = ReadSettings(DA, alignment);
            if (settings == null) return;
            var drawing = new AlignmentDrawing();
            try
            {
                Draw(DA, settings, drawing);
            }
            catch (Exception error) when (error is ArgumentException || error is InvalidOperationException)
            {
                drawing.Dispose();
                AddRuntimeMessage(GH_RuntimeMessageLevel.Error, $"{alignment.Name}: {error.Message}");
                return;
            }
            _drawings.Add(drawing);
            DA.SetDataList(Output.Distances, settings.Major.Select(m => m.Distance));
            DA.SetDataList(Output.Stations, settings.Major.Select(m => m.Station));
        }

        /// <summary>Draws one alignment and sets the outputs after Distances and Stations.</summary>
        /// <exception cref="ArgumentException">Inputs that cannot be drawn; reported as an error.</exception>
        private protected abstract void Draw(IGH_DataAccess DA, ViewSettings settings, AlignmentDrawing drawing);

        private ViewSettings ReadSettings(IGH_DataAccess DA, Alignment alignment)
        {
            var units = DocumentUnits.For(this);
            var length = units.FromMetres(alignment.Path.Length);
            double interval = 0, textSize = 0;
            if (DA.GetData(Input.Interval, ref interval))
            {
                if (!(interval > 0) || double.IsInfinity(interval))
                {
                    AddRuntimeMessage(GH_RuntimeMessageLevel.Error, "Interval must be a number larger than 0.");
                    return null;
                }
            }
            else interval = length > 0 ? Stationing.RoundStep(length, AutomaticStations) : 1;
            if (DA.GetData(Input.TextSize, ref textSize))
            {
                if (!(textSize > 0) || double.IsInfinity(textSize))
                {
                    AddRuntimeMessage(GH_RuntimeMessageLevel.Error, "Text Size must be a number larger than 0.");
                    return null;
                }
            }
            else textSize = interval / 10;

            var stationing = Stationing.Of(alignment);
            IReadOnlyList<(double, double)> major, minor;
            try
            {
                major = stationing.Multiples(units.ToMetres(interval), 0, alignment.Path.Length);
                minor = stationing.Multiples(units.ToMetres(interval / MinorTicks), 0, alignment.Path.Length);
            }
            catch (ArgumentException error)
            {
                AddRuntimeMessage(GH_RuntimeMessageLevel.Error, $"Interval {interval:0.###}: {error.Message}");
                return null;
            }
            var majorDocument = major.Select(m => (units.FromMetres(m.Item1), units.FromMetres(m.Item2))).ToList();
            var labelled = new HashSet<double>(major.Select(m => Math.Round(m.Item1, 6)));
            return new ViewSettings
            {
                Units = units,
                Alignment = alignment,
                Path = alignment.Path,
                Stationing = stationing,
                Interval = interval,
                TextSize = textSize,
                Major = majorDocument,
                Minor = minor.Where(m => !labelled.Contains(Math.Round(m.Item1, 6))).Select(m => units.FromMetres(m.Item1)).ToList(),
                Decimals = Decimals(interval),
            };
        }

        /// <summary>
        /// Station text: kilometres + metres in metre documents (1+234.5), hundreds + feet in foot documents (12+34.5), otherwise the plain value.
        /// </summary>
        internal static string FormatStation(double value, int decimals, UnitSystem system)
        {
            var group = system == UnitSystem.Meters ? 1000 : system == UnitSystem.Feet ? 100 : 0;
            var rounded = Math.Round(Math.Abs(value), decimals, MidpointRounding.AwayFromZero);
            var sign = value < 0 && rounded > 0 ? "-" : "";
            var fraction = decimals > 0 ? "." + new string('0', decimals) : "";
            if (group == 0) return sign + rounded.ToString("0" + fraction, CultureInfo.InvariantCulture);
            var whole = Math.Floor(rounded / group);
            var rest = rounded - whole * group;
            return $"{sign}{whole.ToString("0", CultureInfo.InvariantCulture)}+{rest.ToString((group == 1000 ? "000" : "00") + fraction, CultureInfo.InvariantCulture)}";
        }

        /// <summary>Decimals that show every multiple of the interval exactly, at most three.</summary>
        internal static int Decimals(double interval)
        {
            for (int decimals = 0; decimals < 3; decimals++)
            {
                var scaled = interval * Math.Pow(10, decimals);
                if (Math.Abs(scaled - Math.Round(scaled)) <= 1e-9 * Math.Max(1, scaled)) return decimals;
            }
            return 3;
        }

        protected static string Number(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);

        /// <summary>Colour of the horizontal segment at each distance in metres: from the horizontal layout, or from the curve when there is none.</summary>
        private protected static Func<double, Color> HorizontalColours(ViewSettings settings)
        {
            var layout = settings.Alignment.Horizontal;
            if (layout != null && layout.Segments.Count > 0)
            {
                var segments = layout.Segments;
                return distance =>
                {
                    var segment = segments.LastOrDefault(s => s.StartDistance <= distance) ?? segments[0];
                    return segment.Type == "LINE" ? StraightColour : segment.Type == "CIRCULARARC" ? CircularColour : TransitionColour;
                };
            }
            var parts = settings.Path.Plan.Segments(settings.Units.ToleranceMetres);
            return distance =>
            {
                var part = parts.LastOrDefault(p => p.StartDistance <= distance) ?? parts[0];
                return part.Kind == PathSegmentKind.Line ? StraightColour : part.Kind == PathSegmentKind.Arc ? CircularColour : TransitionColour;
            };
        }

        /// <summary>Height range of a view with grid lines at round heights, in document units.</summary>
        /// <param name="datum">Height at the bottom; null for the round height below the lowest point.</param>
        protected static (double Datum, double Top, double Step) HeightGrid(double lowest, double highest, double? datum, double fallbackSpan)
        {
            var span = highest - lowest;
            var step = Stationing.RoundStep(span > 1e-9 ? span : fallbackSpan, 5);
            var bottom = datum ?? Math.Floor(lowest / step) * step;
            var top = Math.Max(bottom + step, Math.Ceiling(highest / step) * step);
            return (bottom, top, step);
        }

        protected override void BeforeSolveInstance()
        {
            ClearDrawings();
            base.BeforeSolveInstance();
        }

        public override void ClearData()
        {
            ClearDrawings();
            base.ClearData();
        }

        public override void RemovedFromDocument(GH_Document document)
        {
            ClearDrawings();
            base.RemovedFromDocument(document);
        }

        private void ClearDrawings()
        {
            foreach (var drawing in _drawings) drawing.Dispose();
            _drawings.Clear();
        }

        public override bool IsPreviewCapable => true;

        public override BoundingBox ClippingBox
        {
            get
            {
                var box = BoundingBox.Empty;
                foreach (var drawing in _drawings) box.Union(drawing.ClippingBox);
                return box;
            }
        }

        // Only the drawing: the outputs are numbers, and Profile View's Curve is part of the drawing.
        public override void DrawViewportWires(IGH_PreviewArgs args)
        {
            if (Hidden || Locked) return;
            var selected = Attributes?.GetTopLevel.Selected ?? false;
            foreach (var drawing in _drawings) drawing.DrawWires(args, selected);
        }

        public override void DrawViewportMeshes(IGH_PreviewArgs args)
        {
            if (Hidden || Locked) return;
            foreach (var drawing in _drawings) drawing.DrawMeshes(args);
        }

        public override bool IsBakeCapable => _drawings.Any(d => !d.IsEmpty);

        public override void BakeGeometry(RhinoDoc doc, ObjectAttributes att, List<Guid> obj_ids)
        {
            if (doc == null) return;
            foreach (var drawing in _drawings) drawing.Bake(doc, att, obj_ids);
        }
    }
}
