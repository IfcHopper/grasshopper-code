using IfcHopper.Core.IO;

namespace IfcHopper.Core.Model
{
    /// <summary>
    /// Type of elements (IfcElementType subtype, or an IFC2X3 door or window style), shared by its occurrences through IfcRelDefinesByType.
    /// Its geometry (IfcRepresentationMap) is in the type's own coordinates, like a Rhino block definition; occurrences place it with
    /// <see cref="Element.TypeTransform"/>. Types read from a file are shared by every element that uses them.
    /// </summary>
    public class ElementType : ProductDefinition
    {
        public const string DefaultName = "Hopper Type";

        /// <summary>True for a copy created for editing. On write-back the edited type applies to all of its occurrences.</summary>
        public bool Edited { get; private set; }

        public ElementType(string name, string ifcClass) : this(name, ifcClass, IfcBackend.Schema) { }

        /// <summary>Creates an element type whose IFC class metadata comes from <paramref name="schema"/>.</summary>
        public ElementType(string name, string ifcClass, ISchemaInfo schema) : base(name, ifcClass, schema) { }

        protected override void CopyChildren()
        {
            base.CopyChildren();
            // The edit workflow uses ModelObject.Copy. Only the copy is eligible for type write-back.
            Edited = true;
        }
    }
}
