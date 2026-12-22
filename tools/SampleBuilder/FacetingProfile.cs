using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Reflection;
using IfcHopper.Core.Geometry;
using IfcHopper.Core.Model;
using Rhino;
using Rhino.Geometry;
using Grasshopper.Kernel;

namespace SampleBuilder
{
    /// <summary>
    /// Times the two routes from a parametric solid to a preview mesh (docs/PARAMETRIC_GEOMETRY.md, Faceting and preview), for N walls,
    /// N columns and N beams:
    /// <list type="bullet">
    /// <item><c>core</c>: IfcHopper.Core facets the solid from its parameters, and the plugin converts the mesh for display, as previews do.</item>
    /// <item><c>rhino</c>: Rhino builds the extrusion, meshes its Brep with the default meshing parameters (as the plugin meshes Breps), and
    /// the plugin prepares it for display.</item>
    /// <item><c>fast</c>: the same with Rhino's coarsest preset, <see cref="MeshingParameters.FastRenderMesh"/>, closer to the Core density.</item>
    /// </list>
    /// Each route builds new solids, so nothing is cached. Run with <c>--profile-faceting N</c>.
    /// </summary>
    internal static class FacetingProfile
    {
        public static int Run(int count, Assembly plugin)
        {
            Builder.RhinoDocument().ModelUnitSystem = UnitSystem.Meters;
            var geometry = plugin.GetType("IfcHopper.DocumentGeometry", true);
            var unitsType = plugin.GetType("IfcHopper.DocumentUnits", true);
            var units = unitsType.GetMethod("ForDocument", BindingFlags.Public | BindingFlags.Static).Invoke(null, new object[] { (GH_Document)null });
            var welded = geometry.GetMethod("Welded", BindingFlags.Public | BindingFlags.Static);
            var finish = geometry.GetMethod("Finish", BindingFlags.Public | BindingFlags.Static);
            Mesh CoreToDisplay(MeshGeometry mesh) => (Mesh)finish.Invoke(null, new object[] { welded.Invoke(null, new[] { mesh, units }), null });
            Mesh Finish(Mesh mesh) => (Mesh)finish.Invoke(null, new object[] { mesh, null });

            var shapes = new (string Name, Func<int, ExtrudedAreaSolid> Core, Func<int, Extrusion> Rhino)[]
            {
                ("walls (rectangle 4 × 0.2, 3 m)", i => new ExtrudedAreaSolid(new RectangleProfile(4, 0.2), At(i), Up, 3),
                    i => Extrusion.Create(Rectangle(At(i), 4, 0.2), 3, true)),
                ("columns (circle r 0.25, 3 m)", i => new ExtrudedAreaSolid(new CircleProfile(0.25), At(i), Up, 3),
                    i => Extrusion.Create(new Circle(Plane(At(i)), 0.25).ToNurbsCurve(), 3, true)),
                ("beams (I 0.2 × 0.4, 6 m)", i => new ExtrudedAreaSolid(new IShapeProfile(0.2, 0.4, 0.01, 0.02), At(i), Up, 6),
                    i => Extrusion.Create(ISection(At(i)), 6, true)),
            };

            Console.WriteLine($"Faceting {count} solids of each kind into display meshes (ms in total, faces per solid):");
            foreach (var (name, core, rhino) in shapes)
            {
                // Warm up both routes, so first-use costs (JIT, Rhino meshers) are not counted.
                CoreToDisplay(core(0).ToMesh()).Dispose();
                using (var warm = rhino(0)) Display(warm, MeshingParameters.Default, Finish).Dispose();

                int coreFaces = 0, rhinoFaces = 0, fastFaces = 0;
                var timer = Stopwatch.StartNew();
                for (int i = 0; i < count; i++)
                    using (var mesh = CoreToDisplay(core(i).ToMesh())) coreFaces = mesh.Faces.Count;
                var coreTime = timer.Elapsed.TotalMilliseconds;

                timer.Restart();
                for (int i = 0; i < count; i++)
                    using (var extrusion = rhino(i))
                    using (var mesh = Display(extrusion, MeshingParameters.Default, Finish)) rhinoFaces = mesh.Faces.Count;
                var rhinoTime = timer.Elapsed.TotalMilliseconds;

                timer.Restart();
                for (int i = 0; i < count; i++)
                    using (var extrusion = rhino(i))
                    using (var mesh = Display(extrusion, MeshingParameters.FastRenderMesh, Finish)) fastFaces = mesh.Faces.Count;
                var fastTime = timer.Elapsed.TotalMilliseconds;

                Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                    "  {0,-32} core {1,7:0.0} ({2} faces)  rhino {3,8:0.0} ({4} faces)  fast {5,7:0.0} ({6} faces)  fast/core {7:0.0}",
                    name, coreTime, coreFaces, rhinoTime, rhinoFaces, fastTime, fastFaces, fastTime / coreTime));
            }
            return 0;
        }

        private static readonly double[] Up = { 0, 0, 1.0 };

        /// <summary>Solids on a grid far from the origin, as in survey coordinates.</summary>
        private static Affine At(int i) => new Affine(new[] { 600000.0 + (i % 100) * 10, 5000000.0 + (i / 100) * 10, 0 }, new[] { 1.0, 0, 0 }, new[] { 0, 1.0, 0 }, Up);

        private static Plane Plane(Affine at) => new Plane(new Point3d(at.Origin[0], at.Origin[1], at.Origin[2]), Vector3d.XAxis, Vector3d.YAxis);

        private static Curve Rectangle(Affine at, double x, double y) =>
            new Rectangle3d(Plane(at), new Interval(-x / 2, x / 2), new Interval(-y / 2, y / 2)).ToNurbsCurve();

        private static Curve ISection(Affine at)
        {
            double b = 0.1, h = 0.2, w = 0.005, f = 0.02;
            var xy = new[] { -b, -h, b, -h, b, -h + f, w, -h + f, w, h - f, b, h - f, b, h, -b, h, -b, h - f, -w, h - f, -w, -h + f, -b, -h + f, -b, -h };
            var origin = at.Origin;
            return new PolylineCurve(Enumerable.Range(0, xy.Length / 2).Select(i => new Point3d(origin[0] + xy[2 * i], origin[1] + xy[2 * i + 1], origin[2])));
        }

        private static Mesh Display(Extrusion extrusion, MeshingParameters parameters, Func<Mesh, Mesh> finish)
        {
            using (var brep = extrusion.ToBrep())
            {
                var parts = Mesh.CreateFromBrep(brep, parameters);
                var joined = new Mesh();
                joined.Append(parts);
                foreach (var part in parts) part.Dispose();
                return finish(joined);
            }
        }
    }
}
