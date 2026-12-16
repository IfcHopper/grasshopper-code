using IfcHopper.Core.Model;

namespace IfcHopper.Types
{
    public class ReferentGoo : IfcHopperGoo<Referent>
    {
        public ReferentGoo() { }
        public ReferentGoo(Referent value) : base(value) { }
        public override string TypeName => "IFC Referent";

        public override string TypeDescription => "IfcHopper referent (IfcReferent): a point along an alignment.";

        protected override string Label => $"IfcReferent: {Value.Name}";
    }
}
