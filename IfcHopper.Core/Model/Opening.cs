using System;
using System.Collections.Generic;
using IfcHopper.Core.IO;

namespace IfcHopper.Core.Model
{
    /// <summary>
    /// Opening or recess in an element (IfcOpeningElement, or another IfcFeatureElementSubtraction), related to the element it voids by
    /// IfcRelVoidsElement. Its geometry is the volume subtracted from the host, whose own body stays uncut, as IFC stores it.
    /// Doors and windows fill it through IfcRelFillsElement.
    /// </summary>
    public class Opening : Element
    {
        public const string DefaultOpeningClass = "IfcOpeningElement";
        public const string DefaultOpeningName = "Hopper Opening";

        private LazyList<Element> _fills = new LazyList<Element>();

        /// <summary>
        /// Elements filling the opening (IfcRelFillsElement), e.g. a door or window. Read from a file they are separate objects with the
        /// same GlobalId as the element in the spatial structure.
        /// </summary>
        /// <remarks>Loads the filling elements from the source model on first access. Their geometry loads separately.</remarks>
        public List<Element> Fills => _fills.Value;
        internal bool FillsLoaded => _fills.IsLoaded;

        /// <summary>Fills <see cref="Fills"/> on first access (models read from a file).</summary>
        internal void LoadFills(Func<IEnumerable<Element>> loader) => _fills.SetLoader(loader);

        public Opening(string name = DefaultOpeningName, string ifcClass = DefaultOpeningClass) : base(name, ifcClass)
        {
        }

        /// <summary>Creates an opening whose IFC class metadata comes from <paramref name="schema"/>.</summary>
        public Opening(string name, string ifcClass, ISchemaInfo schema) : base(name, ifcClass, schema) { }

        protected override void CopyChildren()
        {
            base.CopyChildren();
            _fills = LazyList<Element>.CopyOf(_fills);
        }
    }
}
