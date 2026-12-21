using System;
using System.Linq;
using Grasshopper.Kernel;
using Grasshopper.Kernel.Special;
using Rhino.Geometry;

namespace SampleBuilder.Samples
{
    /// <summary>A railway alignment from lists with sleepers and signals along it, and a road alignment from Rhino curves.</summary>
    internal sealed class S18Alignment : Sample
    {
        public override int Number => 18;
        public override string Title => "Alignment";
        public override string Summary =>
            "Two alignments written to IFC4X3. The track comes from lists of segments with transition curves and cant; the sleepers are placed by distance along it, the signals by station. A drainage channel shares its plan with heights of its own.\n" +
            "The road comes from two filleted polylines: one in plan, one with the height by distance. Radii are positive when turning left; gradients are ratios (0.01 = 1 %).";

        private const float LayoutX = 320;

        protected override void BuildBody(Canvas c)
        {
            // Track: one list item per segment. The lengths of the three layouts have the same sum, 470 m.
            var horizontal = Layout(c, "Horizontal Layout", Top, "1. Plan: straight, transition, curve to the left (500 m), transition, straight",
                ("Types", "LINE\nCLOTHOID\nCIRCULARARC\nCLOTHOID\nLINE"), ("Lengths", "100\n60\n150\n60\n100"),
                ("Start Radii", "0\n0\n500\n500\n0"), ("End Radii", "0\n500\n500\n0\n0"));
            var vertical = Layout(c, "Vertical Layout", Top + 480, "2. Heights: 1 % up, rounded crest, 1 % down",
                ("Types", "CONSTANTGRADIENT\nPARABOLICARC\nCONSTANTGRADIENT"), ("Lengths", "200\n100\n170"),
                ("Start Gradients", "0.01\n0.01\n-0.01"), ("End Gradients", "0.01\n-0.01\n-0.01"));
            var cant = Layout(c, "Cant Layout", Top + 900, "3. Cant: the outer (right) rail is raised 100 mm in the curve",
                ("Types", "CONSTANTCANT\nLINEARTRANSITION\nCONSTANTCANT\nLINEARTRANSITION\nCONSTANTCANT"), ("Lengths", "100\n60\n150\n60\n100"),
                ("End Cant Right", "0\n0.1\n0.1\n0\n0"));
            Canvas.Set(cant, "Rail Head Distance", 1.5);

            var track = c.Ifc("Alignment", 1080, Top);
            Canvas.Set(track, "Name", "Track 1");
            Canvas.Set(track, "Type", "Railway");
            Canvas.Set(track, "Start Station", 1000.0);
            c.Wire(horizontal, track, "Horizontal");
            c.Wire(vertical, track, "Vertical");
            c.Wire(cant, track, "Cant");
            // Stations every 100 m: one Referent component with lists.
            const float stationY = Top + 480;
            GH_Panel names = List(c, 600, stationY, "km 1+100\nkm 1+200\nkm 1+300\nkm 1+400"), at = List(c, 720, stationY, "100\n200\n300\n400"),
                values = List(c, 720, stationY + 190, "1100\n1200\n1300\n1400");
            var stations = c.Ifc("Referent", 880, stationY);
            c.Wire(names, stations, "Name");
            c.Wire(at, stations, "Distance");
            c.Wire(values, stations, "Station");
            c.Wire(stations, track, "Referents");
            c.Group("Stations every 100 m, written with the track", Canvas.Colours.Ifc, names, at, values, stations);
            var line = c.Ifc("Deconstruct Alignment", Canvas.RightOf(track), Top);
            c.Wire(track, line, "Alignment");
            c.Group("4. Track alignment, starting at station 1000; Curve shows the line", Canvas.Colours.Ifc, track, line);

            // Drainage channel: a child alignment, without a horizontal layout of its own. It falls 0.5 % from 1 m below the track.
            var drainHeights = Layout(c, "Vertical Layout", Top + 2100, "11. Drainage channel heights: 0.5 % down along the whole track",
                ("Types", "CONSTANTGRADIENT"), ("Lengths", "470"), ("Start Gradients", "-0.005"));
            Canvas.Set(drainHeights, "Start Height", -1.0);
            var drain = c.Ifc("Alignment", Canvas.RightOf(drainHeights, 80), Top + 2100);
            Canvas.Set(drain, "Name", "Track 1 drainage");
            c.Wire(drainHeights, drain, "Vertical");
            c.Wire(drain, track, "Alignments");
            c.Group("12. Child alignment: connected to Alignments of the track, it uses the plan of the track", Canvas.Colours.Ifc, drain);

            // Cable trough: an offset alignment, 2.5 m to the left of the track and 0.3 m below it, all along.
            var trough = c.Ifc("Offset Alignment", Canvas.RightOf(drain, 80), Top + 2100);
            Canvas.Set(trough, "Name", "Track 1 cable trough");
            Canvas.Set(trough, "Lateral", 2.5);
            Canvas.Set(trough, "Vertical", -0.3);
            c.Wire(trough, track, "Alignments");
            c.Group("13. Offset alignment: 2.5 m left of the track and 0.3 m below it, written as an offset curve on its line", Canvas.Colours.Ifc, trough);

            // Views of the track: plan, long section beside it with heights ten times larger, and 3D.
            const float viewY = Top + 900;
            var planView = c.Ifc("Alignment Plan View", 600, viewY);
            c.Wire(track, planView, "Alignment");
            var profileView = c.Ifc("Alignment Profile View", Canvas.RightOf(planView), viewY);
            c.Wire(track, profileView, "Alignment");
            Canvas.Set(profileView, "Plane", new Plane(new Point3d(0, -350, 0), Vector3d.XAxis, Vector3d.YAxis));
            Canvas.Set(profileView, "Vertical Scale", 10.0);
            var view3D = c.Ifc("Alignment 3D View", Canvas.RightOf(profileView), viewY);
            c.Wire(track, view3D, "Alignment");
            c.Group("Views of the track: plan with stations, long section below the road (heights x10), 3D with the profile surface",
                Canvas.Colours.Output, planView, profileView, view3D);

            // Sleepers: a placement for each distance, tilted with the cant. Grafted, so that each sleeper is an object of its own.
            float x = Canvas.RightOf(line, 100), y = Top;
            var count = c.Slider("Intervals", 1, 200, 94, x, y, 0);
            var domain = c.Native("Construct Domain", x, Canvas.Below(count));
            Canvas.Set(domain, "Domain start", 0.0);
            c.Wire(line, domain, "Domain end", "Length");
            var range = c.Native("Range", Canvas.RightOf(count), y);
            c.Wire(domain, range, "Domain");
            c.Wire(count, range, "Steps");
            var sleeperPlacement = c.Ifc("Linear Placement", Canvas.RightOf(range), y);
            c.Wire(track, sleeperPlacement, "Alignment");
            c.Wire(range, sleeperPlacement, "Distance");
            Canvas.Set(sleeperPlacement, "Vertical", -0.3);
            Canvas.Set(sleeperPlacement, "Follow Cant", true);
            Canvas.Output(sleeperPlacement).DataMapping = GH_DataMapping.Graft;
            var sleeperBox = c.Native("Center Box", Canvas.RightOf(sleeperPlacement), y);
            c.Wire(sleeperPlacement, sleeperBox, "Base");
            Canvas.Set(sleeperBox, "X", 0.13);
            Canvas.Set(sleeperBox, "Y", 1.3);
            Canvas.Set(sleeperBox, "Z", 0.1);
            var sleepers = Object(c, Canvas.RightOf(sleeperBox), y, sleeperBox, "IfcTrackElement", "Sleeper", "SLEEPER");
            c.Wire(sleeperPlacement, sleepers, "Placement");
            c.Group("5. Sleepers every 5 m, tilted with the cant (placements grafted: one object each)", Canvas.Colours.Geometry,
                count, domain, range, sleeperPlacement, sleeperBox, sleepers);

            // Signals: upright, 3 m to the right of the track.
            y = Canvas.Below(sleepers, 80);
            var stationValues = List(c, range.Attributes.Bounds.X, y, "1050\n1235\n1420");
            var signalPlacement = c.Ifc("Linear Placement", sleeperPlacement.Attributes.Bounds.X, y);
            c.Wire(track, signalPlacement, "Alignment");
            c.Wire(stationValues, signalPlacement, "Station");
            Canvas.Set(signalPlacement, "Lateral", -3.0);
            Canvas.Output(signalPlacement).DataMapping = GH_DataMapping.Graft;
            var mast = c.Native("Cylinder", sleeperBox.Attributes.Bounds.X, y);
            c.Wire(signalPlacement, mast, "Base");
            Canvas.Set(mast, "Radius", 0.1);
            Canvas.Set(mast, "Length", 5.0);
            var signals = Object(c, sleepers.Attributes.Bounds.X, y, mast, "IfcSignal", "Signal");
            c.Wire(signalPlacement, signals, "Placement");
            c.Group("6. Signals at three stations, 3 m to the right and upright", Canvas.Colours.Geometry, stationValues, signalPlacement, mast, signals);

            // Road: Horizontal Layout and Vertical Layout from curves.
            y = Top + 1300;
            var plan = Filleted(c, y, 50, new Point3d(0, -60, 0), new Point3d(200, -60, 0), new Point3d(200, -200, 0));
            var roadPlan = c.Ifc("Horizontal Layout", 680, y);
            c.Wire(plan.Curve, roadPlan, "Curve");
            c.Group("7. Road in plan: a polyline with a 50 m fillet, so lines and an arc", Canvas.Colours.Geometry, plan.Points, plan.Curve, roadPlan);
            // The profile is as long as the plan: 340 m, with a quarter circle instead of the corner.
            var length = 340 - 2 * 50 + Math.PI / 2 * 50;
            var profileY = Canvas.Below(roadPlan, 80);
            var profile = Filleted(c, profileY, 2000, new Point3d(0, 0, 0), new Point3d(150, 3, 0), new Point3d(length, 3 - 0.02 * (length - 150), 0));
            var roadProfile = c.Ifc("Vertical Layout", 680, profileY);
            c.Wire(profile.Curve, roadProfile, "Curve");
            c.Group("8. Road profile in the XY plane: X is the distance along, Y the height", Canvas.Colours.Geometry, profile.Points, profile.Curve, roadProfile);
            var road = c.Ifc("Alignment", Canvas.RightOf(roadPlan, 80), y);
            Canvas.Set(road, "Name", "Access road");
            Canvas.Set(road, "Type", "Road");
            c.Wire(roadPlan, road, "Horizontal");
            c.Wire(roadProfile, road, "Vertical");
            var roadLine = c.Ifc("Deconstruct Alignment", Canvas.RightOf(road), y);
            c.Wire(road, roadLine, "Alignment");
            c.Group("9. Road alignment", Canvas.Colours.Ifc, road, roadLine);

            x = Canvas.RightOf(sleepers, 100);
            var railway = c.Ifc("Railway", x, Top);
            Canvas.Set(railway, "Name", "Railway");
            c.Wire(sleepers, railway, "Elements");
            c.Wire(signals, railway, "Elements");
            // Back to one list, so that there is one railway.
            Canvas.Input(railway, "Elements").DataMapping = GH_DataMapping.Flatten;
            var site = c.Ifc("Site", Canvas.RightOf(railway), Top);
            c.Wire(railway, site, "Facilities");
            var project = c.Ifc("Project", Canvas.RightOf(site), Top);
            Canvas.Set(project, "Name", "Alignment");
            c.Wire(site, project, "Sites");
            c.Wire(track, project, "Alignments");
            c.Wire(road, project, "Alignments");
            // The railway only references its track: the alignment itself belongs to the project.
            c.Wire(track, railway, "Alignments");
            c.Group("10. Objects go to the railway (flattened), alignments to the project; the railway references its track", Canvas.Colours.Ifc, railway, site, project);
            WriteFile(c, Canvas.RightOf(project, 80), Top, project, IfcName);

            // Construction curves and the profile, which is not where the road is.
            foreach (var hidden in new[] { plan.Points, plan.Curve, profile.Points, profile.Curve, sleeperBox, mast }) ((IGH_PreviewObject)hidden).Hidden = true;
        }

        /// <summary>A layout with a panel for each list input, stacked on its left.</summary>
        private static IGH_DocumentObject Layout(Canvas c, string component, float y, string title, params (string Input, string Values)[] lists)
        {
            var layout = c.Ifc(component, LayoutX, y);
            var panels = lists.Select((list, i) =>
            {
                // Two columns: types and lengths, then the values.
                var panel = List(c, i % 2 * 150, y + i / 2 * 190, list.Values, 130);
                panel.NickName = list.Input;
                c.Wire(panel, layout, list.Input);
                return panel;
            }).ToArray();
            c.Group(title, Canvas.Colours.Ifc, panels.Append(layout).ToArray());
            return layout;
        }

        /// <summary>A panel that gives one item per line.</summary>
        private static GH_Panel List(Canvas c, float x, float y, string values, float width = 100)
        {
            var panel = c.Panel(x, y, width, 160, values);
            panel.Properties.Multiline = false;
            return panel;
        }

        /// <summary>A polyline with rounded corners.</summary>
        private static (IGH_DocumentObject Points, IGH_DocumentObject Curve) Filleted(Canvas c, float y, double radius, params Point3d[] points)
        {
            var polyline = c.Native("PolyLine", 0, y);
            Canvas.Set(polyline, "Vertices", points.Cast<object>().ToArray());
            var fillet = c.Native("Fillet", LayoutX, y);
            c.Wire(polyline, fillet, "Curve");
            Canvas.Set(fillet, "Radius", radius);
            return (polyline, fillet);
        }
    }
}
