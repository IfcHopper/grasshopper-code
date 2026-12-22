using System;
using System.Linq;
using IfcHopper.Core.IO;
using IfcHopper.Core.Model;
using Xbim.Ifc4.Interfaces;

namespace IfcHopper.Core.Backends.Xbim
{
    /// <summary>
    /// Profiles as IFC: the DATA section of a STEP file holding the profile, written by <see cref="XbimEntityBuilder.NewProfile"/> in
    /// metres and radians and read back by <see cref="XbimGeometryReader.ProfileOf"/>, whose round trip ProfileWriteTests check.
    /// </summary>
    /// <remarks>
    /// Text: a first line "IfcHopperProfile 1", a second line with the schema and the label of the profile entity (e.g. "IFC4X3_ADD2 #12"),
    /// then the entity lines. IFC4X3_ADD2 keeps every type but the crane rails, which are saved in IFC2X3; a profile holding both a crane
    /// rail and a type IFC2X3 lacks (mirrored, open cross) is saved with that type's IFC2X3 fallback, reported in the changes.
    /// </remarks>
    public sealed class XbimProfileText : IProfileText
    {
        private const string Keyword = "IfcHopperProfile";
        private const int Version = 1;

        private readonly ISchemaInfo _schema;

        /// <summary>Creates the converter, with the schema information the entity builder uses.</summary>
        public XbimProfileText(ISchemaInfo schema) => _schema = schema ?? throw new ArgumentNullException(nameof(schema));

        /// <inheritdoc />
        public string Write(Profile profile, out string[] changes)
        {
            if (profile == null) throw new ArgumentNullException(nameof(profile));
            return XbimStepFragment.Write(Keyword, Version, HasCraneRail(profile) ? IfcSchema.Ifc2x3 : IfcSchema.Ifc4x3, _schema, b => b.NewProfile(profile), out changes);
        }

        /// <inheritdoc />
        public Profile Read(string text) =>
            XbimStepFragment.Read(text, Keyword, Version, "profile", (reader, entity) =>
                reader.ProfileOf(entity as IIfcProfileDef ?? throw new FormatException($"#{entity.EntityLabel} is not a profile.")));

        /// <summary>Whether the profile is or holds a crane rail, which only IFC2X3 has.</summary>
        internal static bool HasCraneRail(Profile profile)
        {
            switch (profile)
            {
                case DerivedProfile d: return HasCraneRail(d.Parent);
                case MirroredProfile m: return HasCraneRail(m.Parent);
                case CompositeProfile c: return c.Profiles.Any(HasCraneRail);
                default: return profile is CraneRailAShapeProfile || profile is CraneRailFShapeProfile;
            }
        }
    }
}
