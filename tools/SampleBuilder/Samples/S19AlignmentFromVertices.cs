using System;
using System.Linq;
using Grasshopper.Kernel;
using Grasshopper.Kernel.Special;
using Rhino.Geometry;

namespace SampleBuilder.Samples
{
    /// <summary>A road set out as a designer does: straights and curves at vertices, the existing ground, then gradients and vertical curves.</summary>
    internal sealed class S19AlignmentFromVertices : Sample
    {
        public override int Number => 19;
        public override string Title => "Alignment from Vertices";
        public override string Summary =>
            "A road designed in the usual order: the straights between vertices with a radius and transitions at each, then the line draped over the terrain, then the gradients between vertical vertices with a vertical curve at each.\n" +
            "The layouts are the same as from segments: IFC keeps the segments, not the vertices. Lengths are in metres, radii are given without sign.";

        public override System.Collections.Generic.IEnumerable<string> ExpectedMessages => new[] { "only the ground is drawn", "segments: " };

        protected override void BuildBody(Canvas c)
        {
            // 1. Vertices in plan.
            GH_Panel xs = List(c, 0, Top, "X", "0\n250\n500\n700"), ys = List(c, 120, Top, "Y", "0\n0\n250\n280");
            var vertices = c.Native("Construct Point", 260, Top);
            c.Wire(xs, vertices, "X coordinate");
            c.Wire(ys, vertices, "Y coordinate");
            c.Group("1. Vertices: where the straights meet", Canvas.Colours.Geometry, xs, ys, vertices);

            // 2. A curve at each vertex between the first and the last.
            const float curveX = 420;
            GH_Panel radii = List(c, curveX, Top, "Radii", "300\n400"), transitions = List(c, curveX + 120, Top, "Transitions In", "60\n40");
            var horizontal = c.Ifc("Horizontal Layout from Vertices", curveX + 280, Top);
            c.Wire(vertices, horizontal, "Vertices");
            c.Wire(radii, horizontal, "Radii");
            c.Wire(transitions, horizontal, "Transitions In");
            var starts = Show(c, horizontal, "Curve Starts", Canvas.RightOf(horizontal), Top, 120, 60);
            var ends = Show(c, horizontal, "Curve Ends", Canvas.RightOf(horizontal), Canvas.Below(starts, 10), 120, 60);
            c.Group("2. At each vertex: a clothoid in, an arc of the radius and a clothoid out (Transitions Out: as in). Curve Starts and Ends are distances along",
                Canvas.Colours.Ifc, radii, transitions, horizontal, starts, ends);

            // 3. The plan on its own, draped over the terrain.
            const float groundY = Top + 300;
            var plan = c.Ifc("Alignment", 0, groundY);
            Canvas.Set(plan, "Name", "Road plan");
            c.Wire(horizontal, plan, "Horizontal", "Layout");
            var terrain = c.Native("Mesh", 0, Canvas.Below(plan, 40));
            terrain.NickName = "Terrain";
            Canvas.Set(terrain, null, Terrain());
            var ground = c.Ifc("Ground Profile", 260, groundY);
            c.Wire(plan, ground, "Alignment");
            c.Wire(terrain, ground, "Terrain");
            Canvas.Set(ground, "Interval", 5.0);
            var groundView = c.Ifc("Alignment Profile View", Canvas.RightOf(ground), groundY);
            c.Wire(plan, groundView, "Alignment");
            c.Wire(ground, groundView, "Ground", "Profile");
            Canvas.Set(groundView, "Plane", new Plane(new Point3d(0, -200, 0), Vector3d.XAxis, Vector3d.YAxis));
            Canvas.Set(groundView, "Vertical Scale", 5.0);
            var length = c.Ifc("Deconstruct Alignment", Canvas.RightOf(groundView), groundY);
            c.Wire(plan, length, "Alignment");
            c.Group("3. The plan draped over the terrain (internalised mesh): the existing ground, drawn below the plan with heights x5", Canvas.Colours.Output,
                plan, terrain, ground, groundView, length);

            // 4. Vertical vertices: the last one at the end of the plan.
            // Below Deconstruct Alignment of step 3 with all its outputs.
            const float heightY = Top + 720;
            var stations = List(c, 0, heightY, "Stations", "0\n200\n430");
            var end = c.Native("Merge", 120, heightY);
            c.Wire(stations, end, "Data 1");
            c.Wire(length, end, "Data 2", "Length");
            var heights = List(c, 240, heightY, "Heights", "24\n31\n16\n30");
            GH_Panel verticalRadii = List(c, 360, heightY, "Radii", "1500\n1200");
            var vertical = c.Ifc("Vertical Layout from Vertices", 500, heightY);
            c.Wire(end, vertical, "Stations");
            c.Wire(heights, vertical, "Heights");
            c.Wire(verticalRadii, vertical, "Radii");
            var gradients = Show(c, vertical, "Gradients", Canvas.RightOf(vertical), heightY, 140, 80);
            c.Group("4. Gradients between vertical vertices, read off the ground, and a parabola at each; the last vertex at the end of the plan", Canvas.Colours.Ifc,
                stations, end, heights, verticalRadii, vertical, gradients);

            // 5. The road, its views against the ground, and the file.
            var road = c.Ifc("Alignment", Canvas.RightOf(gradients, 80), heightY);
            Canvas.Set(road, "Name", "Road");
            Canvas.Set(road, "Type", "Road");
            c.Wire(horizontal, road, "Horizontal", "Layout");
            c.Wire(vertical, road, "Vertical", "Layout");
            var planView = c.Ifc("Alignment Plan View", Canvas.RightOf(road), heightY);
            c.Wire(road, planView, "Alignment");
            var profileView = c.Ifc("Alignment Profile View", Canvas.RightOf(planView), heightY);
            c.Wire(road, profileView, "Alignment");
            c.Wire(ground, profileView, "Ground", "Profile");
            Canvas.Set(profileView, "Plane", new Plane(new Point3d(0, -400, 0), Vector3d.XAxis, Vector3d.YAxis));
            Canvas.Set(profileView, "Vertical Scale", 5.0);
            var view3D = c.Ifc("Alignment 3D View", Canvas.RightOf(profileView), heightY);
            c.Wire(road, view3D, "Alignment");
            c.Group("5. The road: plan, long section over the ground (heights x5) and 3D on the terrain", Canvas.Colours.Output, road, planView, profileView, view3D);

            // 6. Widths and cross slopes as events along the road, and its edges from them.
            const float eventY = heightY + 400;
            var widthNames = List(c, 0, eventY, "Names", "Width 1\nWidth 2\nWidth 3");
            var widthAt = List(c, 120, eventY, "Distances", "0\n150\n300");
            var widthValues = List(c, 240, eventY, "Widths", "3.5\n4.5\n3.5");
            var widths = c.Ifc("Width Event", 380, eventY);
            c.Wire(widthNames, widths, "Name");
            c.Wire(widthAt, widths, "Distance");
            c.Wire(widthValues, widths, "Width");
            var slopeY = eventY + 240;
            var slopeNames = List(c, 0, slopeY, "Names", "Crown\nCurve left\nCurve right\nCrown again");
            var slopeAt = List(c, 120, slopeY, "Distances", "0\n180\n180\n400");
            var slopeSides = List(c, 240, slopeY, "Sides", "BOTH\nLEFT\nRIGHT\nBOTH");
            var slopeValues = List(c, 360, slopeY, "Slopes", "-0.025\n0.03\n-0.03\n-0.025");
            var slopes = c.Ifc("Superelevation Event", 500, slopeY);
            c.Wire(slopeNames, slopes, "Name");
            c.Wire(slopeAt, slopes, "Distance");
            c.Wire(slopeSides, slopes, "Side");
            c.Wire(slopeValues, slopes, "Superelevation");
            var events = c.Native("Merge", Canvas.RightOf(slopes, 60), eventY);
            c.Wire(widths, events, "Data 1");
            c.Wire(slopes, events, "Data 2");
            var edges = c.Ifc("Road Edges", Canvas.RightOf(events, 60), eventY);
            c.Wire(events, edges, "Referents");
            Canvas.Set(edges, "Type", "Edge");
            c.Wire(events, road, "Referents");
            c.Wire(edges, road, "Alignments", "Left");
            c.Wire(edges, road, "Alignments", "Right");
            c.Group("6. Width events (3.5 m each side, 4.5 m at 150 m) and cross slopes (2.5 % fall, tilted into the curve), at the road and as its edges",
                Canvas.Colours.Ifc, widthNames, widthAt, widthValues, widths, slopeNames, slopeAt, slopeSides, slopeValues, slopes, events, edges);

            // 7. A sketched line: an interpolated curve, fitted with lines, arcs and clothoids within 5 cm.
            var sketchY = slopeY + 280;
            var sketch = c.Native("Interpolate", 0, sketchY);
            Canvas.Set(sketch, "Vertices", new Point3d(0, -250, 0), new Point3d(120, -215, 0), new Point3d(260, -280, 0), new Point3d(400, -240, 0));
            var fitted = c.Ifc("Horizontal Layout from Curve", Canvas.RightOf(sketch, 80), sketchY);
            c.Wire(sketch, fitted, "Curve");
            Canvas.Set(fitted, "Tolerance", 0.05);
            var sketched = c.Ifc("Alignment", Canvas.RightOf(fitted, 80), sketchY);
            Canvas.Set(sketched, "Name", "Sketched path");
            c.Wire(fitted, sketched, "Horizontal", "Layout");
            var sketchedLine = c.Ifc("Deconstruct Alignment", Canvas.RightOf(sketched), sketchY);
            c.Wire(sketched, sketchedLine, "Alignment");
            c.Group("7. A sketched curve (Interpolate), fitted with lines, arcs and clothoids within 5 cm: Deviation tells how close", Canvas.Colours.Ifc, sketch, fitted, sketched, sketchedLine);

            var project = c.Ifc("Project", Canvas.RightOf(view3D, 80), heightY);
            Canvas.Set(project, "Name", "Alignment from vertices");
            c.Wire(road, project, "Alignments");
            c.Wire(sketched, project, "Alignments");
            WriteFile(c, Canvas.RightOf(project, 80), heightY, project, IfcName);

            // The first profile view is only the ground; the road's own one replaces it below.
            ((IGH_PreviewObject)groundView).Hidden = true;
        }

        /// <summary>Rolling ground over the road, 760 m by 500 m, with a mesh vertex every 10 m.</summary>
        private static Mesh Terrain()
        {
            const double x0 = -30, y0 = -120, step = 10;
            const int columns = 77, rows = 51;
            var mesh = new Mesh();
            for (int j = 0; j < rows; j++)
                for (int i = 0; i < columns; i++)
                {
                    double x = x0 + i * step, y = y0 + j * step;
                    mesh.Vertices.Add(x, y, 20 + 6 * Math.Sin(x / 90) + 4 * Math.Cos(y / 70) + 0.01 * x);
                }
            for (int j = 0; j + 1 < rows; j++)
                for (int i = 0; i + 1 < columns; i++)
                    mesh.Faces.AddFace(j * columns + i, j * columns + i + 1, (j + 1) * columns + i + 1, (j + 1) * columns + i);
            mesh.Normals.ComputeNormals();
            mesh.Compact();
            return mesh;
        }

        /// <summary>A named panel that gives one item per line.</summary>
        private static GH_Panel List(Canvas c, float x, float y, string name, string values)
        {
            var panel = c.Panel(x, y, 100, 30 + 20 * values.Split('\n').Length, values);
            panel.NickName = name;
            panel.Properties.Multiline = false;
            return panel;
        }
    }
}
