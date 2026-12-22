using System;
using System.Collections.Generic;
using System.Linq;
using GH_IO.Serialization;
using Grasshopper.Kernel;
using Grasshopper.Kernel.Types;
using IfcHopper.Core.Model;
using Rhino.Geometry;

namespace IfcHopper.Types
{
    /// <summary>
    /// Profile wrapper (IfcProfileDef): previews its curves in the world XY plane and can be internalised. Profiles are immutable, so
    /// copies share the Core value.
    /// </summary>
    /// <remarks>
    /// Saved as the versioned text of <see cref="Core.IO.IProfileText"/> (metres, so independent of the document units). Previews and
    /// casts use the units of the active Rhino document, as goo has no owner; a component's outputs use its own document.
    /// </remarks>
    public class ProfileGoo : IfcHopperGoo<Profile>, IGH_PreviewData
    {
        private const string TextKey = "IfcHopperProfile";
        private List<Curve> _curves;
        private double _curvesScale;

        public ProfileGoo() { }

        public ProfileGoo(Profile value) : base(value) { }

        public override string TypeName => "IFC Profile";

        public override string TypeDescription => "IfcHopper profile (IfcProfileDef): the cross section of swept solids, in the XY plane.";

        protected override string Label
        {
            get
            {
                var kind = Value is ParameterizedProfile p ? ProfileType.Of(p).Name : Value.GetType().Name.Replace("Profile", "");
                return Value.Name == null ? $"{kind} Profile" : $"{kind} Profile '{Value.Name}'";
            }
        }

        public override IGH_Goo Duplicate() => new ProfileGoo(Value);

        /// <summary>The curves in document units, kept until the units change.</summary>
        private List<Curve> Curves()
        {
            var units = DocumentUnits.Fallback;
            if (_curves == null || _curvesScale != units.MetresPerUnit)
            {
                _curves = Value == null ? new List<Curve>() : ProfileCurves.Of(Value, units);
                _curvesScale = units.MetresPerUnit;
            }
            return _curves;
        }

        public override bool CastFrom(object source)
        {
            if (source is ProfileGoo goo) source = goo.Value;
            return base.CastFrom(source);
        }

        /// <summary>Casts to its curve when it has exactly one (e.g. an outline without holes), in world XY and document units.</summary>
        public override bool CastTo<Q>(ref Q target)
        {
            if (Value != null && (typeof(Q) == typeof(GH_Curve) || typeof(Q) == typeof(Curve)) && Curves().Count == 1)
            {
                var curve = Curves()[0].DuplicateCurve();
                target = typeof(Q) == typeof(Curve) ? (Q)(object)curve : (Q)(object)new GH_Curve(curve);
                return true;
            }
            return base.CastTo(ref target);
        }

        public override bool Write(GH_IWriter writer)
        {
            if (Value == null) return true;
            writer.SetString(TextKey, PluginBackend.ProfileText.Write(Value, out var changes));
            foreach (var change in changes) writer.AddMessage($"Internalised profile: {change}", GH_Message_Type.warning);
            return true;
        }

        public override bool Read(GH_IReader reader)
        {
            Value = null;
            _curves = null;
            if (!reader.ItemExists(TextKey)) return true;
            try
            {
                Value = PluginBackend.ProfileText.Read(reader.GetString(TextKey));
                return true;
            }
            catch (FormatException e)
            {
                reader.AddMessage($"An internalised profile cannot be read: {e.Message}", GH_Message_Type.warning);
                return false;
            }
        }

        public BoundingBox ClippingBox
        {
            get
            {
                var box = BoundingBox.Empty;
                foreach (var curve in Curves()) box.Union(curve.GetBoundingBox(false));
                return box;
            }
        }

        public void DrawViewportWires(GH_PreviewWireArgs args)
        {
            foreach (var curve in Curves()) args.Pipeline.DrawCurve(curve, args.Color, args.Thickness);
        }

        public void DrawViewportMeshes(GH_PreviewMeshArgs args) { }
    }
}
