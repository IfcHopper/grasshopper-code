using System;
using System.Drawing;
using System.Linq;
using Grasshopper.Kernel;
using Rhino.Geometry;

namespace IfcHopper.Components
{
    public class Alignment3DViewComponent : AlignmentViewComponentBase
    {
        private static class ViewInput
        {
            public const int VerticalScale = 3;
            public const int Datum = 4;
        }

        private static class ViewOutput
        {
            public const int Datum = 2;
        }

        /// <summary>Transparency of the profile surface: 0 opaque, 1 invisible.</summary>
        private const double SurfaceTransparency = 0.7;

        public Alignment3DViewComponent()
          : base("Alignment 3D View", "Al3D",
              "Draws an alignment in 3D: its line coloured by horizontal segment type (blue lines, red circular arcs, purple transitions), with the profile " +
              "as a surface hanging from the line down to the Datum along the horizontal curve, station posts with labels, ticks and the referents. " +
              "With cant, the line is the track centre.")
        {
        }

        protected override void RegisterViewInputs(GH_InputParamManager pManager)
        {
            pManager.AddNumberParameter("Vertical Scale", "VS", "Exaggeration of the heights above the Datum, e.g. 10 to draw heights ten times larger.", GH_ParamAccess.item, 1.0);
            pManager[pManager.AddNumberParameter("Datum", "D", "Height of the bottom of the profile surface in document units, world Z. Empty: the round height below the lowest point.", GH_ParamAccess.item)].Optional = true;
        }

        protected override void RegisterViewOutputs(GH_OutputParamManager pManager)
        {
            pManager.AddNumberParameter("Datum", "D", "Height of the bottom of the profile surface in document units.", GH_ParamAccess.item);
        }

        private protected override void Draw(IGH_DataAccess DA, ViewSettings settings, AlignmentDrawing drawing)
        {
            double scale = 1, datumInput = 0;
            DA.GetData(ViewInput.VerticalScale, ref scale);
            var hasDatum = DA.GetData(ViewInput.Datum, ref datumInput);
            if (!(scale > 0) || double.IsInfinity(scale)) throw new ArgumentException("Vertical Scale must be a number larger than 0.");

            var units = settings.Units;
            var path = settings.Path;
            var plan = path.Plan;
            var colours = HorizontalColours(settings);
            double text = settings.TextSize, tick = text;

            Point3d On(double distance) => units.ToPlane(path.PlacementAt(units.ToMetres(distance))).Origin;
            var distances = path.SampleDistances(units.ToleranceMetres / Math.Max(scale, 1)).Select(units.FromMetres).ToList();
            var line = distances.Select(On).ToList();
            var (datum, _, _) = HeightGrid(line.Min(p => p.Z), line.Max(p => p.Z), hasDatum ? datumInput : (double?)null, settings.Interval);
            DA.SetData(ViewOutput.Datum, datum);

            // Heights grow by the scale above the datum; plan positions stay.
            var exaggerate = Transform.Scale(new Plane(new Point3d(0, 0, datum), Vector3d.ZAxis), 1, 1, scale);
            Point3d Scaled(Point3d point) => new Point3d(point.X, point.Y, datum + (point.Z - datum) * scale);
            Point3d Foot(Point3d point) => new Point3d(point.X, point.Y, datum);

            foreach (var (segment, curve) in PathCurves.Segments(path, units))
            {
                var drawn = curve;
                if (scale != 1)
                {
                    // Arcs and lines do not stay arcs under an unequal scale.
                    drawn = curve.ToNurbsCurve();
                    curve.Dispose();
                    drawn.Transform(exaggerate);
                }
                drawing.AddCurve(drawn, colours((segment.StartDistance + segment.EndDistance) / 2), 3, primary: true);
            }
            foreach (var (segment, curve) in PathCurves.Segments(plan, units))
            {
                // The plan curve lies at the height of the alignment's placement; move each part to the datum.
                curve.Translate(0, 0, datum - curve.PointAtStart.Z);
                drawing.AddCurve(curve, InkColour);
            }

            var surface = new Mesh();
            foreach (var point in line)
            {
                surface.Vertices.Add(Foot(point));
                surface.Vertices.Add(Scaled(point));
            }
            // Triangles, leaving out those where the line touches the datum: a face with coincident corners has no normal, and one such face made
            // the whole mesh invalid, so the surface was not drawn when the lowest point of the line was at a round height.
            var tolerance = units.FromMetres(units.ToleranceMetres);
            void AddTriangle(int a, int b, int c)
            {
                Point3d pa = surface.Vertices[a], pb = surface.Vertices[b], pc = surface.Vertices[c];
                if (Vector3d.CrossProduct(pb - pa, pc - pa).Length > tolerance * tolerance) surface.Faces.AddFace(a, b, c);
            }
            for (int i = 0; i + 1 < line.Count; i++)
            {
                AddTriangle(2 * i, 2 * i + 2, 2 * i + 3);
                AddTriangle(2 * i, 2 * i + 3, 2 * i + 1);
            }
            surface.Normals.ComputeNormals();
            drawing.AddFill(surface, ReferentColour, SurfaceTransparency);

            foreach (var distance in settings.Minor)
            {
                var frame = units.ToPlane(path.PlacementAt(units.ToMetres(distance)));
                var centre = Scaled(frame.Origin);
                drawing.AddLine(centre - frame.YAxis * tick / 2, centre + frame.YAxis * tick / 2, InkColour);
            }
            foreach (var (distance, station) in settings.Major)
            {
                var frame = units.ToPlane(path.PlacementAt(units.ToMetres(distance)));
                var top = Scaled(frame.Origin);
                drawing.AddLine(Foot(top), top, InkColour);
                drawing.AddLine(top - frame.YAxis * tick, top + frame.YAxis * tick, InkColour);
                drawing.AddScreenText(top + Vector3d.ZAxis * tick, settings.Station(station), InkColour);
            }

            var start = Scaled(On(0));
            drawing.AddScreenText(start + Vector3d.ZAxis * tick * 3, settings.Alignment.Name, InkColour);

            foreach (var referent in settings.Alignment.Referents)
            {
                var point = AlignmentPlanViewComponent.ReferentPoint(referent, path, units);
                if (!point.HasValue) continue;
                // A marker on the exact position and the name above it, at the end of a leader, so the text does not cover the position.
                var at = Scaled(point.Value);
                var top = at + Vector3d.ZAxis * tick * 3;
                drawing.AddMarker(at, ReferentColour);
                drawing.AddLine(at, top, ReferentColour);
                drawing.AddScreenText(top, AlignmentPlanViewComponent.ReferentText(referent, settings), ReferentColour);
            }
        }

        protected override Bitmap Icon => Properties.Resources.Alignment3DView;

        public override Guid ComponentGuid => new Guid("911bce2b-c377-4379-ab5b-02211d8bf95e");
    }
}
