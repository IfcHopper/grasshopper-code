using System;
using System.Collections.Generic;
using IfcHopper.Core.IO;
using IfcHopper.Core.Model;
using Xunit;

namespace IfcHopper.Tests
{
    public class BackendServicesTests
    {
        [Fact]
        public void Search_UsesTheSuppliedSchemaForClassMatching()
        {
            var wall = new Element("Wall", "IfcWall");
            var query = new ObjectQuery { Classes = { "Fixture" } };
            Assert.Same(wall, Assert.Single(ModelSearch.Find(wall, query, new StubSchema())).Object);
        }

        [Fact]
        public void PropertySet_UsesTheSuppliedSchemaForValueConversion()
        {
            var set = new PropertySet("Fixture", new StubSchema());
            var property = set.Add("Count", "3", "FixtureInteger");
            Assert.Equal("IfcFixtureInteger", property.ValueType);
            Assert.Equal("3", Property.ValueText(property.Value));
            Assert.Throws<ArgumentException>(() => set.Add("Count", 3.5, "FixtureInteger"));
        }

        private sealed class StubSchema : ISchemaInfo
        {
            public IReadOnlyList<string> ElementClasses => new[] { "IfcWall" };
            public string FindClass(string name) => name == "Fixture" ? "IfcFixture" : null;
            public bool IsClassOf(string ifcClass, string baseClass) => ifcClass == "IfcWall" && baseClass == "IfcFixture";
            public string FindElementClass(string name) => null;
            public string FindTypeClass(string name) => null;
            public string TypeClassOf(string elementClass) => null;
            public string ElementClassOf(string typeClass) => null;
            public IReadOnlyList<string> GetPredefinedTypes(string elementClass) => null;
            public IReadOnlyList<AttributeInfo> GetAttributes(string ifcClass) => Array.Empty<AttributeInfo>();
            public string FindValueType(string name) => name == "FixtureInteger" ? "IfcFixtureInteger" : null;
            public ValueKind? GetValueKind(string valueType) => valueType == "IfcFixtureInteger" ? ValueKind.Integer : (ValueKind?)null;
        }
    }
}
