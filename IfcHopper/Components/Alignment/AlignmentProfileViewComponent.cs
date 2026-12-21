using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using Grasshopper.Kernel;
using IfcHopper.Core.Model;
using Rhino.DocObjects;
using Rhino.Geometry;

namespace IfcHopper.Components
{
    public class AlignmentProfileViewComponent : AlignmentViewComponentBase
    {
        private static class ViewInput
        {
            public const int Plane = 3;
            public const int VerticalScale = 4;
            public const int Datum = 5;
            public const int Ground = 6;
        }

        private static class ViewOutput
        {
            public const int Curve = 2;
            public const int Datum = 3;
        }

        public AlignmentProfileViewComponent()
          : base("Alignment Profile View", "AlProfile",
              "Draws the heights of an alignment as a long section on a plane: distance along the alignment to the right (plane X), height upwards (plane Y). " +
              "Shows a grid of stations and heights, constant gradients in blue with their gradient and length, vertical arcs and parabolas in red with their radius, " +
              "length and the intersection of their tangents (PVI), the referents, and the existing ground when given. Heights are world Z, without cant.")
        {
        }

        protected override void RegisterViewInputs(GH_InputParamManager pManager)
        {
            pManager.AddPlaneParameter("Plane", "P", "Plane of the drawing. Its origin is distance 0 at the Datum height, X points along the alignment and Y up.", GH_ParamAccess.item, Plane.WorldXY);
            pManager.AddNumberParameter("Vertical Scale", "VS", "Exaggeration of the heights, e.g. 10 to draw heights ten times larger than distances.", GH_ParamAccess.item, 1.0);
            pManager[pManager.AddNumberParameter("Datum", "D", "Height at the bottom of the drawing, in document units. Empty: the round height below the lowest point.", GH_ParamAccess.item)].Optional = true;
            pManager[pManager.AddCurveParameter("Ground", "G", "Existing ground as distance/height curves in the world XY plane: X is the distance along, Y the height, in document units, as Ground Profile gives them. Drawn in brown under the line. " +
                "Without a vertical layout, the line of the alignment is not drawn, only the ground.", GH_ParamAccess.list)].Optional = true;
        }

        protected override void RegisterViewOutputs(GH_OutputParamManager pManager)
        {
            pManager.AddCurveParameter("Curve", "C", "The profile as drawn: a polyline on the plane, within the document tolerance before the vertical scale. Empty when only the ground is drawn.", GH_ParamAccess.item);
            pManager.AddNumberParameter("Datum", "D", "Height at the bottom of the drawing, in document units.", GH_ParamAccess.item);
        }

        private protected override void Draw(IGH_DataAccess DA, ViewSettings settings, AlignmentDrawing drawing)
        {
            var plane = Plane.WorldXY;
            double scale = 1, datumInput = 0;
            DA.GetData(ViewInput.Plane, ref plane);
            DA.GetData(ViewInput.VerticalScale, ref scale);
            var hasDatum = DA.GetData(ViewInput.Datum, ref datumInput);
            if (!plane.IsValid) throw new ArgumentException("Plane is not valid.");
            if (!(scale > 0) || double.IsInfinity(scale)) throw new ArgumentException("Vertical Scale must be a number larger than 0.");

            var units = settings.Units;
            var path = settings.Path;
            var alignment = settings.Alignment;
            // Heights are drawn larger by the scale, so the chords must be closer by as much.
            var distances = path.SampleDistances(units.ToleranceMetres / Math.Max(scale, 1)).Select(units.FromMetres).ToList();
            double Height(double distance) => units.FromMetres(path.PlacementAt(units.ToMetres(distance), cant: false).Origin[2]);
            var heights = distances.Select(Height).ToList();

            var vertical = alignment.Vertical?.Segments ?? Array.Empty<VerticalSegment>();
            var ground = ReadGround(DA, units);
            // An alignment in plan only, drawn against the ground to design its heights: its line at height 0 would only stretch the grid.
            // An offset alignment has the heights of its parent.
            var line = vertical.Count > 0 || ground.Count == 0 || alignment.Offsets != null;
            if (alignment.Offsets != null)
                AddRuntimeMessage(GH_RuntimeMessageLevel.Remark, $"Alignment '{alignment.Name}' is an offset alignment: its profile is drawn from its line, without gradients.");
            else if (vertical.Count == 0)
                AddRuntimeMessage(GH_RuntimeMessageLevel.Remark, line
                    ? $"Alignment '{alignment.Name}' has no vertical layout: its profile is drawn from its line, without gradients."
                    : $"Alignment '{alignment.Name}' has no vertical layout: only the ground is drawn.");
            var intersections = vertical.Select(s => Intersection(s, Height, units)).Where(p => p.HasValue).Select(p => p.Value).ToList();

            var all = (line ? heights : Enumerable.Empty<double>()).Concat(intersections.Select(p => p.Height)).Concat(ground.SelectMany(g => g.Select(p => p.Y))).ToList();
            var (datum, top, step) = HeightGrid(all.Min(), all.Max(), hasDatum ? datumInput : (double?)null, settings.Interval);
            if (hasDatum && line && heights.Min() < datum - units.FromMetres(units.ToleranceMetres))
                AddRuntimeMessage(GH_RuntimeMessageLevel.Remark, $"'{alignment.Name}' goes below the Datum {Number(datum)}, to {Number(heights.Min())}; that part is drawn below the grid.");

            double text = settings.TextSize, gap = text / 2;
            Point3d At(double distance, double height) => plane.PointAt(distance, (height - datum) * scale);
            var up = new Plane(Point3d.Origin, plane.YAxis, -plane.XAxis);

            DrawGrid(settings, drawing, plane, At, datum, top, step);
            foreach (var stretch in ground) drawing.AddCurve(new PolylineCurve(stretch.Select(p => At(p.X, p.Y))), GroundColour, 2);

            // The profile, coloured by the vertical segment at each part; ink outside the vertical layout.
            var colours = distances.Select(d => ColourAt(vertical, units.ToMetres(d))).ToList();
            for (int start = 0; line && start + 1 < distances.Count;)
            {
                var colour = colours[start + 1];
                var end = start + 1;
                while (end + 1 < distances.Count && colours[end + 1] == colour) end++;
                var run = new Polyline(Enumerable.Range(start, end - start + 1).Select(i => At(distances[i], heights[i])));
                drawing.AddCurve(new PolylineCurve(run), colour, 3, primary: true);
                start = end;
            }
            if (line) DA.SetData(ViewOutput.Curve, new PolylineCurve(distances.Select((d, i) => At(d, heights[i]))));
            DA.SetData(ViewOutput.Datum, datum);

            foreach (var segment in vertical) DrawSegment(settings, drawing, plane, At, Height, segment, scale);
            if (vertical.Count > 0)
            {
                var last = vertical[vertical.Count - 1];
                var end = units.FromMetres(last.StartDistance + last.Length);
                drawing.AddCircle(plane, At(end, Height(end)), text / 4, InkColour);
            }

            // Referent names read upwards from the top of the grid; the title goes above the longest one.
            var longest = 0;
            foreach (var referent in alignment.Referents.Where(r => r.DistanceAlong.HasValue))
            {
                var distance = units.FromMetres(referent.DistanceAlong.Value);
                drawing.AddLine(At(distance, datum), At(distance, top), ReferentColour, 1, dashed: true);
                var label = up;
                label.Origin = At(distance, top) + plane.YAxis * gap;
                var name = AlignmentPlanViewComponent.ReferentText(referent, settings);
                longest = Math.Max(longest, name.Length);
                drawing.AddLabel(name, label, plane, text * 0.8, TextHorizontalAlignment.Left, TextVerticalAlignment.Middle, ReferentColour);
            }

            var title = plane;
            // Arial averages about 0.6 of the text height per character.
            title.Origin = At(0, top) + plane.YAxis * (gap + (longest > 0 ? 0.6 * text * 0.8 * longest + gap : 0));
            var heading = scale == 1 ? alignment.Name : $"{alignment.Name}  (heights ×{Number(scale)})";
            drawing.AddLabel(heading, title, plane, text * 1.5, TextHorizontalAlignment.Left, TextVerticalAlignment.Bottom, InkColour);
        }

        private static void DrawGrid(ViewSettings settings, AlignmentDrawing drawing, Plane plane, Func<double, double, Point3d> At, double datum, double top, double step)
        {
            double text = settings.TextSize, gap = text / 2, length = settings.Length;
            drawing.AddCurve(new PolylineCurve(new[] { At(0, datum), At(length, datum), At(length, top), At(0, top), At(0, datum) }), InkColour);

            // Station labels read upwards and end below the datum line.
            var up = new Plane(Point3d.Origin, plane.YAxis, -plane.XAxis);
            foreach (var (distance, station) in settings.Major)
            {
                drawing.AddLine(At(distance, datum), At(distance, top), GridColour);
                var label = up;
                label.Origin = At(distance, datum) - plane.YAxis * gap;
                drawing.AddLabel(settings.Station(station), label, plane, text, TextHorizontalAlignment.Right, TextVerticalAlignment.Middle, InkColour);
            }
            foreach (var distance in settings.Minor)
                drawing.AddLine(At(distance, datum), At(distance, datum) + plane.YAxis * text / 2, InkColour);

            var decimals = Decimals(step);
            for (int i = 0; datum + i * step <= top + step * 1e-9; i++)
            {
                var height = datum + i * step;
                if (i > 0 && height < top - step * 1e-9) drawing.AddLine(At(0, height), At(length, height), GridColour);
                var label = plane;
                label.Origin = At(0, height) - plane.XAxis * gap;
                drawing.AddLabel(height.ToString("0" + (decimals > 0 ? "." + new string('0', decimals) : ""), CultureInfo.InvariantCulture),
                    label, plane, text, TextHorizontalAlignment.Right, TextVerticalAlignment.Middle, InkColour);
            }
        }

        private static void DrawSegment(ViewSettings settings, AlignmentDrawing drawing, Plane plane, Func<double, double, Point3d> At,
            Func<double, double> Height, VerticalSegment segment, double scale)
        {
            var units = settings.Units;
            double text = settings.TextSize, gap = text / 2;
            double start = units.FromMetres(segment.StartDistance), end = units.FromMetres(segment.StartDistance + segment.Length);
            double startHeight = Height(start), endHeight = Height(end);
            var length = $"L {Number(units.FromMetres(segment.Length))}";
            drawing.AddCircle(plane, At(start, startHeight), text / 4, InkColour);

            if (segment.Type == "CONSTANTGRADIENT")
            {
                // Along the drawn line, above it.
                Vector3d along = At(end, endHeight) - At(start, startHeight);
                along.Unitize();
                var normal = Vector3d.CrossProduct(plane.ZAxis, along);
                var middle = (At(start, startHeight) + At(end, endHeight)) / 2;
                var label = new Plane(middle + normal * gap, along, normal);
                drawing.AddLabel($"{Gradient(segment.StartGradient)}  {length}", label, plane, text * 0.8,
                    TextHorizontalAlignment.Center, TextVerticalAlignment.Bottom, StraightColour);
                return;
            }

            var intersection = Intersection(segment, Height, units);
            var radius = Radius(segment);
            var lines = new List<string>();
            if (intersection.HasValue)
            {
                var (distance, height) = intersection.Value;
                var point = At(distance, height);
                drawing.AddLine(At(start, startHeight), point, InkColour, 1, dashed: true);
                drawing.AddLine(point, At(end, endHeight), InkColour, 1, dashed: true);
                drawing.AddCircle(plane, point, text / 4, CircularColour);
                lines.Add($"PVI {settings.StationAt(distance)}  H {height.ToString("0.000", CultureInfo.InvariantCulture)}");
            }
            lines.Add($"{segment.Type}  {(radius.HasValue ? $"R {Number(units.FromMetres(Math.Abs(radius.Value)))}  " : "")}{length}");

            // Crests are labelled above their PVI, sags below it.
            var crest = segment.EndGradient < segment.StartGradient;
            var anchorHeight = intersection?.Height ?? Height((start + end) / 2);
            var anchorDistance = intersection?.Distance ?? (start + end) / 2;
            var anchor = At(anchorDistance, anchorHeight) + plane.YAxis * (crest ? gap : -gap) * 1.5;
            var lineHeight = text * 0.8;
            if (crest) lines.Reverse();
            for (int i = 0; i < lines.Count; i++)
            {
                var line = plane;
                line.Origin = anchor + plane.YAxis * (crest ? 1 : -1) * i * lineHeight * 1.5;
                drawing.AddLabel(lines[i], line, plane, lineHeight, TextHorizontalAlignment.Center,
                    crest ? TextVerticalAlignment.Bottom : TextVerticalAlignment.Top, CircularColour);
            }
        }

        /// <summary>Distance and height, in document units, where the tangents at the ends of a vertical curve meet; null for a constant gradient.</summary>
        private static (double Distance, double Height)? Intersection(VerticalSegment segment, Func<double, double> Height, DocumentUnits units)
        {
            double g0 = segment.StartGradient, g1 = segment.EndGradient;
            if (segment.Type == "CONSTANTGRADIENT" || Math.Abs(g1 - g0) < 1e-12) return null;
            double d0 = units.FromMetres(segment.StartDistance), d1 = units.FromMetres(segment.StartDistance + segment.Length);
            double h0 = Height(d0), h1 = Height(d1);
            // h0 + g0 (x - d0) = h1 + g1 (x - d1)
            var x = (h1 - h0 + g0 * d0 - g1 * d1) / (g0 - g1);
            return (x, h0 + g0 * (x - d0));
        }

        /// <summary>Radius in metres: as given, or from the gradients as in <see cref="VerticalLayout.Create"/>; null for a constant gradient.</summary>
        private static double? Radius(VerticalSegment segment)
        {
            if (segment.Radius.HasValue && segment.Radius.Value != 0) return segment.Radius;
            double g0 = segment.StartGradient, g1 = segment.EndGradient;
            if (g0 == g1) return null;
            return segment.Type == "CIRCULARARC"
                ? segment.Length / (Math.Sin(Math.Atan(g1)) - Math.Sin(Math.Atan(g0)))
                : segment.Length / (g1 - g0);
        }

        /// <summary>The ground curves as distance/height points in document units; empty when none are connected.</summary>
        /// <exception cref="ArgumentException">A curve is invalid.</exception>
        private List<List<Point2d>> ReadGround(IGH_DataAccess DA, DocumentUnits units)
        {
            var curves = new List<Curve>();
            DA.GetDataList(ViewInput.Ground, curves);
            var tolerance = units.FromMetres(units.ToleranceMetres);
            var result = new List<List<Point2d>>();
            for (int i = 0; i < curves.Count; i++)
            {
                var curve = curves[i];
                if (curve == null) continue;
                if (!curve.IsValid) throw new ArgumentException($"Ground item {i} is not a valid curve.");
                Polyline polyline;
                if (!curve.TryGetPolyline(out polyline))
                {
                    using (var approximation = curve.ToPolyline(tolerance, Rhino.RhinoMath.ToRadians(1), 0, 0))
                        if (approximation == null || !approximation.TryGetPolyline(out polyline)) throw new ArgumentException($"Ground item {i} cannot be drawn as a polyline.");
                }
                result.Add(polyline.Select(p => new Point2d(p.X, p.Y)).ToList());
            }
            return result;
        }

        private static readonly Color GroundColour = Color.FromArgb(140, 98, 57);

        private static Color ColourAt(IReadOnlyList<VerticalSegment> vertical, double distance)
        {
            if (vertical.Count == 0) return StraightColour;
            const double tolerance = 1e-9;
            var first = vertical[0];
            var last = vertical[vertical.Count - 1];
            if (distance < first.StartDistance - tolerance || distance > last.StartDistance + last.Length + tolerance) return InkColour;
            // The sample at the end of a part takes its colour, so each run ends at a segment end.
            var segment = vertical.FirstOrDefault(s => distance <= s.StartDistance + s.Length + tolerance) ?? last;
            return segment.Type == "CONSTANTGRADIENT" ? StraightColour : CircularColour;
        }

        private static string Gradient(double gradient) => (gradient * 100).ToString("+0.000;-0.000;0.000", CultureInfo.InvariantCulture) + " %";

        protected override Bitmap Icon => Properties.Resources.AlignmentProfileView;

        public override Guid ComponentGuid => new Guid("5e7d696c-d55d-4dbc-9d34-b74e2ef092be");
    }
}
