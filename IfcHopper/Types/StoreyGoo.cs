using IfcHopper.Core.Model;

namespace IfcHopper.Types
{
    public class StoreyGoo : IfcHopperGoo<Storey>
    {
        public StoreyGoo() { }
        public StoreyGoo(Storey value) : base(value) { }
        public override string TypeName => "IFC Storey";

        public override string TypeDescription => "IfcHopper building storey (IfcBuildingStorey).";

        protected override string Label => $"IfcBuildingStorey: {Value.Name}";
    }
}
