using System;
using System.Drawing;
using Grasshopper.Kernel;
using IfcHopper.Core.Geometry;
using IfcHopper.Core.Model;
using IfcHopper.Types;
using Rhino.Geometry;

namespace IfcHopper.Components
{
    /// <summary>
    /// Base of the swept solid components (extrusions, revolutions, sweeps along curves, swept disks): the Position plane, the Solid and
    /// Brep outputs, and the errors of invalid values.
    /// The Brep is built only when something is connected to its output.
    /// </summary>
    public abstract class SweptSolidComponent : IfcComponent
    {
        protected SweptSolidComponent(string name, string nickname, string description)
          : base(name, nickname, description, ComponentCategory.Tab, ComponentCategory.Geometry)
        {
        }

        /// <summary>Adds the Cap input, the last one.</summary>
        protected static void AddCap(GH_InputParamManager pManager, bool tapered) =>
            pManager.AddBooleanParameter("Cap", "C", tapered
                ? "True (default) closes the ends with the profiles, a solid; false leaves them open, a surface, written to IFC as an open faceted mesh (IFC has no tapered surfaces)."
                : "True (default) closes the ends with the profile, a solid; false leaves them open, a surface (the profile may then also be an open curve), " +
                  "written to IFC as an IfcSurfaceOfLinearExtrusion or, for a whole turn, IfcSurfaceOfRevolution when the body holds only such surfaces, else as an open faceted mesh.",
                GH_ParamAccess.item, true);

        /// <summary>The Cap input, the last one; true when empty.</summary>
        internal bool GetCap(IGH_DataAccess DA)
        {
            var cap = true;
            DA.GetData(Params.Input.Count - 1, ref cap);
            return cap;
        }

        /// <summary>Adds the Position input.</summary>
        protected static void AddPosition(GH_InputParamManager pManager, string description) =>
            pManager.AddPlaneParameter("Position", "P", description, GH_ParamAccess.item, Plane.WorldXY);

        protected static void RegisterExtrusionInputs(GH_InputParamManager pManager, bool tapered)
        {
            pManager.AddParameter(new ProfileParam(), tapered ? "Start Profile" : "Profile", "Pf", tapered ? "Profile at the start of the extrusion, an area." : "Profile to extrude, an area (or, with Cap false, an open curve).", GH_ParamAccess.item);
            if (tapered)
                pManager.AddParameter(new ProfileParam(), "End Profile", "E",
                    "Profile at the end: a Derived Profile of the start profile, or a profile of the same type as a parameterised start profile.", GH_ParamAccess.item);
            AddPosition(pManager, "Plane of the profile; its origin and axes place the solid. World XY by default.");
            pManager.AddVectorParameter("Direction", "D", "Direction of the extrusion, in world coordinates; not in the profile plane. Z of Position by default.", GH_ParamAccess.item);
            pManager.AddNumberParameter("Depth", "H", "Length of the extrusion along Direction, in document units; positive.", GH_ParamAccess.item);
            pManager[tapered ? 3 : 2].Optional = true;
            AddCap(pManager, tapered);
        }

        protected static void RegisterRevolutionInputs(GH_InputParamManager pManager, bool tapered)
        {
            pManager.AddParameter(new ProfileParam(), tapered ? "Start Profile" : "Profile", "Pf", tapered ? "Profile at the start of the revolution, an area." : "Profile to revolve, an area (or, with Cap false, an open curve).", GH_ParamAccess.item);
            if (tapered)
                pManager.AddParameter(new ProfileParam(), "End Profile", "E",
                    "Profile at the end: a Derived Profile of the start profile, or a profile of the same type as a parameterised start profile.", GH_ParamAccess.item);
            AddPosition(pManager, "Plane of the profile; its origin and axes place the solid. World XY by default.");
            pManager.AddLineParameter("Axis", "A", "Axis of revolution, in world coordinates: a line in the XY plane of Position that does not cross the profile.", GH_ParamAccess.item);
            pManager.AddAngleParameter("Angle", "θ", "Angle of revolution, more than 0 and at most a whole turn. A whole turn by default.", GH_ParamAccess.item, 2 * Math.PI);
            AddCap(pManager, tapered);
        }

        protected override void RegisterOutputParams(GH_OutputParamManager pManager)
        {
            pManager.AddParameter(new SolidParam(), "Solid", "S", "IfcHopper solid, previewed as its Brep; written to IFC as the solid.", GH_ParamAccess.item);
            pManager.AddBrepParameter("Brep", "B", "The solid as a Rhino Brep (open when not capped), built only when this output is connected.", GH_ParamAccess.item);
        }

        /// <summary>The solid's position from a plane, in metres.</summary>
        private protected static Affine ToPosition(Plane plane, DocumentUnits units)
        {
            Vector3d x = plane.XAxis, y = plane.YAxis, z = plane.ZAxis;
            return new Affine(new[] { units.ToMetres(plane.OriginX), units.ToMetres(plane.OriginY), units.ToMetres(plane.OriginZ) },
                new[] { x.X, x.Y, x.Z }, new[] { y.X, y.Y, y.Z }, new[] { z.X, z.Y, z.Z });
        }

        /// <summary>Gets the profile of input <paramref name="index"/>, with an error for an empty item.</summary>
        internal bool GetProfileInput(IGH_DataAccess DA, int index, out Profile profile)
        {
            ProfileGoo goo = null;
            profile = DA.GetData(index, ref goo) ? goo?.Value : null;
            return profile != null;
        }

        /// <summary>Gets the position plane, with an error for an invalid plane.</summary>
        internal bool GetPositionInput(IGH_DataAccess DA, int index, DocumentUnits units, out Affine position)
        {
            var plane = Plane.WorldXY;
            position = null;
            if (!DA.GetData(index, ref plane)) return false;
            if (!plane.IsValid)
            {
                AddRuntimeMessage(GH_RuntimeMessageLevel.Error, "Position is not a valid plane.");
                return false;
            }
            position = ToPosition(plane, units);
            return true;
        }

        /// <summary>Makes the solid and sets the outputs; the solid's refusals (values IFC does not allow) become errors.</summary>
        internal void SetSolidOutputs(IGH_DataAccess DA, Func<BodyItem> create)
        {
            BodyItem solid;
            try
            {
                solid = create();
            }
            catch (ArgumentException e)
            {
                AddRuntimeMessage(GH_RuntimeMessageLevel.Error, MessageOf(e));
                return;
            }
            // Null: an input was missing, which Grasshopper reports itself.
            if (solid == null) return;
            DA.SetData(0, new SolidGoo(solid));
            if (Params.Output[1].Recipients.Count == 0) return;
            var brep = SolidBreps.Of(solid, DocumentUnits.For(this));
            if (brep == null) AddRuntimeMessage(GH_RuntimeMessageLevel.Warning, ((solid as SweptAreaSolid)?.Capped ?? (solid as AlignmentSolid)?.Capped) != false
                ? "Rhino could not build a closed Brep of this solid; the Solid output is unaffected."
                : "Rhino could not build a Brep of this sweep; the Solid output is unaffected.");
            else DA.SetData(1, brep);
        }
    }

    /// <summary>Extrusion of a profile (IfcExtrudedAreaSolid).</summary>
    public class ExtrusionComponent : SweptSolidComponent
    {
        public ExtrusionComponent()
          : base("Extrusion", "Extr",
              "Extrudes a profile (IfcExtrudedAreaSolid): the profile lies in the XY plane of Position and is swept along Direction by Depth.")
        {
        }

        protected override void RegisterInputParams(GH_InputParamManager pManager) => RegisterExtrusionInputs(pManager, tapered: false);

        protected override void SolveInstance(IGH_DataAccess DA) => SolveExtrusion(this, DA, tapered: false);

        internal static void SolveExtrusion(SweptSolidComponent component, IGH_DataAccess DA, bool tapered)
        {
            var units = DocumentUnits.For(component);
            var i = 0;
            Profile end = null;
            if (!component.GetProfileInput(DA, i++, out var start) || (tapered && !component.GetProfileInput(DA, i++, out end))) return;
            if (!component.GetPositionInput(DA, i++, units, out var position)) return;
            var direction = Vector3d.Unset;
            var local = new[] { 0, 0, 1.0 };
            if (DA.GetData(i++, ref direction))
            {
                if (!direction.IsValid || direction.IsTiny())
                {
                    component.AddRuntimeMessage(GH_RuntimeMessageLevel.Error, "Direction is not a valid vector.");
                    return;
                }
                direction.Unitize();
                var x = position.X;
                var y = position.Y;
                var z = position.Z;
                local = new[] { Dot(direction, x), Dot(direction, y), Dot(direction, z) };
            }
            double depth = 0;
            if (!DA.GetData(i, ref depth)) return;
            depth = units.ToMetres(depth);
            var cap = component.GetCap(DA);
            component.SetSolidOutputs(DA, () => tapered
                ? new ExtrudedAreaSolidTapered(start, end, position, local, depth, capped: cap)
                : new ExtrudedAreaSolid(start, position, local, depth, capped: cap));
        }

        private static double Dot(Vector3d v, double[] axis) => v.X * axis[0] + v.Y * axis[1] + v.Z * axis[2];

        protected override Bitmap Icon => Properties.Resources.Extrusion;

        public override Guid ComponentGuid => new Guid("335f6815-4d1f-4f13-ae27-b7db474f7167");
    }

    /// <summary>Extrusion from a start profile to an end profile (IfcExtrudedAreaSolidTapered).</summary>
    public class TaperedExtrusionComponent : SweptSolidComponent
    {
        public TaperedExtrusionComponent()
          : base("Tapered Extrusion", "TExtr",
              "Extrudes a profile that changes to an end profile (IfcExtrudedAreaSolidTapered): straight edges join each corner of the start profile " +
              "to the matching corner of the end profile. IFC2X3 has no tapered solids: there it is written faceted, with a warning.")
        {
        }

        protected override void RegisterInputParams(GH_InputParamManager pManager) => RegisterExtrusionInputs(pManager, tapered: true);

        protected override void SolveInstance(IGH_DataAccess DA) => ExtrusionComponent.SolveExtrusion(this, DA, tapered: true);

        protected override Bitmap Icon => Properties.Resources.TaperedExtrusion;

        public override Guid ComponentGuid => new Guid("ec1ed093-dc86-493f-a0d2-1defb44ea8ba");
    }

    /// <summary>Revolution of a profile about an axis (IfcRevolvedAreaSolid).</summary>
    public class RevolutionComponent : SweptSolidComponent
    {
        public RevolutionComponent()
          : base("Revolution", "Rev",
              "Revolves a profile about an axis (IfcRevolvedAreaSolid): the profile lies in the XY plane of Position and turns by Angle about Axis, " +
              "counterclockwise looking against the axis direction.")
        {
        }

        protected override void RegisterInputParams(GH_InputParamManager pManager) => RegisterRevolutionInputs(pManager, tapered: false);

        protected override void SolveInstance(IGH_DataAccess DA) => SolveRevolution(this, DA, tapered: false);

        internal static void SolveRevolution(SweptSolidComponent component, IGH_DataAccess DA, bool tapered)
        {
            var units = DocumentUnits.For(component);
            var i = 0;
            Profile end = null;
            if (!component.GetProfileInput(DA, i++, out var start) || (tapered && !component.GetProfileInput(DA, i++, out end))) return;
            if (!component.GetPositionInput(DA, i++, units, out var position)) return;
            var axis = Line.Unset;
            if (!DA.GetData(i++, ref axis)) return;
            if (!axis.IsValid || axis.Length <= 0)
            {
                component.AddRuntimeMessage(GH_RuntimeMessageLevel.Error, "Axis is not a valid line.");
                return;
            }
            double angle = 0;
            if (!DA.GetData(i, ref angle)) return;

            // The axis in the coordinates of Position, in metres.
            var toLocal = position.Inverse();
            var from = toLocal.Apply(new[] { units.ToMetres(axis.FromX), units.ToMetres(axis.FromY), units.ToMetres(axis.FromZ) });
            var direction = axis.Direction;
            direction.Unitize();
            var along = toLocal.ApplyVector(new[] { direction.X, direction.Y, direction.Z });
            var tolerance = Math.Max(units.ToleranceMetres, 1e-9);
            if (Math.Abs(from[2]) > tolerance || Math.Abs(along[2]) > 1e-9)
            {
                component.AddRuntimeMessage(GH_RuntimeMessageLevel.Error, "Axis must lie in the XY plane of Position, the plane of the profile.");
                return;
            }
            from[2] = along[2] = 0;
            var cap = component.GetCap(DA);
            component.SetSolidOutputs(DA, () => tapered
                ? new RevolvedAreaSolidTapered(start, end, position, from, along, angle, capped: cap)
                : new RevolvedAreaSolid(start, position, from, along, angle, capped: cap));
        }

        protected override Bitmap Icon => Properties.Resources.Revolution;

        public override Guid ComponentGuid => new Guid("d5f764aa-b2c1-4b3c-a1e8-e01f86b0b89c");
    }

    /// <summary>Revolution from a start profile to an end profile (IfcRevolvedAreaSolidTapered).</summary>
    public class TaperedRevolutionComponent : SweptSolidComponent
    {
        public TaperedRevolutionComponent()
          : base("Tapered Revolution", "TRev",
              "Revolves a profile that changes to an end profile (IfcRevolvedAreaSolidTapered), each corner moving from the start profile to the " +
              "matching corner of the end profile as it turns. The Brep is lofted through sections every 15°. IFC2X3 has no tapered solids: there " +
              "it is written faceted, with a warning.")
        {
        }

        protected override void RegisterInputParams(GH_InputParamManager pManager) => RegisterRevolutionInputs(pManager, tapered: true);

        protected override void SolveInstance(IGH_DataAccess DA) => RevolutionComponent.SolveRevolution(this, DA, tapered: true);

        protected override Bitmap Icon => Properties.Resources.TaperedRevolution;

        public override Guid ComponentGuid => new Guid("1322d118-029f-49ec-8e1b-20e9d298751b");
    }
}
