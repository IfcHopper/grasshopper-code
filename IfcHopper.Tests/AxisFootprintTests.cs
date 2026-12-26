using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using IfcHopper.Core.Geometry;
using IfcHopper.Core.IO;
using IfcHopper.Core.Model;
using Xbim.Ifc4.Interfaces;
using Xbim.IO.Memory;
using Xunit;

namespace IfcHopper.Tests
{
    /// <summary>
    /// Axis, FootPrint and Box representations and Meshes Only (step 9 of docs/PARAMETRIC_GEOMETRY.md): writing, reading back, moving,
    /// copying, in-place edits, and meshes only matching a body of faceted items.
    /// </summary>
    public class AxisFootprintTests
    {
        private static readonly double[] Up = { 0, 0, 1.0 };

        /// <summary>A placement at (10, 20, 3), turned a quarter turn about Z.</summary>
        private static Placement Turned() => new Placement(new[] { 10.0, 20, 3 }, new[] { 0.0, 1, 0 }, Up);

        private static CompositeCurve Line(params double[][] points) => new CompositeCurve(new[] { new PolylineSegment(points) });

        private static double[] P(double x, double y, double z) => new[] { x, y, z };

        /// <summary>A world point of the turned placement given in its local coordinates.</summary>
        private static double[] W(double x, double y, double z) => Turned().PointToWorld(P(x, y, z));

        /// <summary>A closed circle of radius 1 about local (2, 0, 0), in world coordinates of the turned placement.</summary>
        private static CompositeCurve Circle()
        {
            var world = Turned().ToAffine().Compose(new Affine(P(2, 0, 0), P(1, 0, 0), P(0, 1, 0), Up));
            return new CompositeCurve(new[] { new ArcSegment(world, 1, 1, 0, 2 * Math.PI) });
        }

        private static Element Wall()
        {
            var element = new Element("W", "IfcWall") { Placement = Turned() };
            element.Body.Add(new ExtrudedAreaSolid(new RectangleProfile(4, 0.2, new Affine(P(2, 0, 0), P(1, 0, 0), P(0, 1, 0), Up)), Affine.Identity, Up, 3)
                .Transform(Turned().ToAffine()));
            return element;
        }

        private static IIfcShapeRepresentation Representation(MemoryModel ifc, string identifier, string element = "W") =>
            ifc.Instances.OfType<IIfcElement>().Single(e => e.Name == element).Representation?.Representations.OfType<IIfcShapeRepresentation>()
                .SingleOrDefault(r => r.RepresentationIdentifier == identifier);

        private static void SamePoints(CompositeCurve expected, CompositeCurve actual)
        {
            Assert.Equal(expected.Segments.Count, actual.Segments.Count);
            foreach (var (e, a) in expected.Segments.Zip(actual.Segments, (e, a) => (e, a)))
            {
                Assert.Equal(e.GetType(), a.GetType());
                Assert.True(Vector3.Distance(e.StartPoint, a.StartPoint) < 1e-9 && Vector3.Distance(e.EndPoint, a.EndPoint) < 1e-9,
                    $"{string.Join(",", e.StartPoint)} → {string.Join(",", a.StartPoint)}");
            }
        }

        [Theory]
        [InlineData(IfcSchema.Ifc4x3)]
        [InlineData(IfcSchema.Ifc4)]
        [InlineData(IfcSchema.Ifc2x3)]
        public void PlanarAxis_IsCurve2DAndReadsBackInWorld(IfcSchema schema)
        {
            var wall = Wall();
            var axis = Line(W(0, 0, 0), W(4, 0, 0));
            wall.Axis.Add(axis);
            var path = GeometryTests.Write(wall, new Units { Length = Units.Find(UnitKind.Length, "mm") }, schema);

            using (var ifc = MemoryModel.OpenRead(path))
            {
                var representation = Representation(ifc, "Axis");
                Assert.Equal("Curve2D", (string)representation.RepresentationType);
                Assert.Equal("Axis", (string)((IIfcGeometricRepresentationSubContext)representation.ContextOfItems).ContextIdentifier);
                var curve = Assert.IsAssignableFrom<IIfcCurve>(Assert.Single(representation.Items));
                Assert.Equal(2, (int)curve.Dim);
            }
            var read = TestModel.ElementsByName(path)["W"];
            SamePoints(axis, Assert.Single(read.Axis));
            Assert.Empty(read.Footprint);
        }

        [Fact]
        public void AxisOutOfThePlane_IsCurve3D()
        {
            var wall = Wall();
            var axis = Line(W(0, 0, 0), W(4, 0, 3));
            wall.Axis.Add(axis);
            var path = GeometryTests.Write(wall);
            using (var ifc = MemoryModel.OpenRead(path))
            {
                var representation = Representation(ifc, "Axis");
                Assert.Equal("Curve3D", (string)representation.RepresentationType);
                Assert.Equal(3, (int)((IIfcCurve)representation.Items.Single()).Dim);
            }
            SamePoints(axis, Assert.Single(TestModel.ElementsByName(path)["W"].Axis));
        }

        [Theory]
        [InlineData(IfcSchema.Ifc4x3)]
        [InlineData(IfcSchema.Ifc2x3)]
        public void Footprint_IsCurve2DForOneCurveAndACurveSetForMore(IfcSchema schema)
        {
            var outline = Line(W(0, -0.1, 0), W(4, -0.1, 0), W(4, 0.1, 0), W(0, 0.1, 0), W(0, -0.1, 0));
            var wall = Wall();
            wall.Footprint.Add(outline);
            var path = GeometryTests.Write(wall, schema: schema);
            using (var ifc = MemoryModel.OpenRead(path))
                Assert.Equal("Curve2D", (string)Representation(ifc, "FootPrint").RepresentationType);
            SamePoints(outline, Assert.Single(TestModel.ElementsByName(path)["W"].Footprint));

            wall.Footprint.Add(Circle());
            path = GeometryTests.Write(wall, schema: schema);
            using (var ifc = MemoryModel.OpenRead(path))
            {
                var representation = Representation(ifc, "FootPrint");
                Assert.Equal("GeometricCurveSet", (string)representation.RepresentationType);
                Assert.Equal(2, Assert.IsAssignableFrom<IIfcGeometricCurveSet>(Assert.Single(representation.Items)).Elements.Count);
            }
            var read = TestModel.ElementsByName(path)["W"].Footprint;
            Assert.Equal(2, read.Count);
            SamePoints(outline, read[0]);
            Assert.Equal(1, Assert.IsType<ArcSegment>(Assert.Single(read[1].Segments)).SemiAxis1, 9);
        }

        [Fact]
        public void FootprintOutOfThePlane_FailsTheWrite()
        {
            var wall = Wall();
            wall.Footprint.Add(Line(W(0, 0, 0), W(4, 0, 1)));
            Assert.False(PlanarCurves.InXYPlane(wall.Footprint[0], wall.Placement));
            var error = Assert.Throws<InvalidOperationException>(() => GeometryTests.Write(wall));
            Assert.Contains("footprint of 'W'", error.Message);
        }

        [Theory]
        [InlineData(IfcSchema.Ifc4x3)]
        [InlineData(IfcSchema.Ifc2x3)]
        public void Box_BoundsTheBodyInObjectCoordinatesAndFileUnits(IfcSchema schema)
        {
            var path = GeometryTests.Write(Wall(), new Units { Length = Units.Find(UnitKind.Length, "mm") }, schema);
            using (var ifc = MemoryModel.OpenRead(path))
            {
                var representation = Representation(ifc, "Box");
                Assert.Equal("BoundingBox", (string)representation.RepresentationType);
                var box = Assert.IsAssignableFrom<IIfcBoundingBox>(Assert.Single(representation.Items));
                Assert.Equal(new[] { 0.0, -100, 0 }, box.Corner.Coordinates.Select(c => Math.Round((double)c.Value, 6)));
                Assert.Equal(4000, (double)box.XDim.Value, 6);
                Assert.Equal(200, (double)box.YDim.Value, 6);
                Assert.Equal(3000, (double)box.ZDim.Value, 6);
            }
        }

        [Fact]
        public void Box_IsLeftOutForNoBodyAndForAFlatOne()
        {
            var flat = new Element("W");
            flat.Body.Add(new MeshGeometry(new[] { P(0, 0, 0), P(1, 0, 0), P(0, 1, 0) }, new[] { new[] { 0, 1, 2 } }));
            var path = GeometryTests.Write(flat);
            using (var ifc = MemoryModel.OpenRead(path))
            {
                Assert.NotNull(Representation(ifc, "Body"));
                Assert.Null(Representation(ifc, "Box"));
            }

            var empty = new Element("W");
            empty.Axis.Add(Line(P(0, 0, 0), P(1, 0, 0)));
            path = GeometryTests.Write(empty);
            using (var ifc = MemoryModel.OpenRead(path))
            {
                Assert.NotNull(Representation(ifc, "Axis"));
                Assert.Null(Representation(ifc, "Box"));
                Assert.Null(Representation(ifc, "Body"));
            }
        }

        [Fact]
        public void MovedGeometry_MovesTheCurvesAndCopiesKeepThem()
        {
            var wall = Wall();
            wall.Axis.Add(Line(W(0, 0, 0), W(4, 0, 0)));
            wall.Footprint.Add(Circle());
            var copy = (Element)wall.Copy();
            var to = Placement.Translation(100, 0, 0);
            copy.MoveGeometry(wall.Placement, to);
            copy.Placement = to;

            SamePoints(Line(to.PointToWorld(P(0, 0, 0)), to.PointToWorld(P(4, 0, 0))), copy.Axis[0]);
            Assert.True(PlanarCurves.InXYPlane(copy.Footprint[0], to));
            Assert.Equal(W(0, 0, 0), wall.Axis[0].Segments[0].StartPoint);
        }

        [Fact]
        public void InPlace_ChangedBodyRewritesTheBoxAndEditedCurvesTheirRepresentations()
        {
            var wall = Wall();
            wall.Axis.Add(Line(W(0, 0, 0), W(4, 0, 0)));
            var other = new Element("O") { Placement = Placement.Translation(50, 0, 0) };
            other.Body.Add(GeometryTests.Cube(50));
            var source = TestFiles.NewPath();
            IfcBackend.Writer.Write(TestModel.WithElements(wall, other), source);
            string Text(string file, int label) => File.ReadAllLines(file).Single(l => l.StartsWith("#" + label + "="));
            int box, otherBox, axis;
            using (var ifc = MemoryModel.OpenRead(source))
            {
                box = Representation(ifc, "Box").Items.Single().EntityLabel;
                otherBox = Representation(ifc, "Box", "O").Items.Single().EntityLabel;
                axis = Representation(ifc, "Axis").EntityLabel;
            }

            // Reading the curves without changing them keeps them; a changed body rewrites the Box around it.
            var model = IfcBackend.Reader.Read(source);
            var read = TestModel.ElementsByName(model)["W"];
            Assert.Single(read.Axis);
            read.Body[0] = read.Body[0].Transform(new Affine(P(0, 0, 1), P(1, 0, 0), P(0, 1, 0), Up));
            var edited = TestFiles.NewPath();
            Assert.Empty(IfcBackend.Writer.Write(model, edited));
            using (var ifc = MemoryModel.OpenRead(edited))
            {
                Assert.Equal(axis, Representation(ifc, "Axis").EntityLabel);
                Assert.Equal(Text(source, otherBox), Text(edited, Representation(ifc, "Box", "O").Items.Single().EntityLabel));
                var moved = (IIfcBoundingBox)Representation(ifc, "Box").Items.Single();
                Assert.NotEqual(box, moved.EntityLabel);
                Assert.Equal(1, (double)moved.Corner.Coordinates[2].Value, 9);
                Assert.Equal(2, ifc.Instances.OfType<IIfcBoundingBox>().Count());
            }

            // An edited axis and a new footprint are written; the body, unchanged, keeps its Box.
            model = IfcBackend.Reader.Read(edited);
            read = TestModel.ElementsByName(model)["W"];
            read.Axis[0] = Line(W(0, 0, 0), W(2, 0, 0));
            read.Footprint.Add(Circle());
            var curves = TestFiles.NewPath();
            Assert.Empty(IfcBackend.Writer.Write(model, curves));
            using (var ifc = MemoryModel.OpenRead(curves))
            {
                Assert.NotEqual(axis, Representation(ifc, "Axis").EntityLabel);
                Assert.Equal("Curve2D", (string)Representation(ifc, "FootPrint").RepresentationType);
                Assert.NotNull(Representation(ifc, "Body"));
                Assert.Equal(2, ifc.Instances.OfType<IIfcBoundingBox>().Count());
            }
            var again = TestModel.ElementsByName(curves)["W"];
            SamePoints(Line(W(0, 0, 0), W(2, 0, 0)), Assert.Single(again.Axis));
            Assert.Single(again.Footprint);
        }

        /// <summary>A body of each kind of item Core can facet: a mesh, an extrusion, a CSG block, a clipping and a swept disk.</summary>
        private static IfcHopperModel MixedModel(bool faceted)
        {
            var wall = Wall();
            wall.Body.Add(new Block(new Affine(P(12, 22, 0), P(1, 0, 0), P(0, 1, 0), Up), 1, 2, 3));
            wall.Body.Add(new ClippedSolid(new Block(new Affine(P(14, 22, 0), P(1, 0, 0), P(0, 1, 0), Up), 1, 1, 1),
                new[] { new HalfSpace(new Affine(P(14, 22, 0.5), P(1, 0, 0), P(0, 1, 0), Up), false) }));
            wall.Body.Add(new SweptDiskSolid(Line(P(10, 25, 0), P(15, 25, 0), P(15, 28, 2)), 0.2));
            wall.Body.Add(GeometryTests.Cube(30));
            wall.Axis.Add(Line(W(0, 0, 0), W(4, 0, 0)));
            if (faceted) wall.ReplaceBody(wall.Body.Select(i => (BodyItem)i.ToMesh()).ToList());
            return TestModel.WithElements(wall);
        }

        /// <summary>The DATA lines of a file, with times and GlobalIds the writer makes up masked.</summary>
        private static string[] Data(string path) => File.ReadAllLines(path).Where(l => l.StartsWith("#"))
            .Select(l => l.Contains("IFCOWNERHISTORY") ? Regex.Replace(l, @"\d{9,}", "T") : l)
            .Select(l => Regex.Replace(l, @"\('[0-9A-Za-z_$]{22}'", "('G'")).ToArray();

        [Theory]
        [InlineData(IfcSchema.Ifc4x3)]
        [InlineData(IfcSchema.Ifc4)]
        [InlineData(IfcSchema.Ifc2x3)]
        public void MeshesOnly_GivesTheFileOfABodyWithEveryItemFaceted(IfcSchema schema)
        {
            var meshesOnly = MixedModel(false);
            meshesOnly.MeshesOnly = true;
            var a = TestFiles.NewPath();
            IfcBackend.Writer.Write(meshesOnly, a, schema);
            var b = TestFiles.NewPath();
            IfcBackend.Writer.Write(MixedModel(true), b, schema);

            Assert.Equal(Data(b), Data(a));
            using (var ifc = MemoryModel.OpenRead(a))
            {
                Assert.DoesNotContain(ifc.Instances.OfType<IIfcSolidModel>(), s => !(s is IIfcFacetedBrep));
                Assert.Empty(ifc.Instances.OfType<IIfcBooleanResult>());
                Assert.NotNull(Representation(ifc, "Box"));
                Assert.NotNull(Representation(ifc, "Axis"));
            }
        }

        [Fact]
        public void MeshesOnlyInPlace_LeavesUnchangedBodiesAlone()
        {
            var wall = Wall();
            var other = Wall();
            other.Name = "O";
            var source = TestFiles.NewPath();
            IfcBackend.Writer.Write(TestModel.WithElements(wall, other), source);

            var model = IfcBackend.Reader.Read(source);
            model.MeshesOnly = true;
            var read = TestModel.ElementsByName(model)["W"];
            read.Body.Add(GeometryTests.Cube(30));
            _ = TestModel.ElementsByName(model)["O"].Body;
            var edited = TestFiles.NewPath();
            IfcBackend.Writer.Write(model, edited);
            using (var ifc = MemoryModel.OpenRead(edited))
            {
                Assert.IsAssignableFrom<IIfcExtrudedAreaSolid>(Representation(ifc, "Body", "O").Items.Single());
                Assert.Equal("Tessellation", (string)Representation(ifc, "Body").RepresentationType);
                Assert.Equal(2, Representation(ifc, "Body").Items.Count);
                Assert.Single(ifc.Instances.OfType<IIfcExtrudedAreaSolid>());
            }
        }
    }
}
