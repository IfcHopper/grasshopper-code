using IfcHopper.Core.Model;

namespace IfcHopper.Types
{
    public class AlignmentLayoutGoo : IfcHopperGoo<AlignmentLayout>
    {
        public AlignmentLayoutGoo() { }
        public AlignmentLayoutGoo(AlignmentLayout value) : base(value) { }
        public override string TypeName => "IFC Alignment Layout";

        public override string TypeDescription => "Horizontal, vertical or cant layout of an alignment.";

        protected override string Label => $"{Value.Kind} layout ({Value.AllSegments.Count} segments)";
    }
}
