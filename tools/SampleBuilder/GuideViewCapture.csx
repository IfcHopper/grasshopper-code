// Captures the view images of the Work with alignments guide in a Rhino 9 viewport. Run it in Rhino's script editor (C#) after
// `SampleBuilder --guide-images <site>`, which writes the previews of the three view components to %TEMP%\ifchopper-guide-views.
// Set SITE to the clone of the documentation site. The script empties the open document: use a new one.
//
// Each .3dm holds the parts of an AlignmentDrawing with their display settings in user strings (see GuideImages.Export). They are hidden
// and drawn by a conduit that does what AlignmentDrawing.DrawWires and DrawMeshes do, with Grasshopper's default curve thickness of 1,
// so the images show the preview as it looks in Rhino, not a bake of it.
using System.Drawing;
using System.Globalization;
using System.IO;
using Rhino.Display;
using Rhino.DocObjects;
using Rhino.Geometry;

var SITE = @"C:\path\to\grasshopper-documentation";
string ONLY = null; // "plan", "profile" or "3d" to capture one view
if (!File.Exists(Path.Combine(SITE, "docusaurus.config.js"))) throw new InvalidOperationException("Set SITE to the clone of the documentation site.");
var doc = __rhino_doc__;
var all = new ObjectEnumeratorSettings { HiddenObjects = true, LockedObjects = true };
var folder = Path.Combine(Path.GetTempPath(), "ifchopper-guide-views");
Vector3d V(string s) { var p = s.Split(',').Select(t => double.Parse(t, CultureInfo.InvariantCulture)).ToArray(); return new Vector3d(p[0], p[1], p[2]); }

foreach (var name in new[] { "plan", "profile", "3d" })
{
    foreach (var o in doc.Objects.GetObjectList(all).ToList()) { doc.Objects.Show(o, true); doc.Objects.Delete(o, true); }
    if (ONLY != null && name != ONLY) continue;
    if (!doc.Import(Path.Combine(folder, name + ".3dm"))) throw new InvalidOperationException($"Could not import {name}.3dm; run SampleBuilder --guide-images first.");
    var objs = doc.Objects.GetObjectList(all).ToList();

    var parts = new List<Action<DrawEventArgs>>();
    var meshes = new List<Action<DrawEventArgs>>();
    var box = BoundingBox.Empty;
    foreach (var o in objs)
    {
        var a = o.Attributes;
        var colour = a.ObjectColor;
        switch (a.GetUserString("ifchopper"))
        {
            case "stroke":
            {
                var curve = ((CurveObject)o).CurveGeometry.DuplicateCurve();
                int thickness = int.Parse(a.GetUserString("thickness"), CultureInfo.InvariantCulture);
                bool dashed = bool.Parse(a.GetUserString("dashed")), primary = bool.Parse(a.GetUserString("primary")), arrow = bool.Parse(a.GetUserString("arrow"));
                box.Union(curve.GetBoundingBox(false));
                parts.Add(e =>
                {
                    if (arrow) e.Display.DrawArrow(new Line(curve.PointAtStart, curve.PointAtEnd), colour);
                    else if (dashed) e.Display.DrawPatternedLine(curve.PointAtStart, curve.PointAtEnd, colour, unchecked((int)0xFF00FF00), thickness);
                    else e.Display.DrawCurve(curve, colour, primary ? Math.Max(thickness, 1) : thickness);
                });
                break;
            }
            case "label":
            {
                var origin = ((PointObject)o).PointGeometry.Location;
                var plane = new Plane(origin, V(a.GetUserString("xaxis")), V(a.GetUserString("yaxis")));
                var text = a.GetUserString("text");
                var height = double.Parse(a.GetUserString("height"), CultureInfo.InvariantCulture);
                var h = (TextHorizontalAlignment)Enum.Parse(typeof(TextHorizontalAlignment), a.GetUserString("horizontal"));
                var v = (TextVerticalAlignment)Enum.Parse(typeof(TextVerticalAlignment), a.GetUserString("vertical"));
                // Frame the text too, estimated as AlignmentDrawing.UnionText does: Arial averages 0.6 of the height per character.
                double w = 0.6 * height * text.Length, x0 = h == TextHorizontalAlignment.Right ? -w : h == TextHorizontalAlignment.Center ? -w / 2 : 0;
                double y0 = v == TextVerticalAlignment.Top ? -height : v == TextVerticalAlignment.Bottom ? 0 : -height / 2;
                foreach (var (x, y) in new[] { (x0, y0), (x0 + w, y0), (x0, y0 + height), (x0 + w, y0 + height) }) box.Union(plane.PointAt(x, y));
                parts.Add(e => e.Display.Draw3dText(text, colour, plane, height, "Arial", false, false, h, v));
                break;
            }
            case "tag":
            {
                var p = ((PointObject)o).PointGeometry.Location;
                var text = a.GetUserString("text");
                box.Union(p);
                parts.Add(e => e.Display.Draw2dText(text, colour, p, true, 12, "Arial"));
                break;
            }
            case "marker":
            {
                var p = ((PointObject)o).PointGeometry.Location;
                box.Union(p);
                parts.Add(e => e.Display.DrawPoint(p, PointStyle.RoundControlPoint, 3, colour));
                break;
            }
            case "fill":
            {
                var mesh = ((MeshObject)o).MeshGeometry.DuplicateMesh();
                var material = new DisplayMaterial(colour, double.Parse(a.GetUserString("transparency"), CultureInfo.InvariantCulture));
                box.Union(mesh.GetBoundingBox(false));
                meshes.Add(e => e.Display.DrawMeshShaded(mesh, material));
                break;
            }
        }
    }
    foreach (var o in objs) doc.Objects.Hide(o, true);

    var conduit = new GuideConduit { Parts = parts, Meshes = meshes, Box = box };
    conduit.Enabled = true;
    try
    {
        var rv = doc.Views.Find(name == "3d" ? "Perspective" : "Top", false) ?? doc.Views.ActiveView;
        doc.Views.ActiveView = rv;
        rv.Maximized = true;
        var vp = rv.ActiveViewport;
        vp.DisplayMode = DisplayModeDescription.FindByName("Shaded");
        if (name == "3d")
        {
            // From the south and above, so the line runs across the image and the surface down to the datum shows.
            vp.SetCameraLocations(box.Center, box.Center + new Vector3d(0, -480, 180));
            vp.ZoomBoundingBox(box);
            // Room for the text that faces the screen, which the box holds only by its anchor.
            vp.Magnify(0.9, false);
        }
        else
        {
            vp.SetProjection(DefinedViewportProjection.Top, "Top", false);
            vp.ZoomBoundingBox(box);
            vp.Magnify(0.95, false);
        }
        doc.Views.Redraw();
        var size = vp.Size;
        var capture = new ViewCapture { Width = 1600, Height = (int)Math.Round(1600.0 * size.Height / size.Width), ScaleScreenItems = false, DrawAxes = false, DrawGrid = false, DrawGridAxes = false };
        var path = Path.Combine(SITE, "static", "img", "getting-started", $"alignment-4-{name}.png");
        using (var bitmap = capture.CaptureToBitmap(rv))
        using (var image = Trimmed(bitmap))
            image.Save(path, System.Drawing.Imaging.ImageFormat.Png);
        Console.WriteLine($"Wrote {path}");
    }
    finally
    {
        conduit.Enabled = false;
    }
}
foreach (var o in doc.Objects.GetObjectList(all).ToList()) { doc.Objects.Show(o, true); doc.Objects.Delete(o, true); }

// Removes empty background above and below the drawing, keeping a margin; a perspective view frames its bounding sphere, not the drawing.
static Bitmap Trimmed(Bitmap source)
{
    var background = source.GetPixel(2, 2).ToArgb();
    bool Empty(int y) { for (int x = 0; x < source.Width; x++) if (source.GetPixel(x, y).ToArgb() != background) return false; return true; }
    int top = 0, bottom = source.Height - 1;
    while (top < bottom && Empty(top)) top++;
    while (bottom > top && Empty(bottom)) bottom--;
    top = Math.Max(0, top - 50);
    bottom = Math.Min(source.Height - 1, bottom + 50);
    return source.Clone(new Rectangle(0, top, source.Width, bottom - top + 1), source.PixelFormat);
}

class GuideConduit : DisplayConduit
{
    public List<Action<DrawEventArgs>> Parts, Meshes;
    public BoundingBox Box;
    protected override void CalculateBoundingBox(CalculateBoundingBoxEventArgs e) => e.IncludeBoundingBox(Box);
    protected override void PostDrawObjects(DrawEventArgs e)
    {
        // Grasshopper draws preview meshes before wires.
        foreach (var m in Meshes) m(e);
        foreach (var p in Parts) p(e);
    }
}
