using System;
using System.Drawing;
using Grasshopper.Kernel;
using Grasshopper.Kernel.Types;
using IfcHopper.Core.Model;
using IfcHopper.Types;
using Rhino.Geometry;

namespace IfcHopper.Components
{
    public class LinearPlacementComponent : CollapsibleComponent
    {
        private static class Input
        {
            public const int Alignment = 0;
            public const int Distance = 1;
            public const int Lateral = 2;
            public const int Vertical = 3;
            public const int Axes = 4;
            public const int FollowCant = 5;
        }

        public LinearPlacementComponent()
          : base("Linear Placement", "LinPlace",
              "Placement at a distance along an alignment (IfcLinearPlacement). Connect it to a Placement input: the object stays linked to the alignment when it is " +
              "written to the IFC4X3 file that contains the alignment. The placement also converts to a plane, e.g. to orient geometry.",
              ComponentCategory.Tab, ComponentCategory.Alignment)
        {
        }

        protected override void RegisterInputParams(GH_InputParamManager pManager)
        {
            pManager.AddParameter(new AlignmentParam(), "Alignment", "Al", "IfcHopper alignment of the model the object is in.", GH_ParamAccess.item);
            pManager.AddNumberParameter("Distance", "Di", "Distance along the horizontal curve of the alignment in document units. This is not the station value.", GH_ParamAccess.item);
            pManager.AddNumberParameter("Lateral", "La", "Horizontal offset in document units, positive to the left.", GH_ParamAccess.item, 0.0);
            pManager.AddNumberParameter("Vertical", "Ve", "Vertical offset in document units, positive upwards.", GH_ParamAccess.item, 0.0);
            pManager[pManager.AddPlaneParameter("Axes", "Ax",
                "Orientation relative to the alignment: in this plane, world X is the direction of the alignment, Y its left and Z up. The origin is ignored. Empty: X along the alignment, level.", GH_ParamAccess.item)].Optional = true;
            pManager.AddBooleanParameter("Follow Cant", "FC",
                "True: raised and tilted with the cant, e.g. for sleepers. False: upright at the height of the vertical layout, e.g. for signals. No effect without cant.", GH_ParamAccess.item, false);
        }

        protected override void RegisterOutputParams(GH_OutputParamManager pManager)
        {
            pManager.AddParameter(new PlacementParam(), "Placement", "Pl", "Placement linked to the alignment.", GH_ParamAccess.item);
        }

        protected override void SolveInstance(IGH_DataAccess DA)
        {
            AlignmentGoo goo = null;
            double distance = 0, lateral = 0, vertical = 0;
            var followCant = false;
            if (!ComponentInputs.TryGetValid(DA, Input.Alignment, ref goo) || !DA.GetData(Input.Distance, ref distance) ||
                !DA.GetData(Input.Lateral, ref lateral) || !DA.GetData(Input.Vertical, ref vertical) || !DA.GetData(Input.FollowCant, ref followCant)) return;

            var units = DocumentUnits.For(this);
            GH_Plane axes = null;
            var orientation = ComponentInputs.TryGetValid(DA, Input.Axes, ref axes) ? units.ToPlacement(axes.Value) : null;

            var alignment = goo.Value;
            Placement placement;
            try
            {
                placement = LinearPlacement.Place(alignment, units.ToMetres(distance), units.ToMetres(lateral), units.ToMetres(vertical), orientation, followCant);
            }
            catch (Exception error) when (error is ArgumentException || error is InvalidOperationException)
            {
                AddRuntimeMessage(GH_RuntimeMessageLevel.Error, error.Message);
                return;
            }
            var length = units.FromMetres(alignment.Path.Length);
            // Distances computed from the length may exceed it by rounding.
            if (units.ToMetres(distance) < -1e-6 || units.ToMetres(distance) > alignment.Path.Length + 1e-6)
                AddRuntimeMessage(GH_RuntimeMessageLevel.Warning, $"Distance {distance:0.###} is outside alignment '{alignment.Name}' (0 to {length:0.###}); the position is on its end tangent.");
            DA.SetData(0, new PlacementGoo(units.ToPlane(placement), placement));
        }

        protected override Bitmap Icon => Properties.Resources.LinearPlacement;

        public override Guid ComponentGuid => new Guid("0d06f50c-0e4e-4e0a-981e-62a626bb3c86");
    }
}
