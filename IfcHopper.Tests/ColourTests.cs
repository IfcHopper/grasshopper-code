using System.Collections.Generic;
using System.Linq;
using IfcHopper.Core.Backends.Xbim;
using IfcHopper.Core.IO;
using IfcHopper.Core.Model;
using Xbim.Common;
using Xbim.Ifc4x3.GeometricModelResource;
using Xbim.Ifc4x3.GeometryResource;
using Xbim.Ifc4x3.MeasureResource;
using Xbim.Ifc4x3.PresentationAppearanceResource;
using Xbim.Ifc4x3.ProductExtension;
using Xbim.Ifc4x3.ProfileResource;
using Xbim.Ifc4x3.RepresentationResource;
using Xbim.IO.Memory;
using Xunit;

// These tests also cover ProductDefinition.Geometry, the obsolete mesh view of Body, which scripts written before 1.2 still use.
#pragma warning disable CS0618
namespace IfcHopper.Tests
{
    public class ColourTests
    {
        private static readonly Colour Red = new Colour(1, 0, 0, 0.5);
        private static readonly Colour Blue = new Colour(0, 0, 1);

        [Fact]
        public void ColourEquality_UsesTheSameRoundedChannelsAsHashing()
        {
            var belowBoundary = new Colour(0.49999, 0, 0);
            var aboveBoundary = new Colour(0.50001, 0, 0);
            var sameRoundedValue = new Colour(0.5015, 0, 0);

            Assert.NotEqual(belowBoundary, aboveBoundary);
            Assert.Equal(aboveBoundary, sameRoundedValue);
            Assert.Equal(aboveBoundary.GetHashCode(), sameRoundedValue.GetHashCode());
        }

        [Fact]
        public void Colours_RoundTripAndShareStyles()
        {
            var element = new Element("Boxes");
            element.Geometry.AddRange(new[] { GeometryTests.Cube(0).WithColour(Red), GeometryTests.Cube(2).WithColour(Blue), GeometryTests.Cube(4).WithColour(Red), GeometryTests.Cube(6) });
            var path = GeometryTests.Write(element, new Units { Length = Units.Find(UnitKind.Length, "mm") });

            using (var ifc = MemoryModel.OpenRead(path))
            {
                Assert.Equal(3, ifc.Instances.OfType<IfcStyledItem>().Count());
                Assert.Equal(2, ifc.Instances.OfType<IfcSurfaceStyle>().Count());
            }
            Assert.Equal(new[] { Red, Blue, Red, null }, GeometryReadTests.ReadElement(path).Geometry.Select(m => m.Colour));
        }

        [Fact]
        public void MappedItemStyle_IsInheritedUnlessTheItemHasItsOwn()
        {
            var path = GeometryReadTests.WriteWithBody(ifc =>
            {
                IfcExtrudedAreaSolid Box() => GeometryReadTests.Extruded(ifc, ifc.Instances.New<IfcRectangleProfileDef>(p =>
                {
                    p.ProfileType = IfcProfileTypeEnum.AREA;
                    p.XDim = 1000;
                    p.YDim = 1000;
                }), 1000);
                var own = Box();
                Style(ifc, own, 0, 0, 1);
                var map = ifc.Instances.New<IfcRepresentationMap>(m =>
                {
                    m.MappingOrigin = ifc.Instances.New<IfcAxis2Placement3D>(a => a.Location = ifc.Instances.New<IfcCartesianPoint>(p => p.Coordinates.AddRange(new IfcLengthMeasure[] { 0, 0, 0 })));
                    m.MappedRepresentation = ifc.Instances.New<IfcShapeRepresentation>(r =>
                    {
                        r.ContextOfItems = ifc.Instances.OfType<IfcGeometricRepresentationContext>().First();
                        r.Items.AddRange(new IfcRepresentationItem[] { Box(), own });
                    });
                });
                var mapped = ifc.Instances.New<IfcMappedItem>(i =>
                {
                    i.MappingSource = map;
                    i.MappingTarget = ifc.Instances.New<IfcCartesianTransformationOperator3D>(o =>
                        o.LocalOrigin = ifc.Instances.New<IfcCartesianPoint>(p => p.Coordinates.AddRange(new IfcLengthMeasure[] { 0, 0, 0 })));
                });
                Style(ifc, mapped, 1, 0, 0);
                return new IfcRepresentationItem[] { mapped };
            });

            Assert.Equal(new[] { new Colour(1, 0, 0), new Colour(0, 0, 1) }, GeometryReadTests.ReadElement(path).Geometry.Select(m => m.Colour));
        }

        [Fact]
        public void ChangedColour_ReplacesTheBodyAndUnchangedColourKeepsIt()
        {
            var element = new Element("Box") { Placement = Placement.Translation(1, 0, 0) };
            element.Geometry.Add(GeometryTests.Cube(1).WithColour(Blue));
            var source = GeometryTests.Write(element);

            var model = IfcBackend.Reader.Read(source);
            var read = TestModel.FirstStorey(model).Elements[0];
            Assert.Equal(Blue, read.Geometry[0].Colour);
            var unchanged = TestFiles.NewPath();
            IfcBackend.Writer.Write(model, unchanged);
            using (var ifc = MemoryModel.OpenRead(unchanged))
                Assert.Equal(FaceSetLabel(source), (int)Assert.Single(ifc.Instances.OfType<IfcPolygonalFaceSet>()).EntityLabel);

            read.SetColour(Red);
            var recoloured = TestFiles.NewPath();
            IfcBackend.Writer.Write(model, recoloured);
            using (var ifc = MemoryModel.OpenRead(recoloured))
                Assert.Single(ifc.Instances.OfType<IfcStyledItem>());
            Assert.Equal(Red, Assert.Single(GeometryReadTests.ReadElement(recoloured).Geometry).Colour);
        }


        [Fact]
        public void StyleIndex_MatchesStyledByItemInFileOrder()
        {
            var path = GeometryReadTests.WriteWithBody(ifc =>
            {
                IfcExtrudedAreaSolid Box(double x) => GeometryReadTests.Extruded(ifc, ifc.Instances.New<IfcRectangleProfileDef>(p =>
                {
                    p.ProfileType = IfcProfileTypeEnum.AREA;
                    p.XDim = 1000;
                    p.YDim = 1000 + x;
                }), 1000);
                var twice = Box(0);
                Style(ifc, twice, 1, 0, 0);
                Style(ifc, twice, 0, 0, 1);
                var unstyled = Box(100);
                // A styled item without an item is valid IFC (IfcStyledItem.Item is optional) and styles nothing.
                Style(ifc, null, 0, 1, 0);
                return new IfcRepresentationItem[] { twice, unstyled };
            });

            using (var ifc = MemoryModel.OpenRead(path))
            {
                var index = new XbimGeometryReader.StyleIndex(ifc);
                var items = ifc.Instances.OfType<Xbim.Ifc4.Interfaces.IIfcRepresentationItem>().ToList();
                Assert.NotEmpty(items);
                foreach (var item in items)
                    Assert.Equal(item.StyledByItem.Select(s => s.EntityLabel), index.Of(item).Select(s => s.EntityLabel));
            }
            // The first style of an item gives its colour, as when the inverse was read directly.
            Assert.Equal(new[] { new Colour(1, 0, 0), null }, GeometryReadTests.ReadElement(path).Geometry.Select(m => m.Colour));
        }

        private static int FaceSetLabel(string path)
        {
            using (var ifc = MemoryModel.OpenRead(path)) return ifc.Instances.OfType<IfcPolygonalFaceSet>().Single().EntityLabel;
        }

        private static void Style(IModel ifc, IfcRepresentationItem item, double r, double g, double b) =>
            ifc.Instances.New<IfcStyledItem>(s =>
            {
                s.Item = item;
                s.Styles.Add(ifc.Instances.New<IfcSurfaceStyle>(style =>
                {
                    style.Side = IfcSurfaceSide.BOTH;
                    style.Styles.Add(ifc.Instances.New<IfcSurfaceStyleShading>(shading =>
                        shading.SurfaceColour = ifc.Instances.New<IfcColourRgb>(c =>
                        {
                            c.Red = r;
                            c.Green = g;
                            c.Blue = b;
                        })));
                }));
            });
    }
}
