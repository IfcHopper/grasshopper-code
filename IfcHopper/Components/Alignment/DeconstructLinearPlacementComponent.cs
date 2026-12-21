using System;
using System.Drawing;
using Grasshopper.Kernel;
using IfcHopper.Core.Model;
using IfcHopper.Types;

namespace IfcHopper.Components
{
    public class DeconstructLinearPlacementComponent : CollapsibleComponent
    {
        public DeconstructLinearPlacementComponent()
          : base("Deconstruct Linear Placement", "DeLinPlace",
              "Deconstructs a placement along an alignment. The outputs match the inputs of Linear Placement.",
              ComponentCategory.Tab, ComponentCategory.Alignment)
        {
        }

        public override GH_Exposure Exposure => GH_Exposure.secondary;

        protected override void RegisterInputParams(GH_InputParamManager pManager)
        {
            pManager.AddParameter(new PlacementParam(), "Placement", "Pl", "Placement along an alignment, from the Linear Placement output of a Deconstruct component.", GH_ParamAccess.item);
        }

        protected override void RegisterOutputParams(GH_OutputParamManager pManager)
        {
            pManager.AddParameter(new AlignmentParam(), "Alignment", "Al", "Alignment the placement refers to.", GH_ParamAccess.item);
            pManager.AddNumberParameter("Distance", "Di", "Distance along the horizontal curve in document units.", GH_ParamAccess.item);
            pManager.AddNumberParameter("Lateral", "La", "Horizontal offset in document units, positive to the left.", GH_ParamAccess.item);
            pManager.AddNumberParameter("Vertical", "Ve", "Vertical offset in document units, positive upwards, perpendicular to the alignment or straight up: see Perpendicular.", GH_ParamAccess.item);
            pManager.AddPlaneParameter("Axes", "Ax", "Orientation relative to the alignment: X is its direction, Y its left and Z up.", GH_ParamAccess.item);
            pManager.AddBooleanParameter("Follow Cant", "FC", "True when the placement is raised and tilted with the cant.", GH_ParamAccess.item);
            pManager.AddNumberParameter("Station", "St", "Station value at the distance in document units, from the referents of the alignment with a station; the distance when there are none.", GH_ParamAccess.item);
            pManager.AddBooleanParameter(ComponentAlignments.Perpendicular, ComponentAlignments.PerpendicularNickName, "True when the vertical offset is perpendicular to the alignment, tilted back by its gradient; false when it is straight up.", GH_ParamAccess.item);
        }

        protected override void SolveInstance(IGH_DataAccess DA)
        {
            PlacementGoo goo = null;
            if (!ComponentInputs.TryGetValid(DA, 0, ref goo)) return;
            var linear = goo.Linked?.Linear;
            if (linear == null)
            {
                AddRuntimeMessage(GH_RuntimeMessageLevel.Warning, "This placement is not linked to an alignment.");
                return;
            }

            var units = DocumentUnits.For(this);
            DA.SetData(0, new AlignmentGoo(linear.Alignment));
            DA.SetData(1, units.FromMetres(linear.DistanceAlong));
            DA.SetData(2, units.FromMetres(linear.OffsetLateral));
            DA.SetData(3, units.FromMetres(linear.OffsetVertical));
            DA.SetData(4, units.ToPlane(linear.Axes ?? Placement.World));
            DA.SetData(5, linear.FollowsCant);
            DA.SetData(6, units.FromMetres(Stationing.Of(linear.Alignment).StationAt(linear.DistanceAlong)));
            DA.SetData(7, linear.VerticalDirection == VerticalOffsetDirection.Perpendicular);
        }

        protected override Bitmap Icon => Properties.Resources.DeconstructLinearPlacement;

        public override Guid ComponentGuid => new Guid("d9a6f7f3-2918-4492-8b5a-8045ecc0292f");
    }
}
