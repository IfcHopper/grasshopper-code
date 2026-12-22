using System;
using System.Linq;
using IfcHopper.Core.Geometry;
using IfcHopper.Core.IO;
using IfcHopper.Core.Model;
using Xbim.Ifc4.Interfaces;
using Xbim.IO.Memory;
using Xunit;

namespace IfcHopper.Tests
{
    /// <summary>Cut bodies (IfcBooleanResult DIFFERENCE): writing, reading back, representation types and in-place edits.</summary>
    /// <remarks>Core alone cannot subtract meshes (<see cref="CutBody.MeshDifference"/> is the host's), so these tests do not set it.</remarks>
    public class CutBodyTests
    {
        private static readonly double[] Up = { 0, 0, 1.0 };

        /// <summary>A 2 × 2 × 1 m box, red, at (10.5, 20.5, 0).</summary>
        private static ExtrudedAreaSolid Box() =>
            new ExtrudedAreaSolid(new RectangleProfile(2, 2), new Affine(new[] { 10.5, 20.5, 0 }, new[] { 1.0, 0, 0 }, new[] { 0, 1.0, 0 }, Up), Up, 1,
                new Colour(1, 0, 0));

        private static MeshGeometry Hole() => GeometryTests.Cube(10).Transform(Move(0, 20, 0));

        private static Affine Move(double x, double y, double z) => new Affine(new[] { x, y, z }, new[] { 1.0, 0, 0 }, new[] { 0, 1.0, 0 }, Up);

        /// <summary>The lowest corner of the bounding box of an item's mesh.</summary>
        private static double[] Min(BodyItem item)
        {
            var vertices = item.ToMesh().Vertices.ToList();
            return Enumerable.Range(0, 3).Select(i => vertices.Min(v => v[i])).ToArray();
        }

        private static Element Element(params BodyItem[] body)
        {
            var element = new Element("E") { Placement = Placement.Translation(10, 20, 0) };
            foreach (var item in body) element.Body.Add(item);
            return element;
        }

        private static IIfcShapeRepresentation BodyOf(MemoryModel ifc) =>
            ifc.Instances.OfType<IIfcShapeRepresentation>().Single(r => r.RepresentationIdentifier == "Body");

        [Theory]
        [InlineData(IfcSchema.Ifc4x3)]
        [InlineData(IfcSchema.Ifc4)]
        [InlineData(IfcSchema.Ifc2x3)]
        public void CutBodies_AreWrittenAsDifferences_AndReadBack(IfcSchema schema)
        {
            var model = TestModel.WithElements(Element(new CutBody(Box(), new[] { Hole() })));
            model.Project.Units = new Units { Length = Units.Find(UnitKind.Length, "mm") };
            var path = TestFiles.NewPath();
            Assert.Empty(IfcBackend.Writer.Write(model, path, schema));

            using (var ifc = MemoryModel.OpenRead(path))
            {
                var body = BodyOf(ifc);
                Assert.Equal("CSG", body.RepresentationType.ToString());
                var result = Assert.IsAssignableFrom<IIfcBooleanResult>(Assert.Single(body.Items));
                Assert.Equal(IfcBooleanOperator.DIFFERENCE, result.Operator);
                Assert.IsAssignableFrom<IIfcExtrudedAreaSolid>(result.FirstOperand);
                if (schema == IfcSchema.Ifc2x3) Assert.IsAssignableFrom<IIfcFacetedBrep>(result.SecondOperand);
                else Assert.True(Assert.IsAssignableFrom<IIfcPolygonalFaceSet>(result.SecondOperand).Closed);
                Assert.Single(ifc.Instances.OfType<IIfcStyledItem>(), s => s.Item.EntityLabel == result.EntityLabel);
            }

            var cut = Assert.IsType<CutBody>(Assert.Single(GeometryReadTests.ReadElement(path).Body));
            Assert.Equal(new Colour(1, 0, 0), cut.Colour);
            var box = Assert.IsType<ExtrudedAreaSolid>(cut.Body);
            Assert.Equal(10.5, box.Position.Origin[0], 9);
            Assert.Equal(20.5, box.Position.Origin[1], 9);
            var hole = Assert.IsType<MeshGeometry>(Assert.Single(cut.Cuts));
            Assert.True(hole.IsClosed);
            Assert.Equal(1, hole.SignedVolume(), 6);
            Assert.Equal(Min(Hole()), Min(hole).Select(c => Math.Round(c, 9)));
        }

        [Fact]
        public void SeveralCuts_AreNestedDifferences_ReadBackAsOneCutBody()
        {
            var slot = new ExtrudedAreaSolid(new RectangleProfile(0.2, 3), new Affine(new[] { 11.0, 20.5, -1 }, new[] { 1.0, 0, 0 }, new[] { 0, 1.0, 0 }, Up), Up, 3);
            var path = GeometryTests.Write(Element(new CutBody(Box(), new BodyItem[] { Hole(), slot })));
            using (var ifc = MemoryModel.OpenRead(path))
            {
                var outer = Assert.IsAssignableFrom<IIfcBooleanResult>(Assert.Single(BodyOf(ifc).Items));
                Assert.IsAssignableFrom<IIfcExtrudedAreaSolid>(outer.SecondOperand);
                Assert.IsAssignableFrom<IIfcBooleanResult>(outer.FirstOperand);
                Assert.Equal(2, ifc.Instances.OfType<IIfcBooleanResult>().Count());
            }
            var cut = Assert.IsType<CutBody>(Assert.Single(GeometryReadTests.ReadElement(path).Body));
            Assert.IsType<ExtrudedAreaSolid>(cut.Body);
            Assert.Collection(cut.Cuts, c => Assert.IsType<MeshGeometry>(c), c => Assert.Equal(3, Assert.IsType<ExtrudedAreaSolid>(c).Depth, 9));
        }

        [Theory]
        [InlineData(IfcSchema.Ifc4x3, "SurfaceOrSolidModel")]
        [InlineData(IfcSchema.Ifc2x3, "SolidModel")]
        public void CutBodiesWithOtherItems_AreCsgSolids(IfcSchema schema, string type)
        {
            var path = GeometryTests.Write(Element(new CutBody(Box(), new[] { Hole() }), GeometryTests.Cube(30)), schema: schema);
            using (var ifc = MemoryModel.OpenRead(path))
            {
                var body = BodyOf(ifc);
                Assert.Equal(type, body.RepresentationType.ToString());
                var csg = Assert.IsAssignableFrom<IIfcCsgSolid>(body.Items.First());
                Assert.IsAssignableFrom<IIfcBooleanResult>(csg.TreeRootExpression);
                Assert.Single(ifc.Instances.OfType<IIfcStyledItem>(), s => s.Item.EntityLabel == csg.EntityLabel);
            }
            var read = GeometryReadTests.ReadElement(path).Body;
            Assert.Equal(new Colour(1, 0, 0), Assert.IsType<CutBody>(read[0]).Colour);
            Assert.IsType<MeshGeometry>(read[1]);
        }

        [Fact]
        public void CutBodiesWithAnOpenMesh_AreWrittenUncut_WithAWarning()
        {
            var open = new MeshGeometry(new[] { new[] { 10.0, 20, 0 }, new[] { 11.0, 20, 0 }, new[] { 10.0, 21, 0 } }, new[] { new[] { 0, 1, 2 } });
            var model = TestModel.WithElements(Element(new CutBody(Box(), new[] { open })));
            var path = TestFiles.NewPath();
            Assert.Contains(IfcBackend.Writer.Write(model, path), w => w.Contains("written uncut"));
            Assert.IsType<ExtrudedAreaSolid>(Assert.Single(GeometryReadTests.ReadElement(path).Body));
        }

        [Fact]
        public void WithoutAHost_ACutBodyFacetsAsItsUncutBody()
        {
            var cut = new CutBody(Box(), new[] { Hole() });
            Assert.Equal(Box().ToMesh().Vertices.Count, cut.ToMesh().Vertices.Count);
            Assert.Equal(new Colour(1, 0, 0), cut.ToMesh().Colour);
            Assert.True(cut.IsUncut);
            Assert.Throws<ArgumentException>(() => new CutBody(Box(), Array.Empty<BodyItem>()));
            Assert.Throws<ArgumentException>(() => new CutBody(Box(), new BodyItem[] { null }));
            Assert.Throws<ArgumentNullException>(() => new CutBody(null, new[] { Hole() }));
        }

        [Fact]
        public void CutBodies_MoveAndRecolourAsAWhole()
        {
            var cut = new CutBody(Box(), new[] { Hole() });
            var moved = Assert.IsType<CutBody>(cut.Transform(Move(1, 0, 0)));
            Assert.Equal(11.5, ((ExtrudedAreaSolid)moved.Body).Position.Origin[0], 9);
            Assert.Equal(11, Min(moved.Cuts[0])[0], 9);
            var blue = Assert.IsType<CutBody>(cut.WithColour(new Colour(0, 0, 1)));
            Assert.Equal(new Colour(0, 0, 1), blue.Body.Colour);
            Assert.Equal(new Colour(0, 0, 1), blue.Colour);
        }

        [Fact]
        public void Solids_ScaledUniformly_StaySolids()
        {
            var box = Box();
            var scaled = Assert.IsType<ExtrudedAreaSolid>(box.Transform(new Affine(new[] { 0.0, 0, 0 }, new[] { 2.0, 0, 0 }, new[] { 0, 2.0, 0 }, new[] { 0, 0, 2.0 })));
            Assert.Equal(2, scaled.Depth, 9);
            Assert.Equal(21, scaled.Position.Origin[0], 9);
            Assert.Equal(8 * box.ToMesh().SignedVolume(), scaled.ToMesh().SignedVolume(), 6);
            var cut = Assert.IsType<CutBody>(new CutBody(box, new[] { Hole() }).Transform(new Affine(new[] { 0.0, 0, 0 }, new[] { 0.5, 0, 0 }, new[] { 0, 0.5, 0 }, new[] { 0, 0, 0.5 })));
            Assert.Equal(0.5, Assert.IsType<ExtrudedAreaSolid>(cut.Body).Depth, 9);
            Assert.Equal(0.125, cut.Cuts[0].ToMesh().SignedVolume(), 9);
        }

        [Fact]
        public void InPlace_AnUnchangedCutBodyKeepsItsEntities()
        {
            var source = GeometryTests.Write(Element(new CutBody(Box(), new[] { Hole() }), GeometryTests.Cube(30)));
            int result;
            using (var ifc = MemoryModel.OpenRead(source))
                result = ifc.Instances.OfType<IIfcBooleanResult>().Single().EntityLabel;

            var model = IfcBackend.Reader.Read(source);
            var read = TestModel.FirstStorey(model).Elements[0];
            Assert.IsType<CutBody>(read.Body[0]);
            read.Body[1] = read.Body[1].WithColour(new Colour(0, 1, 0));
            var edited = TestFiles.NewPath();
            Assert.Empty(IfcBackend.Writer.Write(model, edited));
            using (var ifc = MemoryModel.OpenRead(edited))
            {
                Assert.Equal(result, ifc.Instances.OfType<IIfcBooleanResult>().Single().EntityLabel);
                Assert.Equal(2, BodyOf(ifc).Items.Count);
            }

            // Recolouring the cut body writes it again.
            model = IfcBackend.Reader.Read(edited);
            read = TestModel.FirstStorey(model).Elements[0];
            read.Body[0] = read.Body[0].WithColour(new Colour(0, 0, 1));
            var recoloured = TestFiles.NewPath();
            IfcBackend.Writer.Write(model, recoloured);
            var back = GeometryReadTests.ReadElement(recoloured).Body;
            Assert.Equal(new Colour(0, 0, 1), Assert.IsType<CutBody>(back[0]).Colour);
        }
    }
}
