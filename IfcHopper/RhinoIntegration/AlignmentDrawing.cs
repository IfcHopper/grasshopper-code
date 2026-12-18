using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using Grasshopper.Kernel;
using Rhino;
using Rhino.Display;
using Rhino.DocObjects;
using Rhino.Geometry;

namespace IfcHopper
{
    /// <summary>
    /// Line work, text and fills of one alignment view, in document units and world coordinates. Built during a solve and then only read:
    /// drawing and baking do no geometry work besides copying for the document.
    /// </summary>
    /// <remarks>Owns its geometry and display materials; the component that built it disposes it when it solves again or is removed.</remarks>
    internal sealed class AlignmentDrawing : IDisposable
    {
        private const string Font = "Arial";

        /// <summary>Height in pixels of text that faces the screen.</summary>
        private const int ScreenTextHeight = 12;

        /// <summary>Radius in pixels of a point marker.</summary>
        private const int MarkerRadius = 3;

        /// <summary>Repeating dash pattern, one bit per pixel.</summary>
        private static readonly int DashPattern = unchecked((int)0xFF00FF00);

        private sealed class Stroke
        {
            public Curve Curve;
            public Color Colour;
            public int Thickness;
            public bool Dashed;
            public bool Primary;
            public bool Arrow;
        }

        private sealed class Label
        {
            public string Text;
            public Plane Plane;
            public double Height;
            public TextHorizontalAlignment Horizontal;
            public TextVerticalAlignment Vertical;
            public Color Colour;
        }

        /// <summary>Text that faces the screen at a point; baked as a text dot.</summary>
        private sealed class Tag
        {
            public Point3d Point;
            public string Text;
            public Color Colour;
        }

        private sealed class Marker
        {
            public Point3d Point;
            public Color Colour;
        }

        private sealed class Fill
        {
            public Mesh Mesh;
            public DisplayMaterial Material;
            public Color Colour;
        }

        private readonly List<Stroke> _strokes = new List<Stroke>();
        private readonly List<Label> _labels = new List<Label>();
        private readonly List<Tag> _tags = new List<Tag>();
        private readonly List<Fill> _fills = new List<Fill>();
        private readonly List<Marker> _markers = new List<Marker>();
        private BoundingBox _box = BoundingBox.Empty;

        public BoundingBox ClippingBox => _box;

        public bool IsEmpty => _strokes.Count == 0 && _labels.Count == 0 && _tags.Count == 0 && _fills.Count == 0 && _markers.Count == 0;

        /// <param name="primary">The line of the alignment itself: drawn in the selection colour when the component is selected.</param>
        public void AddCurve(Curve curve, Color colour, int thickness = 1, bool dashed = false, bool primary = false)
        {
            if (curve == null || !curve.IsValid) return;
            _strokes.Add(new Stroke { Curve = curve, Colour = colour, Thickness = thickness, Dashed = dashed, Primary = primary });
            _box.Union(curve.GetBoundingBox(false));
        }

        public void AddLine(Point3d from, Point3d to, Color colour, int thickness = 1, bool dashed = false)
        {
            if (from.DistanceTo(to) <= RhinoMath.ZeroTolerance) return;
            AddCurve(new LineCurve(from, to), colour, thickness, dashed);
        }

        /// <summary>A line with an arrowhead at its end; baked with an end arrowhead decoration.</summary>
        public void AddArrow(Point3d from, Point3d to, Color colour)
        {
            if (from.DistanceTo(to) <= RhinoMath.ZeroTolerance) return;
            _strokes.Add(new Stroke { Curve = new LineCurve(from, to), Colour = colour, Thickness = 1, Arrow = true });
            _box.Union(from);
            _box.Union(to);
        }

        /// <summary>Closed circle in a plane, e.g. to mark a point of a profile.</summary>
        public void AddCircle(Plane plane, Point3d centre, double radius, Color colour)
        {
            if (!(radius > 0)) return;
            plane.Origin = centre;
            AddCurve(new ArcCurve(new Circle(plane, radius)), colour);
        }

        /// <summary>
        /// Text in a plane, scaled with the model. With <paramref name="reading"/>, it is turned half a turn when it would read backwards in
        /// that plane, keeping the side of the anchor it is on.
        /// </summary>
        /// <param name="plane">Origin at the anchor; text runs along X, up is Y.</param>
        /// <param name="reading">
        /// Plane whose X and Y give the reading directions, e.g. that of a profile; null to keep the text as given, e.g. in a frame along an
        /// alignment, where it must read the same way all along the line.
        /// </param>
        public void AddLabel(string text, Plane plane, Plane? reading, double height, TextHorizontalAlignment horizontal, TextVerticalAlignment vertical, Color colour)
        {
            if (string.IsNullOrEmpty(text) || !(height > 0) || !plane.IsValid) return;
            var along = reading.HasValue ? plane.XAxis * reading.Value.XAxis : 1;
            if (along < -1e-9 || Math.Abs(along) <= 1e-9 && plane.XAxis * reading.Value.YAxis < 0)
            {
                plane = new Plane(plane.Origin, -plane.XAxis, -plane.YAxis);
                horizontal = horizontal == TextHorizontalAlignment.Left ? TextHorizontalAlignment.Right
                    : horizontal == TextHorizontalAlignment.Right ? TextHorizontalAlignment.Left : horizontal;
                vertical = vertical == TextVerticalAlignment.Top ? TextVerticalAlignment.Bottom
                    : vertical == TextVerticalAlignment.Bottom ? TextVerticalAlignment.Top : vertical;
            }
            _labels.Add(new Label { Text = text, Plane = plane, Height = height, Horizontal = horizontal, Vertical = vertical, Colour = colour });
            UnionText(plane, text, height, horizontal, vertical);
        }

        /// <summary>Text at a point that faces the screen at a fixed size, e.g. in 3D views; baked as a text dot.</summary>
        public void AddScreenText(Point3d point, string text, Color colour)
        {
            if (string.IsNullOrEmpty(text) || !point.IsValid) return;
            _tags.Add(new Tag { Point = point, Text = text, Colour = colour });
            _box.Union(point);
        }

        /// <summary>A round point of fixed screen size that marks an exact position without covering it; baked as a point.</summary>
        public void AddMarker(Point3d point, Color colour)
        {
            if (!point.IsValid) return;
            _markers.Add(new Marker { Point = point, Colour = colour });
            _box.Union(point);
        }

        /// <param name="transparency">0 for opaque to 1 for invisible.</param>
        public void AddFill(Mesh mesh, Color colour, double transparency)
        {
            if (mesh == null || !mesh.IsValid || mesh.Faces.Count == 0) return;
            _fills.Add(new Fill { Mesh = mesh, Colour = colour, Material = new DisplayMaterial(colour, transparency) });
            _box.Union(mesh.GetBoundingBox(false));
        }

        public void DrawWires(IGH_PreviewArgs args, bool selected)
        {
            var display = args.Display;
            foreach (var stroke in _strokes)
            {
                var colour = stroke.Primary && selected ? args.WireColour_Selected : stroke.Colour;
                if (stroke.Arrow)
                    display.DrawArrow(new Line(stroke.Curve.PointAtStart, stroke.Curve.PointAtEnd), colour);
                else if (stroke.Dashed)
                    display.DrawPatternedLine(stroke.Curve.PointAtStart, stroke.Curve.PointAtEnd, colour, DashPattern, stroke.Thickness);
                else
                    display.DrawCurve(stroke.Curve, colour, stroke.Primary ? Math.Max(stroke.Thickness, args.DefaultCurveThickness) : stroke.Thickness);
            }
            foreach (var label in _labels)
                display.Draw3dText(label.Text, label.Colour, label.Plane, label.Height, Font, false, false, label.Horizontal, label.Vertical);
            foreach (var tag in _tags) display.Draw2dText(tag.Text, tag.Colour, tag.Point, true, ScreenTextHeight, Font);
            foreach (var marker in _markers) display.DrawPoint(marker.Point, PointStyle.RoundControlPoint, MarkerRadius, marker.Colour);
        }

        public void DrawMeshes(IGH_PreviewArgs args)
        {
            foreach (var fill in _fills) args.Display.DrawMeshShaded(fill.Mesh, fill.Material);
        }

        /// <summary>
        /// Adds copies of everything to <paramref name="doc"/> with the given attributes and the colour of each part. Each bake adds new objects.
        /// Dashes become continuous lines and transparency is not kept.
        /// </summary>
        public void Bake(RhinoDoc doc, ObjectAttributes attributes, List<Guid> ids)
        {
            ObjectAttributes Coloured(Color colour, ObjectDecoration decoration = ObjectDecoration.None)
            {
                var result = attributes?.Duplicate() ?? doc.CreateDefaultAttributes();
                result.ColorSource = ObjectColorSource.ColorFromObject;
                result.ObjectColor = colour;
                if (decoration != ObjectDecoration.None) result.ObjectDecoration = decoration;
                return result;
            }
            void Keep(Guid id)
            {
                if (id != Guid.Empty) ids.Add(id);
            }

            foreach (var fill in _fills) Keep(doc.Objects.AddMesh(fill.Mesh.DuplicateMesh(), Coloured(fill.Colour)));
            foreach (var stroke in _strokes)
                Keep(doc.Objects.AddCurve(stroke.Curve.DuplicateCurve(), Coloured(stroke.Colour, stroke.Arrow ? ObjectDecoration.EndArrowhead : ObjectDecoration.None)));
            foreach (var label in _labels)
                Keep(doc.Objects.AddText(label.Text, label.Plane, label.Height, Font, false, false, Justification(label), Coloured(label.Colour)));
            foreach (var tag in _tags) Keep(doc.Objects.AddTextDot(new TextDot(tag.Text, tag.Point), Coloured(tag.Colour)));
            foreach (var marker in _markers) Keep(doc.Objects.AddPoint(marker.Point, Coloured(marker.Colour)));
        }

        public void Dispose()
        {
            foreach (var stroke in _strokes) stroke.Curve.Dispose();
            foreach (var fill in _fills)
            {
                fill.Mesh.Dispose();
                fill.Material.Dispose();
            }
            _strokes.Clear();
            _fills.Clear();
            _labels.Clear();
            _tags.Clear();
            _markers.Clear();
            _box = BoundingBox.Empty;
        }

        private static TextJustification Justification(Label label)
        {
            var bottom = label.Vertical == TextVerticalAlignment.Bottom || label.Vertical == TextVerticalAlignment.BottomOfBoundingBox;
            var top = label.Vertical == TextVerticalAlignment.Top;
            switch (label.Horizontal)
            {
                case TextHorizontalAlignment.Left: return bottom ? TextJustification.BottomLeft : top ? TextJustification.TopLeft : TextJustification.MiddleLeft;
                case TextHorizontalAlignment.Right: return bottom ? TextJustification.BottomRight : top ? TextJustification.TopRight : TextJustification.MiddleRight;
                default: return bottom ? TextJustification.BottomCenter : top ? TextJustification.TopCenter : TextJustification.MiddleCenter;
            }
        }

        /// <summary>Adds an estimate of the area of the text to the clipping box, so the viewport does not cut it off.</summary>
        private void UnionText(Plane plane, string text, double height, TextHorizontalAlignment horizontal, TextVerticalAlignment vertical)
        {
            var lines = text.Split('\n');
            // Arial averages about 0.6 of the text height per character.
            double width = 0.6 * height * lines.Max(l => l.Length), tall = height * (1.6 * lines.Length - 0.6);
            double x0 = horizontal == TextHorizontalAlignment.Right ? -width : horizontal == TextHorizontalAlignment.Center ? -width / 2 : 0;
            double y0 = vertical == TextVerticalAlignment.Top ? -tall : vertical == TextVerticalAlignment.Bottom ? 0 : -tall / 2;
            foreach (var (x, y) in new[] { (x0, y0), (x0 + width, y0), (x0, y0 + tall), (x0 + width, y0 + tall) }) _box.Union(plane.PointAt(x, y));
        }
    }
}
