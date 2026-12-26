using System;
using System.Collections.Generic;
using System.Linq;
using Grasshopper.Kernel;
using Grasshopper.Kernel.Parameters;
using IfcHopper.Core.Model;
using Rhino.Geometry;

namespace IfcHopper.Components
{
    /// <summary>The Axis and Footprint inputs and outputs of objects (step 9 of the 1.2 design): world curves in document units.</summary>
    internal static class ComponentCurves
    {
        public const string AxisName = "Axis";
        public const string AxisNickName = "Ax";
        public const string FootprintName = "Footprint";
        public const string FootprintNickName = "FP";

        private const string AxisText = "Curves along the object (IFC Axis representation), in world coordinates and document units. Written as 2D curves when they lie in the XY plane of the placement, else as 3D curves.";
        private const string FootprintText = "Planar curves outlining the object seen from above (IFC FootPrint representation), in world coordinates and document units. They must lie in the XY plane of the placement.";

        /// <summary>Adds the Axis and Footprint inputs; call from RegisterInputParams.</summary>
        /// <param name="modify">True for Modify Object: unconnected inputs keep the curves.</param>
        public static void RegisterInputs(GH_Component component, bool modify)
        {
            var note = modify ? " Unconnected: unchanged (they move with a new placement). Connected but empty: removes them." : "";
            component.Params.RegisterInputParam(new Param_Curve { Name = AxisName, NickName = AxisNickName, Description = AxisText + note, Access = GH_ParamAccess.list, Optional = true });
            component.Params.RegisterInputParam(new Param_Curve { Name = FootprintName, NickName = FootprintNickName, Description = FootprintText + note, Access = GH_ParamAccess.list, Optional = true });
        }

        /// <summary>Adds the Axis and Footprint outputs; call from RegisterOutputParams.</summary>
        public static void RegisterOutputs(GH_Component component)
        {
            component.Params.RegisterOutputParam(new Param_Curve { Name = AxisName, NickName = AxisNickName, Description = "Curves along the object (IFC Axis representation), in world coordinates and document units.", Access = GH_ParamAccess.list });
            component.Params.RegisterOutputParam(new Param_Curve { Name = FootprintName, NickName = FootprintNickName, Description = "Planar curves outlining the object seen from above (IFC FootPrint representation), in world coordinates and document units.", Access = GH_ParamAccess.list });
        }

        /// <summary>The curves of the input named <paramref name="name"/> in metres; null when a curve is invalid (with an error).</summary>
        public static List<CompositeCurve> Read(GH_Component component, IGH_DataAccess DA, string name)
        {
            var index = component.Params.IndexOfInputParam(name);
            var curves = new List<Curve>();
            DA.GetDataList(index, curves);
            curves.RemoveAll(c => c == null);
            if (curves.Any(c => !c.IsValid))
            {
                component.AddRuntimeMessage(GH_RuntimeMessageLevel.Error, $"{name} has an invalid curve.");
                return null;
            }
            var units = DocumentUnits.For(component);
            var tolerance = Math.Max(units.FromMetres(units.ToleranceMetres), 1e-9);
            return curves.Select(c => ProfileCurves.ToCore3D(c, units, tolerance)).ToList();
        }

        /// <summary>Whether the input named <paramref name="name"/> is connected or has values.</summary>
        public static bool IsSupplied(GH_Component component, string name) => ComponentInputs.IsSupplied(component.Params.Input[component.Params.IndexOfInputParam(name)]);

        /// <summary>
        /// False, with an error, when a footprint curve does not lie in the XY plane of the element's placement. An element without a
        /// placement takes its parent's, so its footprint is checked when written.
        /// </summary>
        public static bool CheckFootprint(GH_Component component, Element element)
        {
            if (element.Placement == null || element.Footprint.All(c => PlanarCurves.InXYPlane(c, element.Placement))) return true;
            component.AddRuntimeMessage(GH_RuntimeMessageLevel.Error, "Footprint curves must lie in the XY plane of the placement.");
            return false;
        }

        /// <summary>Sets the Axis and Footprint outputs from the element.</summary>
        public static void SetOutputs(GH_Component component, IGH_DataAccess DA, Element element)
        {
            var units = DocumentUnits.For(component);
            DA.SetDataList(component.Params.IndexOfOutputParam(AxisName), element.Axis.Select(c => ProfileCurves.ToRhino(c, units)));
            DA.SetDataList(component.Params.IndexOfOutputParam(FootprintName), element.Footprint.Select(c => ProfileCurves.ToRhino(c, units)));
        }
    }
}
