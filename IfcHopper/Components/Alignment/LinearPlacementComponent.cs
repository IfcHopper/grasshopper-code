using System;
using System.Collections.Generic;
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
            public const int Station = 6;
            public const int Perpendicular = 7;
        }

        public LinearPlacementComponent()
          : base("Linear Placement", "LinPlace",
              "Placement at a distance or a station along an alignment (IfcLinearPlacement). Connect it to a Placement input: the object stays linked to the alignment in IFC4X3 files. " +
              "The alignment must be in the same project. The placement also converts to a plane, e.g. to orient geometry.",
              ComponentCategory.Tab, ComponentCategory.Alignment)
        {
        }

        protected override void RegisterInputParams(GH_InputParamManager pManager)
        {
            pManager.AddParameter(new AlignmentParam(), "Alignment", "Al", "IfcHopper alignment of the model the object is in.", GH_ParamAccess.item);
            pManager[pManager.AddNumberParameter("Distance", "Di", "Distance along the horizontal curve of the alignment in document units, from its start. This is not the station value: give that to Station instead.", GH_ParamAccess.item)].Optional = true;
            pManager.AddNumberParameter("Lateral", "La", "Horizontal offset in document units, positive to the left.", GH_ParamAccess.item, 0.0);
            pManager.AddNumberParameter("Vertical", "Ve", "Vertical offset in document units, positive upwards, perpendicular to the alignment or straight up: see Perpendicular.", GH_ParamAccess.item, 0.0);
            pManager[pManager.AddPlaneParameter("Axes", "Ax",
                "Orientation relative to the alignment: in this plane, world X is the direction of the alignment, Y its left and Z up. The origin is ignored. Empty: X along the alignment, level.", GH_ParamAccess.item)].Optional = true;
            pManager.AddBooleanParameter("Follow Cant", "FC",
                "True: raised and tilted with the cant, e.g. for sleepers. False: upright at the height of the vertical layout, e.g. for signals. No effect without cant.", GH_ParamAccess.item, false);
            pManager[pManager.AddNumberParameter("Station", "St",
                "Station value in document units, instead of Distance. Stations come from the referents of the alignment with a station (e.g. Start Station), including jumps; without them the station is the distance. " +
                "A station that a jump skips is an error; one that a jump back repeats takes the first place, with a warning.", GH_ParamAccess.item)].Optional = true;
            pManager[pManager.AddBooleanParameter(ComponentAlignments.Perpendicular, ComponentAlignments.PerpendicularNickName, ComponentAlignments.PerpendicularDescription, GH_ParamAccess.item, true)].Optional = true;
        }

        protected override void RegisterOutputParams(GH_OutputParamManager pManager)
        {
            pManager.AddParameter(new PlacementParam(), "Placement", "Pl", "Placement linked to the alignment.", GH_ParamAccess.item);
        }

        protected override void SolveInstance(IGH_DataAccess DA)
        {
            AlignmentGoo goo = null;
            double distance = 0, station = 0, lateral = 0, vertical = 0;
            bool followCant = false, perpendicular = true;
            if (!ComponentInputs.TryGetValid(DA, Input.Alignment, ref goo) ||
                !DA.GetData(Input.Lateral, ref lateral) || !DA.GetData(Input.Vertical, ref vertical) || !DA.GetData(Input.FollowCant, ref followCant)) return;
            var hasDistance = DA.GetData(Input.Distance, ref distance);
            var hasStation = DA.GetData(Input.Station, ref station);
            DA.GetData(Input.Perpendicular, ref perpendicular);
            if (hasDistance == hasStation)
            {
                AddRuntimeMessage(hasDistance ? GH_RuntimeMessageLevel.Error : GH_RuntimeMessageLevel.Warning,
                    hasDistance ? "Give a Distance or a Station, not both." : "Give a Distance or a Station along the alignment.");
                return;
            }

            var units = DocumentUnits.For(this);
            if (hasStation && !TryDistanceOf(goo.Value, units, station, out distance)) return;
            GH_Plane axes = null;
            var orientation = ComponentInputs.TryGetValid(DA, Input.Axes, ref axes) ? units.ToPlacement(axes.Value) : null;

            var alignment = goo.Value;
            Placement placement;
            try
            {
                placement = LinearPlacement.Place(alignment, units.ToMetres(distance), units.ToMetres(lateral), units.ToMetres(vertical), orientation, followCant,
                    perpendicular ? VerticalOffsetDirection.Perpendicular : VerticalOffsetDirection.StraightUp);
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

        /// <summary>The distance of a station in document units; false, with a message, when the alignment does not have it.</summary>
        private bool TryDistanceOf(Alignment alignment, DocumentUnits units, double station, out double distance)
        {
            distance = 0;
            IReadOnlyList<double> distances;
            try
            {
                distances = Stationing.Of(alignment).DistancesOf(units.ToMetres(station));
            }
            catch (ArgumentException error)
            {
                AddRuntimeMessage(GH_RuntimeMessageLevel.Error, error.Message);
                return false;
            }
            if (distances.Count == 0)
            {
                AddRuntimeMessage(GH_RuntimeMessageLevel.Error, $"Alignment '{alignment.Name}' has no station {station:0.###}: a jump in its stationing skips it.");
                return false;
            }
            if (distances.Count > 1)
                AddRuntimeMessage(GH_RuntimeMessageLevel.Warning,
                    $"Station {station:0.###} is at {distances.Count} places along alignment '{alignment.Name}', where its stationing jumps back; the first, at distance {units.FromMetres(distances[0]):0.###}, is used. Give the Distance to choose another.");
            distance = units.FromMetres(distances[0]);
            return true;
        }

        protected override Bitmap Icon => Properties.Resources.LinearPlacement;

        public override Guid ComponentGuid => new Guid("0d06f50c-0e4e-4e0a-981e-62a626bb3c86");
    }
}
