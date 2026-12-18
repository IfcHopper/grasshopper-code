using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using Grasshopper.Kernel;
using Grasshopper.Kernel.Types;
using IfcHopper.Core.Model;
using IfcHopper.Types;
using Rhino.Geometry;
using Rhino.Geometry.Intersect;

namespace IfcHopper.Components
{
    /// <summary>
    /// The existing ground along an alignment: its horizontal curve draped over a terrain. Only in Grasshopper: IFC has no place for it in the
    /// alignment, whose vertical layout is the design.
    /// </summary>
    public class GroundProfileComponent : IfcComponent
    {
        private static class Input
        {
            public const int Alignment = 0;
            public const int Terrain = 1;
            public const int Interval = 2;
        }

        private static class Output
        {
            public const int Distances = 0;
            public const int Heights = 1;
            public const int Points = 2;
            public const int Profile = 3;
        }

        /// <summary>About this many intervals along the line when the interval is not given.</summary>
        private const int AutomaticSamples = 200;

        /// <summary>Most samples, to bound the time of one solve.</summary>
        private const int MaximumSamples = 100000;

        public GroundProfileComponent()
          : base("Ground Profile", "Ground",
              "Heights of a terrain along the horizontal curve of an alignment: the existing ground, to design the vertical layout against. " +
              "Samples the terrain straight below and above the line at regular distances. Not written to IFC.",
              ComponentCategory.Tab, ComponentCategory.Alignment)
        {
        }

        public override GH_Exposure Exposure => GH_Exposure.quarternary;

        protected override void RegisterInputParams(GH_InputParamManager pManager)
        {
            pManager.AddParameter(new AlignmentParam(), "Alignment", "Al", "IfcHopper alignment; its horizontal curve is used, so one without a vertical layout will do.", GH_ParamAccess.item);
            pManager.AddGeometryParameter("Terrain", "Te", "Meshes, surfaces or Breps of the ground. Where they overlap in plan, the highest is taken. Meshes are the fastest.", GH_ParamAccess.list);
            pManager[pManager.AddNumberParameter("Interval", "I", $"Distance between samples along the alignment, in document units; the end is sampled too. Empty: a round interval for about {AutomaticSamples} samples.", GH_ParamAccess.item)].Optional = true;
        }

        protected override void RegisterOutputParams(GH_OutputParamManager pManager)
        {
            pManager.AddNumberParameter("Distances", "Di", "Distance along the alignment of each sample, in document units.", GH_ParamAccess.list);
            pManager.AddNumberParameter("Heights", "H", "Height of the ground at each sample, in document units; empty where the line is outside the terrain.", GH_ParamAccess.list);
            pManager.AddPointParameter("Points", "P", "Point on the ground at each sample; empty where the line is outside the terrain.", GH_ParamAccess.list);
            pManager.AddCurveParameter("Profile", "Pr", "The ground as distance/height polylines in the world XY plane: X is the distance along, Y the height, in document units, " +
                "as the Curve of Vertical Layout and the Ground of Alignment Profile View take them. One per stretch on the terrain.", GH_ParamAccess.list);
        }

        protected override void SolveInstance(IGH_DataAccess DA)
        {
            AlignmentGoo goo = null;
            if (!ComponentInputs.TryGetValid(DA, Input.Alignment, ref goo)) return;
            var alignment = goo.Value;
            if (alignment.Path == null)
            {
                AddRuntimeMessage(GH_RuntimeMessageLevel.Error, $"Alignment '{alignment.Name}' has no line. {string.Join(" ", alignment.PathWarnings)}");
                return;
            }

            var units = DocumentUnits.For(this);
            var tolerance = units.FromMetres(units.ToleranceMetres);
            var terrain = ReadTerrain(DA, tolerance);
            if (terrain == null) return;

            var length = units.FromMetres(alignment.Path.Length);
            double interval = 0;
            if (DA.GetData(Input.Interval, ref interval))
            {
                if (!(interval > 0) || double.IsInfinity(interval))
                {
                    AddRuntimeMessage(GH_RuntimeMessageLevel.Error, "Interval must be a number larger than 0.");
                    return;
                }
            }
            else interval = length > 0 ? Stationing.RoundStep(length, AutomaticSamples) : 1;
            if (length / interval > MaximumSamples)
            {
                AddRuntimeMessage(GH_RuntimeMessageLevel.Error, $"Interval {interval:0.###} gives more than {MaximumSamples} samples along {length:0.###}: make it larger.");
                return;
            }

            var distances = new List<double>();
            for (int i = 0; i * interval < length - tolerance; i++) distances.Add(i * interval);
            distances.Add(length);

            var box = BoundingBox.Empty;
            foreach (var part in terrain) box.Union(part.Box);
            var plan = alignment.Path.Plan;
            var points = distances.Select(d =>
            {
                var origin = units.ToPlane(plan.PlacementAt(units.ToMetres(d))).Origin;
                var line = new Line(new Point3d(origin.X, origin.Y, box.Min.Z - 1), new Point3d(origin.X, origin.Y, box.Max.Z + 1));
                return terrain.Select(part => part.Highest(line, tolerance)).Where(p => p.HasValue).Select(p => p.Value).OrderByDescending(p => p.Z).Cast<Point3d?>().FirstOrDefault();
            }).ToList();

            var profiles = new List<Curve>();
            var run = new List<Point3d>();
            void Close()
            {
                if (run.Count > 1) profiles.Add(new PolylineCurve(run));
                run = new List<Point3d>();
            }
            for (int i = 0; i < distances.Count; i++)
            {
                if (points[i].HasValue) run.Add(new Point3d(distances[i], points[i].Value.Z, 0));
                else Close();
            }
            Close();

            var missing = points.Count(p => !p.HasValue);
            if (missing == points.Count) AddRuntimeMessage(GH_RuntimeMessageLevel.Warning, $"'{alignment.Name}' is nowhere over the terrain.");
            else if (missing > 0) AddRuntimeMessage(GH_RuntimeMessageLevel.Remark, $"{missing} of {points.Count} samples are outside the terrain: their heights and points are empty, and the profile has gaps there.");

            DA.SetDataList(Output.Distances, distances);
            DA.SetDataList(Output.Heights, points.Select(p => p?.Z));
            DA.SetDataList(Output.Points, points.Select(p => p.HasValue ? new GH_Point(p.Value) : null));
            DA.SetDataList(Output.Profile, profiles);
        }

        /// <summary>A part of the terrain, intersected with vertical lines.</summary>
        private sealed class TerrainPart
        {
            private readonly Mesh _mesh;
            private readonly Brep _brep;

            public BoundingBox Box { get; }

            public TerrainPart(Mesh mesh)
            {
                _mesh = mesh;
                Box = mesh.GetBoundingBox(false);
            }

            public TerrainPart(Brep brep)
            {
                _brep = brep;
                Box = brep.GetBoundingBox(false);
            }

            /// <summary>The highest point where the line meets this part, or null.</summary>
            public Point3d? Highest(Line line, double tolerance)
            {
                if (line.From.X < Box.Min.X - tolerance || line.From.X > Box.Max.X + tolerance || line.From.Y < Box.Min.Y - tolerance || line.From.Y > Box.Max.Y + tolerance) return null;
                IEnumerable<Point3d> hits;
                if (_mesh != null) hits = Intersection.MeshLine(_mesh, line) ?? Array.Empty<Point3d>();
                else
                {
                    using (var curve = new LineCurve(line))
                    {
                        if (!Intersection.CurveBrep(curve, _brep, tolerance, out var overlaps, out var found)) return null;
                        // A vertical face along the line touches it over a stretch: its top counts.
                        hits = found.Concat(overlaps.SelectMany(o => new[] { o.PointAtStart, o.PointAtEnd }));
                        foreach (var overlap in overlaps) overlap.Dispose();
                    }
                }
                var list = hits.ToList();
                return list.Count == 0 ? (Point3d?)null : list.OrderByDescending(p => p.Z).First();
            }
        }

        /// <summary>The terrain; null, with a message, when there is none or a part cannot be used.</summary>
        private List<TerrainPart> ReadTerrain(IGH_DataAccess DA, double tolerance)
        {
            var items = new List<IGH_GeometricGoo>();
            DA.GetDataList(Input.Terrain, items);
            var parts = new List<TerrainPart>();
            for (int i = 0; i < items.Count; i++)
            {
                if (items[i] == null) continue;
                var geometry = GH_Convert.ToGeometryBase(items[i]);
                switch (geometry)
                {
                    case Mesh mesh when mesh.IsValid && mesh.Faces.Count > 0:
                        parts.Add(new TerrainPart(mesh));
                        break;
                    case Brep brep when brep.IsValid:
                        parts.Add(new TerrainPart(brep));
                        break;
                    case Surface surface when surface.IsValid:
                        parts.Add(new TerrainPart(surface.ToBrep()));
                        break;
                    case Extrusion extrusion when extrusion.IsValid:
                        parts.Add(new TerrainPart(extrusion.ToBrep()));
                        break;
                    case SubD subd when subd.IsValid:
                        parts.Add(new TerrainPart(subd.ToBrep(SubDToBrepOptions.Default)));
                        break;
                    default:
                        AddRuntimeMessage(GH_RuntimeMessageLevel.Error, $"Terrain item {i} ({geometry?.GetType().Name ?? items[i].TypeName}) is not a valid mesh, surface, Brep or SubD.");
                        return null;
                }
            }
            if (parts.Count > 0) return parts;
            AddRuntimeMessage(GH_RuntimeMessageLevel.Warning, "Connect Terrain: meshes, surfaces or Breps of the ground.");
            return null;
        }

        protected override Bitmap Icon => Properties.Resources.GroundProfile;

        public override Guid ComponentGuid => new Guid("417dd722-d7f0-4b40-9a28-0cfa9d56becb");
    }
}
