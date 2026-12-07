using System.Collections.Generic;
using IfcHopper.Core.IO;

namespace IfcHopper.Core.Model
{
    /// <summary>A space (IfcSpace) in a site, facility, storey, facility part or another space.</summary>
    public class Space : TypedModelObject
    {
        public const string DefaultName = "Hopper Space";

        public override IReadOnlyList<string> PredefinedTypes => IfcBackend.Schema.GetPredefinedTypes("IfcSpace");

        /// <summary>Nested spaces (partial spaces).</summary>
        public ChildView<Space> Spaces => new ChildView<Space>(this);
        public ChildView<Element> Elements => new ChildView<Element>(this);

        public Space(string name = DefaultName) : base(name) { }
    }
}
