using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using Grasshopper.Kernel;
using Grasshopper.Kernel.Types;
using IfcHopper.Core.Geometry;
using IfcHopper.Core.Model;
using IfcHopper.Types;
using Rhino.Geometry;

namespace IfcHopper.Components
{
    /// <summary>The type, values, curves and parts of a profile.</summary>
    public class DeconstructProfileComponent : IfcComponent
    {
        public DeconstructProfileComponent()
          : base("Deconstruct Profile", "DeProf",
              "Gives the IFC type, name, dimensions, position, curves and parts of a profile. Lengths in document units, slopes in radians.",
              ComponentCategory.Tab, ComponentCategory.Geometry)
        {
        }

        public override GH_Exposure Exposure => GH_Exposure.secondary;

        protected override void RegisterInputParams(GH_InputParamManager pManager)
        {
            pManager.AddParameter(new ProfileParam(), "Profile", "Pf", "Profile to deconstruct.", GH_ParamAccess.item);
        }

        protected override void RegisterOutputParams(GH_OutputParamManager pManager)
        {
            pManager.AddTextParameter("Type", "T", "IFC entity of the profile, e.g. IfcIShapeProfileDef; Profile's type menu lists the parameterised ones.", GH_ParamAccess.item);
            pManager.AddTextParameter("Name", "N", "Profile name (ProfileName); empty when unnamed.", GH_ParamAccess.item);
            pManager.AddTextParameter("Dimension Names", "DN", "IFC attribute names of the dimensions (e.g. OverallWidth), in IFC order, as Profile's inputs.", GH_ParamAccess.list);
            pManager.AddNumberParameter("Dimension Values", "DV", "Values of the dimensions, matching Dimension Names: lengths in document units, slopes in radians; empty items for optional values not given.", GH_ParamAccess.list);
            pManager.AddPlaneParameter("Position", "P", "Position of a parameterised profile in its XY plane; empty when centred on the origin or for other profiles.", GH_ParamAccess.item);
            pManager.AddCurveParameter("Curves", "C", "Exact curves of the profile in world XY: the outer boundary and holes of each area, or the lines of a curve profile.", GH_ParamAccess.list);
            pManager.AddParameter(new ProfileParam(), "Parts", "Pf", "The profile a derived or mirrored profile transforms, or the profiles of a composite.", GH_ParamAccess.list);
            pManager.AddTransformParameter("Transform", "X", "The transform of a derived profile (the mirror of a mirrored one), in document units.", GH_ParamAccess.item);
            pManager.AddTextParameter("Label", "L", "Label of a derived, mirrored or composite profile.", GH_ParamAccess.item);
        }

        protected override void SolveInstance(IGH_DataAccess DA)
        {
            ProfileGoo goo = null;
            if (!DA.GetData(0, ref goo) || goo?.Value == null) return;
            var profile = goo.Value;
            var units = DocumentUnits.For(this);

            var (type, names, values) = Describe(profile, units);
            DA.SetData(0, type);
            DA.SetData(1, profile.Name);
            DA.SetDataList(2, names);
            DA.SetDataList(3, values.Select(v => v.HasValue ? new GH_Number(v.Value) : null));
            if (profile is ParameterizedProfile parameterized && parameterized.Position != null) DA.SetData(4, ToPlane(parameterized.Position, units));
            DA.SetDataList(5, ProfileCurves.Of(profile, units));

            switch (profile)
            {
                case DerivedProfile derived:
                    DA.SetDataList(6, new[] { new ProfileGoo(derived.Parent) });
                    DA.SetData(7, ToTransform(derived.Operator, units));
                    DA.SetData(8, derived.Label);
                    break;
                case MirroredProfile mirrored:
                    DA.SetDataList(6, new[] { new ProfileGoo(mirrored.Parent) });
                    DA.SetData(7, ToTransform(MirroredProfile.Mirror, units));
                    DA.SetData(8, mirrored.Label);
                    break;
                case CompositeProfile composite:
                    DA.SetDataList(6, composite.Profiles.Select(p => new ProfileGoo(p)));
                    DA.SetData(8, composite.Label);
                    break;
            }
        }

        /// <summary>The IFC entity of the profile and its values (lengths in document units).</summary>
        private static (string Type, List<string> Names, List<double?> Values) Describe(Profile profile, DocumentUnits units)
        {
            double? L(double? metres) => metres.HasValue ? units.FromMetres(metres.Value) : (double?)null;
            switch (profile)
            {
                case ParameterizedProfile p:
                    {
                        var type = ProfileType.Of(p);
                        var values = type.Values(p).Select((v, i) => type.Dimensions[i].Kind == ProfileDimensionKind.Length ? L(v) : v).ToList();
                        return (type.IfcClass, type.Dimensions.Select(d => d.Name).ToList(), values);
                    }
                case ArbitraryProfile a:
                    return (a.Holes.Count > 0 ? "IfcArbitraryProfileDefWithVoids" : "IfcArbitraryClosedProfileDef", new List<string>(), new List<double?>());
                case CenterLineProfile c:
                    return ("IfcCenterLineProfileDef", new List<string> { "Thickness" }, new List<double?> { L(c.Thickness) });
                case OpenProfile _:
                    return ("IfcArbitraryOpenProfileDef", new List<string>(), new List<double?>());
                case OpenCrossProfile x:
                    {
                        var names = new List<string> { "HorizontalWidths" };
                        var values = new List<double?> { x.HorizontalWidths ? 1 : 0 };
                        for (int i = 0; i < x.Widths.Count; i++)
                        {
                            names.Add($"Widths[{i}]");
                            values.Add(L(x.Widths[i]));
                        }
                        for (int i = 0; i < x.Slopes.Count; i++)
                        {
                            names.Add($"Slopes[{i}]");
                            values.Add(x.Slopes[i]);
                        }
                        var offset = x.OffsetPoint;
                        if (offset != null)
                        {
                            names.AddRange(new[] { "OffsetPoint.X", "OffsetPoint.Y" });
                            values.AddRange(new[] { L(offset[0]), L(offset[1]) });
                        }
                        return ("IfcOpenCrossProfileDef", names, values);
                    }
                case MirroredProfile _:
                    return ("IfcMirroredProfileDef", new List<string>(), new List<double?>());
                case DerivedProfile _:
                    return ("IfcDerivedProfileDef", new List<string>(), new List<double?>());
                case CompositeProfile _:
                    return ("IfcCompositeProfileDef", new List<string>(), new List<double?>());
                default:
                    return (profile.GetType().Name, new List<string>(), new List<double?>());
            }
        }

        private static Plane ToPlane(Affine position, DocumentUnits units) =>
            new Plane(new Point3d(units.FromMetres(position.Origin[0]), units.FromMetres(position.Origin[1]), 0),
                new Vector3d(position.X[0], position.X[1], 0), new Vector3d(position.Y[0], position.Y[1], 0));

        private static Transform ToTransform(Affine affine, DocumentUnits units)
        {
            var t = Transform.Identity;
            t.M00 = affine.X[0];
            t.M10 = affine.X[1];
            t.M01 = affine.Y[0];
            t.M11 = affine.Y[1];
            t.M03 = units.FromMetres(affine.Origin[0]);
            t.M13 = units.FromMetres(affine.Origin[1]);
            return t;
        }

        protected override Bitmap Icon => Properties.Resources.DeconstructProfile;

        public override Guid ComponentGuid => new Guid("8f0464e7-7a77-497c-aefd-f4808c3497fe");
    }
}
