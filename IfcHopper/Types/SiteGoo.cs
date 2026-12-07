using IfcHopper.Core.Model;

namespace IfcHopper.Types
{
    public class SiteGoo : IfcHopperGoo<Site>
    {
        public SiteGoo() { }
        public SiteGoo(Site value) : base(value) { }
        public override string TypeName => "IFC Site";

        public override string TypeDescription => "IfcHopper site (IfcSite).";

        protected override string Label => $"IfcSite: {Value.Name}";
    }
}
