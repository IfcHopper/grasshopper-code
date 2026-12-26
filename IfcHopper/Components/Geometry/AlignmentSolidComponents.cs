using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using Grasshopper.Kernel;
using IfcHopper.Core.Model;
using IfcHopper.Types;

namespace IfcHopper.Components
{
    /// <summary>Base of the components of solids along an alignment: the alignment input and the note on how they are written.</summary>
    public abstract class AlignmentSolidComponent : SweptSolidComponent
    {
        /// <summary>How solids along an alignment are written, for the component descriptions.</summary>
        internal const string Writing =
            " The solid stays linked to the alignment, which must be in the same project, and follows it when the alignment changes. It is written " +
            "as this IFC4X3 entity when its element is placed where the alignment is (both at the world origin by default) and it is capped; else, " +
            "and in IFC4 and IFC2X3, which have no alignments, as a faceted mesh, with a warning. Offset alignments and alignments without a " +
            "vertical layout are refused.";

        protected AlignmentSolidComponent(string name, string nickname, string description)
          : base(name, nickname, description + Writing)
        {
        }

        protected static void AddAlignment(GH_InputParamManager pManager) =>
            pManager.AddParameter(new AlignmentParam(), "Alignment", "Al",
                "IfcHopper alignment of the model the element is in, with a vertical layout; not an offset alignment.", GH_ParamAccess.item);

        protected static void AddFollowCant(GH_InputParamManager pManager) =>
            pManager.AddBooleanParameter("Follow Cant", "FC",
                "True: the sections are raised and tilted with the cant of the alignment, e.g. for a track bed. False: upright, at the height of the " +
                "vertical layout. No effect without cant.", GH_ParamAccess.item, false);

        /// <summary>Adds the Cap input, the last one.</summary>
        protected static void AddAlignmentCap(GH_InputParamManager pManager) =>
            pManager.AddBooleanParameter("Cap", "C",
                "True (default) closes the ends with the profiles, a solid; false leaves them open, a surface, written to IFC as an open faceted mesh, since IFC has no such surfaces.", GH_ParamAccess.item, true);

        /// <summary>Gets the alignment of input 0.</summary>
        internal static bool GetAlignment(IGH_DataAccess DA, out Alignment alignment)
        {
            AlignmentGoo goo = null;
            alignment = ComponentInputs.TryGetValid(DA, 0, ref goo) ? goo.Value : null;
            return alignment != null;
        }
    }

    /// <summary>Cross sections along an alignment, interpolated linearly between them (IfcSectionedSolidHorizontal).</summary>
    public class SectionedSolidComponent : AlignmentSolidComponent
    {
        private static class Input
        {
            public const int Alignment = 0;
            public const int Profiles = 1;
            public const int Distances = 2;
            public const int Lateral = 3;
            public const int Vertical = 4;
            public const int FollowCant = 5;
            public const int VerticalSections = 6;
        }

        public SectionedSolidComponent()
          : base("Sectioned Solid", "Sectioned",
              "A solid through cross sections along an alignment (IfcSectionedSolidHorizontal), e.g. a road or a cutting whose section changes: each " +
              "profile is placed across the alignment at its distance, its X axis to the left and its Y axis up, square to the alignment in 3D " +
              "(tilted back by the gradient) or, with Vertical Sections, in a vertical plane; between two sections every point " +
              "of the profile moves straight from one to the other. All profiles must be of one type and have the same number of curves and " +
              "corners, e.g. Derived Profiles of one profile, or parameterised profiles of one kind.")
        {
        }

        protected override void RegisterInputParams(GH_InputParamManager pManager)
        {
            AddAlignment(pManager);
            pManager.AddParameter(new ProfileParam(), "Profiles", "Pf",
                "Profiles of the cross sections, in order along the alignment, at least two, areas. Their XY plane " +
                "is placed across the alignment.", GH_ParamAccess.list);
            pManager.AddNumberParameter("Distances", "Di",
                "Distance of each cross section along the horizontal curve of the alignment from its start, in document units, one per profile and " +
                "increasing. Not the station value.", GH_ParamAccess.list);
            pManager[pManager.AddNumberParameter("Lateral", "La",
                "Horizontal offset of each cross section in document units, positive to the left: one value per profile, or one for all. Empty: 0.",
                GH_ParamAccess.list)].Optional = true;
            pManager[pManager.AddNumberParameter("Vertical", "Ve",
                "Vertical offset of each cross section in document units, positive upwards, perpendicular to the alignment in its vertical plane: one " +
                "value per profile, or one for all. Empty: 0.", GH_ParamAccess.list)].Optional = true;
            AddFollowCant(pManager);
            pManager.AddBooleanParameter("Vertical Sections", "VS",
                "False (default): each section is square to the alignment in 3D, tilted back by the gradient, as IFC places sections without axes. " +
                "True: each section stands in a vertical plane across the alignment, e.g. for walls that stay plumb; written with the axes of each " +
                "section. No difference on a level alignment.", GH_ParamAccess.item, false);
            AddAlignmentCap(pManager);
        }

        protected override void SolveInstance(IGH_DataAccess DA)
        {
            if (!GetAlignment(DA, out var alignment)) return;
            var goos = new List<ProfileGoo>();
            var distances = new List<double>();
            if (!DA.GetDataList(Input.Profiles, goos) || !DA.GetDataList(Input.Distances, distances)) return;
            var profiles = goos.Select(g => g?.Value).ToList();
            if (profiles.Any(p => p == null))
            {
                AddRuntimeMessage(GH_RuntimeMessageLevel.Error, "Profiles has empty items.");
                return;
            }
            if (distances.Count != profiles.Count)
            {
                AddRuntimeMessage(GH_RuntimeMessageLevel.Error, $"Give one distance per profile: {profiles.Count} profiles, {distances.Count} distances.");
                return;
            }
            if (!GetOffsets(DA, Input.Lateral, "Lateral", profiles.Count, out var lateral) || !GetOffsets(DA, Input.Vertical, "Vertical", profiles.Count, out var vertical))
                return;
            bool followCant = false, verticalSections = false;
            DA.GetData(Input.FollowCant, ref followCant);
            DA.GetData(Input.VerticalSections, ref verticalSections);
            var cap = GetCap(DA);
            var units = DocumentUnits.For(this);
            SetSolidOutputs(DA, () => new SectionedSolidHorizontal(alignment,
                profiles.Select((p, i) => new AlignmentCrossSection(p, units.ToMetres(distances[i]), units.ToMetres(lateral[i]), units.ToMetres(vertical[i]))),
                followCant, capped: cap, verticalSections: verticalSections));
        }

        /// <summary>The offsets of input <paramref name="index"/>, one per cross section; false, with an error, for a wrong count.</summary>
        private bool GetOffsets(IGH_DataAccess DA, int index, string name, int count, out List<double> offsets)
        {
            var values = new List<double>();
            DA.GetDataList(index, values);
            offsets = values.Count == 0 ? Enumerable.Repeat(0.0, count).ToList()
                : values.Count == 1 ? Enumerable.Repeat(values[0], count).ToList()
                : values.Count == count ? values : null;
            if (offsets == null) AddRuntimeMessage(GH_RuntimeMessageLevel.Error, $"Give one {name} value per profile, or one for all: {count} profiles, {values.Count} values.");
            return offsets != null;
        }

        protected override Bitmap Icon => Properties.Resources.SectionedSolid;

        public override Guid ComponentGuid => new Guid("c157e3bf-4883-44ff-b1a3-7fc68c76ff08");
    }

    /// <summary>A profile swept along an alignment (IfcDirectrixDerivedReferenceSweptAreaSolid).</summary>
    public class AlignmentSweepComponent : AlignmentSolidComponent
    {
        private static class Input
        {
            public const int Alignment = 0;
            public const int Profile = 1;
            public const int Start = 2;
            public const int End = 3;
            public const int FollowCant = 4;
        }

        public AlignmentSweepComponent()
          : base("Alignment Sweep", "AlSweep",
              "Sweeps a profile along an alignment (IfcDirectrixDerivedReferenceSweptAreaSolid), e.g. a kerb, a barrier or a rail: the profile is " +
              "placed square to the alignment in 3D (tilted back by the gradient), its X axis to the left and its Y axis up, from Start to End.")
        {
        }

        protected override void RegisterInputParams(GH_InputParamManager pManager)
        {
            AddAlignment(pManager);
            pManager.AddParameter(new ProfileParam(), "Profile", "Pf",
                "Profile to sweep, an area. Its XY plane is placed across the alignment: offset it in the profile " +
                "to move the solid off the alignment.", GH_ParamAccess.item);
            pManager[pManager.AddNumberParameter("Start", "S",
                "Distance along the horizontal curve of the alignment where the sweep starts, in document units. Empty: the start of the alignment. " +
                "Not the station value.", GH_ParamAccess.item)].Optional = true;
            pManager[pManager.AddNumberParameter("End", "E",
                "Distance along the horizontal curve of the alignment where the sweep ends, in document units; more than Start. Empty: the end of " +
                "the alignment. Not the station value.", GH_ParamAccess.item)].Optional = true;
            AddFollowCant(pManager);
            AddAlignmentCap(pManager);
        }

        protected override void SolveInstance(IGH_DataAccess DA)
        {
            if (!GetAlignment(DA, out var alignment)) return;
            if (!GetProfileInput(DA, Input.Profile, out var profile)) return;
            var units = DocumentUnits.For(this);
            double start = 0, end = 0;
            double? startDistance = DA.GetData(Input.Start, ref start) ? units.ToMetres(start) : (double?)null;
            double? endDistance = DA.GetData(Input.End, ref end) ? units.ToMetres(end) : (double?)null;
            var followCant = false;
            DA.GetData(Input.FollowCant, ref followCant);
            var cap = GetCap(DA);
            SetSolidOutputs(DA, () => new AlignmentSweptAreaSolid(profile, alignment, startDistance, endDistance, followCant, capped: cap));
        }

        protected override Bitmap Icon => Properties.Resources.AlignmentSweep;

        public override Guid ComponentGuid => new Guid("89870205-eb27-4ac5-9161-ce5b97cb876b");
    }
}
