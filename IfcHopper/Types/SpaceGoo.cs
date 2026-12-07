using IfcHopper.Core.Model;

namespace IfcHopper.Types
{
    public class SpaceGoo : IfcHopperGoo<Space>
    {
        public SpaceGoo() { }
        public SpaceGoo(Space value) : base(value) { }
        public override string TypeName => "IFC Space";

        public override string TypeDescription => "IfcHopper space (IfcSpace).";

        protected override string Label => $"IfcSpace: {Value.Name}";
    }
}
