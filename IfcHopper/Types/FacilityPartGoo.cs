using IfcHopper.Core.Model;

namespace IfcHopper.Types
{
    public class FacilityPartGoo : IfcHopperGoo<FacilityPart>
    {
        public FacilityPartGoo() { }
        public FacilityPartGoo(FacilityPart value) : base(value) { }
        public override string TypeName => "IFC Facility Part";

        public override string TypeDescription => "IfcHopper facility part (IfcRoadPart, IfcBridgePart, IfcRailwayPart, IfcMarinePart, IfcFacilityPartCommon).";

        protected override string Label => $"{Value.IfcClass}: {Value.Name}";
    }
}
