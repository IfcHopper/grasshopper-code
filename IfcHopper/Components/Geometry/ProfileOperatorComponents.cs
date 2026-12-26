using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using Grasshopper.Kernel;
using IfcHopper.Core.Geometry;
using IfcHopper.Core.Model;
using IfcHopper.Types;
using Rhino.Geometry;

namespace IfcHopper.Components
{
    /// <summary>Two or more profiles as one (IfcCompositeProfileDef).</summary>
    public class CompositeProfileComponent : IfcComponent
    {
        public CompositeProfileComponent()
          : base("Composite Profile", "CompProf",
              "Combines two or more profiles into one (IfcCompositeProfileDef), e.g. two angles back to back. All areas or all curves. " +
              "Composite profiles inside it are written as one composite of all their parts, as IFC does not nest them.",
              ComponentCategory.Tab, ComponentCategory.Geometry)
        {
        }

        protected override void RegisterInputParams(GH_InputParamManager pManager)
        {
            pManager.AddParameter(new ProfileParam(), "Profiles", "Pf", "Profiles to combine, two or more, in order.", GH_ParamAccess.list);
            pManager.AddTextParameter("Name", "N", "Profile name (ProfileName). Optional.", GH_ParamAccess.item);
            pManager.AddTextParameter("Label", "L", "Label of the combination (Label). Optional.", GH_ParamAccess.item);
            pManager[1].Optional = pManager[2].Optional = true;
        }

        protected override void RegisterOutputParams(GH_OutputParamManager pManager)
        {
            pManager.AddParameter(new ProfileParam(), "Profile", "Pf", "IfcHopper profile, previewed in the world XY plane.", GH_ParamAccess.item);
        }

        protected override void SolveInstance(IGH_DataAccess DA)
        {
            var parts = new List<ProfileGoo>();
            if (!DA.GetDataList(0, parts)) return;
            if (parts.Any(p => p?.Value == null))
            {
                AddRuntimeMessage(GH_RuntimeMessageLevel.Error, "Profiles holds an empty item: every item must be a profile.");
                return;
            }
            string name = null, label = null;
            DA.GetData(1, ref name);
            DA.GetData(2, ref label);
            try
            {
                DA.SetData(0, new ProfileGoo(new CompositeProfile(parts.Select(p => p.Value), Clean(name), Clean(label))));
            }
            catch (ArgumentException e)
            {
                AddRuntimeMessage(GH_RuntimeMessageLevel.Error, MessageOf(e));
            }
        }

        internal static string Clean(string text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

        protected override Bitmap Icon => Properties.Resources.CompositeProfile;

        public override Guid ComponentGuid => new Guid("0c08aaac-a26e-49bb-82c5-052d811e5a0b");
    }

    /// <summary>A profile moved, turned, scaled or mirrored in its plane (IfcDerivedProfileDef).</summary>
    public class DerivedProfileComponent : IfcComponent
    {
        public DerivedProfileComponent()
          : base("Derived Profile", "DerProf",
              "Transforms a profile in its XY plane (IfcDerivedProfileDef with an IfcCartesianTransformationOperator2D): move, turn, scale " +
              "(also unequally along X and Y) and mirror. A transform that shears is written as the faceted outline, with a warning.",
              ComponentCategory.Tab, ComponentCategory.Geometry)
        {
        }

        protected override void RegisterInputParams(GH_InputParamManager pManager)
        {
            pManager.AddParameter(new ProfileParam(), "Profile", "Pf", "Profile to transform.", GH_ParamAccess.item);
            pManager.AddTransformParameter("Transform", "X", "Transform in the XY plane, in document units: it must keep points in that plane (no rotation about X or Y, no move along Z, no projection).", GH_ParamAccess.item);
            pManager.AddTextParameter("Name", "N", "Profile name (ProfileName). Optional.", GH_ParamAccess.item);
            pManager.AddTextParameter("Label", "L", "Label of the derived profile (Label). Optional.", GH_ParamAccess.item);
            pManager[2].Optional = pManager[3].Optional = true;
        }

        protected override void RegisterOutputParams(GH_OutputParamManager pManager)
        {
            pManager.AddParameter(new ProfileParam(), "Profile", "Pf", "IfcHopper profile, previewed in the world XY plane.", GH_ParamAccess.item);
        }

        protected override void SolveInstance(IGH_DataAccess DA)
        {
            ProfileGoo parent = null;
            var transform = Transform.Identity;
            if (!DA.GetData(0, ref parent) || parent?.Value == null || !DA.GetData(1, ref transform)) return;
            string name = null, label = null;
            DA.GetData(2, ref name);
            DA.GetData(3, ref label);

            const double tolerance = 1e-9;
            if (Math.Abs(transform.M20) > tolerance || Math.Abs(transform.M21) > tolerance || Math.Abs(transform.M23) > tolerance
                || Math.Abs(transform.M30) > tolerance || Math.Abs(transform.M31) > tolerance || Math.Abs(transform.M32) > tolerance || Math.Abs(transform.M33 - 1) > tolerance)
            {
                AddRuntimeMessage(GH_RuntimeMessageLevel.Error, "The transform moves points out of the XY plane or projects them; a profile operator acts in the XY plane only.");
                return;
            }
            var units = DocumentUnits.For(this);
            var affine = new Affine(new[] { units.ToMetres(transform.M03), units.ToMetres(transform.M13), 0 },
                new[] { transform.M00, transform.M10, 0 }, new[] { transform.M01, transform.M11, 0 }, new[] { 0, 0, 1.0 });
            if (Math.Abs(transform.M00 * transform.M11 - transform.M01 * transform.M10) < 1e-12)
            {
                AddRuntimeMessage(GH_RuntimeMessageLevel.Error, "The transform flattens the profile to a line or a point.");
                return;
            }
            try
            {
                DA.SetData(0, new ProfileGoo(new DerivedProfile(parent.Value, affine, CompositeProfileComponent.Clean(name), CompositeProfileComponent.Clean(label))));
                if (Math.Abs(transform.M00 * transform.M01 + transform.M10 * transform.M11) > 1e-9 * Math.Sqrt((transform.M00 * transform.M00 + transform.M10 * transform.M10) * (transform.M01 * transform.M01 + transform.M11 * transform.M11)))
                    AddRuntimeMessage(GH_RuntimeMessageLevel.Warning, "The transform shears the profile: IFC operators cannot shear, so it is written as its faceted outline.");
            }
            catch (ArgumentException e)
            {
                AddRuntimeMessage(GH_RuntimeMessageLevel.Error, MessageOf(e));
            }
        }

        protected override Bitmap Icon => Properties.Resources.DerivedProfile;

        public override Guid ComponentGuid => new Guid("65e15935-0881-4257-a17d-9377801ed030");
    }

    /// <summary>A profile mirrored about its Y axis (IfcMirroredProfileDef).</summary>
    public class MirroredProfileComponent : IfcComponent
    {
        public MirroredProfileComponent()
          : base("Mirrored Profile", "MirProf",
              "Mirrors a profile about its Y axis: X becomes −X (IfcMirroredProfileDef; in IFC2X3 an IfcDerivedProfileDef with a mirror operator).",
              ComponentCategory.Tab, ComponentCategory.Geometry)
        {
        }

        protected override void RegisterInputParams(GH_InputParamManager pManager)
        {
            pManager.AddParameter(new ProfileParam(), "Profile", "Pf", "Profile to mirror.", GH_ParamAccess.item);
            pManager.AddTextParameter("Name", "N", "Profile name (ProfileName). Optional.", GH_ParamAccess.item);
            pManager.AddTextParameter("Label", "L", "Label of the mirrored profile (Label). Optional.", GH_ParamAccess.item);
            pManager[1].Optional = pManager[2].Optional = true;
        }

        protected override void RegisterOutputParams(GH_OutputParamManager pManager)
        {
            pManager.AddParameter(new ProfileParam(), "Profile", "Pf", "IfcHopper profile, previewed in the world XY plane.", GH_ParamAccess.item);
        }

        protected override void SolveInstance(IGH_DataAccess DA)
        {
            ProfileGoo parent = null;
            if (!DA.GetData(0, ref parent) || parent?.Value == null) return;
            string name = null, label = null;
            DA.GetData(1, ref name);
            DA.GetData(2, ref label);
            DA.SetData(0, new ProfileGoo(new MirroredProfile(parent.Value, CompositeProfileComponent.Clean(name), CompositeProfileComponent.Clean(label))));
        }

        protected override Bitmap Icon => Properties.Resources.MirroredProfile;

        public override Guid ComponentGuid => new Guid("b024742e-3356-4360-a149-428d5c764cca");
    }
}
