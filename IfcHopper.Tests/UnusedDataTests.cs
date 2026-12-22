using System.Collections;
using System.Collections.Generic;
using System.Linq;
using IfcHopper.Core.IO;
using IfcHopper.Core.Model;
using Xbim.Common;
using Xbim.Ifc4.Interfaces;
using Xbim.IO.Memory;
using Xunit;

// These tests also cover ProductDefinition.Geometry, the obsolete mesh view of Body, which scripts written before 1.2 still use.
#pragma warning disable CS0618
namespace IfcHopper.Tests
{
    /// <summary>Styles and axis placements an in-place edit stops using are deleted, unless something else still uses them.</summary>
    public class UnusedDataTests
    {
        private static readonly Colour Red = new Colour(1, 0, 0);
        private static readonly Colour Blue = new Colour(0, 0, 1);

        /// <summary>The entities of the file that no other entity refers to and that are of a kind only meaningful when used.</summary>
        internal static List<string> Unused(MemoryModel ifc)
        {
            // By label: xBIM's entity equality can throw.
            var used = new HashSet<int>();
            void Visit(object value)
            {
                if (value is IPersistEntity entity) used.Add(entity.EntityLabel);
                else if (value is IEnumerable list && !(value is string)) foreach (var item in list) Visit(item);
            }
            foreach (var entity in ifc.Instances)
                foreach (var attribute in entity.ExpressType.Properties.Values) Visit(attribute.PropertyInfo.GetValue(entity));
            return ifc.Instances.Where(e => (e is IIfcPresentationStyle || e is IIfcSurfaceStyleShading || e is IIfcColourRgb ||
                    e is IIfcAxis2Placement || e is IIfcCartesianPoint || e is IIfcDirection) && !used.Contains(e.EntityLabel))
                .Select(e => $"#{e.EntityLabel} {e.ExpressType.Name}").ToList();
        }

        private static (IfcHopperModel Model, Storey Storey) Read(params Element[] elements)
        {
            var storey = new Storey("L1", 0);
            storey.Elements.AddRange(elements);
            var building = new Building();
            building.Storeys.Add(storey);
            var site = new Site();
            site.Facilities.Add(building);
            var project = new Project();
            project.Sites.Add(site);
            var source = TestFiles.NewPath();
            IfcBackend.Writer.Write(new IfcHopperModel(project), source);
            var model = IfcBackend.Reader.Read(source);
            return (model, TestModel.FirstStorey(model));
        }

        private static Element Box(string name, Colour colour, double x = 0)
        {
            var element = new Element(name) { Placement = Placement.Translation(x, 0, 0) };
            element.Geometry.Add(GeometryTests.Cube(x).WithColour(colour));
            return element;
        }

        private static string Write(IfcHopperModel model)
        {
            var path = TestFiles.NewPath();
            IfcBackend.Writer.Write(model, path);
            return path;
        }

        [Fact]
        public void Recoloured_TheOldStyleGoes()
        {
            var (model, storey) = Read(Box("Box", Blue));
            storey.Elements[0].SetColour(Red);

            using (var ifc = MemoryModel.OpenRead(Write(model)))
            {
                Assert.Empty(Unused(ifc));
                var colour = Assert.Single(ifc.Instances.OfType<IIfcColourRgb>());
                Assert.Equal(1, (double)colour.Red, 9);
            }
        }

        [Fact]
        public void Recoloured_AStyleAnotherElementUsesStays()
        {
            var (model, storey) = Read(Box("A", Blue), Box("B", Blue, 3));
            storey.Elements[0].SetColour(Red);

            var path = Write(model);
            using (var ifc = MemoryModel.OpenRead(path))
            {
                Assert.Empty(Unused(ifc));
                Assert.Equal(2, ifc.Instances.OfType<IIfcSurfaceStyle>().Count());
            }
            var read = TestModel.FirstStorey(IfcBackend.Reader.Read(path)).Elements;
            Assert.Equal(new[] { Red, Blue }, read.Select(e => e.Geometry[0].Colour));
        }

        [Fact]
        public void Moved_TheOldAxisGoes()
        {
            var (model, storey) = Read(Box("Box", Blue));
            var element = storey.Elements[0];
            var target = Placement.Translation(5, 0, 0);
            element.MoveGeometry(element.Placement, target);
            element.Placement = target;

            using (var ifc = MemoryModel.OpenRead(Write(model)))
                Assert.Empty(Unused(ifc));
        }

        [Fact]
        public void Deleted_ItsStyleAndAxisGo_ASharedStyleStays()
        {
            var (model, storey) = Read(Box("A", Red), Box("B", Blue, 3), Box("C", Blue, 6));
            var edited = (Storey)storey.Copy();
            edited.Elements.RemoveAll(e => e.Name == "A" || e.Name == "B");

            var path = TestFiles.NewPath();
            IfcBackend.Writer.Write(ModelEdits.Apply(model, new ModelObject[] { edited }, out _), path);
            using (var ifc = MemoryModel.OpenRead(path))
            {
                Assert.Empty(Unused(ifc));
                Assert.Equal(0, ((double)Assert.Single(ifc.Instances.OfType<IIfcColourRgb>()).Red), 9);
            }
        }
    }
}
