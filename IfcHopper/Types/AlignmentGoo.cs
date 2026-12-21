using IfcHopper.Core.Model;

namespace IfcHopper.Types
{
    public class AlignmentGoo : IfcHopperGoo<Alignment>
    {
        public AlignmentGoo() { }
        public AlignmentGoo(Alignment value) : base(value) { }
        public override string TypeName => "IFC Alignment";

        public override string TypeDescription => "IfcHopper alignment (IfcAlignment).";

        protected override string Label => $"IfcAlignment: {Value.Name}";
    }
}
