using GH_IO.Serialization;
using Grasshopper.Kernel;
using Grasshopper.Kernel.Types;
using IfcHopper.Core.Model;
using Rhino.Geometry;

namespace IfcHopper.Types
{
    /// <summary>
    /// Placement input value: a world plane in document units, optionally linked to a position along an alignment.
    /// Converting it to a plane drops the link.
    /// </summary>
    public class PlacementGoo : GH_Goo<Plane>, IGH_PreviewData
    {
        public PlacementGoo() { Value = Plane.Unset; }

        public PlacementGoo(Plane value) : base(value) { }

        /// <param name="value">World plane of <paramref name="placement"/> in document units.</param>
        /// <param name="placement">Placement along an alignment.</param>
        internal PlacementGoo(Plane value, Placement placement) : base(value) { Linked = placement; }

        /// <summary>The placement (metres) with its position along an alignment; null for a free placement, which only has the plane.</summary>
        internal Placement Linked { get; private set; }

        public override Plane Value
        {
            get => base.Value;
            set
            {
                base.Value = value;
                Linked = null;
            }
        }

        public override bool IsValid => Value.IsValid;

        public override string TypeName => "IFC Placement";

        public override string TypeDescription => "IfcHopper placement: a world plane in document units, or a position along an alignment.";

        public override IGH_Goo Duplicate() => new PlacementGoo(Value, Linked);
        public override string ToString() => !IsValid ? "Null Placement" : Linked == null ? $"Placement {new GH_Plane(Value)}"
            : $"Linear Placement on '{Linked.Linear.Alignment?.Name}' {new GH_Plane(Value)}";

        public override bool CastFrom(object source)
        {
            if (source is PlacementGoo goo)
            {
                Value = goo.Value;
                Linked = goo.Linked;
                return true;
            }
            var plane = Plane.Unset;
            if (!GH_Convert.ToPlane(source, ref plane, GH_Conversion.Both)) return false;
            Value = plane;
            return true;
        }

        public override bool CastTo<Q>(ref Q target)
        {
            if (typeof(Q) == typeof(GH_Plane) || typeof(Q) == typeof(IGH_GeometricGoo))
            {
                target = (Q)(object)new GH_Plane(Value);
                return true;
            }
            if (typeof(Q) == typeof(Plane))
            {
                target = (Q)(object)Value;
                return true;
            }
            return false;
        }

        // Stored like a plane, so values internalised in the former plane inputs still load.
        public override bool Write(GH_IWriter writer)
        {
            if (Linked != null)
                writer.AddMessage("The link of a linear placement to its alignment cannot be internalised; only its plane is saved. Keep it connected to the component that supplies it.", GH_Message_Type.warning);
            return new GH_Plane(Value).Write(writer);
        }

        public override bool Read(GH_IReader reader)
        {
            var plane = new GH_Plane();
            if (!plane.Read(reader)) return false;
            Value = plane.Value;
            return true;
        }

        public BoundingBox ClippingBox => new GH_Plane(Value).ClippingBox;

        public void DrawViewportWires(GH_PreviewWireArgs args) => new GH_Plane(Value).DrawViewportWires(args);

        public void DrawViewportMeshes(GH_PreviewMeshArgs args) { }
    }
}
