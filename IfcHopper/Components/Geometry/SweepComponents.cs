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
    /// <summary>
    /// A profile swept along a curve: with a fixed reference direction (IfcFixedReferenceSweptAreaSolid), or on a surface
    /// (IfcSurfaceCurveSweptAreaSolid) when one is connected.
    /// </summary>
    public class SweepComponent : SweptSolidComponent
    {
        public SweepComponent()
          : base("Sweep", "Sweep",
              "Sweeps a profile along a directrix curve. The profile's origin follows the curve and its normal the tangent; its X axis points towards " +
              "Reference (IfcFixedReferenceSweptAreaSolid) or, when Surface is connected, along the surface normal (IfcSurfaceCurveSweptAreaSolid). " +
              "Its Y axis is the tangent × X. Corners of the curve are mitred. IFC2X3 has no fixed reference sweeps: there one is written as a sweep " +
              "on the plane of its curve when that is the same solid, else faceted, with a warning.")
        {
        }

        protected override void RegisterInputParams(GH_InputParamManager pManager)
        {
            pManager.AddParameter(new ProfileParam(), "Profile", "Pf", "Profile to sweep, an area (or, with Cap false, an open curve). Its XY plane is placed across the curve.", GH_ParamAccess.item);
            pManager.AddCurveParameter("Directrix", "C", "Curve the profile's origin follows, in world coordinates.", GH_ParamAccess.item);
            pManager.AddVectorParameter("Reference", "R",
                "Direction the profile's X axis points towards, in world coordinates; projected across the curve at each point, so it must not be " +
                "parallel to the curve anywhere. World Z by default. Ignored when Surface is connected.", GH_ParamAccess.item, Vector3d.ZAxis);
            pManager.AddSurfaceParameter("Surface", "Srf",
                "Optional surface the curve lies on: a plane, cylinder, sphere or torus (within 0.1 mm). The profile's X axis is then the surface " +
                "normal (outwards for cylinders, spheres and tori). IFC2X3 has only planes.", GH_ParamAccess.item);
            pManager[3].Optional = true;
            pManager.AddBooleanParameter("Cap", "C",
                "True (default) closes the ends with the profile, a solid; false leaves them open, a surface (the profile may then also be an open curve), " +
                "written to IFC as an open faceted mesh, since IFC has no such surfaces.", GH_ParamAccess.item, true);
        }

        protected override void SolveInstance(IGH_DataAccess DA)
        {
            var units = DocumentUnits.For(this);
            var tolerance = Math.Max(units.FromMetres(units.ToleranceMetres), 1e-9);
            if (!GetProfileInput(DA, 0, out var profile)) return;
            Curve curve = null;
            if (!DA.GetData(1, ref curve) || curve == null) return;
            if (!curve.IsValid)
            {
                AddRuntimeMessage(GH_RuntimeMessageLevel.Error, "Directrix is not a valid curve.");
                return;
            }
            var reference = Vector3d.ZAxis;
            DA.GetData(2, ref reference);
            Surface surface = null;
            var onSurface = DA.GetData(3, ref surface) && surface != null;
            var cap = GetCap(DA);

            // The sweep is placed at the start of the curve, with world axes, so that its values stay small far from the origin.
            var start = curve.PointAtStart;
            var origin = new[] { units.ToMetres(start.X), units.ToMetres(start.Y), units.ToMetres(start.Z) };
            var position = new Affine(origin, new[] { 1.0, 0, 0 }, new[] { 0, 1.0, 0 }, new[] { 0, 0, 1.0 });
            var local = curve.DuplicateCurve();
            local.Translate(-(Vector3d)start);
            var directrix = ProfileCurves.ToCore3D(local, units, tolerance);

            ElementarySurface reference3D = null;
            if (onSurface)
            {
                reference3D = Elementary(surface, start, units, tolerance);
                if (reference3D == null)
                {
                    AddRuntimeMessage(GH_RuntimeMessageLevel.Error, "Surface must be a plane, cylinder, sphere or torus.");
                    return;
                }
            }
            else if (!reference.IsValid || reference.IsTiny())
            {
                AddRuntimeMessage(GH_RuntimeMessageLevel.Error, "Reference is not a valid vector.");
                return;
            }
            SetSolidOutputs(DA, () => onSurface
                ? (BodyItem)new SurfaceCurveSweptAreaSolid(profile, position, directrix, reference3D, capped: cap)
                : new FixedReferenceSweptAreaSolid(profile, position, directrix, new[] { reference.X, reference.Y, reference.Z }, capped: cap));
        }

        /// <summary>
        /// The elementary surface a Rhino surface is, in metres relative to <paramref name="start"/> (the sweep's position); null when it is
        /// none of a plane, cylinder, sphere or torus. A plane keeps its normal; the others' normals point outwards, as IFC's do.
        /// </summary>
        private static ElementarySurface Elementary(Surface surface, Point3d start, DocumentUnits units, double tolerance)
        {
            double[] P(Point3d p) => new[] { units.ToMetres(p.X - start.X), units.ToMetres(p.Y - start.Y), units.ToMetres(p.Z - start.Z) };
            double[] V(Vector3d v) => new[] { v.X, v.Y, v.Z };
            Affine At(Plane p) => new Affine(P(p.Origin), V(p.XAxis), V(p.YAxis), V(p.ZAxis));
            if (surface.TryGetPlane(out var plane, tolerance)) return new ElementarySurface(ElementarySurfaceKind.Plane, At(plane));
            if (surface.TryGetCylinder(out var cylinder, tolerance))
                return new ElementarySurface(ElementarySurfaceKind.Cylinder, At(cylinder.BasePlane), units.ToMetres(cylinder.Radius));
            if (surface.TryGetSphere(out var sphere, tolerance))
                return new ElementarySurface(ElementarySurfaceKind.Sphere, At(sphere.EquatorialPlane), units.ToMetres(sphere.Radius));
            if (surface.TryGetTorus(out var torus, tolerance) && torus.MinorRadius < torus.MajorRadius)
                return new ElementarySurface(ElementarySurfaceKind.Torus, At(torus.Plane), units.ToMetres(torus.MajorRadius), units.ToMetres(torus.MinorRadius));
            return null;
        }

        protected override Bitmap Icon => Properties.Resources.Sweep;

        public override Guid ComponentGuid => new Guid("d93de3c4-40a2-4a27-9287-693f21c709b4");
    }

    /// <summary>A circular disk swept along a curve (IfcSweptDiskSolid), or along a polyline with rounded corners (IfcSweptDiskSolidPolygonal).</summary>
    public class SweptDiskComponent : SweptSolidComponent
    {
        public SweptDiskComponent()
          : base("Swept Disk", "Disk",
              "Sweeps a circular disk along a directrix curve: a bar, or with an inner radius a pipe (IfcSweptDiskSolid). Along a polyline it is an " +
              "IfcSweptDiskSolidPolygonal, whose corners Fillet Radius may round; IFC2X3 has none, so there it is a swept disk along the rounded " +
              "polyline, with a warning. Sharp corners are mitred.")
        {
        }

        protected override void RegisterInputParams(GH_InputParamManager pManager)
        {
            pManager.AddCurveParameter("Directrix", "C", "Curve the disk's centre follows, in world coordinates.", GH_ParamAccess.item);
            pManager.AddNumberParameter("Radius", "R", "Radius of the disk, in document units; positive.", GH_ParamAccess.item);
            pManager.AddNumberParameter("Inner Radius", "Ri", "Optional radius of the hole in the disk, in document units: positive and smaller than Radius.", GH_ParamAccess.item);
            pManager.AddNumberParameter("Fillet Radius", "F",
                "Optional radius of arcs rounding the corners of a polyline Directrix, in document units: at least Radius, and small enough for " +
                "the arcs of the two ends of a segment to fit on it.", GH_ParamAccess.item);
            pManager[2].Optional = true;
            pManager[3].Optional = true;
        }

        protected override void SolveInstance(IGH_DataAccess DA)
        {
            var units = DocumentUnits.For(this);
            var tolerance = Math.Max(units.FromMetres(units.ToleranceMetres), 1e-9);
            Curve curve = null;
            if (!DA.GetData(0, ref curve) || curve == null) return;
            if (!curve.IsValid)
            {
                AddRuntimeMessage(GH_RuntimeMessageLevel.Error, "Directrix is not a valid curve.");
                return;
            }
            double radius = 0;
            if (!DA.GetData(1, ref radius)) return;
            double inner = 0, fillet = 0;
            double? innerRadius = DA.GetData(2, ref inner) ? units.ToMetres(inner) : (double?)null;
            double? filletRadius = DA.GetData(3, ref fillet) ? units.ToMetres(fillet) : (double?)null;
            var polygonal = curve.TryGetPolyline(out var polyline);
            if (filletRadius.HasValue && !polygonal)
            {
                AddRuntimeMessage(GH_RuntimeMessageLevel.Error, "Fillet Radius rounds the corners of a polyline: Directrix must be a polyline.");
                return;
            }
            SetSolidOutputs(DA, () => polygonal
                ? (BodyItem)new SweptDiskSolidPolygonal(polyline.Select(p => new[] { units.ToMetres(p.X), units.ToMetres(p.Y), units.ToMetres(p.Z) }),
                    units.ToMetres(radius), innerRadius, filletRadius)
                : new SweptDiskSolid(ProfileCurves.ToCore3D(curve, units, tolerance), units.ToMetres(radius), innerRadius));
        }

        protected override Bitmap Icon => Properties.Resources.SweptDisk;

        public override Guid ComponentGuid => new Guid("c1de4653-87a1-497b-81a5-a78ffdcf47dd");
    }
}
