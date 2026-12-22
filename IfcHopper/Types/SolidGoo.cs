using System;
using GH_IO.Serialization;
using Grasshopper.Kernel;
using Grasshopper.Kernel.Types;
using IfcHopper.Core.Model;
using Rhino.Geometry;

namespace IfcHopper.Types
{
    /// <summary>
    /// Solid wrapper (an IFC solid body item, e.g. IfcExtrudedAreaSolid): previews its faceted mesh, casts to a Brep and a mesh, and can be
    /// internalised. Solids are immutable, so copies share the Core value.
    /// </summary>
    /// <remarks>
    /// Saved as the versioned text of <see cref="Core.IO.ISolidText"/> (metres, so independent of the document units). Previews and casts
    /// use the units of the active Rhino document, as goo has no owner; a component's outputs use its own document.
    /// </remarks>
    public class SolidGoo : IfcHopperGoo<BodyItem>, IGH_PreviewData
    {
        private const string TextKey = "IfcHopperSolid";
        private Mesh _mesh;
        private double _meshScale;

        public SolidGoo() { }

        public SolidGoo(BodyItem value) : base(value) { }

        public override string TypeName => "IFC Solid";

        public override string TypeDescription => "IfcHopper solid (e.g. IfcExtrudedAreaSolid, IfcRevolvedAreaSolid): a parametric solid body item.";

        protected override string Label
        {
            get
            {
                switch (Value)
                {
                    case ExtrudedAreaSolidTapered _: return "Tapered Extrusion";
                    case ExtrudedAreaSolid _: return "Extrusion";
                    case RevolvedAreaSolidTapered _: return "Tapered Revolution";
                    case RevolvedAreaSolid _: return "Revolution";
                    default: return Value.GetType().Name;
                }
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
                var brep = SolidBreps.Of(Value, DocumentUnits.Fallback);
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
            if (!(Value is SweptAreaSolid solid)) return base.Write(writer);
            var text = PluginBackend.SolidText.Write(solid, out var changes);
            foreach (var change in changes) writer.AddMessage($"Internalised solid: {change}", GH_Message_Type.warning);
            if (text == null) return false;
            writer.SetString(TextKey, text);
            return true;
        }

        public override bool Read(GH_IReader reader)
        {
            Value = null;
            _mesh = null;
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

        public BoundingBox ClippingBox => Mesh()?.GetBoundingBox(false) ?? BoundingBox.Empty;

        public void DrawViewportMeshes(GH_PreviewMeshArgs args)
        {
            var mesh = Mesh();
            if (mesh != null) args.Pipeline.DrawMeshShaded(mesh, args.Material);
        }

        public void DrawViewportWires(GH_PreviewWireArgs args)
        {
            if (!Grasshopper.CentralSettings.PreviewMeshEdges) return;
            var mesh = Mesh();
            if (mesh != null) args.Pipeline.DrawMeshWires(mesh, args.Color, args.Thickness);
        }
    }
}
