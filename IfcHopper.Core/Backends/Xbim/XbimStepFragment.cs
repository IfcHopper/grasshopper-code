using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using IfcHopper.Core.IO;
using IfcHopper.Core.Model;
using Xbim.Common;
using Xbim.IO.Memory;

namespace IfcHopper.Core.Backends.Xbim
{
    /// <summary>
    /// Values saved as the DATA section of a small STEP file, in metres and radians: a first line with a keyword and the format version, a
    /// second line with the schema and the label of the root entity (e.g. "IFC4X3_ADD2 #12"), then the entity lines.
    /// </summary>
    internal static class XbimStepFragment
    {
        /// <summary>The text of the entities <paramref name="write"/> makes with a builder in metres and radians.</summary>
        /// <returns>The text, or null when <paramref name="write"/> wrote nothing.</returns>
        public static string Write(string keyword, int version, IfcSchema schema, ISchemaInfo schemaInfo, Func<XbimEntityBuilder, IPersistEntity> write, out string[] changes)
        {
            using (var ifc = new MemoryModel(XbimIfcWriter.Factory(schema)))
            {
                int label;
                using (var txn = ifc.BeginTransaction("fragment"))
                {
                    var builder = new XbimEntityBuilder(ifc, schemaInfo, 1.0, null, new Units());
                    var root = write(builder);
                    changes = builder.Warnings.ToArray();
                    if (root == null) return null;
                    label = root.EntityLabel;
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
                return string.Join("\n", new[] { $"{keyword} {version}", $"{schema.Name()} #{label}" }.Concat(data));
            }
        }

        /// <summary>Reads text written by <see cref="Write"/>: <paramref name="read"/> gets the root entity and a reader in metres.</summary>
        /// <param name="what">What the text holds, for messages, e.g. "profile".</param>
        /// <exception cref="FormatException">The text is not of this kind, of a later version, or cannot be read.</exception>
        public static T Read<T>(string text, string keyword, int version, string what, Func<XbimGeometryReader, IPersistEntity, T> read)
        {
            var lines = (text ?? throw new FormatException($"No saved {what}.")).Replace("\r\n", "\n").Split('\n');
            var first = lines[0].Split(' ');
            if (first.Length != 2 || first[0] != keyword || !int.TryParse(first[1], out var saved)) throw new FormatException($"The text is not a saved IfcHopper {what}.");
            if (saved > version) throw new FormatException($"The {what} was saved by a later IfcHopper (format {saved}); this one reads format {version} and earlier.");
            var second = lines.Length > 1 ? lines[1].Split(' ') : new string[0];
            if (second.Length != 2 || !second[1].StartsWith("#", StringComparison.Ordinal) || !int.TryParse(second[1].Substring(1), out var label))
                throw new FormatException($"The saved {what} names no entity.");
            var schema = IfcSchemas.Parse(second[0]) ?? throw new FormatException($"Unknown schema {second[0]}.");

            var step = "ISO-10303-21;\nHEADER;\nFILE_DESCRIPTION((''),'2;1');\nFILE_NAME('','',(''),(''),'','','');\n" +
                $"FILE_SCHEMA(('{second[0]}'));\nENDSEC;\nDATA;\n" + string.Join("\n", lines.Skip(2)) + "\nENDSEC;\nEND-ISO-10303-21;\n";
            using (var ifc = new MemoryModel(XbimIfcWriter.Factory(schema)))
            using (var stream = new MemoryStream(Encoding.UTF8.GetBytes(step)))
            {
                ifc.LoadStep21(stream, stream.Length);
                var entity = ifc.Instances[label] ?? throw new FormatException($"The saved {what} has no entity #{label}.");
                var reader = new XbimGeometryReader(1, null, new List<string>(), new XbimGeometryReader.FacetCache(), new XbimGeometryReader.StyleIndex(ifc));
                try
                {
                    return read(reader, entity);
                }
                catch (Exception e) when (e is NotSupportedException || e is ArgumentException)
                {
                    throw new FormatException($"The saved {what} cannot be read: {e.Message}", e);
                }
            }
        }
    }
}
