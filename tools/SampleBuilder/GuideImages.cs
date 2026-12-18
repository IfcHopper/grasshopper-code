using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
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
                foreach (var file in new[] { Name + ".gh", Name + "-edit.gh" }) File.Copy(Path.Combine(work, file), Path.Combine(files, file), true);
                File.Copy(Path.Combine(work, IfcFile), Path.Combine(files, Name + ".ifc"), true);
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
            c.Wire(scale, view3D, "Vertical Scale");

            Solve(c, path);
            CheckLayout(c.Document);
            Capture(c.Document, layouts, Path.Combine(images, "alignment-1-layouts.png"));
            Capture(c.Document, alignment, Path.Combine(images, "alignment-2-alignment.png"));
            Capture(c.Document, placement, Path.Combine(images, "alignment-3-placement.png"));
            Capture(c.Document, new[] { interval, plan, profile, scale, view3D }, Path.Combine(images, "alignment-4-views.png"));
            var top = new Vector3d(0, 0, -1);
            Render(rhino, Path.Combine(images, "alignment-4-plan.png"), top, new Size(1600, 1000), (GH_Component)plan);
            Render(rhino, Path.Combine(images, "alignment-4-profile.png"), top, new Size(1600, 600), (GH_Component)profile);
            Render(rhino, Path.Combine(images, "alignment-4-3d.png"), new Vector3d(-0.4, 1, -0.6), new Size(1600, 900), (GH_Component)view3D);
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
        /// Bakes components and draws what they baked as the Rhino viewport shows it. A host without a window has no display pipeline to
        /// capture, so curves, text, points and meshes are drawn here in parallel projection; drawings of the views are transparent.
        /// </summary>
        private static void Render(RhinoDoc doc, string path, Vector3d direction, Size size, params GH_Component[] components)
        {
            foreach (var obj in doc.Objects.ToList()) doc.Objects.Delete(obj, true);
            var parts = new List<(RhinoObject Object, bool Drawing)>();
            foreach (var component in components)
            {
                var ids = new List<Guid>();
                var drawing = component is IGH_BakeAwareObject aware && aware.IsBakeCapable;
                if (drawing) ((IGH_BakeAwareObject)component).BakeGeometry(doc, new ObjectAttributes(), ids);
                else foreach (var param in component.Params.Output.OfType<IGH_BakeAwareObject>().Where(p => p.IsBakeCapable).Take(1)) param.BakeGeometry(doc, new ObjectAttributes(), ids);
                Require(ids.Count > 0, $"Nothing to bake from {component.Name}.");
                parts.AddRange(ids.Select(id => (doc.Objects.FindId(id), drawing)));
            }
            new Projection(direction, size).Draw(parts, path);
            foreach (var obj in doc.Objects.ToList()) doc.Objects.Delete(obj, true);
            Console.WriteLine($"Wrote {path}");
        }

        /// <summary>A parallel projection of baked objects to an image that they fill.</summary>
        private sealed class Projection
        {
            private readonly Vector3d _right, _up, _forward;
            private readonly Size _size;
            private double _scale;
            private PointF _offset;

            public Projection(Vector3d direction, Size size)
            {
                direction.Unitize();
                _forward = direction;
                _right = Math.Abs(direction.Z) > 0.999 ? Vector3d.XAxis : Vector3d.CrossProduct(direction, Vector3d.ZAxis);
                _right.Unitize();
                _up = Vector3d.CrossProduct(_right, _forward);
                _size = size;
            }

            private PointF Raw(Point3d p) => new PointF((float)(new Vector3d(p) * _right), (float)-(new Vector3d(p) * _up));

            private PointF Map(Point3d p)
            {
                var raw = Raw(p);
                return new PointF((float)(raw.X * _scale) + _offset.X, (float)(raw.Y * _scale) + _offset.Y);
            }

            private double Depth(Point3d p) => new Vector3d(p) * _forward;

            public void Draw(List<(RhinoObject Object, bool Drawing)> parts, string path)
            {
                // Fit the geometry and the text.
                var points = parts.SelectMany(p => Samples(p.Object.Geometry)).Select(Raw).ToList();
                float minX = points.Min(p => p.X), maxX = points.Max(p => p.X), minY = points.Min(p => p.Y), maxY = points.Max(p => p.Y);
                const float margin = 70;
                _scale = Math.Min((_size.Width - 2 * margin) / (maxX - minX), (_size.Height - 2 * margin) / (maxY - minY));
                _offset = new PointF((float)(_size.Width / 2 - (minX + maxX) / 2 * _scale), (float)(_size.Height / 2 - (minY + maxY) / 2 * _scale));

                using (var bitmap = new Bitmap(_size.Width, _size.Height))
                using (var g = Graphics.FromImage(bitmap))
                {
                    g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                    g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                    g.Clear(Color.White);
                    // Faces from back to front, shaded by their angle to the view; then lines, points and text on top.
                    var faces = new List<(double Depth, PointF[] Corners, Color Colour)>();
                    foreach (var (obj, drawing) in parts)
                        foreach (var mesh in Meshes(obj.Geometry))
                        {
                            mesh.FaceNormals.ComputeFaceNormals();
                            var colour = Colour(obj);
                            for (int i = 0; i < mesh.Faces.Count; i++)
                            {
                                var face = mesh.Faces[i];
                                var corners = (face.IsQuad ? new[] { face.A, face.B, face.C, face.D } : new[] { face.A, face.B, face.C }).Select(v => (Point3d)mesh.Vertices[v]).ToArray();
                                var light = 0.6 + 0.4 * Math.Abs(new Vector3d(mesh.FaceNormals[i]) * _forward);
                                faces.Add((corners.Average(Depth), corners.Select(Map).ToArray(),
                                    Color.FromArgb(drawing ? 130 : 255, (int)(colour.R * light), (int)(colour.G * light), (int)(colour.B * light))));
                            }
                        }
                    foreach (var face in faces.OrderByDescending(f => f.Depth))
                        using (var brush = new SolidBrush(face.Colour)) g.FillPolygon(brush, face.Corners);
                    foreach (var (obj, _) in parts)
                    {
                        var colour = Colour(obj);
                        if (obj.Geometry is Curve curve)
                            using (var pen = new Pen(colour, 2f))
                            {
                                if (obj.Attributes.ObjectDecoration == ObjectDecoration.EndArrowhead) pen.CustomEndCap = new System.Drawing.Drawing2D.AdjustableArrowCap(4, 6);
                                var line = Polyline(curve);
                                if (line.Length > 1) g.DrawLines(pen, line);
                            }
                        else if (obj.Geometry is Rhino.Geometry.Point point)
                        {
                            var at = Map(point.Location);
                            using (var brush = new SolidBrush(colour)) g.FillEllipse(brush, at.X - 5, at.Y - 5, 10, 10);
                        }
                    }
                    foreach (var (obj, _) in parts)
                    {
                        if (obj.Geometry is TextEntity text) Text(g, text, Colour(obj));
                        else if (obj.Geometry is TextDot dot) Dot(g, dot, Colour(obj));
                    }
                    bitmap.Save(path, System.Drawing.Imaging.ImageFormat.Png);
                }
            }

            private PointF[] Polyline(Curve curve)
            {
                if (curve.TryGetPolyline(out var polyline)) return polyline.Select(Map).ToArray();
                const int steps = 200;
                return Enumerable.Range(0, steps + 1).Select(i => Map(curve.PointAt(curve.Domain.ParameterAt(i / (double)steps)))).ToArray();
            }

            private void Text(Graphics g, TextEntity text, Color colour)
            {
                var plane = text.Plane;
                PointF origin = Map(plane.Origin), along = Map(plane.Origin + plane.XAxis), up = Map(plane.Origin + plane.YAxis);
                var height = (float)(text.TextHeight * _scale);
                if (height < 4) return;
                using (var font = new System.Drawing.Font("Arial", height * 1.4f, GraphicsUnit.Pixel))
                using (var brush = new SolidBrush(colour))
                {
                    var content = text.PlainText;
                    var measured = g.MeasureString(content, font, PointF.Empty, StringFormat.GenericTypographic);
                    var state = g.Save();
                    g.TranslateTransform(origin.X, origin.Y);
                    g.RotateTransform((float)(Math.Atan2(along.Y - origin.Y, along.X - origin.X) * 180 / Math.PI));
                    // The image Y runs down: a plane whose Y projects downwards after the rotation is seen from behind.
                    var cross = (along.X - origin.X) * (up.Y - origin.Y) - (along.Y - origin.Y) * (up.X - origin.X);
                    if (cross > 0) g.ScaleTransform(1, -1);
                    var justification = text.Justification.ToString();
                    float dx = justification.Contains("Center") ? -measured.Width / 2 : justification.Contains("Right") ? -measured.Width : 0;
                    float dy = justification.Contains("Middle") ? -measured.Height / 2 : justification.Contains("Top") ? 0 : -measured.Height;
                    g.DrawString(content, font, brush, dx, dy, StringFormat.GenericTypographic);
                    g.Restore(state);
                }
            }

            private void Dot(Graphics g, TextDot dot, Color colour)
            {
                var at = Map(dot.Point);
                using (var font = new System.Drawing.Font("Arial", 15, GraphicsUnit.Pixel))
                using (var brush = new SolidBrush(colour))
                {
                    var size = g.MeasureString(dot.Text, font);
                    var box = new RectangleF(at.X - size.Width / 2 - 4, at.Y - size.Height / 2 - 2, size.Width + 8, size.Height + 4);
                    g.FillRectangle(brush, box);
                    g.DrawString(dot.Text, font, Brushes.White, box.X + 4, box.Y + 2);
                }
            }

            private static Color Colour(RhinoObject obj) =>
                obj.Attributes.ColorSource == ObjectColorSource.ColorFromObject ? obj.Attributes.ObjectColor : Color.FromArgb(150, 150, 150);

            private static IEnumerable<Mesh> Meshes(GeometryBase geometry)
            {
                switch (geometry)
                {
                    case Mesh mesh: return new[] { mesh };
                    case Brep brep: return Mesh.CreateFromBrep(brep, MeshingParameters.Default) ?? new Mesh[0];
                    case Extrusion extrusion: return Mesh.CreateFromBrep(extrusion.ToBrep(), MeshingParameters.Default) ?? new Mesh[0];
                    default: return new Mesh[0];
                }
            }

            private static IEnumerable<Point3d> Samples(GeometryBase geometry)
            {
                switch (geometry)
                {
                    case Curve curve: return Enumerable.Range(0, 51).Select(i => curve.PointAt(curve.Domain.ParameterAt(i / 50.0)));
                    case Rhino.Geometry.Point point: return new[] { point.Location };
                    case TextDot dot: return new[] { dot.Point };
                    case TextEntity text:
                        // Roughly the box of the text, so that labels at the edges are in the image.
                        var plane = text.Plane;
                        var width = text.PlainText.Length * text.TextHeight * 0.6;
                        var name = text.Justification.ToString();
                        var shift = name.Contains("Center") ? -width / 2 : name.Contains("Right") ? -width : 0;
                        return new[] { plane.PointAt(shift, 0), plane.PointAt(shift + width, 0), plane.PointAt(shift, text.TextHeight), plane.PointAt(shift + width, text.TextHeight) };
                    default: return Meshes(geometry).SelectMany(m => m.Vertices.Select(v => (Point3d)v));
                }
            }
        }
    }
}
