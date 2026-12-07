using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Windows.Forms;
using Grasshopper.GUI.Canvas;
using Grasshopper.Kernel;

namespace IfcHopper.Components
{
    internal sealed partial class CollapsibleComponentAttributes
    {
        private void AttachHoverCanvas(GH_Canvas canvas)
        {
            if (ReferenceEquals(canvas, _hoverCanvas)) return;
            DetachHoverCanvas();
            if (!ReferenceEquals(canvas.Document, _component.OnPingDocument())) return;
            _hoverCanvas = canvas;
            CanvasControls.For(canvas).Add(this);
        }

        internal void DetachHoverCanvas()
        {
            if (_hoverCanvas == null) return;
            CanvasControls.For(_hoverCanvas).Remove(this);
            _hoverCanvas = null;
            SetHover(null, null);
        }

        private bool SetHover(Point? location, PointF? cursor)
        {
            _hasCursor = location.HasValue;
            _cursorControl = location.GetValueOrDefault();
            var radius = cursor.HasValue ? ButtonRadius(Distance(ButtonCenter, cursor.Value)) : 1.5f;
            bool changed = _hoverRadius != radius;
            _hoverRadius = radius;
            var collapseRadius = cursor.HasValue && !_collapseButton.IsEmpty ? ButtonRadius(Distance(CenterOf(_collapseButton), cursor.Value)) : 1.5f;
            changed |= _collapseRadius != collapseRadius;
            _collapseRadius = collapseRadius;
            for (int i = 0; i < _parameterControls.Count; i++)
            {
                var controlRadius = cursor.HasValue ? ButtonRadius(Distance(_parameterControls[i].Center, cursor.Value)) : 1.5f;
                changed |= _parameterRadii[i] != controlRadius;
                _parameterRadii[i] = controlRadius;
            }
            return changed;
        }

        /// <summary>One set of handlers per live canvas. Only visible component controls and occluders take part in each frame.</summary>
        private sealed class CanvasControls
        {
            private static readonly ConditionalWeakTable<GH_Canvas, CanvasControls> ByCanvas =
                new ConditionalWeakTable<GH_Canvas, CanvasControls>();
            private readonly GH_Canvas _canvas;
            private readonly HashSet<CollapsibleComponentAttributes> _owners = new HashSet<CollapsibleComponentAttributes>();
            private readonly List<CollapsibleComponentAttributes> _visibleOwners = new List<CollapsibleComponentAttributes>();
            private readonly List<(IGH_DocumentObject Object, RectangleF Bounds)> _visible = new List<(IGH_DocumentObject, RectangleF)>();
            private Point? _cursor;

            private CanvasControls(GH_Canvas canvas)
            {
                _canvas = canvas;
                var position = canvas.PointToClient(Cursor.Position);
                if (canvas.ClientRectangle.Contains(position)) _cursor = position;
                canvas.MouseMove += MouseMove;
                canvas.MouseLeave += MouseLeave;
                canvas.CanvasPrePaintOverlay += DrawOverlay;
                canvas.DocumentChanged += DocumentChanged;
                canvas.Disposed += Disposed;
            }

            internal static CanvasControls For(GH_Canvas canvas) => ByCanvas.GetValue(canvas, c => new CanvasControls(c));

            public void Add(CollapsibleComponentAttributes owner) => _owners.Add(owner);

            public void Remove(CollapsibleComponentAttributes owner)
            {
                _owners.Remove(owner);
                _visibleOwners.Remove(owner);
                _visible.RemoveAll(entry => ReferenceEquals(entry.Object, owner.Owner));
            }

            private void MouseMove(object sender, MouseEventArgs e) => Hover(e.Location);
            private void MouseLeave(object sender, EventArgs e) => Hover(null);

            private void Hover(Point? location)
            {
                _cursor = location;
                PointF? cursor = location.HasValue ? _canvas.Viewport.UnprojectPoint(location.Value) : (PointF?)null;
                var changed = false;
                foreach (var owner in _visibleOwners) changed |= owner.SetHover(location, cursor);
                if (changed) _canvas.Invalidate();
            }

            private void DrawOverlay(GH_Canvas canvas)
            {
                if (canvas.DrawingMode != GH_CanvasMode.Control || canvas.Document == null || _owners.Count == 0) return;
                _visible.Clear();
                _visibleOwners.Clear();
                foreach (var obj in canvas.Document.Objects)
                {
                    if (obj.Attributes == null) continue;
                    var bounds = obj.Attributes.Bounds;
                    if (!canvas.Viewport.IsVisible(ref bounds, 10)) continue;
                    _visible.Add((obj, bounds));
                    if (obj.Attributes is CollapsibleComponentAttributes owner && _owners.Contains(owner)) _visibleOwners.Add(owner);
                }

                PointF? cursor = _cursor.HasValue ? canvas.Viewport.UnprojectPoint(_cursor.Value) : (PointF?)null;
                foreach (var owner in _visibleOwners)
                {
                    owner.SetHover(_cursor, cursor);
                    owner.PaintOverlay(canvas, _visible);
                }
            }

            private void DocumentChanged(GH_Canvas canvas, GH_CanvasDocumentChangedEventArgs args) => Clear();

            private void Clear()
            {
                foreach (var owner in _owners.ToArray()) owner.DetachHoverCanvas();
                _visibleOwners.Clear();
                _visible.Clear();
            }

            private void Disposed(object sender, EventArgs args)
            {
                Clear();
                _canvas.MouseMove -= MouseMove;
                _canvas.MouseLeave -= MouseLeave;
                _canvas.CanvasPrePaintOverlay -= DrawOverlay;
                _canvas.DocumentChanged -= DocumentChanged;
                _canvas.Disposed -= Disposed;
                ByCanvas.Remove(_canvas);
            }
        }
    }
}
