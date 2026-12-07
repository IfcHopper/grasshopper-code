using IfcHopper.Core.Model;

namespace IfcHopper.Types
{
    public class ModelGoo : IfcHopperGoo<IfcHopperModel>
    {
        public ModelGoo() { }
        public ModelGoo(IfcHopperModel value) : base(value) { }
        public override bool IsValid => Value?.Project != null;

        public override string TypeName => "IFC Model";

        public override string TypeDescription => "IfcHopper model, ready to be written to IFC. Keep this value wired; it cannot be saved as internalised data.";

        protected override string Label => $"IfcHopper Model: {Value.Project?.Name}";
    }
}
