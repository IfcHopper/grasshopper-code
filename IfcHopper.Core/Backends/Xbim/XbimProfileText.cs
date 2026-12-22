using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using IfcHopper.Core.IO;
using IfcHopper.Core.Model;
using Xbim.Ifc4.Interfaces;
using Xbim.IO.Memory;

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
        private const string Magic = "IfcHopperProfile";
        private const int Version = 1;

        private readonly ISchemaInfo _schema;

        /// <summary>Creates the converter, with the schema information the entity builder uses.</summary>
        public XbimProfileText(ISchemaInfo schema) => _schema = schema ?? throw new ArgumentNullException(nameof(schema));

        /// <inheritdoc />
        public string Write(Profile profile, out string[] changes)
        {
            if (profile == null) throw new ArgumentNullException(nameof(profile));
            var schema = Contains(profile, p => p is CraneRailAShapeProfile || p is CraneRailFShapeProfile) ? IfcSchema.Ifc2x3 : IfcSchema.Ifc4x3;
            using (var ifc = new MemoryModel(XbimIfcWriter.Factory(schema)))
            {
                int label;
                using (var txn = ifc.BeginTransaction("profile"))
                {
                    var builder = new XbimEntityBuilder(ifc, _schema, 1.0, null, new Units());
                    label = builder.NewProfile(profile).EntityLabel;
                    changes = builder.Warnings.ToArray();
                    txn.Commit();
                }
                string step;
                using (var stream = new MemoryStream())
                {
                    ifc.SaveAsStep21(stream);
                    step = Encoding.UTF8.GetString(stream.ToArray());
                }
                var lines = step.Replace("\r\n", "\n").Split('\n');
                var data = lines.SkipWhile(l => l.Trim() != "DATA;").Skip(1).TakeWhile(l => l.Trim() != "ENDSEC;");
                return string.Join("\n", new[] { $"{Magic} {Version}", $"{schema.Name()} #{label}" }.Concat(data));
            }
        }

        /// <inheritdoc />
        public Profile Read(string text)
        {
            var lines = (text ?? throw new FormatException("No saved profile.")).Replace("\r\n", "\n").Split('\n');
            var first = lines[0].Split(' ');
            if (first.Length != 2 || first[0] != Magic || !int.TryParse(first[1], out var version)) throw new FormatException("The text is not a saved IfcHopper profile.");
            if (version > Version) throw new FormatException($"The profile was saved by a later IfcHopper (format {version}); this one reads format {Version} and earlier.");
            var second = lines.Length > 1 ? lines[1].Split(' ') : new string[0];
            if (second.Length != 2 || !second[1].StartsWith("#", StringComparison.Ordinal) || !int.TryParse(second[1].Substring(1), out var label))
                throw new FormatException("The saved profile names no profile entity.");
            var schema = IfcSchemas.Parse(second[0]) ?? throw new FormatException($"Unknown schema {second[0]}.");

            var step = "ISO-10303-21;\nHEADER;\nFILE_DESCRIPTION((''),'2;1');\nFILE_NAME('','',(''),(''),'','','');\n" +
                $"FILE_SCHEMA(('{second[0]}'));\nENDSEC;\nDATA;\n" + string.Join("\n", lines.Skip(2)) + "\nENDSEC;\nEND-ISO-10303-21;\n";
            using (var ifc = new MemoryModel(XbimIfcWriter.Factory(schema)))
            using (var stream = new MemoryStream(Encoding.UTF8.GetBytes(step)))
            {
                ifc.LoadStep21(stream, stream.Length);
                var entity = ifc.Instances[label] as IIfcProfileDef ?? throw new FormatException($"#{label} is not a profile.");
                var reader = new XbimGeometryReader(1, null, new List<string>(), new XbimGeometryReader.FacetCache(), new XbimGeometryReader.StyleIndex(ifc));
                try
                {
                    return reader.ProfileOf(entity);
                }
                catch (Exception e) when (e is NotSupportedException || e is ArgumentException)
                {
                    throw new FormatException($"The saved profile cannot be read: {e.Message}", e);
                }
            }
        }

        private static bool Contains(Profile profile, Func<Profile, bool> match)
        {
            switch (profile)
            {
                case DerivedProfile d: return match(d) || Contains(d.Parent, match);
                case MirroredProfile m: return match(m) || Contains(m.Parent, match);
                case CompositeProfile c: return match(c) || c.Profiles.Any(p => Contains(p, match));
                default: return match(profile);
            }
        }
    }
}
