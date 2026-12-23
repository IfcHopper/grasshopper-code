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
              "revolutions, directrix and reference of sweeps along curves, directrix and radii of swept disks, alignment, cross sections and distances of solids along alignments, and whether it is capped; for a cut body (from Deconstruct Object), the uncut item and the solids that cut it. Lengths in document units, " +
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
            pManager.AddTextParameter("Kind", "K", "IFC entity of the solid, e.g. IfcExtrudedAreaSolid or IfcBlock; IfcBooleanResult for a cut body, union or intersection; IfcBooleanClippingResult for a clipped swept solid.", GH_ParamAccess.item);
            pManager.AddParameter(new ProfileParam(), "Profile", "Pf", "Profile of a swept solid (the start profile of a tapered one).", GH_ParamAccess.item);
            pManager.AddParameter(new ProfileParam(), "End Profile", "E", "End profile of a tapered solid.", GH_ParamAccess.item);
            pManager.AddPlaneParameter("Position", "P", "Plane of the profile of a swept solid, or the position of a CSG primitive, in world coordinates.", GH_ParamAccess.item);
            pManager.AddVectorParameter("Direction", "D", "Unit direction of an extrusion, in world coordinates.", GH_ParamAccess.item);
            pManager.AddNumberParameter("Depth", "H", "Length of an extrusion along Direction.", GH_ParamAccess.item);
            pManager.AddLineParameter("Axis", "A", "Axis of a revolution in world coordinates: from a point of the axis, one document unit long in its direction.", GH_ParamAccess.item);
            pManager.AddNumberParameter("Angle", "θ", "Angle of a revolution, in radians.", GH_ParamAccess.item);
            pManager.AddGeometryParameter("Body", "B", "The uncut item of a cut body or the unclipped item of a clipped solid: a solid, a Brep or a mesh.", GH_ParamAccess.item);
            pManager.AddGeometryParameter("Cuts", "Cu", "The items subtracted from a cut body (the bodies of the openings, or the voids of a Brep read from a file), in world coordinates.", GH_ParamAccess.list);
            pManager.AddBooleanParameter("Capped", "Cap", "Whether a swept solid has its ends closed (a solid) or open (a surface).", GH_ParamAccess.item);
            pManager.AddCurveParameter("Directrix", "C", "Curve a sweep or swept disk follows, in world coordinates; for a polygonal swept disk, the polyline before its corners are rounded.", GH_ParamAccess.item);
            pManager.AddVectorParameter("Reference", "R", "Unit fixed reference direction of a sweep (IfcFixedReferenceSweptAreaSolid), in world coordinates.", GH_ParamAccess.item);
            pManager.AddSurfaceParameter("Surface", "Srf",
                "Surface a sweep on a surface (IfcSurfaceCurveSweptAreaSolid) follows, in world coordinates: a plane or cylinder trimmed around the directrix, or a whole sphere or torus.", GH_ParamAccess.item);
            pManager.AddNumberParameter("Radius", "Rd", "Radius of a swept disk.", GH_ParamAccess.item);
            pManager.AddNumberParameter("Inner Radius", "Ri", "Inner radius of a swept disk; empty when it has none.", GH_ParamAccess.item);
            pManager.AddNumberParameter("Fillet Radius", "F", "Radius of the rounded corners of a polygonal swept disk; empty when they are sharp.", GH_ParamAccess.item);
            pManager.AddParameter(new AlignmentParam(), "Alignment", "Al", "Alignment a solid along an alignment follows.", GH_ParamAccess.item);
            pManager.AddParameter(new ProfileParam(), "Profiles", "Pfs", "Profiles of the cross sections of a sectioned solid, in order along its alignment.", GH_ParamAccess.list);
            pManager.AddNumberParameter("Distances", "Di",
                "Distances along the horizontal curve of the alignment of the cross sections of a sectioned solid, or of the start and end of an alignment sweep.", GH_ParamAccess.list);
            pManager.AddNumberParameter("Lateral", "La", "Horizontal offsets of the cross sections of a sectioned solid, positive to the left.", GH_ParamAccess.list);
            pManager.AddNumberParameter("Vertical", "Ve", "Vertical offsets of the cross sections of a sectioned solid, positive upwards.", GH_ParamAccess.list);
            pManager.AddBooleanParameter("Follows Cant", "FC", "Whether a solid along an alignment is raised and tilted with its cant.", GH_ParamAccess.item);
            pManager.AddBooleanParameter("Vertical Sections", "VS",
                "Whether the sections of a solid along an alignment stand in vertical planes (true) or square to the alignment in 3D (false).", GH_ParamAccess.item);
            pManager.AddNumberParameter("Dimensions", "Dim",
                "Dimensions of a CSG primitive in document units: block X, Y, Z lengths; pyramid X, Y lengths and height; cone height and bottom radius; cylinder height and radius; sphere radius.",
                GH_ParamAccess.list);
            pManager.AddTextParameter("Operation", "O", "Boolean operation: UNION, INTERSECTION, or DIFFERENCE for a cut body or a clipped solid.", GH_ParamAccess.item);
            pManager.AddGeometryParameter("Operands", "Op", "Operands of a boolean in order: the two of a union or intersection; the body and its cuts for a cut body; the body for a clipped solid.", GH_ParamAccess.list);
            pManager.AddParameter(new HalfSpaceParam(), "Half Spaces", "Hs", "Half spaces cut away from a clipped solid, in order.", GH_ParamAccess.list);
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
                    if (solid is DirectrixSweptAreaSolid sweep)
                    {
                        // The directrix in world coordinates; Position is the plane of the profile at its start.
                        var toWorld = DocumentBlocks.ToTransform(p, units);
                        var directrix = ProfileCurves.ToRhino(sweep.Directrix, units);
                        directrix.Transform(toWorld);
                        var x = Vector(p.ApplyVector(sweep.StartXAxis));
                        var tangent = Vector(p.ApplyVector(sweep.StartTangent));
                        DA.SetData(3, new Plane(directrix.PointAtStart, x, Vector3d.CrossProduct(tangent, x)));
                        DA.SetData(11, directrix);
                        if (sweep is FixedReferenceSweptAreaSolid fixedReference)
                        {
                            var reference = Vector(p.ApplyVector(fixedReference.FixedReference));
                            reference.Unitize();
                            DA.SetData(12, reference);
                        }
                        if (sweep is SurfaceCurveSweptAreaSolid onSurface)
                        {
                            // The surface around the directrix, built in the sweep's metres, then placed and scaled like the directrix.
                            var local = ProfileCurves.ToRhino(sweep.Directrix, units);
                            var points = Enumerable.Range(0, 33).Select(i => local.PointAt(local.Domain.ParameterAt(i / 32.0)) * units.MetresPerUnit).ToList();
                            var surface = DocumentBreps.ToRhino(onSurface.ReferenceSurface, points, units.ToleranceMetres);
                            surface.Transform(Transform.Scale(Point3d.Origin, 1 / units.MetresPerUnit));
                            surface.Transform(toWorld);
                            DA.SetData(13, surface);
                        }
                    }
                    else DA.SetData(3, new Plane(Point(p.Origin, units), Vector(p.X), Vector(p.Y)));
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
                case SweptDiskSolid disk:
                    DA.SetData(0, disk is SweptDiskSolidPolygonal ? "IfcSweptDiskSolidPolygonal" : "IfcSweptDiskSolid");
                    DA.SetData(10, true);
                    DA.SetData(11, ProfileCurves.ToRhino(disk.Directrix, units));
                    DA.SetData(14, units.FromMetres(disk.Radius));
                    if (disk.InnerRadius is double inner) DA.SetData(15, units.FromMetres(inner));
                    if (disk is SweptDiskSolidPolygonal polygonal && polygonal.FilletRadius is double fillet) DA.SetData(16, units.FromMetres(fillet));
                    break;
                case AlignmentSolid along:
                    DA.SetData(0, along is SectionedSolidHorizontal ? "IfcSectionedSolidHorizontal" : "IfcDirectrixDerivedReferenceSweptAreaSolid");
                    DA.SetData(10, along.Capped);
                    DA.SetData(17, new AlignmentGoo(along.Alignment));
                    if (along is SectionedSolidHorizontal sectioned)
                    {
                        DA.SetDataList(18, sectioned.CrossSections.Select(c => new ProfileGoo(c.Profile)));
                        DA.SetDataList(19, sectioned.CrossSections.Select(c => units.FromMetres(c.DistanceAlong)));
                        DA.SetDataList(20, sectioned.CrossSections.Select(c => units.FromMetres(c.OffsetLateral)));
                        DA.SetDataList(21, sectioned.CrossSections.Select(c => units.FromMetres(c.OffsetVertical)));
                    }
                    if (along is AlignmentSweptAreaSolid alignmentSweep)
                    {
                        DA.SetData(1, new ProfileGoo(alignmentSweep.SweptArea));
                        DA.SetDataList(19, new[] { alignmentSweep.StartDistance ?? 0, alignmentSweep.EndDistance ?? along.Alignment.Path.Length }.Select(units.FromMetres));
                    }
                    DA.SetData(22, along.FollowsCant);
                    DA.SetData(23, along.VerticalSections);
                    break;
                case CutBody cut:
                    DA.SetData(0, "IfcBooleanResult");
                    DA.SetData(8, ComponentGeometry.ToGoo(cut.Body, units));
                    DA.SetDataList(9, cut.Cuts.Select(c => ComponentGeometry.ToGoo(c, units)));
                    DA.SetData(25, "DIFFERENCE");
                    DA.SetDataList(26, new[] { cut.Body }.Concat(cut.Cuts).Select(c => ComponentGeometry.ToGoo(c, units)));
                    if (CutBody.MeshDifference == null || cut.IsUncut)
                        AddRuntimeMessage(GH_RuntimeMessageLevel.Remark, "The cuts could not be subtracted from this body, so it previews uncut.");
                    break;
                case CsgPrimitive primitive:
                    DA.SetData(0, primitive.Kind);
                    var q = primitive.Position;
                    DA.SetData(3, new Plane(Point(q.Origin, units), Vector(q.X), Vector(q.Y)));
                    DA.SetData(10, true);
                    DA.SetDataList(24, primitive.Dimensions.Select(units.FromMetres));
                    break;
                case BooleanResult boolean:
                    DA.SetData(0, "IfcBooleanResult");
                    DA.SetData(25, boolean.Operation == BooleanOperation.Union ? "UNION" : "INTERSECTION");
                    DA.SetDataList(26, new[] { boolean.First, boolean.Second }.Select(o => ComponentGeometry.ToGoo(o, units)));
                    if (BooleanResult.MeshBoolean == null || boolean.IsUnresolved)
                        AddRuntimeMessage(GH_RuntimeMessageLevel.Remark, "The operands could not be combined, so this solid previews approximately.");
                    break;
                case ClippedSolid clipped:
                    var swept = clipped.Body is SweptAreaSolid || clipped.Body is SweptDiskSolid;
                    DA.SetData(0, swept ? "IfcBooleanClippingResult" : "IfcBooleanResult");
                    DA.SetData(8, ComponentGeometry.ToGoo(clipped.Body, units));
                    DA.SetData(25, "DIFFERENCE");
                    DA.SetDataList(26, new[] { ComponentGeometry.ToGoo(clipped.Body, units) });
                    DA.SetDataList(27, clipped.HalfSpaces.Select(h => new HalfSpaceGoo(h)));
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
            : solid is RevolvedAreaSolidTapered ? "IfcRevolvedAreaSolidTapered" : solid is RevolvedAreaSolid ? "IfcRevolvedAreaSolid"
            : solid is FixedReferenceSweptAreaSolid ? "IfcFixedReferenceSweptAreaSolid" : solid is SurfaceCurveSweptAreaSolid ? "IfcSurfaceCurveSweptAreaSolid"
            : solid.GetType().Name;

        private static Point3d Point(double[] p, DocumentUnits units) => new Point3d(units.FromMetres(p[0]), units.FromMetres(p[1]), units.FromMetres(p[2]));

        private static Vector3d Vector(double[] v) => new Vector3d(v[0], v[1], v[2]);

        protected override Bitmap Icon => Properties.Resources.DeconstructSolid;

        public override Guid ComponentGuid => new Guid("336bce85-1c5a-4c0c-928d-e10137f08767");
    }
}
