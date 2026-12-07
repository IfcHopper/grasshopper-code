using System.Collections.Generic;
using Grasshopper.Kernel;
using Grasshopper.Kernel.Types;
using IfcHopper.Components;

namespace IfcHopper.Types
{
    /// <summary>Common registration for ordinary IfcHopper value parameters.</summary>
    public abstract class IfcParam<TGoo> : GH_Param<TGoo> where TGoo : class, IGH_Goo
    {
        private readonly GH_Exposure _exposure;

        protected IfcParam(string name, string nickname, string description, GH_Exposure exposure)
            : base(name, nickname, description, ComponentCategory.Tab, ComponentCategory.Params, GH_ParamAccess.item)
        {
            _exposure = exposure;
        }

        public override GH_Exposure Exposure => _exposure;
    }

    /// <summary>Parameters whose values come from IfcHopper components and can be internalised.</summary>
    public abstract class IfcPersistentParam<TGoo> : GH_PersistentParam<TGoo> where TGoo : class, IGH_Goo
    {
        private readonly GH_Exposure _exposure;

        protected IfcPersistentParam(string name, string nickname, string description, GH_Exposure exposure)
            : base(name, nickname, description, ComponentCategory.Tab, ComponentCategory.Params)
        {
            _exposure = exposure;
        }

        public override GH_Exposure Exposure => _exposure;
        protected override GH_GetterResult Prompt_Singular(ref TGoo value) => GH_GetterResult.cancel;
        protected override GH_GetterResult Prompt_Plural(ref List<TGoo> values) => GH_GetterResult.cancel;
    }
}
