using System;
using System.Linq;
using IfcHopper.Core.IO;
using IfcHopper.Core.Model;
using Xbim.Ifc4.Interfaces;

namespace IfcHopper.Core.Backends.Xbim
{
    /// <summary>
    /// Swept area solids (extruded and revolved, swept along a curve) and swept disks as IFC: the DATA section of a STEP file holding the solid, its profiles and its colour (an
    /// <c>IfcStyledItem</c>), written by the entity builder in metres and radians and read back by <see cref="XbimGeometryReader.Solid"/>.
    /// </summary>
    /// <remarks>
    /// Text: a first line "IfcHopperSolid 1", a second line with the schema and the label of the solid entity, then the entity lines.
    /// IFC4X3_ADD2, or IFC2X3 for a plain solid with a crane rail profile. A tapered solid saves a crane rail as its outline, with a change;
    /// one whose start and end are both crane rails cannot be saved, as the two outlines no longer pair: the text is null and the change says so.
    /// Uncapped sweeps: those with an IFC surface are saved as it, in format 2 (format 1 readers would not know surfaces); the others under
    /// the keyword "IfcHopperUncappedSolid" as their capped solid. An open curve swept where IFC has no surface cannot be saved. CSG primitives,
    /// unions, intersections, cut bodies and clippings of such solids are saved in format 2.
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
        public bool CanWrite(BodyItem solid) => solid is SweptAreaSolid || solid is SweptDiskSolid || IsCsg(solid);

        /// <summary>
        /// A CSG primitive, or a union, intersection, cut body or clipping whose operands are all capped swept solids, swept disks or CSG items
        /// of this kind (meshes and Breps are not saved as text).
        /// </summary>
        private static bool IsCsg(BodyItem item)
        {
            bool Operand(BodyItem o) => o is SweptAreaSolid s && s.Capped || o is SweptDiskSolid || IsCsg(o);
            switch (item)
            {
                case CsgPrimitive _: return true;
                case BooleanResult b: return Operand(b.First) && Operand(b.Second);
                case ClippedSolid c: return Operand(c.Body);
                case CutBody cut: return Operand(cut.Body) && cut.Cuts.All(Operand);
                default: return false;
            }
        }

        /// <inheritdoc />
        public string Write(BodyItem item, out string[] changes)
        {
            if (item == null) throw new ArgumentNullException(nameof(item));
            if (IsCsg(item)) return XbimStepFragment.Write(Keyword, Version, IfcSchema.Ifc4x3, _schema, b => b.NewStyledSolid(item), out changes);
            if (item is SweptDiskSolid disk) return XbimStepFragment.Write(Keyword, 1, IfcSchema.Ifc4x3, _schema, b => b.NewStyledSolid(disk), out changes);
            if (!(item is SweptAreaSolid solid)) throw new ArgumentException("Only swept area solids and swept disks are saved as text.", nameof(item));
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
            // IFC2X3 keeps crane rail profiles, but has only extrusions and revolutions of the solids saved here.
            var schema = !tapered && !(solid is DirectrixSweptAreaSolid) && XbimProfileText.HasCraneRail(solid.SweptArea) ? IfcSchema.Ifc2x3 : IfcSchema.Ifc4x3;
            // Capped solids stay in format 1, which earlier IfcHopper 1.2 builds read.
            var text = XbimStepFragment.Write(keyword, 1, schema, _schema, b => b.NewStyledSolid(capped), out changes);
            if (text == null) changes = new[] { "This tapered solid cannot be saved: only IFC2X3 has its crane rail profiles, and it has no tapered solids." };
            return text;
        }

        /// <inheritdoc />
        public BodyItem Read(string text)
        {
            var uncapped = text != null && text.StartsWith(UncappedKeyword + " ", StringComparison.Ordinal);
            return XbimStepFragment.Read(text, uncapped ? UncappedKeyword : Keyword, uncapped ? 1 : Version, "solid", (reader, entity) =>
            {
                var item = entity as IIfcRepresentationItem;
                var csg = item is IIfcCsgPrimitive3D || item is IIfcBooleanResult || item is IIfcCsgSolid;
                var solid = (item == null ? null : csg ? reader.Saved(item) : (BodyItem)reader.Solid(item) ?? reader.Sweep(item)) ?? throw new FormatException($"#{entity.EntityLabel} is not a swept solid.");
                if (uncapped) solid = ((SweptAreaSolid)solid).WithCapped(false);
                return solid.WithColour(reader.StyleColourOf(item));
            });
        }
    }
}
