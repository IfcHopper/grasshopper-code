using System;
using System.Drawing;
using Grasshopper.Kernel;
using IfcHopper.Types;

namespace IfcHopper.Components
{
    public class DeconstructReferentComponent : DeconstructComponentBase
    {
        public DeconstructReferentComponent()
          : base("Deconstruct Referent", "DeReferent",
              "Deconstructs a referent: a station or another point along an alignment.",
              ComponentCategory.Alignment)
        {
        }

        public override GH_Exposure Exposure => GH_Exposure.secondary;

        protected override void RegisterInputParams(GH_InputParamManager pManager)
        {
            pManager.AddParameter(new ReferentParam(), "Referent", "Re", "IfcHopper referent.", GH_ParamAccess.item);
        }

        protected override void RegisterOutputParams(GH_OutputParamManager pManager)
        {
            RegisterCommonOutputs(pManager);
            pManager.AddTextParameter("Type", "T", "Predefined type (e.g. STATION), or the object type when user defined.", GH_ParamAccess.item);
            pManager.AddNumberParameter("Distance", "Di", "Distance along the alignment in document units. Empty when the referent is not placed by distance.", GH_ParamAccess.item);
            pManager.AddNumberParameter("Station", "St", "Station value in document units (Pset_Stationing). It can differ from the distance. Empty when not given.", GH_ParamAccess.item);
            pManager.AddParameter(new PropertySetParam(), ComponentPropertySets.Name, ComponentPropertySets.NickName, ComponentPropertySets.OutputDescription, GH_ParamAccess.list);
            ComponentClassifications.RegisterOutput(this);
            RegisterPlacementOutput(pManager);
        }

        protected override void SolveInstance(IGH_DataAccess DA)
        {
            ReferentGoo goo = null;
            if (!ComponentInputs.TryGetValid(DA, 0, ref goo)) return;

            var referent = goo.Value;
            var units = DocumentUnits.For(this);
            SetCommonOutputs(DA, referent);
            DA.SetData(3, TypeOf(referent));
            if (referent.DistanceAlong is double distance) DA.SetData(4, units.FromMetres(distance));
            if (referent.Station is double station) DA.SetData(5, units.FromMetres(station));
            SetMetadataOutputs(DA, referent, 6, 8);
        }

        protected override Bitmap Icon => Properties.Resources.DeconstructReferent;

        public override Guid ComponentGuid => new Guid("5f2d8b70-3ac1-4e96-b4d8-e09c6a17f35b");
    }
}
