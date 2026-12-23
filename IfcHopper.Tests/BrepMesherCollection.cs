using Xunit;

namespace IfcHopper.Tests
{
    /// <summary>
    /// The test classes that set <see cref="IfcHopper.Core.Model.BrepGeometry.Mesher"/>, a static the whole process shares: xUnit runs the
    /// classes of one collection one at a time, so none of them sees the mesher another one set.
    /// </summary>
    [CollectionDefinition(Name)]
    public sealed class BrepMesherCollection
    {
        /// <summary>The collection's name.</summary>
        public const string Name = "Brep mesher";
    }
}
