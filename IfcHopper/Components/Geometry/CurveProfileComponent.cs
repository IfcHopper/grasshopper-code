using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using Grasshopper.Kernel;
using IfcHopper.Core.Model;
using IfcHopper.Types;
using Rhino.Geometry;

namespace IfcHopper.Components
{
    /// <summary>An arbitrary profile from Rhino curves: an area (outer curve and holes), an open curve, or a centre line with a thickness.</summary>
    public class CurveProfileComponent : IfcComponent
    {
        public CurveProfileComponent()
          : base("Curve Profile", "CrvProf",
              "Creates a profile from curves in a plane: a closed outer curve with optional closed holes (IfcArbitraryClosedProfileDef, " +
              "IfcArbitraryProfileDefWithVoids), an open curve (IfcArbitraryOpenProfileDef, for swept surfaces), or, with a Thickness, an area " +
              "of that thickness along the curve (IfcCenterLineProfileDef). Lines, polylines, arcs, circles and ellipses stay exact; other " +
              "curves are kept as NURBS (IFC2X3 files get them as polylines).",
              ComponentCategory.Tab, ComponentCategory.Geometry)
        {
        }

        protected override void RegisterInputParams(GH_InputParamManager pManager)
        {
            pManager.AddCurveParameter("Curve", "C", "Outer boundary (closed) or open curve, in the profile plane.", GH_ParamAccess.item);
            pManager.AddCurveParameter("Holes", "H", "Closed curves inside the outer boundary, in the profile plane. Optional.", GH_ParamAccess.list);
            pManager.AddNumberParameter("Thickness", "T", "Thickness across the curve, in document units: makes a centre line profile, an area with mitred joins and square ends. Optional.", GH_ParamAccess.item);
            pManager.AddPlaneParameter("Plane", "Pl", "Plane of the curves; its XY plane becomes the profile plane. Default: world XY.", GH_ParamAccess.item, Plane.WorldXY);
            pManager.AddTextParameter("Name", "N", "Profile name (ProfileName). Optional.", GH_ParamAccess.item);
            for (int i = 1; i < 5; i++) pManager[i].Optional = true;
        }

        protected override void RegisterOutputParams(GH_OutputParamManager pManager)
        {
            pManager.AddParameter(new ProfileParam(), "Profile", "Pf", "IfcHopper profile, previewed in the world XY plane.", GH_ParamAccess.item);
        }

        protected override void SolveInstance(IGH_DataAccess DA)
        {
            Curve outer = null;
            if (!DA.GetData(0, ref outer)) return;
            var holes = new List<Curve>();
            DA.GetDataList(1, holes);
            double thickness = 0;
            var hasThickness = DA.GetData(2, ref thickness);
            var plane = Plane.WorldXY;
            DA.GetData(3, ref plane);
            string name = null;
            DA.GetData(4, ref name);
            name = string.IsNullOrWhiteSpace(name) ? null : name.Trim();

            var units = DocumentUnits.For(this);
            var tolerance = units.ToleranceMetres / units.MetresPerUnit;
            try
            {
                if (!plane.IsValid) throw new ArgumentException("The plane is not valid.");
                var curve = ProfileCurves.ToCore(outer, plane, units, tolerance);
                if (hasThickness)
                {
                    if (holes.Count > 0) throw new ArgumentException("A centre line profile has no holes: leave Holes empty, or Thickness for an area with holes.");
                    DA.SetData(0, new ProfileGoo(new CenterLineProfile(curve, units.ToMetres(thickness), name)));
                    return;
                }
                if (!outer.IsClosed)
                {
                    if (holes.Count > 0) throw new ArgumentException("An open curve has no holes: close the outer curve, or leave Holes empty.");
                    DA.SetData(0, new ProfileGoo(new OpenProfile(curve, name)));
                    AddRuntimeMessage(GH_RuntimeMessageLevel.Remark, "An open curve makes a curve profile, for swept surfaces; extrusions need a closed curve.");
                    return;
                }
                var holeCurves = new List<CompositeCurve>();
                for (int i = 0; i < holes.Count; i++)
                {
                    if (holes[i] == null || !holes[i].IsClosed) throw new ArgumentException($"Hole {i} is not a closed curve.");
                    holeCurves.Add(ProfileCurves.ToCore(holes[i], plane, units, tolerance));
                }
                var profile = new ArbitraryProfile(curve, holeCurves, name);
                if (!profile.IsValidArea) throw new ArgumentException("The curves do not bound an area: the outer curve crosses itself or a hole, or a hole lies outside it.");
                DA.SetData(0, new ProfileGoo(profile));
            }
            catch (ArgumentException e)
            {
                AddRuntimeMessage(GH_RuntimeMessageLevel.Error, MessageOf(e));
            }
        }

        protected override Bitmap Icon => Properties.Resources.CurveProfile;

        public override Guid ComponentGuid => new Guid("3bac53ca-be65-4588-9c33-e06a04397724");
    }
}
