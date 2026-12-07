using System;
using System.Collections.Generic;
using System.Linq;
using Grasshopper.Kernel;
using Grasshopper.Kernel.Types;
using IfcHopper.Core.Model;
using Rhino;
using Rhino.DocObjects;
using Rhino.Geometry;

namespace IfcHopper.Types
{
    /// <summary>
    /// Element wrapper that previews and bakes its body geometry. The cut meshes are shared by all wrappers of the element
    /// (<see cref="CutBodies"/>); element parameters prepare them at the end of a solve, so drawing does not compute them.
    /// </summary>
    public class ElementGoo : IfcHopperGoo<Element>, IGH_PreviewData, IGH_BakeAwareData
    {
        /// <summary>This wrapper's view of the shared cut meshes of the element and its parts, for <see cref="_metresPerUnit"/>.</summary>
        private Mesh[] _meshes;
        private double _metresPerUnit;
        private double _toleranceMetres;
        private Element _preparedElement;
        private BoundingBox _clippingBox = BoundingBox.Empty;
        private string _previewWarning;

        public ElementGoo() { }

        public ElementGoo(Element value) : base(value) { }

        public override string TypeName => "IFC Element";

        public override string TypeDescription => "IfcHopper element (IfcElement subtype). Keep this value wired; it cannot be saved as internalised data.";

        public override IGH_Goo Duplicate() => new ElementGoo(Value);

        public override string ToString() => Value == null ? "Null Element" :
            $"{Value.IfcClass}: {Value.Name}" + (Value == _preparedElement && _previewWarning != null ? $" ({_previewWarning})" : "");

        /// <summary>Display colour of each mesh: its own style, else the material colour of its element; null when neither is styled.</summary>
        private Colour[] _colours;

        /// <summary>Computes the shared cut meshes now (during a solve), so that drawing finds them ready.</summary>
        internal string PrepareMeshes(DocumentUnits units)
        {
            _ = Meshes(units);
            return _previewWarning;
        }

        /// <summary>
        /// Body meshes of the element and of its parts (recursively) with their openings subtracted, in document units; empty when there is
        /// none or it cannot be read. Shared with other wrappers through <see cref="CutBodies"/>: never change them.
        /// </summary>
        private Mesh[] Meshes(DocumentUnits units)
        {
            var scale = units.MetresPerUnit;
            if (_meshes != null && _preparedElement == Value && _metresPerUnit == scale && _toleranceMetres == units.ToleranceMetres) return _meshes;
            var bounds = BoundingBox.Empty;
            string warning = null;
            var body = new List<(Mesh Mesh, Colour Colour)>();
            try
            {
                if (Value != null)
                    foreach (var element in WithParts(Value))
                    {
                        var cut = CutBodies.Get(element, units);
                        body.AddRange(cut.Body);
                        bounds.Union(cut.Bounds);
                        if (cut.Failed && warning == null)
                            warning = $"Could not subtract openings from {element.IfcClass} '{element.Name}'. The uncut body is displayed.";
                    }
            }
            catch (Exception error) when (CutBodies.IsReadFailure(error))
            {
                warning = $"Preview unavailable for {Value.IfcClass} '{Value.Name}': {error.Message}";
                body.Clear();
                bounds = BoundingBox.Empty;
            }
            // Preview meshes carry no IFC colour. Baking restores the colour on a copy.
            _colours = body.Select(b => b.Colour).ToArray();
            _meshes = body.Select(b => b.Mesh).ToArray();
            _clippingBox = bounds;
            _previewWarning = warning;
            _preparedElement = Value;
            _metresPerUnit = scale;
            _toleranceMetres = units.ToleranceMetres;
            return _meshes;
        }

        private static IEnumerable<Element> WithParts(Element element) => new[] { element }.Concat(element.Parts.SelectMany(WithParts));

        /// <summary>All body meshes joined into an owned mesh; optionally restore IFC colours for baking. Null without geometry.</summary>
        private Mesh JoinedMesh(DocumentUnits units, bool includeIfcColours = false)
        {
            var meshes = Meshes(units);
            if (meshes.Length == 0) return null;
            var joined = new Mesh();
            for (int i = 0; i < meshes.Length; i++)
            {
                if (!includeIfcColours || _colours[i] == null) joined.Append(meshes[i]);
                else
                {
                    using var coloured = meshes[i].DuplicateMesh();
                    coloured.VertexColors.CreateMonotoneMesh(DocumentGeometry.ToColor(_colours[i]));
                    joined.Append(coloured);
                }
            }
            return joined;
        }

        public override bool CastTo<Q>(ref Q target)
        {
            if (typeof(Q) == typeof(GH_Mesh) || typeof(Q) == typeof(IGH_GeometricGoo))
            {
                var mesh = JoinedMesh(DocumentUnits.Fallback);
                if (mesh == null) return false;
                target = (Q)(object)new GH_Mesh(mesh);
                return true;
            }
            return base.CastTo(ref target);
        }

        public BoundingBox ClippingBox => Bounds(DocumentUnits.Fallback);

        internal BoundingBox Bounds(DocumentUnits units)
        {
            _ = Meshes(units);
            return _clippingBox;
        }

        public void DrawViewportMeshes(GH_PreviewMeshArgs args)
        {
            var document = args.Viewport?.ParentView?.Document;
            var units = document == null ? DocumentUnits.Fallback : DocumentUnits.ForRhino(document);
            foreach (var mesh in Meshes(units)) args.Pipeline.DrawMeshShaded(mesh, args.Material);
        }

        public void DrawViewportWires(GH_PreviewWireArgs args)
        {
            if (!Grasshopper.CentralSettings.PreviewMeshEdges) return;
            var document = args.Viewport?.ParentView?.Document;
            var units = document == null ? DocumentUnits.Fallback : DocumentUnits.ForRhino(document);
            foreach (var mesh in Meshes(units)) args.Pipeline.DrawMeshWires(mesh, args.Color, args.Thickness);
        }

        public bool BakeGeometry(RhinoDoc doc, ObjectAttributes att, out Guid obj_guid) => BakeGeometry(doc, att, true, out obj_guid);

        /// <summary>
        /// Bakes the element named after it, with its IFC class and GlobalId as user text. When <paramref name="asBlock"/> and its geometry is
        /// its type's geometry placed once (and it has no parts or openings), it is baked as an instance of the type's block definition, else as
        /// one mesh object with its parts and its openings subtracted.
        /// </summary>
        internal bool BakeGeometry(RhinoDoc doc, ObjectAttributes att, bool asBlock, out Guid obj_guid)
        {
            obj_guid = Guid.Empty;
            if (Value == null) return false;

            var units = DocumentUnits.ForRhino(doc);
            var attributes = att?.Duplicate() ?? doc.CreateDefaultAttributes();
            attributes.Name = Value.Name;
            attributes.SetUserString(DocumentBlocks.IfcClassKey, Value.IfcClass ?? "");
            if (!string.IsNullOrEmpty(Value.GlobalId)) attributes.SetUserString(DocumentBlocks.GlobalIdKey, Value.GlobalId);

            if (asBlock && Value.Type != null && Value.TypeTransform != null && Value.Parts.Count == 0 && Value.Openings.Count == 0)
            {
                var definition = DocumentBlocks.Definition(doc, Value.Type);
                if (definition >= 0)
                {
                    SetColour(attributes, Value.Material?.DisplayColour);
                    obj_guid = doc.Objects.AddInstanceObject(definition, DocumentBlocks.ToTransform(Value.TypeTransform, units), attributes);
                    return obj_guid != Guid.Empty;
                }
            }

            using var mesh = JoinedMesh(units, includeIfcColours: true);
            if (mesh == null) return false;
            SetColour(attributes, _colours.FirstOrDefault(c => c != null));
            obj_guid = doc.Objects.AddMesh(mesh, attributes);
            return obj_guid != Guid.Empty;
        }

        private static void SetColour(ObjectAttributes attributes, Colour colour)
        {
            if (colour == null) return;
            attributes.ObjectColor = DocumentGeometry.ToColor(colour);
            attributes.ColorSource = ObjectColorSource.ColorFromObject;
        }
    }
}
