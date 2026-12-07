using System;
using GH_IO.Serialization;
using Grasshopper.Kernel.Types;

namespace IfcHopper.Types
{
    /// <summary>
    /// Base Grasshopper wrapper for IfcHopper Core objects. Data is passed by reference:
    /// components must not modify incoming objects, they create new ones.
    /// </summary>
    public abstract class IfcHopperGoo<T> : GH_Goo<T> where T : class
    {
        protected IfcHopperGoo() { }

        protected IfcHopperGoo(T value) : base(value) { }

        public override bool IsValid => Value != null;

        /// <summary>Copies the wrapper. Small persistent values and wrappers with their own caches override this method.</summary>
        public override IGH_Goo Duplicate() => (IGH_Goo)MemberwiseClone();

        protected virtual string Label => Value.ToString();

        protected virtual string NullLabel =>
            "Null " + (TypeName.StartsWith("IFC ", StringComparison.Ordinal) ? TypeName.Substring(4) : TypeName);

        public override string ToString() => Value == null ? NullLabel : Label;

        public override bool Write(GH_IWriter writer)
        {
            if (Value == null) return true;
            writer.AddMessage($"{TypeName} cannot be saved as internalised data. Keep it connected to the component that supplies it.", GH_Message_Type.warning);
            return false;
        }

        public override bool Read(GH_IReader reader)
        {
            Value = null;
            reader.AddMessage($"{TypeName} has no saved value. Reconnect the component that supplies it.", GH_Message_Type.warning);
            return false;
        }

        public override bool CastFrom(object source)
        {
            if (source is T value)
            {
                Value = value;
                return true;
            }
            return false;
        }

        public override bool CastTo<Q>(ref Q target)
        {
            if (Value is Q value)
            {
                target = value;
                return true;
            }
            return false;
        }
    }
}
