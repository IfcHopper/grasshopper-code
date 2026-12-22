using System;
using IfcHopper.Core.IO;
using IfcHopper.Core.Model;
using Xbim.Ifc4.Interfaces;

namespace IfcHopper.Core.Backends.Xbim
{
    /// <summary>
    /// Extruded and revolved solids as IFC: the DATA section of a STEP file holding the solid, its profiles and its colour (an
    /// <c>IfcStyledItem</c>), written by the entity builder in metres and radians and read back by <see cref="XbimGeometryReader.Solid"/>.
    /// </summary>
    /// <remarks>
    /// Text: a first line "IfcHopperSolid 1", a second line with the schema and the label of the solid entity, then the entity lines.
    /// IFC4X3_ADD2, or IFC2X3 for a plain solid with a crane rail profile. A tapered solid saves a crane rail as its outline, with a change;
    /// one whose start and end are both crane rails cannot be saved, as the two outlines no longer pair: the text is null and the change says so.
    /// Uncapped sweeps: those with an IFC surface are saved as it, in format 2 (format 1 readers would not know surfaces); the others under
    /// the keyword "IfcHopperUncappedSolid" as their capped solid. An open curve swept where IFC has no surface cannot be saved.
    /// </remarks>
    public sealed class XbimSolidText : ISolidText
    {
        private const string Keyword = "IfcHopperSolid";
        private const int Version = 2;
        private const string UncappedKeyword = "IfcHopperUncappedSolid";

        private readonly ISchemaInfo _schema;

        /// <summary>Creates the converter, with the schema information the entity builder uses.</summary>
        public XbimSolidText(ISchemaInfo schema) => _schema = schema ?? throw new ArgumentNullException(nameof(schema));

        /// <inheritdoc />
        public string Write(SweptAreaSolid solid, out string[] changes)
        {
            if (solid == null) throw new ArgumentNullException(nameof(solid));
            var tapered = solid is ExtrudedAreaSolidTapered || solid is RevolvedAreaSolidTapered;
            if (!solid.Capped && XbimEntityBuilder.SurfaceWritable(solid))
                return XbimStepFragment.Write(Keyword, Version, IfcSchema.Ifc4x3, _schema, b => b.NewStyledSurface(solid), out changes);
            if (!solid.Capped && solid.SweptArea.IsCurve)
            {
                changes = new[] { "This uncapped sweep cannot be saved: IFC sweeps an open curve only as a plain extrusion or a whole turn." };
                return null;
            }
            var keyword = solid.Capped ? Keyword : UncappedKeyword;
            var capped = solid.WithCapped(true);
            var schema = !tapered && XbimProfileText.HasCraneRail(solid.SweptArea) ? IfcSchema.Ifc2x3 : IfcSchema.Ifc4x3;
            // Capped solids stay in format 1, which earlier IfcHopper 1.2 builds read.
            var text = XbimStepFragment.Write(keyword, 1, schema, _schema, b => b.NewStyledSolid(capped), out changes);
            if (text == null) changes = new[] { "This tapered solid cannot be saved: only IFC2X3 has its crane rail profiles, and it has no tapered solids." };
            return text;
        }

        /// <inheritdoc />
        public SweptAreaSolid Read(string text)
        {
            var uncapped = text != null && text.StartsWith(UncappedKeyword + " ", StringComparison.Ordinal);
            return XbimStepFragment.Read(text, uncapped ? UncappedKeyword : Keyword, uncapped ? 1 : Version, "solid", (reader, entity) =>
            {
                var item = entity as IIfcRepresentationItem;
                var solid = (item == null ? null : reader.Solid(item)) ?? throw new FormatException($"#{entity.EntityLabel} is not an extruded or revolved solid.");
                if (uncapped) solid = solid.WithCapped(false);
                return (SweptAreaSolid)solid.WithColour(reader.StyleColourOf(item));
            });
        }
    }
}
