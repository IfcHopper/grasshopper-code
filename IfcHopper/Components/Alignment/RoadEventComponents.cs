using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using Grasshopper.Kernel;
using IfcHopper.Core.Model;
using IfcHopper.Types;

namespace IfcHopper.Components
{
    /// <summary>
    /// Width and superelevation events: referents of their type with their property set, made like those of the Referent component. Inputs: Name,
    /// Description, Distance, Side, the values of the event, Station, Property Sets, Classifications, GlobalId.
    /// </summary>
    public abstract class RoadEventComponentBase : CollapsibleComponent
    {
        protected RoadEventComponentBase(string name, string nickname, string description)
          : base(name, nickname, description + " Connect it to the Referents input of Alignment, which places it, and to Road Edges for the edges. Give lists to make several.",
              ComponentCategory.Tab, ComponentCategory.Alignment)
        {
        }

        public override GH_Exposure Exposure => GH_Exposure.primary;

        protected abstract string DefaultName { get; }

        /// <summary>Registers the inputs with the values of the event, after Side.</summary>
        protected abstract void RegisterValueInputs(GH_InputParamManager pManager);

        /// <summary>The event; null, with an error, when its values are invalid.</summary>
        private protected abstract Referent Create(IGH_DataAccess DA, string name, double distance, EventSide side, DocumentUnits units);

        protected override void RegisterInputParams(GH_InputParamManager pManager)
        {
            pManager.AddTextParameter("Name", "N", "Event name.", GH_ParamAccess.item, DefaultName);
            pManager[pManager.AddTextParameter("Description", "D", "Event description.", GH_ParamAccess.item)].Optional = true;
            pManager.AddNumberParameter("Distance", "Di", "Distance along the horizontal curve of the alignment in document units, from 0 at its start.", GH_ParamAccess.item);
            pManager.AddTextParameter("Side", "Si", "Side of the line: LEFT, RIGHT, or BOTH for the same value on each side.", GH_ParamAccess.item, "BOTH");
            RegisterValueInputs(pManager);
            pManager[pManager.AddNumberParameter("Station", "St", "Station value at this point in document units (Pset_Stationing). Empty: none.", GH_ParamAccess.item)].Optional = true;
            pManager[pManager.AddParameter(new PropertySetParam(), ComponentPropertySets.Name, ComponentPropertySets.NickName, ComponentPropertySets.Description, GH_ParamAccess.list)].Optional = true;
            ComponentClassifications.RegisterInput(this, ComponentClassifications.Description);
            pManager[pManager.AddTextParameter(ComponentGlobalId.Name, ComponentGlobalId.NickName,
                "IFC GlobalId (22 characters) or GUID. Empty: a stable id derived from this component, the solve iteration index and the alignment, so one event can be used in several alignments.", GH_ParamAccess.item)].Optional = true;
        }

        protected override void RegisterOutputParams(GH_OutputParamManager pManager)
        {
            pManager.AddParameter(new ReferentParam(), "Referent", "Re", "IfcHopper referent. It gets its placement in the alignment: see Deconstruct Alignment.", GH_ParamAccess.item);
        }

        protected override void SolveInstance(IGH_DataAccess DA)
        {
            string description = null, sideText = null, id = null;
            double distance = 0, station = 0;
            if (!TryReadName(DA, 0, out string name) || !DA.GetData(2, ref distance) || !DA.GetData(3, ref sideText)) return;
            DA.GetData(1, ref description);
            if (!TryReadSide(sideText, out var side))
            {
                AddRuntimeMessage(GH_RuntimeMessageLevel.Error, $"Side '{sideText}' is not LEFT, RIGHT or BOTH.");
                return;
            }

            var units = DocumentUnits.For(this);
            try
            {
                var referent = Create(DA, name, units.ToMetres(distance), side, units);
                if (referent == null) return;
                referent.Description = ComponentInputs.NormalizeText(description);
                int stationIndex = Params.IndexOfInputParam("Station"), idIndex = Params.IndexOfInputParam(ComponentGlobalId.Name);
                if (DA.GetData(idIndex, ref id) && !string.IsNullOrWhiteSpace(id))
                {
                    referent.GlobalId = ComponentGlobalId.Resolve(this, DA, idIndex);
                    if (referent.GlobalId == null) return;
                }
                else referent.IdSeed = $"{InstanceGuid:N}/{DA.Iteration}";
                ComponentPropertySets.Apply(this, DA, Params.IndexOfInputParam(ComponentPropertySets.Name), referent);
                ComponentClassifications.Apply(this, DA, referent);
                if (DA.GetData(stationIndex, ref station)) referent.SetStation(units.ToMetres(station));
                DA.SetData(0, new ReferentGoo(referent));
            }
            catch (ArgumentException error)
            {
                AddRuntimeMessage(GH_RuntimeMessageLevel.Error, error.Message);
            }
        }

        internal static bool TryReadSide(string text, out EventSide side) => Enum.TryParse((text ?? "").Trim(), true, out side) && Enum.IsDefined(typeof(EventSide), side);
    }

    public class WidthEventComponent : RoadEventComponentBase
    {
        public WidthEventComponent()
          : base("Width Event", "WidthEvent",
              "The width of a road at a distance along its alignment, on one side or both (IfcReferent WIDTHEVENT with Pset_Width).")
        {
        }

        protected override string DefaultName => "Width";

        protected override void RegisterValueInputs(GH_InputParamManager pManager)
        {
            pManager.AddNumberParameter("Width", "W", "Width from the line in document units: on the side, or on each side for BOTH (Pset_Width NominalWidth).", GH_ParamAccess.item);
            pManager.AddTextParameter("Transition", "Tr", "How the width changes from the previous width event to this one: LINEAR, or CONST to keep the previous width up to here and change it at once.", GH_ParamAccess.item, "LINEAR");
        }

        private protected override Referent Create(IGH_DataAccess DA, string name, double distance, EventSide side, DocumentUnits units)
        {
            double width = 0;
            string text = null;
            if (!DA.GetData(4, ref width) || !DA.GetData(5, ref text)) return null;
            WidthTransition transition;
            switch ((text ?? "").Trim().ToUpperInvariant())
            {
                case "LINEAR": transition = WidthTransition.Linear; break;
                case "CONST":
                case "CONSTANT": transition = WidthTransition.Constant; break;
                default:
                    AddRuntimeMessage(GH_RuntimeMessageLevel.Error, $"Transition '{text}' is not LINEAR or CONST.");
                    return null;
            }
            return Referent.NewWidthEvent(name, distance, side, units.ToMetres(width), transition);
        }

        protected override Bitmap Icon => Properties.Resources.WidthEvent;

        public override Guid ComponentGuid => new Guid("7ee84710-9572-42c0-a937-8d4982e9fda0");
    }

    public class SuperelevationEventComponent : RoadEventComponentBase
    {
        public SuperelevationEventComponent()
          : base("Superelevation Event", "SuperEvent",
              "The cross slope of a road at a distance along its alignment, on one side or both (IfcReferent SUPERELEVATIONEVENT with Pset_Superelevation). It changes linearly between events.")
        {
        }

        protected override string DefaultName => "Superelevation";

        protected override void RegisterValueInputs(GH_InputParamManager pManager)
        {
            pManager.AddNumberParameter("Superelevation", "SE", "Cross slope as a ratio, positive rising away from the line: -0.025 falls 2.5 % towards the edge. IFC does not say which way is positive.", GH_ParamAccess.item);
        }

        private protected override Referent Create(IGH_DataAccess DA, string name, double distance, EventSide side, DocumentUnits units)
        {
            double slope = 0;
            return DA.GetData(4, ref slope) ? Referent.NewSuperelevationEvent(name, distance, side, slope) : null;
        }

        protected override Bitmap Icon => Properties.Resources.SuperelevationEvent;

        public override Guid ComponentGuid => new Guid("371a6fc9-9bb8-453e-84b1-710887343697");
    }

    /// <summary>The edges of a road as offset alignments, from its width and superelevation events.</summary>
    public class RoadEdgesComponent : CollapsibleComponent
    {
        public RoadEdgesComponent()
          : base("Road Edges", "RoadEdges",
              "The left and right edges of a road as offset alignments, from its width and superelevation events: the width on each side, and the width times the cross slope in height. " +
              "Connect the events to the Referents input of the road's Alignment too, and the edges to its Alignments input.",
              ComponentCategory.Tab, ComponentCategory.Alignment)
        {
        }

        public override GH_Exposure Exposure => GH_Exposure.primary;

        protected override void RegisterInputParams(GH_InputParamManager pManager)
        {
            pManager.AddParameter(new ReferentParam(), "Referents", "Re", "Referents of the road; its width and superelevation events give the edges, others are left out.", GH_ParamAccess.list);
            pManager.AddTextParameter("Left Name", "LN", "Name of the left edge.", GH_ParamAccess.item, "Left edge");
            pManager.AddTextParameter("Right Name", "RN", "Name of the right edge.", GH_ParamAccess.item, "Right edge");
            pManager[pManager.AddTextParameter("Type", "T", "Type of both edges, e.g. Edge. Written as USERDEFINED with the value as object type.", GH_ParamAccess.item)].Optional = true;
        }

        protected override void RegisterOutputParams(GH_OutputParamManager pManager)
        {
            pManager.AddParameter(new AlignmentParam(), "Left", "L", "The left edge as an offset alignment; empty without width events for the left side.", GH_ParamAccess.item);
            pManager.AddParameter(new AlignmentParam(), "Right", "R", "The right edge as an offset alignment; empty without width events for the right side.", GH_ParamAccess.item);
        }

        protected override void SolveInstance(IGH_DataAccess DA)
        {
            string type = null;
            if (!TryReadName(DA, 1, out string leftName) || !TryReadName(DA, 2, out string rightName)) return;
            DA.GetData(3, ref type);
            var referents = ComponentInputs.ValidItems<Referent>(DA, 0).ToList();
            var units = DocumentUnits.For(this);
            (AlignmentOffsets Left, AlignmentOffsets Right) edges;
            try { edges = RoadEdges.Of(referents, units.ToleranceMetres); }
            catch (ArgumentException error)
            {
                AddRuntimeMessage(GH_RuntimeMessageLevel.Error, error.Message);
                return;
            }
            if (edges.Left == null && edges.Right == null)
            {
                AddRuntimeMessage(GH_RuntimeMessageLevel.Warning, "There are no width events with a distance along: connect Width Event.");
                return;
            }
            Output(0, leftName, edges.Left);
            Output(1, rightName, edges.Right);

            void Output(int index, string name, AlignmentOffsets offsets)
            {
                if (offsets == null) return;
                // Stable ids, as other components derive them, so that writing in place again edits the edges instead of replacing them.
                var edge = new Alignment(name, offsets) { GlobalId = GlobalIds.FromSeed($"{InstanceGuid:N}/{DA.Iteration}/{(index == 0 ? "left" : "right")}") };
                edge.SetType(type);
                DA.SetData(index, new AlignmentGoo(edge));
            }
        }

        protected override Bitmap Icon => Properties.Resources.RoadEdges;

        public override Guid ComponentGuid => new Guid("e9b13ad0-c8d3-43a8-ab23-b94d49428b8e");
    }
}
