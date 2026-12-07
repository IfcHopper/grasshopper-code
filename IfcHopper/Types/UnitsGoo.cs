using GH_IO.Serialization;
using Grasshopper.Kernel.Types;
using IfcHopper.Core.Model;

namespace IfcHopper.Types
{
    public class UnitsGoo : IfcHopperGoo<Units>
    {
        public UnitsGoo() { }

        public UnitsGoo(Units value) : base(value) { }

        public override string TypeName => "IFC Units";

        public override string TypeDescription => "IfcHopper project units (IfcUnitAssignment).";

        public override IGH_Goo Duplicate() => new UnitsGoo(Value == null ? null : new Units
        {
            Length = Value.Length,
            Area = Value.Area,
            Volume = Value.Volume,
            Angle = Value.Angle,
        });

        public override string ToString() =>
            Value == null ? "Null Units" : $"IfcUnitAssignment: {Value.Length.Symbol}, {Value.Area.Symbol}, {Value.Volume.Symbol}, {Value.Angle.Symbol}";

        public override bool Write(GH_IWriter writer)
        {
            writer.SetInt32("Version", 1);
            if (Value == null) return true;
            writer.SetString("Length", Value.Length.Symbol);
            writer.SetString("Area", Value.Area.Symbol);
            writer.SetString("Volume", Value.Volume.Symbol);
            writer.SetString("Angle", Value.Angle.Symbol);
            return true;
        }

        public override bool Read(GH_IReader reader)
        {
            Value = null;
            // An absent version identifies definitions written before versioning.
            if (reader.ItemExists("Version") && reader.GetInt32("Version") != 1)
            {
                reader.AddMessage($"Unsupported saved {TypeName} version.", GH_Message_Type.warning);
                return false;
            }

            if (!reader.ItemExists("Length"))
            {
                Value = null;
                return true;
            }
            var units = new Units();
            UnitDefinition ReadUnit(string key, UnitKind kind, UnitDefinition fallback) =>
                reader.ItemExists(key) ? Units.Find(kind, reader.GetString(key)) : fallback;

            units.Length = ReadUnit("Length", UnitKind.Length, units.Length);
            units.Area = ReadUnit("Area", UnitKind.Area, units.Area);
            units.Volume = ReadUnit("Volume", UnitKind.Volume, units.Volume);
            units.Angle = ReadUnit("Angle", UnitKind.Angle, units.Angle);
            if (units.Length == null || units.Area == null || units.Volume == null || units.Angle == null)
            {
                reader.AddMessage("Saved IFC units contain an unknown symbol. Reconnect the Units component.", GH_Message_Type.warning);
                return false;
            }
            Value = units;
            return true;
        }
    }
}
