using System;
using System.Drawing;
using System.Linq;
using Grasshopper.Kernel;
using IfcHopper.Core.Geometry;
using IfcHopper.Core.Model;
using IfcHopper.Types;
using Rhino.Geometry;

namespace IfcHopper.Components
{
    /// <summary>The kind, profiles, position and values of a solid, or the parts of a cut body.</summary>
    /// <remarks>Outputs for later kinds of solids (sweeps, CSG) are added at the end.</remarks>
    public class DeconstructSolidComponent : IfcComponent
    {
        public DeconstructSolidComponent()
          : base("Deconstruct Solid", "DeSolid",
              "Gives the IFC kind and values of an IfcHopper solid: profiles, position, direction and depth of extrusions, axis and angle of " +
              "revolutions, and whether it is capped; for a cut body (from Deconstruct Object), the uncut item and the solids that cut it. Lengths in document units, " +
              "angles in radians; outputs that do not apply to the kind stay empty.",
              ComponentCategory.Tab, ComponentCategory.Geometry)
        {
        }

        public override GH_Exposure Exposure => GH_Exposure.secondary;

        protected override void RegisterInputParams(GH_InputParamManager pManager)
        {
            pManager.AddParameter(new SolidParam(), "Solid", "S", "IfcHopper solid or cut body to deconstruct.", GH_ParamAccess.item);
        }

        protected override void RegisterOutputParams(GH_OutputParamManager pManager)
        {
            pManager.AddTextParameter("Kind", "K", "IFC entity of the solid, e.g. IfcExtrudedAreaSolid; IfcBooleanResult for a cut body.", GH_ParamAccess.item);
            pManager.AddParameter(new ProfileParam(), "Profile", "Pf", "Profile of a swept solid (the start profile of a tapered one).", GH_ParamAccess.item);
            pManager.AddParameter(new ProfileParam(), "End Profile", "E", "End profile of a tapered solid.", GH_ParamAccess.item);
            pManager.AddPlaneParameter("Position", "P", "Plane of the profile of a swept solid, in world coordinates.", GH_ParamAccess.item);
            pManager.AddVectorParameter("Direction", "D", "Unit direction of an extrusion, in world coordinates.", GH_ParamAccess.item);
            pManager.AddNumberParameter("Depth", "H", "Length of an extrusion along Direction.", GH_ParamAccess.item);
            pManager.AddLineParameter("Axis", "A", "Axis of a revolution in world coordinates: from a point of the axis, one document unit long in its direction.", GH_ParamAccess.item);
            pManager.AddNumberParameter("Angle", "θ", "Angle of a revolution, in radians.", GH_ParamAccess.item);
            pManager.AddGeometryParameter("Body", "B", "The uncut item of a cut body: a solid, a Brep or a mesh.", GH_ParamAccess.item);
            pManager.AddGeometryParameter("Cuts", "Cu", "The items subtracted from a cut body (the bodies of the openings, or the voids of a Brep read from a file), in world coordinates.", GH_ParamAccess.list);
            pManager.AddBooleanParameter("Capped", "Cap", "Whether a swept solid has its ends closed (a solid) or open (a surface).", GH_ParamAccess.item);
        }

        protected override void SolveInstance(IGH_DataAccess DA)
        {
            SolidGoo goo = null;
            if (!DA.GetData(0, ref goo) || goo?.Value == null) return;
            var units = DocumentUnits.For(this);
            var item = goo.Value;
            switch (item)
            {
                case SweptAreaSolid solid:
                    DA.SetData(0, Kind(solid));
                    DA.SetData(1, new ProfileGoo(solid.SweptArea));
                    if (solid is ExtrudedAreaSolidTapered te) DA.SetData(2, new ProfileGoo(te.EndSweptArea));
                    if (solid is RevolvedAreaSolidTapered tr) DA.SetData(2, new ProfileGoo(tr.EndSweptArea));
                    var p = solid.Position;
                    DA.SetData(3, new Plane(Point(p.Origin, units), Vector(p.X), Vector(p.Y)));
                    if (solid is ExtrudedAreaSolid e)
                    {
                        var d = Vector(p.ApplyVector(e.Direction));
                        d.Unitize();
                        DA.SetData(4, d);
                        DA.SetData(5, units.FromMetres(e.Depth));
                    }
                    if (solid is RevolvedAreaSolid r)
                    {
                        var along = Vector(p.ApplyVector(r.AxisDirection));
                        along.Unitize();
                        var from = Point(p.Apply(r.AxisOrigin), units);
                        DA.SetData(6, new Line(from, along));
                        DA.SetData(7, r.Angle);
                    }
                    DA.SetData(10, solid.Capped);
                    break;
                case CutBody cut:
                    DA.SetData(0, "IfcBooleanResult");
                    DA.SetData(8, ComponentGeometry.ToGoo(cut.Body, units));
                    DA.SetDataList(9, cut.Cuts.Select(c => ComponentGeometry.ToGoo(c, units)));
                    if (CutBody.MeshDifference == null || cut.IsUncut)
                        AddRuntimeMessage(GH_RuntimeMessageLevel.Remark, "The cuts could not be subtracted from this body, so it previews uncut.");
                    break;
                default:
                    DA.SetData(0, item.GetType().Name);
                    break;
            }
        }

        /// <summary>The IFC entity of a swept solid; for an uncapped plain sweep, the IFC surface it is written as where one exists.</summary>
        internal static string Kind(SweptAreaSolid solid) =>
            !solid.Capped && solid is ExtrudedAreaSolid && !(solid is ExtrudedAreaSolidTapered) ? "IfcSurfaceOfLinearExtrusion"
            : !solid.Capped && solid is RevolvedAreaSolid whole && !(solid is RevolvedAreaSolidTapered) && whole.IsWholeTurn ? "IfcSurfaceOfRevolution"
            : solid is ExtrudedAreaSolidTapered ? "IfcExtrudedAreaSolidTapered" : solid is ExtrudedAreaSolid ? "IfcExtrudedAreaSolid"
            : solid is RevolvedAreaSolidTapered ? "IfcRevolvedAreaSolidTapered" : "IfcRevolvedAreaSolid";

        private static Point3d Point(double[] p, DocumentUnits units) => new Point3d(units.FromMetres(p[0]), units.FromMetres(p[1]), units.FromMetres(p[2]));

        private static Vector3d Vector(double[] v) => new Vector3d(v[0], v[1], v[2]);

        protected override Bitmap Icon => Properties.Resources.DeconstructSolid;

        public override Guid ComponentGuid => new Guid("336bce85-1c5a-4c0c-928d-e10137f08767");
    }
}
