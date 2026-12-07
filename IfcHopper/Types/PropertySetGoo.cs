using IfcHopper.Core.Model;

namespace IfcHopper.Types
{
    /// <summary>Property or quantity set wrapper (IfcPropertySet or IfcElementQuantity).</summary>
    public class PropertySetGoo : IfcHopperGoo<PropertySetDefinition>
    {
        public PropertySetGoo() { }
        public PropertySetGoo(PropertySetDefinition value) : base(value) { }
        public override string TypeName => "IFC Property Set";

        public override string TypeDescription => "IfcHopper property set (IfcPropertySet) or quantity set (IfcElementQuantity).";

        protected override string Label => $"{Value.IfcClass}: {Value}{(Value.FromType ? " from type" : "")}";
    }
}
