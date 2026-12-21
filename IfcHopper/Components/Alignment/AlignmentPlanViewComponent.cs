using System;
using System.Drawing;
using System.Linq;
using Grasshopper.Kernel;
using IfcHopper.Core.Model;
using Rhino.DocObjects;
using Rhino.Geometry;

namespace IfcHopper.Components
{
    public class AlignmentPlanViewComponent : AlignmentViewComponentBase
    {
        public AlignmentPlanViewComponent()
          : base("Alignment Plan View", "AlPlan",
              "Draws the horizontal curve of an alignment in the XY plane of its placement: segments coloured by type (blue lines, red circular arcs, purple transitions), " +
              "station ticks and labels, segment ends with their type, radii and length, the direction at the start, and the referents.")
        {
        }

        private protected override void Draw(IGH_DataAccess DA, ViewSettings settings, AlignmentDrawing drawing)
        {
            var units = settings.Units;
            var plan = settings.Path.Plan;
            var colours = HorizontalColours(settings);
            double text = settings.TextSize, tick = text, gap = text / 2;
            // Labels keep their direction in the frame of the line, so they read the same way all along it, for someone walking along it:
            // across the line from left to right, with the top ahead; along it in its direction. Turning them by their direction in the
            // world would turn some over where the line changes direction.
            Plane? reading = null;

            foreach (var (segment, curve) in PathCurves.Segments(plan, units))
                drawing.AddCurve(curve, colours((segment.StartDistance + segment.EndDistance) / 2), 3, primary: true);

            // Frame at a distance in document units: origin on the line, X along it, Y to its left.
            Plane Frame(double distance) => units.ToPlane(plan.PlacementAt(units.ToMetres(distance)));

            foreach (var distance in settings.Minor)
            {
                var frame = Frame(distance);
                drawing.AddLine(frame.Origin - frame.YAxis * tick / 2, frame.Origin + frame.YAxis * tick / 2, InkColour);
            }
            foreach (var (distance, station) in settings.Major)
            {
                var frame = Frame(distance);
                drawing.AddLine(frame.Origin - frame.YAxis * tick, frame.Origin + frame.YAxis * tick, InkColour);
                // Across the line, to its left: reading towards the line, so it ends next to the tick.
                var label = new Plane(frame.Origin + frame.YAxis * (tick + gap), -frame.YAxis, frame.XAxis);
                drawing.AddLabel(settings.Station(station), label, reading, text, TextHorizontalAlignment.Right, TextVerticalAlignment.Middle, InkColour);
            }

            var layout = settings.Alignment.Horizontal;
            if (layout != null && layout.Segments.Count > 0)
            {
                var ends = layout.Segments.Select(s => s.StartDistance).Append(layout.Segments.Last().StartDistance + layout.Segments.Last().Length);
                foreach (var end in ends)
                {
                    var frame = Frame(units.FromMetres(end));
                    drawing.AddLine(frame.Origin - frame.YAxis * tick * 2, frame.Origin + frame.YAxis * tick * 0.5, InkColour, 2);
                }
                foreach (var segment in layout.Segments)
                {
                    var middle = units.FromMetres(segment.StartDistance + segment.Length / 2);
                    var frame = Frame(middle);
                    // Along the line, to its right.
                    var label = new Plane(frame.Origin - frame.YAxis * (tick + gap), frame.XAxis, frame.YAxis);
                    drawing.AddLabel(SegmentText(segment, units), label, reading, text * 0.7, TextHorizontalAlignment.Center, TextVerticalAlignment.Top, colours(segment.StartDistance + segment.Length / 2));
                }
            }

            var start = Frame(0);
            drawing.AddArrow(start.Origin, start.Origin + start.XAxis * tick * 4, InkColour);
            var title = new Plane(start.Origin - start.XAxis * gap, start.XAxis, start.YAxis);
            drawing.AddLabel(settings.Alignment.Name, title, reading, text * 1.5, TextHorizontalAlignment.Right, TextVerticalAlignment.Middle, InkColour);

            // A marker on the exact position; the name at the end of a leader to the right, across the line, so it covers neither the
            // position nor the station labels on the left. It reads outwards from the end of the leader.
            foreach (var referent in settings.Alignment.Referents)
            {
                var point = ReferentPoint(referent, plan, units);
                if (!point.HasValue) continue;
                drawing.AddMarker(point.Value, ReferentColour);
                if (referent.DistanceAlong is double distance)
                {
                    var frame = Frame(units.FromMetres(distance));
                    // A width event shows its width across the line, on its side or both.
                    if (referent.Width is WidthEvent width && width.Width > 0)
                        foreach (var side in new[] { EventSide.Left, EventSide.Right }.Where(s => width.Side == EventSide.Both || width.Side == s))
                            drawing.AddLine(frame.Origin, frame.Origin + frame.YAxis * (side == EventSide.Left ? 1 : -1) * units.FromMetres(width.Width), ReferentColour, 2);
                    var end = point.Value - frame.YAxis * tick * 3;
                    drawing.AddLine(point.Value, end, ReferentColour);
                    var label = new Plane(end - frame.YAxis * gap / 2, -frame.YAxis, frame.XAxis);
                    drawing.AddLabel(ReferentText(referent, settings), label, reading, text * 0.8, TextHorizontalAlignment.Left, TextVerticalAlignment.Middle, ReferentColour);
                }
                else
                {
                    // Not on the line: there is no direction to follow, so it reads in world XY.
                    var label = new Plane(point.Value + Vector3d.XAxis * gap, Vector3d.XAxis, Vector3d.YAxis);
                    drawing.AddLabel(ReferentText(referent, settings), label, Plane.WorldXY, text * 0.8, TextHorizontalAlignment.Left, TextVerticalAlignment.Middle, ReferentColour);
                }
            }
        }

        private static string SegmentText(HorizontalSegment segment, DocumentUnits units)
        {
            string Radius(double radius) => radius == 0 ? "∞" : Number(units.FromMetres(radius));
            var length = $"L {Number(units.FromMetres(segment.Length))}";
            switch (segment.Type)
            {
                case "LINE": return $"LINE  {length}";
                case "CIRCULARARC": return $"CIRCULARARC  R {Radius(segment.StartRadius)}  {length}";
                default: return $"{segment.Type}  R {Radius(segment.StartRadius)} → {Radius(segment.EndRadius)}  {length}";
            }
        }

        /// <summary>
        /// The referent on a line at its distance and offsets, upright as referents are placed; at its placement when it has no distance.
        /// </summary>
        internal static Point3d? ReferentPoint(Referent referent, Core.Geometry.AlignmentPath line, DocumentUnits units)
        {
            var linear = referent.Placement?.Linear;
            if (referent.DistanceAlong is double distance)
                return units.ToPlane(line.PlacementAt(distance, linear?.OffsetLateral ?? 0, linear?.OffsetVertical ?? 0, false, linear?.VerticalDirection ?? VerticalOffsetDirection.Perpendicular)).Origin;
            return referent.Placement != null ? units.ToPlane(referent.Placement).Origin : (Point3d?)null;
        }

        /// <summary>Name, station, and the value of a width or superelevation event.</summary>
        internal static string ReferentText(Referent referent, ViewSettings settings)
        {
            var text = referent.Station is double station
                ? $"{referent.Name ?? "Referent"} {FormatStation(settings.Units.FromMetres(station), 3, settings.Units.System)}"
                : referent.Name ?? "Referent";
            string Side(EventSide side) => side == EventSide.Both ? "" : " " + side.ToString().ToLowerInvariant();
            if (referent.Width is WidthEvent width)
                text += $"  W {Number(settings.Units.FromMetres(width.Width))}{Side(width.Side)}{(width.Transition == WidthTransition.Constant ? " const" : "")}";
            if (referent.Superelevation is SuperelevationEvent slope)
                text += $"  SE {Number(slope.Slope * 100)} %{Side(slope.Side)}";
            return text;
        }

        protected override Bitmap Icon => Properties.Resources.AlignmentPlanView;

        public override Guid ComponentGuid => new Guid("8362959d-c394-48f0-a183-b62b279500f3");
    }
}
