using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using Grasshopper.GUI.Canvas;
using Grasshopper.Kernel;
using Grasshopper.Kernel.Special;
using Rhino;
using Rhino.DocObjects;
using Rhino.Geometry;
using static SampleBuilder.HostCheck;

namespace SampleBuilder
{
    /// <summary>
    /// Builds the definitions of the Work with alignments guide, and writes them, the IFC file they make, canvas images of their parts and
    /// images of the views to the documentation site. Run with --guide-images and the path of a clone of the site.
    /// </summary>
    internal static class GuideImages
    {
        private const string Name = "getting-started-alignment";
        private const string IfcFile = "Getting started - alignment.ifc";
        private const string RoadIfcFile = "Getting started - road.ifc";
        private const float Zoom = 1.5f;

        public static int Run(string site)
        {
            if (!File.Exists(Path.Combine(site, "docusaurus.config.js")))
            {
                Console.Error.WriteLine("The --guide-images path must contain docusaurus.config.js.");
                return 2;
            }
            string images = Path.Combine(site, "static", "img", "getting-started"), files = Path.Combine(site, "static", "files");
            var work = Path.Combine(Path.GetTempPath(), "ifchopper-guide-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(work);
            try
            {
                var doc = Builder.RhinoDocument();
                Create(Path.Combine(work, Name + ".gh"), images, doc);
                Edit(Path.Combine(work, Name + "-edit.gh"), images);
                Road(Path.Combine(work, Name + "-road.gh"), images);
                foreach (var file in new[] { Name + ".gh", Name + "-edit.gh", Name + "-road.gh" }) File.Copy(Path.Combine(work, file), Path.Combine(files, file), true);
                File.Copy(Path.Combine(work, IfcFile), Path.Combine(files, Name + ".ifc"), true);
                File.Copy(Path.Combine(work, RoadIfcFile), Path.Combine(files, Name + "-road.ifc"), true);
                // The IFC text in the guide is taken from these.
                var text = Path.Combine(Path.GetTempPath(), "ifchopper-guide-text");
                Directory.CreateDirectory(text);
                foreach (var ifc in Directory.GetFiles(work, "*.ifc")) File.Copy(ifc, Path.Combine(text, Path.GetFileName(ifc)), true);
                Console.WriteLine($"Guide definitions, files and images written; the IFC files are also in {text}.");
                return 0;
            }
            finally { Directory.Delete(work, true); }
        }

        /// <summary>The definition that creates the track with a child alignment, places signals along it by station and draws it.</summary>
        private static void Create(string path, string images, RhinoDoc rhino)
        {
            var c = new Canvas(expandAdvancedInputs: false);
            // Column 1: layouts.
            var horizontal = Layout(c, 0, 0, "Horizontal Layout",
                ("Types", "LINE\nCLOTHOID\nCIRCULARARC\nCLOTHOID\nLINE"), ("Lengths", "100\n60\n150\n60\n100"),
                ("Start Radii", "0\n0\n500\n500\n0"), ("End Radii", "0\n500\n500\n0\n0"));
            var vertical = Layout(c, 0, 340, "Vertical Layout",
                ("Types", "CONSTANTGRADIENT\nPARABOLICARC\nCONSTANTGRADIENT"), ("Lengths", "200\n100\n170"),
                ("Start Gradients", "0.02\n0.02\n-0.02"), ("End Gradients", "0.02\n-0.02\n-0.02"));
            var cant = Layout(c, 0, 680, "Cant Layout",
                ("Types", "CONSTANTCANT\nLINEARTRANSITION\nCONSTANTCANT\nLINEARTRANSITION\nCONSTANTCANT"), ("Lengths", "100\n60\n150\n60\n100"),
                ("Start Cant Right", "0\n0\n0.1\n0.1\n0"), ("End Cant Right", "0\n0.1\n0.1\n0\n0"));
            var railHead = Text(c, 0, 990, "Rail Head Distance", "1.5", 170);
            c.Wire(railHead, cant, "Rail Head Distance");
            var layouts = c.Document.Objects.ToList();

            // Column 2: the track with stations, and the drainage channel with heights only.
            const float x2 = 760;
            var name = Text(c, x2, 0, "Name", "Track 1");
            var type = Text(c, x2, 70, "Type", "Railway");
            var start = Text(c, x2, 140, "Start Station", "1000");
            var names = Text(c, x2, 260, "Name", "km 1+100\nkm 1+200\nkm 1+300\nkm 1+400");
            var at = Text(c, x2, 400, "Distance", "100\n200\n300\n400");
            var values = Text(c, x2, 540, "Station", "1100\n1200\n1300\n1400");
            var stations = c.Ifc("Referent", x2 + 240, 400);
            c.Wire(names, stations, "Name");
            c.Wire(at, stations, "Distance");
            c.Wire(values, stations, "Station");
            var drainHeights = Layout(c, x2, 720, "Vertical Layout", ("Types", "CONSTANTGRADIENT"), ("Lengths", "470"), ("Start Gradients", "-0.005"));
            var drainStart = Text(c, x2 + 190, 860, "Start Height", "-1", 170);
            c.Wire(drainStart, drainHeights, "Start Height");
            var drainName = Text(c, x2 + 380, 1000, "Name", "Track 1 drainage");
            var drain = c.Ifc("Alignment", x2 + 620, 860);
            c.Wire(drainName, drain, "Name");
            c.Wire(drainHeights, drain, "Vertical");
            var track = c.Ifc("Alignment", x2 + 620, 0);
            c.Wire(name, track, "Name");
            c.Wire(type, track, "Type");
            c.Wire(horizontal, track, "Horizontal");
            c.Wire(vertical, track, "Vertical");
            c.Wire(cant, track, "Cant");
            c.Wire(start, track, "Start Station");
            c.Wire(stations, track, "Referents");
            c.Wire(drain, track, "Alignments");
            var line = c.Ifc("Deconstruct Alignment", Canvas.RightOf(track, 80), 0);
            c.Wire(track, line, "Alignment");
            var alignment = new IGH_DocumentObject[] { name, type, start, names, at, values, stations, drainStart, drainName, drain, track, line }
                .Concat(c.Document.Objects.Where(o => Math.Abs(o.Attributes.Bounds.Y - 720) < 1 || Math.Abs(o.Attributes.Bounds.Y - 920) < 1 || o == drainHeights)
                    .Where(o => o.Attributes.Bounds.X >= x2 - 1)).Distinct().ToList();

            // Column 3: signals by station, and the file.
            var x3 = Canvas.RightOf(line, 160);
            var signalStations = Text(c, x3, 0, "Station", "1050\n1235\n1420");
            var lateral = Text(c, x3, 140, "Lateral", "-3");
            var place = c.Ifc("Linear Placement", x3 + 240, 0);
            c.Wire(track, place, "Alignment");
            c.Wire(signalStations, place, "Station");
            c.Wire(lateral, place, "Lateral");
            Canvas.Output(place).DataMapping = GH_DataMapping.Graft;
            var x4 = Canvas.RightOf(place, 100);
            var mast = c.Native("Cylinder", x4 + 200, 0);
            c.Wire(place, mast, "Base");
            var radius = Text(c, x4, 160, "Radius", "0.1", 120);
            var height = Text(c, x4, 230, "Length", "5", 120);
            c.Wire(radius, mast, "Radius");
            c.Wire(height, mast, "Length");
            var signalClass = Text(c, x4, 330, "Class", "IfcSignal");
            var signalName = Text(c, x4, 400, "Name", "Signal");
            var signals = c.Ifc("Object", Canvas.RightOf(mast, 120), 0);
            c.Wire(signalClass, signals, "Class");
            c.Wire(signalName, signals, "Name");
            c.Wire(mast, signals, "Geometry");
            c.Wire(place, signals, "Placement");
            var siteName = Text(c, Canvas.RightOf(signals, 80), 160, "Name", "Site");
            var site = c.Ifc("Site", Canvas.RightOf(signals, 80) + 200, 0);
            c.Wire(siteName, site, "Name");
            c.Wire(signals, site, "Elements");
            Canvas.Input(site, "Elements").DataMapping = GH_DataMapping.Flatten;
            var project = c.Ifc("Project", Canvas.RightOf(site, 80), 0);
            c.Wire(site, project, "Sites");
            c.Wire(track, project, "Alignments");
            var model = c.Ifc("Model", Canvas.RightOf(project, 80), 0);
            c.Wire(project, model, "Project");
            var x5 = Canvas.RightOf(model, 80);
            var file = Text(c, x5, 100, "File name", IfcFile, 260);
            var folder = Text(c, x5, 170, "Directory", ".", 260);
            var schema = Text(c, x5, 240, "Schema", "IFC4X3", 260);
            var toggle = c.Toggle("Write", true, x5 + 60, 320);
            var write = c.Ifc("Write IFC", x5 + 340, 0);
            c.Wire(model, write, "Model");
            c.Wire(file, write, "Name");
            c.Wire(folder, write, "Directory");
            c.Wire(schema, write, "Schema");
            c.Wire(toggle, write, "Write");
            var placement = new IGH_DocumentObject[] { signalStations, lateral, place, mast, radius, height, signalClass, signalName, signals, siteName, site, project, model, file, folder, schema, toggle, write };

            // Below column 3: the views.
            const float vy = 520;
            var interval = Text(c, x3, vy, "Interval", "50");
            var plan = c.Ifc("Alignment Plan View", x3 + 240, vy);
            c.Wire(track, plan, "Alignment");
            c.Wire(interval, plan, "Interval");
            var profile = c.Ifc("Alignment Profile View", x3 + 240, Canvas.Below(plan, 40));
            c.Wire(track, profile, "Alignment");
            c.Wire(interval, profile, "Interval");
            var scale = Text(c, x3, profile.Attributes.Bounds.Y + 80, "Vertical Scale", "20");
            c.Wire(scale, profile, "Vertical Scale");
            var view3D = c.Ifc("Alignment 3D View", x3 + 240, Canvas.Below(profile, 40));
            c.Wire(track, view3D, "Alignment");
            c.Wire(interval, view3D, "Interval");
            // The 3D view stays at true scale: only the profile exaggerates heights.

            Solve(c, path);
            CheckLayout(c.Document);
            Capture(c.Document, layouts, Path.Combine(images, "alignment-1-layouts.png"));
            Capture(c.Document, alignment, Path.Combine(images, "alignment-2-alignment.png"));
            Capture(c.Document, placement, Path.Combine(images, "alignment-3-placement.png"));
            Capture(c.Document, new[] { interval, plan, profile, scale, view3D }, Path.Combine(images, "alignment-4-views.png"));
            Export(rhino, "plan", (GH_Component)plan);
            Export(rhino, "profile", (GH_Component)profile);
            Export(rhino, "3d", (GH_Component)view3D);
            Save(c, path);
        }

        /// <summary>The definition that reads the file of the first one and gives the track other heights.</summary>
        private static void Edit(string path, string images)
        {
            var c = new Canvas(expandAdvancedInputs: false);
            var file = Text(c, 0, 0, "Path", IfcFile, 260);
            var read = c.Ifc("Read IFC", 320, 0);
            c.Wire(file, read, "Path");
            var model = c.Ifc("Deconstruct Model", Canvas.RightOf(read, 60), 0);
            c.Wire(read, model, "Model");
            var project = c.Ifc("Deconstruct Project", Canvas.RightOf(model, 60), 0);
            c.Wire(model, project, "Project", "Project");
            var heights = Layout(c, Canvas.RightOf(project, 60) - 400, 340, "Vertical Layout",
                ("Types", "CONSTANTGRADIENT\nPARABOLICARC\nCONSTANTGRADIENT"), ("Lengths", "150\n200\n120"),
                ("Start Gradients", "0.015\n0.015\n-0.01"), ("End Gradients", "0.015\n-0.01\n-0.01"));
            var heightStart = Text(c, Canvas.RightOf(project, 60) - 400, 640, "Start Height", "1", 170);
            c.Wire(heightStart, heights, "Start Height");
            var modify = c.Ifc("Modify Alignment", Canvas.RightOf(heights, 100), 0);
            c.Wire(project, modify, "Alignment", "Alignments");
            c.Wire(heights, modify, "Vertical");
            var apply = c.Ifc("Apply Edits", Canvas.RightOf(modify, 80), 0);
            c.Wire(read, apply, "Model");
            c.Wire(modify, apply, "Edits");
            var x = Canvas.RightOf(apply, 80);
            var name = Text(c, x, 100, "File name", "Getting started - alignment edited.ifc", 300);
            var folder = Text(c, x, 170, "Directory", ".", 300);
            var toggle = c.Toggle("Write", true, x + 60, 250);
            var write = c.Ifc("Write IFC", x + 380, 0);
            c.Wire(apply, write, "Model");
            c.Wire(name, write, "Name");
            c.Wire(folder, write, "Directory");
            c.Wire(toggle, write, "Write");
            // The file of the first definition is next to this one.
            Solve(c, path);
            CheckLayout(c.Document);
            Capture(c.Document, c.Document.Objects.ToList(), Path.Combine(images, "alignment-5-edit.png"));
            Save(c, path);
        }

        /// <summary>
        /// The definition of a road: a sketched line fitted with a layout, heights to the end of it, width and superelevation events with the edges
        /// they give, a footpath at an offset, and a Road facility that references the alignment.
        /// </summary>
        private static void Road(string path, string images)
        {
            var c = new Canvas(expandAdvancedInputs: false);
            // Row 1: the sketched line, fitted, and heights from vertices that end at the end of the fitted plan.
            var sketch = c.Native("Interpolate", 0, 0);
            Canvas.Set(sketch, "Vertices", new Point3d(0, 0, 0), new Point3d(120, 35, 0), new Point3d(260, -30, 0), new Point3d(400, 10, 0));
            var tolerance = Text(c, 0, Canvas.Below(sketch, 40), "Tolerance", "0.05", 120);
            var fitted = c.Ifc("Horizontal Layout from Curve", Canvas.RightOf(sketch, 80), 0);
            c.Wire(sketch, fitted, "Curve");
            c.Wire(tolerance, fitted, "Tolerance");
            var plan = c.Ifc("Alignment", Canvas.RightOf(fitted, 80), 0);
            c.Wire(fitted, plan, "Horizontal", "Layout");
            var length = c.Ifc("Deconstruct Alignment", Canvas.RightOf(plan, 60), 0);
            c.Wire(plan, length, "Alignment");
            var xh = Canvas.RightOf(length, 80);
            var stations = Text(c, xh, 0, "Stations", "0\n200", 120);
            var end = c.Native("Merge", xh, Canvas.Below(stations, 30));
            c.Wire(stations, end, "Data 1");
            c.Wire(length, end, "Data 2", "Length");
            var heights = Text(c, xh + 160, 0, "Heights", "20\n24\n22", 120);
            var radii = Text(c, xh + 160, Canvas.Below(heights, 30), "Radii", "2000", 120);
            var vertical = c.Ifc("Vertical Layout from Vertices", xh + 320, 0);
            c.Wire(end, vertical, "Stations");
            c.Wire(heights, vertical, "Heights");
            c.Wire(radii, vertical, "Radii");
            var line = new IGH_DocumentObject[] { sketch, tolerance, fitted, plan, length, stations, end, heights, radii, vertical };

            // Row 2: widths and cross slopes as events, the edges they give, and a footpath at an offset.
            var ey = line.Max(o => o.Attributes.Bounds.Bottom) + 80;
            var widthNames = Text(c, 0, ey, "Name", "Width 1\nWidth 2\nWidth 3", 120);
            var widthAt = Text(c, 140, ey, "Distance", "0\n150\n300", 120);
            var widthValues = Text(c, 280, ey, "Width", "3.5\n4.5\n3.5", 120);
            var widths = c.Ifc("Width Event", 440, ey);
            c.Wire(widthNames, widths, "Name");
            c.Wire(widthAt, widths, "Distance");
            c.Wire(widthValues, widths, "Width");
            var sy = Math.Max(Canvas.Below(widthNames, 40), Canvas.Below(widths, 40));
            var slopeNames = Text(c, 0, sy, "Name", "Crown\nCurve left\nCurve right", 120);
            var slopeAt = Text(c, 140, sy, "Distance", "0\n120\n120", 120);
            var slopeSides = Text(c, 280, sy, "Side", "BOTH\nLEFT\nRIGHT", 120);
            var slopeValues = Text(c, 420, sy, "Superelevation", "-0.025\n0.03\n-0.03", 120);
            var slopes = c.Ifc("Superelevation Event", 580, sy);
            c.Wire(slopeNames, slopes, "Name");
            c.Wire(slopeAt, slopes, "Distance");
            c.Wire(slopeSides, slopes, "Side");
            c.Wire(slopeValues, slopes, "Superelevation");
            var events = c.Native("Merge", Canvas.RightOf(slopes, 60), ey);
            c.Wire(widths, events, "Data 1");
            c.Wire(slopes, events, "Data 2");
            var edges = c.Ifc("Road Edges", Canvas.RightOf(events, 60), ey);
            c.Wire(events, edges, "Referents");
            var xo = Canvas.RightOf(edges, 80);
            var pathName = Text(c, xo, ey, "Name", "Footpath", 160);
            var pathLateral = Text(c, xo, Canvas.Below(pathName, 20), "Lateral", "7", 160);
            var pathVertical = Text(c, xo, Canvas.Below(pathLateral, 20), "Vertical", "0.15", 160);
            var footpath = c.Ifc("Offset Alignment", xo + 200, ey);
            c.Wire(pathName, footpath, "Name");
            c.Wire(pathLateral, footpath, "Lateral");
            c.Wire(pathVertical, footpath, "Vertical");
            // A footpath 15 cm above the road: straight up, whatever the gradient.
            Canvas.Set(footpath, "Perpendicular", false);
            var sides = new IGH_DocumentObject[] { widthNames, widthAt, widthValues, widths, slopeNames, slopeAt, slopeSides, slopeValues, slopes, events, edges,
                pathName, pathLateral, pathVertical, footpath };

            // Row 3: the road alignment, the Road facility that references it, and the file.
            var ry = sides.Max(o => o.Attributes.Bounds.Bottom) + 80;
            var roadName = Text(c, 0, ry, "Name", "Road", 120);
            var roadType = Text(c, 0, Canvas.Below(roadName, 20), "Type", "Road", 120);
            var road = c.Ifc("Alignment", 200, ry);
            c.Wire(roadName, road, "Name");
            c.Wire(roadType, road, "Type");
            c.Wire(fitted, road, "Horizontal", "Layout");
            c.Wire(vertical, road, "Vertical", "Layout");
            c.Wire(events, road, "Referents");
            c.Wire(edges, road, "Alignments", "Left");
            c.Wire(edges, road, "Alignments", "Right");
            c.Wire(footpath, road, "Alignments");
            var facilityName = Text(c, Canvas.RightOf(road, 80), Canvas.Below(roadType, 20), "Name", "Road", 120);
            var facility = c.Ifc("Road", Canvas.RightOf(facilityName, 60), ry);
            Canvas.ShowAdvanced(facility);
            foreach (var param in ((GH_Component)facility).Params.Input.Concat(((GH_Component)facility).Params.Output)) param.NickName = param.Name;
            c.Wire(facilityName, facility, "Name");
            c.Wire(road, facility, "Alignments");
            var site = c.Ifc("Site", Canvas.RightOf(facility, 80), ry);
            c.Wire(facility, site, "Facilities");
            var project = c.Ifc("Project", Canvas.RightOf(site, 80), ry);
            c.Wire(site, project, "Sites");
            c.Wire(road, project, "Alignments");
            var model = c.Ifc("Model", Canvas.RightOf(project, 80), ry);
            c.Wire(project, model, "Project");
            var xw = Canvas.RightOf(model, 80);
            var file = Text(c, xw, ry + 100, "File name", RoadIfcFile, 260);
            var folder = Text(c, xw, ry + 170, "Directory", ".", 260);
            var schema = Text(c, xw, ry + 240, "Schema", "IFC4X3", 260);
            var toggle = c.Toggle("Write", true, xw + 60, ry + 320);
            var write = c.Ifc("Write IFC", xw + 340, ry);
            c.Wire(model, write, "Model");
            c.Wire(file, write, "Name");
            c.Wire(folder, write, "Directory");
            c.Wire(schema, write, "Schema");
            c.Wire(toggle, write, "Write");
            var facilities = new IGH_DocumentObject[] { roadName, roadType, road, facilityName, facility, site, project, model, file, folder, schema, toggle, write };

            Solve(c, path);
            CheckLayout(c.Document);
            Capture(c.Document, line, Path.Combine(images, "alignment-6-fit.png"));
            Capture(c.Document, sides, Path.Combine(images, "alignment-7-events.png"));
            Capture(c.Document, facilities, Path.Combine(images, "alignment-8-facility.png"));
            Save(c, path);
        }

        private static void Solve(Canvas c, string path)
        {
            c.Document.FilePath = path;
            c.Document.Enabled = true;
            c.Document.NewSolution(true, GH_SolutionMode.Silent);
            foreach (var obj in c.Document.ActiveObjects())
                foreach (var level in new[] { GH_RuntimeMessageLevel.Error, GH_RuntimeMessageLevel.Warning })
                    foreach (var message in obj.RuntimeMessages(level))
                        Require(false, $"{Path.GetFileName(path)}: {level} {obj.Name}: {message}");
        }

        private static void CheckLayout(GH_Document document)
        {
            var placed = document.Objects.Where(o => !(o is GH_Group)).ToList();
            foreach (var obj in placed) obj.Attributes.PerformLayout();
            for (int i = 0; i < placed.Count; i++)
                for (int j = i + 1; j < placed.Count; j++)
                {
                    var a = placed[i].Attributes.Bounds;
                    a.Inflate(-1, -1);
                    Require(!a.IntersectsWith(placed[j].Attributes.Bounds), $"{placed[i].NickName} {placed[i].Attributes.Bounds} overlaps {placed[j].NickName} {placed[j].Attributes.Bounds}.");
                }
        }

        private static void Save(Canvas c, string path)
        {
            Require(new GH_DocumentIO(c.Document).SaveQuiet(path), $"Could not save '{path}'.");
            c.Document.Enabled = false;
        }

        /// <summary>A layout with a named panel for each list, in two columns on its left.</summary>
        private static IGH_DocumentObject Layout(Canvas c, float x, float y, string component, params (string Input, string Values)[] lists)
        {
            var layout = c.Ifc(component, x + 420, y);
            for (int i = 0; i < lists.Length; i++)
            {
                var panel = Text(c, x + i % 2 * 190, y + i / 2 * 150, lists[i].Input, lists[i].Values, 170);
                c.Wire(panel, layout, lists[i].Input);
            }
            return layout;
        }

        /// <summary>A panel with a title, one item per line.</summary>
        private static GH_Panel Text(Canvas c, float x, float y, string title, string text, float width = 200)
        {
            var lines = text.Split('\n').Length;
            var panel = c.Panel(x, y, width, 26 + 20 * lines, text);
            panel.NickName = title;
            panel.Properties.Multiline = false;
            panel.Properties.DrawIndices = lines > 1;
            panel.Properties.DrawPaths = false;
            return panel;
        }

        /// <summary>A canvas image of some objects, with a white background like an image exported from the Grasshopper window.</summary>
        private static void Capture(GH_Document document, IEnumerable<IGH_DocumentObject> objects, string path)
        {
            var bounds = objects.Select(o => o.Attributes.Bounds).Aggregate(RectangleF.Union);
            bounds.Inflate(30, 30);
            var size = new Size((int)(bounds.Width * Zoom), (int)(bounds.Height * Zoom));
            using (var canvas = new GH_Canvas { Size = size, Document = document })
            {
                canvas.CreateControl();
                var viewport = canvas.Viewport;
                viewport.Width = size.Width;
                viewport.Height = size.Height;
                viewport.Zoom = Zoom;
                // Tx and Ty are whole pixels: find how they move a point, then put the corner of the region at the corner of the image.
                viewport.Tx = 0;
                viewport.Ty = 0;
                viewport.ComputeProjection();
                var origin = viewport.ProjectPoint(bounds.Location);
                viewport.Tx = 1;
                viewport.Ty = 1;
                viewport.ComputeProjection();
                var moved = viewport.ProjectPoint(bounds.Location);
                viewport.Tx = (int)Math.Round(-origin.X / (moved.X - origin.X));
                viewport.Ty = (int)Math.Round(-origin.Y / (moved.Y - origin.Y));
                viewport.ComputeProjection();
                var corner = viewport.ProjectPoint(bounds.Location);
                Require(Math.Abs(corner.X) < 2 && Math.Abs(corner.Y) < 2, $"The region starts at {corner} in the image.");
                using (var image = (Bitmap)canvas.GenerateHiResImageTile(viewport, Color.White))
                    image.Save(path, System.Drawing.Imaging.ImageFormat.Png);
                canvas.Document = null;
            }
            Console.WriteLine($"Wrote {path}");
        }

        /// <summary>
        /// Writes the preview of a view component to a .3dm file in <see cref="ViewFolder"/>. Headless Rhino has no display to capture, so the
        /// images of the guide are taken from these files in a Rhino 9 viewport; see docs/RELEASING.md. Baking would lose what makes the preview
        /// (thickness, dashes, arrows, transparency, text facing the screen), so each part is written with its display settings in user strings
        /// under the key "ifchopper", and the viewport draws them as the component does.
        /// </summary>
        /// <remarks>Reads the private parts of the drawings by reflection: this is a tool of the repository, not a contract of the plugin.</remarks>
        private static void Export(RhinoDoc doc, string name, GH_Component view)
        {
            const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
            object Field(object target, string field)
            {
                for (var type = target.GetType(); type != null; type = type.BaseType)
                {
                    var info = type.GetField(field, Private);
                    if (info != null) return info.GetValue(target);
                }
                throw new InvalidOperationException($"{target.GetType().Name} has no field {field}.");
            }
            T Value<T>(object part, string field) => (T)part.GetType().GetField(field).GetValue(part);
            ObjectAttributes Part(object part, string kind)
            {
                var attributes = new ObjectAttributes { ColorSource = ObjectColorSource.ColorFromObject, ObjectColor = Value<Color>(part, "Colour") };
                attributes.SetUserString("ifchopper", kind);
                return attributes;
            }

            foreach (var obj in doc.Objects.ToList()) doc.Objects.Delete(obj, true);
            var count = 0;
            foreach (var drawing in (System.Collections.IEnumerable)Field(view, "_drawings"))
            {
                foreach (var stroke in (System.Collections.IEnumerable)Field(drawing, "_strokes"))
                {
                    var a = Part(stroke, "stroke");
                    a.SetUserString("thickness", Value<int>(stroke, "Thickness").ToString(CultureInfo.InvariantCulture));
                    a.SetUserString("dashed", Value<bool>(stroke, "Dashed").ToString());
                    a.SetUserString("primary", Value<bool>(stroke, "Primary").ToString());
                    a.SetUserString("arrow", Value<bool>(stroke, "Arrow").ToString());
                    doc.Objects.AddCurve(Value<Curve>(stroke, "Curve").DuplicateCurve(), a);
                    count++;
                }
                foreach (var label in (System.Collections.IEnumerable)Field(drawing, "_labels"))
                {
                    var a = Part(label, "label");
                    var plane = Value<Plane>(label, "Plane");
                    a.SetUserString("text", Value<string>(label, "Text"));
                    a.SetUserString("height", Value<double>(label, "Height").ToString("R", CultureInfo.InvariantCulture));
                    a.SetUserString("horizontal", Value<Rhino.DocObjects.TextHorizontalAlignment>(label, "Horizontal").ToString());
                    a.SetUserString("vertical", Value<Rhino.DocObjects.TextVerticalAlignment>(label, "Vertical").ToString());
                    a.SetUserString("xaxis", Text(plane.XAxis));
                    a.SetUserString("yaxis", Text(plane.YAxis));
                    doc.Objects.AddPoint(plane.Origin, a);
                    count++;
                }
                foreach (var tag in (System.Collections.IEnumerable)Field(drawing, "_tags"))
                {
                    var a = Part(tag, "tag");
                    a.SetUserString("text", Value<string>(tag, "Text"));
                    doc.Objects.AddPoint(Value<Point3d>(tag, "Point"), a);
                    count++;
                }
                foreach (var marker in (System.Collections.IEnumerable)Field(drawing, "_markers"))
                {
                    doc.Objects.AddPoint(Value<Point3d>(marker, "Point"), Part(marker, "marker"));
                    count++;
                }
                foreach (var fill in (System.Collections.IEnumerable)Field(drawing, "_fills"))
                {
                    var a = Part(fill, "fill");
                    a.SetUserString("transparency", Value<Rhino.Display.DisplayMaterial>(fill, "Material").Transparency.ToString("R", CultureInfo.InvariantCulture));
                    doc.Objects.AddMesh(Value<Mesh>(fill, "Mesh").DuplicateMesh(), a);
                    count++;
                }
            }
            Require(count > 0, $"Nothing to export from {view.Name}.");
            Directory.CreateDirectory(ViewFolder);
            var path = Path.Combine(ViewFolder, name + ".3dm");
            // The document holds only what was just added.
            Require(doc.Write3dmFile(path, new Rhino.FileIO.FileWriteOptions { SuppressDialogBoxes = true }), $"Could not write {path}.");
            foreach (var obj in doc.Objects.ToList()) doc.Objects.Delete(obj, true);
            Console.WriteLine($"Wrote {path} ({count} parts)");
        }

        private static string Text(Vector3d v) => string.Join(",", new[] { v.X, v.Y, v.Z }.Select(d => d.ToString("R", CultureInfo.InvariantCulture)));

        private static string ViewFolder => Path.Combine(Path.GetTempPath(), "ifchopper-guide-views");
    }
}
