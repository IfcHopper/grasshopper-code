using IfcHopper.Core.Model;

namespace IfcHopper.Types
{
    public class ProjectGoo : IfcHopperGoo<Project>
    {
        public ProjectGoo() { }
        public ProjectGoo(Project value) : base(value) { }
        public override string TypeName => "IFC Project";

        public override string TypeDescription => "IfcHopper project (IfcProject).";

        protected override string Label => $"IfcProject: {Value.Name}";
    }
}
