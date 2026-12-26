using System;
using GH_IO.Serialization;
using Grasshopper.Kernel;
using Grasshopper.Kernel.Types;
using IfcHopper.Core.Model;
using Rhino;
using Rhino.DocObjects;
using Rhino.Geometry;

namespace IfcHopper.Types
{
    /// <summary>
    /// Solid wrapper (an IFC solid body item, e.g. IfcExtrudedAreaSolid): previews its Brep as Grasshopper previews Breps (its faceted mesh
    /// only when it has no Brep), casts to a Brep and a mesh, and can be internalised. Solids are immutable, so copies share the Core value
    /// and the cached Brep and mesh are never handed out uncopied. It is Grasshopper geometry, so Geometry parameters take it and
    /// transform components move it: a rigid or uniformly scaling transform keeps a solid, any other gives its Brep. It bakes as its Brep.
    /// </summary>
    /// <remarks>
    /// Saved as the versioned text of <see cref="Core.IO.ISolidText"/> (metres, so independent of the document units). Previews and casts
    /// use the units of the active Rhino document, as goo has no owner; a component's outputs use its own document.
    /// </remarks>
    public class SolidGoo : IfcHopperGoo<BodyItem>, IGH_PreviewData, IGH_GeometricGoo, IGH_BakeAwareData
    {
        private const string TextKey = "IfcHopperSolid";
        private Mesh _mesh;
        private double _meshScale;
        private BrepPreview _preview;
        private bool _previewBuilt;
        private double _previewScale;

        public SolidGoo() { }

        public SolidGoo(BodyItem value) : base(value) { }

        public override string TypeName => "IFC Solid";

        public override string TypeDescription => "IfcHopper solid (e.g. IfcExtrudedAreaSolid, IfcRevolvedAreaSolid, IfcFixedReferenceSweptAreaSolid, IfcSweptDiskSolid, IfcSectionedSolidHorizontal): a parametric solid body item.";

        protected override string Label
        {
            get
            {
                if (Value is SweptAreaSolid open && !open.Capped) return Kind(open) + " (uncapped)";
                if (Value is AlignmentSolid along) return (along is SectionedSolidHorizontal ? "Sectioned Solid" : "Alignment Sweep") + (along.Capped ? "" : " (uncapped)");
                switch (Value)
                {
                    case SweptAreaSolid solid: return Kind(solid);
                    case SweptDiskSolidPolygonal _: return "Polygonal Swept Disk";
                    case SweptDiskSolid _: return "Swept Disk";
                    case CutBody _: return "Cut Body";
                    default: return Value.GetType().Name;
                }
            }
        }

        private static string Kind(SweptAreaSolid solid)
        {
            switch (solid)
            {
                case ExtrudedAreaSolidTapered _: return "Tapered Extrusion";
                case ExtrudedAreaSolid _: return "Extrusion";
                case RevolvedAreaSolidTapered _: return "Tapered Revolution";
                case RevolvedAreaSolid _: return "Revolution";
                case FixedReferenceSweptAreaSolid _: return "Sweep";
                case SurfaceCurveSweptAreaSolid _: return "Sweep on Surface";
                default: return solid.GetType().Name;
            }
        }

        public override IGH_Goo Duplicate() => new SolidGoo(Value);

        /// <summary>The faceted mesh in document units, kept until the units change.</summary>
        private Mesh Mesh()
        {
            var units = DocumentUnits.Fallback;
            if (_mesh == null || _meshScale != units.MetresPerUnit)
            {
                _mesh = Value == null ? null : DocumentGeometry.ToRhino(Value.ToMesh(), units);
                _meshScale = units.MetresPerUnit;
            }
            return _mesh;
        }

        /// <summary>
        /// The Brep and its render mesh in document units, kept until the units change. Null when the solid has no Brep (e.g. a boolean Rhino
        /// cannot do); that result is kept too, so a failing Brep is not rebuilt on every redraw. Shared: duplicate before handing out.
        /// </summary>
        private BrepPreview Preview()
        {
            var units = DocumentUnits.Fallback;
            if (!_previewBuilt || _previewScale != units.MetresPerUnit)
            {
                _preview = BrepPreview.Of(Value, units);
                _previewBuilt = true;
                _previewScale = units.MetresPerUnit;
            }
            return _preview;
        }

        private Brep Brep() => Preview()?.Brep;

        public override bool CastFrom(object source)
        {
            if (source is SolidGoo goo) source = goo.Value;
            // Meshes are body items too, but not solids.
            return !(source is MeshGeometry) && base.CastFrom(source);
        }

        /// <summary>Casts to its Brep (exact, or lofted for tapered revolutions) and to its faceted mesh, in document units.</summary>
        public override bool CastTo<Q>(ref Q target)
        {
            if (Value != null && (typeof(Q) == typeof(GH_Brep) || typeof(Q) == typeof(Brep)))
            {
                var brep = Brep()?.DuplicateBrep();
                if (brep == null) return false;
                target = typeof(Q) == typeof(Brep) ? (Q)(object)brep : (Q)(object)new GH_Brep(brep);
                return true;
            }
            if (Value != null && (typeof(Q) == typeof(GH_Mesh) || typeof(Q) == typeof(Mesh)))
            {
                var mesh = Mesh()?.DuplicateMesh();
                if (mesh == null) return false;
                target = typeof(Q) == typeof(Mesh) ? (Q)(object)mesh : (Q)(object)new GH_Mesh(mesh);
                return true;
            }
            return base.CastTo(ref target);
        }

        public override bool Write(GH_IWriter writer)
        {
            if (Value == null) return true;
            if (!PluginBackend.SolidText.CanWrite(Value)) return base.Write(writer);
            var text = PluginBackend.SolidText.Write(Value, out var changes);
            foreach (var change in changes) writer.AddMessage($"Internalised solid: {change}", GH_Message_Type.warning);
            if (text == null) return false;
            writer.SetString(TextKey, text);
            return true;
        }

        public override bool Read(GH_IReader reader)
        {
            Value = null;
            ClearCaches();
            if (!reader.ItemExists(TextKey)) return true;
            try
            {
                Value = PluginBackend.SolidText.Read(reader.GetString(TextKey));
                return true;
            }
            catch (FormatException e)
            {
                reader.AddMessage($"An internalised solid cannot be read: {e.Message}", GH_Message_Type.warning);
                return false;
            }
        }

        public BoundingBox ClippingBox => Preview()?.Bounds ?? Mesh()?.GetBoundingBox(false) ?? BoundingBox.Empty;

        public BoundingBox Boundingbox => ClippingBox;

        public BoundingBox GetBoundingBox(Transform xform) => Brep()?.GetBoundingBox(xform) ?? Mesh()?.GetBoundingBox(xform) ?? BoundingBox.Empty;

        public IGH_GeometricGoo DuplicateGeometry() => new SolidGoo(Value);

        /// <summary>
        /// Bakes the solid in the units of <paramref name="doc"/>: its Brep, or its faceted mesh when it has no Brep (e.g. a boolean Rhino cannot
        /// do), with its IFC colour as the object colour.
        /// </summary>
        public bool BakeGeometry(RhinoDoc doc, ObjectAttributes att, out Guid obj_guid)
        {
            obj_guid = Guid.Empty;
            if (Value == null || doc == null) return false;
            var units = DocumentUnits.ForRhino(doc);
            var attributes = att?.Duplicate() ?? doc.CreateDefaultAttributes();
            if (Value.Colour != null)
            {
                attributes.ObjectColor = DocumentGeometry.ToColor(Value.Colour);
                attributes.ColorSource = ObjectColorSource.ColorFromObject;
            }
            // The cached Brep is in the active document's units, which are usually those of the bake document.
            var brep = units.MetresPerUnit == DocumentUnits.Fallback.MetresPerUnit ? Brep() : BrepPreview.Of(Value, units)?.Brep;
            if (brep != null) obj_guid = doc.Objects.AddBrep(brep, attributes);
            else
            {
                using var mesh = DocumentGeometry.ToRhino(Value.ToMesh(), units);
                if (mesh != null && mesh.Faces.Count > 0) obj_guid = doc.Objects.AddMesh(mesh, attributes);
            }
            return obj_guid != Guid.Empty;
        }

        /// <summary>The solid transformed (document units): a solid while the transform keeps it one, else its Brep (its mesh when it has no Brep).</summary>
        public IGH_GeometricGoo Transform(Transform xform)
        {
            if (Value == null) return null;
            var units = DocumentUnits.Fallback;
            if (!xform.IsAffine) return Morphed(m => m.Transform(xform));
            BodyItem moved;
            try
            {
                moved = Value.Transform(DocumentBlocks.ToAffine(xform, units));
            }
            catch (ArgumentException)
            {
                return Morphed(m => m.Transform(xform));
            }
            // Core gives a mesh when the transform does not keep the solid (e.g. a non-uniform scale): transform the Brep instead.
            return moved is MeshGeometry ? Morphed(m => m.Transform(xform)) : new SolidGoo(moved);
        }

        public IGH_GeometricGoo Morph(SpaceMorph xmorph) => Morphed(m => xmorph.Morph(m));

        /// <summary>A copy of the Brep changed by <paramref name="change"/>, or of the mesh when there is no Brep or the Brep cannot be changed.</summary>
        private IGH_GeometricGoo Morphed(Func<GeometryBase, bool> change)
        {
            var brep = Brep()?.DuplicateBrep();
            if (brep != null && change(brep) && brep.IsValid) return new GH_Brep(brep);
            var mesh = Mesh()?.DuplicateMesh();
            return mesh != null && change(mesh) ? new GH_Mesh(mesh) : null;
        }

        public Guid ReferenceID { get => Guid.Empty; set { } }

        public bool IsReferencedGeometry => false;

        public bool IsGeometryLoaded => Value != null;

        public void ClearCaches()
        {
            _mesh = null;
            _preview = null;
            _previewBuilt = false;
        }

        public bool LoadGeometry() => IsGeometryLoaded;

        public bool LoadGeometry(Rhino.RhinoDoc doc) => IsGeometryLoaded;

        // Drawn as Rhino draws Breps (shaded render mesh, edges), not as the IFC faceting; the faceted mesh only when there is no Brep.
        public void DrawViewportMeshes(GH_PreviewMeshArgs args)
        {
            var preview = Preview();
            if (preview != null)
            {
                preview.DrawShaded(args.Pipeline, args.Material);
                return;
            }
            var mesh = Mesh();
            if (mesh != null) args.Pipeline.DrawMeshShaded(mesh, args.Material);
        }

        public void DrawViewportWires(GH_PreviewWireArgs args)
        {
            var preview = Preview();
            if (preview != null)
            {
                preview.DrawWires(args.Pipeline, args.Color);
                return;
            }
            if (!Grasshopper.CentralSettings.PreviewMeshEdges) return;
            var mesh = Mesh();
            if (mesh != null) args.Pipeline.DrawMeshWires(mesh, args.Color, args.Thickness);
        }
    }
}
