using System;
using System.Drawing;
using Grasshopper.Kernel;
using IfcHopper.Core.Model;
using IfcHopper.Types;

namespace IfcHopper.Components
{
    public class ReferentComponent : CollapsibleComponent
    {
        private static class Input
        {
            public const int Name = 0;
            public const int Description = 1;
            public const int Type = 2;
            public const int Distance = 3;
            public const int Station = 4;
            public const int PropertySets = 5;
            public const int GlobalId = 7;
        }

        public ReferentComponent()
          : base("Referent", "Referent",
              "A named point at a distance along an alignment (IfcReferent), e.g. a station or a landmark. Connect it to the Referents input of Alignment, which places it. Give lists to make several.",
              ComponentCategory.Tab, ComponentCategory.Alignment)
        {
        }

        protected override void RegisterInputParams(GH_InputParamManager pManager)
        {
            pManager.AddTextParameter("Name", "N", "Referent name, e.g. km 1+200.", GH_ParamAccess.item, "Referent");
            pManager[pManager.AddTextParameter("Description", "D", "Referent description.", GH_ParamAccess.item)].Optional = true;
            pManager.AddTextParameter("Type", "T", "Predefined type, e.g. STATION, KILOPOINT, MILEPOINT, LANDMARK, REFERENCEMARKER or INTERSECTION. Other values are written as object type (USERDEFINED).", GH_ParamAccess.item, Referent.StationType);
            pManager.AddNumberParameter("Distance", "Di", "Distance along the horizontal curve of the alignment in document units, from 0 at its start.", GH_ParamAccess.item);
            pManager[pManager.AddNumberParameter("Station", "St", "Station value at this point in document units (Pset_Stationing). It can differ from the distance, e.g. after a jump in the stationing. Empty: none.", GH_ParamAccess.item)].Optional = true;
            pManager[pManager.AddParameter(new PropertySetParam(), ComponentPropertySets.Name, ComponentPropertySets.NickName, ComponentPropertySets.Description, GH_ParamAccess.list)].Optional = true;
            ComponentClassifications.RegisterInput(this, ComponentClassifications.Description);
            pManager[pManager.AddTextParameter(ComponentGlobalId.Name, ComponentGlobalId.NickName,
                "IFC GlobalId (22 characters) or GUID. Empty: a stable id derived from this component, the solve iteration index and the alignment, so one referent can be used in several alignments.", GH_ParamAccess.item)].Optional = true;
        }

        protected override void RegisterOutputParams(GH_OutputParamManager pManager)
        {
            pManager.AddParameter(new ReferentParam(), "Referent", "Re", "IfcHopper referent. It gets its placement in the alignment: see Deconstruct Alignment.", GH_ParamAccess.item);
        }

        protected override void SolveInstance(IGH_DataAccess DA)
        {
            string description = null, type = null, id = null;
            double distance = 0, station = 0;
            if (!TryReadName(DA, Input.Name, out string name) || !DA.GetData(Input.Distance, ref distance)) return;
            DA.GetData(Input.Description, ref description);
            DA.GetData(Input.Type, ref type);

            var units = DocumentUnits.For(this);
            try
            {
                var referent = new Referent(name, units.ToMetres(distance)) { Description = ComponentInputs.NormalizeText(description) };
                if (!referent.SetType(type)) AddRuntimeMessage(GH_RuntimeMessageLevel.Remark, $"'{type}' is not a predefined type; written as USERDEFINED.");
                if (DA.GetData(Input.GlobalId, ref id) && !string.IsNullOrWhiteSpace(id))
                {
                    referent.GlobalId = ComponentGlobalId.Resolve(this, DA, Input.GlobalId);
                    if (referent.GlobalId == null) return;
                }
                else referent.IdSeed = $"{InstanceGuid:N}/{DA.Iteration}";
                ComponentPropertySets.Apply(this, DA, Input.PropertySets, referent);
                ComponentClassifications.Apply(this, DA, referent);
                // After the property sets: a Pset_Stationing given there keeps its other properties, e.g. IncomingStation.
                if (DA.GetData(Input.Station, ref station)) referent.SetStation(units.ToMetres(station));
                DA.SetData(0, new ReferentGoo(referent));
            }
            catch (ArgumentException error)
            {
                AddRuntimeMessage(GH_RuntimeMessageLevel.Error, error.Message);
            }
        }

        protected override Bitmap Icon => Properties.Resources.Referent;

        public override Guid ComponentGuid => new Guid("c4b07d1e-58f3-4a92-9e6d-2f71a80b3c65");
    }
}
