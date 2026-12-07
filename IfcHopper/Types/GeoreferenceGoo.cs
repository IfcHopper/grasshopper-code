using GH_IO.Serialization;
using Grasshopper.Kernel.Types;
using IfcHopper.Core.Model;

namespace IfcHopper.Types
{
    public class GeoreferenceGoo : IfcHopperGoo<Georeference>
    {
        public GeoreferenceGoo() { }

        public GeoreferenceGoo(Georeference value) : base(value) { }

        public override string TypeName => "IFC Georeference";

        public override string TypeDescription => "IfcHopper georeference (IfcMapConversion to an IfcProjectedCRS).";

        public override IGH_Goo Duplicate() => new GeoreferenceGoo(Value == null ? null : new Georeference(Value.CrsName)
        {
            CrsDescription = Value.CrsDescription,
            GeodeticDatum = Value.GeodeticDatum,
            VerticalDatum = Value.VerticalDatum,
            MapProjection = Value.MapProjection,
            MapZone = Value.MapZone,
            Eastings = Value.Eastings,
            Northings = Value.Northings,
            OrthogonalHeight = Value.OrthogonalHeight,
            XAxisAbscissa = Value.XAxisAbscissa,
            XAxisOrdinate = Value.XAxisOrdinate,
            Scale = Value.Scale,
        });

        public override string ToString() =>
            Value == null ? "Null Georeference" : $"IfcMapConversion: {Value.CrsName} E {Value.Eastings:0.###} N {Value.Northings:0.###}";

        public override bool Write(GH_IWriter writer)
        {
            writer.SetInt32("Version", 1);
            if (Value == null) return true;
            SetString(writer, "CrsName", Value.CrsName);
            SetString(writer, "CrsDescription", Value.CrsDescription);
            SetString(writer, "GeodeticDatum", Value.GeodeticDatum);
            SetString(writer, "VerticalDatum", Value.VerticalDatum);
            SetString(writer, "MapProjection", Value.MapProjection);
            SetString(writer, "MapZone", Value.MapZone);
            writer.SetDouble("Eastings", Value.Eastings);
            writer.SetDouble("Northings", Value.Northings);
            writer.SetDouble("OrthogonalHeight", Value.OrthogonalHeight);
            writer.SetDouble("XAxisAbscissa", Value.XAxisAbscissa);
            writer.SetDouble("XAxisOrdinate", Value.XAxisOrdinate);
            writer.SetDouble("Scale", Value.Scale);
            return true;
        }

        public override bool Read(GH_IReader reader)
        {
            Value = null;
            if (reader.ItemExists("Version") && reader.GetInt32("Version") != 1)
            {
                reader.AddMessage($"Unsupported saved {TypeName} version.", GH_Message_Type.warning);
                return false;
            }

            if (!reader.ItemExists("Eastings"))
            {
                Value = null;
                return true;
            }
            Value = new Georeference(GetString(reader, "CrsName"))
            {
                CrsDescription = GetString(reader, "CrsDescription"),
                GeodeticDatum = GetString(reader, "GeodeticDatum"),
                VerticalDatum = GetString(reader, "VerticalDatum"),
                MapProjection = GetString(reader, "MapProjection"),
                MapZone = GetString(reader, "MapZone"),
                Eastings = reader.GetDouble("Eastings"),
                Northings = reader.ItemExists("Northings") ? reader.GetDouble("Northings") : 0,
                OrthogonalHeight = reader.ItemExists("OrthogonalHeight") ? reader.GetDouble("OrthogonalHeight") : 0,
                XAxisAbscissa = reader.ItemExists("XAxisAbscissa") ? reader.GetDouble("XAxisAbscissa") : 1,
                XAxisOrdinate = reader.ItemExists("XAxisOrdinate") ? reader.GetDouble("XAxisOrdinate") : 0,
                Scale = reader.ItemExists("Scale") ? reader.GetDouble("Scale") : 1,
            };
            return true;
        }

        private static void SetString(GH_IWriter writer, string name, string value)
        {
            if (value != null) writer.SetString(name, value);
        }

        private static string GetString(GH_IReader reader, string name) => reader.ItemExists(name) ? reader.GetString(name) : null;
    }
}
