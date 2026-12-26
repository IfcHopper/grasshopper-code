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
    /// <summary>
    /// CSG primitives, unions and intersections, and clippings by half spaces (step 8 of docs/PARAMETRIC_GEOMETRY.md): faceting, refusals,
    /// transforms, writing, reading back, representation types, saved text and in-place edits.
    /// </summary>
    /// <remarks>Core alone has no mesh booleans (<see cref="BooleanResult.MeshBoolean"/> is the host's), so these tests do not set it.</remarks>
    public class CsgTests
    {
        private static readonly double[] Up = { 0, 0, 1.0 };

        private static Affine At(double x, double y, double z) => new Affine(new[] { x, y, z }, new[] { 1.0, 0, 0 }, new[] { 0, 1.0, 0 }, Up);

        /// <summary>A plane through (0, 0, z) facing up.</summary>
        private static Affine Level(double z) => At(0, 0, z);

        /// <summary>Area of a circle of radius 1 faceted with 24 segments.</summary>
        private static readonly double Polygon = 12 * Math.Sin(Math.PI / 12);

        private static double[] Min(BodyItem item) => Enumerable.Range(0, 3).Select(i => item.ToMesh().Vertices.Min(v => v[i])).ToArray();
        private static double[] Max(BodyItem item) => Enumerable.Range(0, 3).Select(i => item.ToMesh().Vertices.Max(v => v[i])).ToArray();

        private static Element Element(params BodyItem[] body)
        {
            var element = new Element("E") { Placement = Placement.Translation(10, 20, 0) };
            foreach (var item in body) element.Body.Add(item);
            return element;
        }

        private static IIfcShapeRepresentation BodyOf(MemoryModel ifc) =>
            ifc.Instances.OfType<IIfcShapeRepresentation>().Single(r => r.RepresentationIdentifier == "Body");

        /// <summary>A 2 × 2 × 1 m extruded box from (10, 20, 0), red.</summary>
        private static ExtrudedAreaSolid Box() =>
            new ExtrudedAreaSolid(new RectangleProfile(2, 2), At(11, 21, 0), Up, 1, new Colour(1, 0, 0));

        [Fact]
        public void Primitives_FacetToTheirShapes()
        {
            var block = new Block(At(1, 2, 3), 1, 2, 3);
            Assert.Equal(6, block.ToMesh().SignedVolume(), 9);
            Assert.Equal(new[] { 1.0, 2, 3 }, Min(block));
            Assert.Equal(new[] { 2.0, 4, 6 }, Max(block));
            Assert.True(block.ToMesh().IsClosed);

            var pyramid = new RectangularPyramid(At(0, 0, 0), 1, 2, 3);
            Assert.Equal(2, pyramid.ToMesh().SignedVolume(), 9);
            Assert.Contains(pyramid.ToMesh().Vertices, v => Math.Abs(v[0] - 0.5) < 1e-12 && Math.Abs(v[1] - 1) < 1e-12 && Math.Abs(v[2] - 3) < 1e-12);
            Assert.Equal(new[] { 0.0, 0, 0 }, Min(pyramid));

            var cone = new RightCircularCone(At(0, 0, 0), 3, 1);
            Assert.Equal(Polygon, cone.ToMesh().SignedVolume(), 9);
            Assert.Equal(0, Min(cone)[2], 12);
            Assert.Equal(3, Max(cone)[2], 12);

            var cylinder = new RightCircularCylinder(At(0, 0, 0), 3, 1);
            Assert.Equal(3 * Polygon, cylinder.ToMesh().SignedVolume(), 9);
            Assert.Equal(-1, Min(cylinder)[0], 12);

            var sphere = new CsgSphere(At(5, 0, 0), 2);
            var volume = sphere.ToMesh().SignedVolume();
            Assert.InRange(volume, 0.95 * 4 / 3.0 * Math.PI * 8, 4 / 3.0 * Math.PI * 8);
            Assert.Equal(new[] { 3.0, -2, -2 }, Min(sphere).Select(c => Math.Round(c, 9)));
            Assert.True(sphere.ToMesh().IsClosed);
        }

        [Fact]
        public void Primitives_RefuseValuesIfcDoesNotAllow()
        {
            Assert.Throws<ArgumentException>(() => new Block(Affine.Identity, 0, 1, 1));
            Assert.Throws<ArgumentException>(() => new RectangularPyramid(Affine.Identity, 1, 1, -1));
            Assert.Throws<ArgumentException>(() => new RightCircularCone(Affine.Identity, 1, double.PositiveInfinity));
            Assert.Throws<ArgumentException>(() => new RightCircularCylinder(Affine.Identity, double.NaN, 1));
            var error = Assert.Throws<ArgumentException>(() => new CsgSphere(Affine.Identity, 0));
            Assert.Contains("radius must be positive", error.Message);
            Assert.Throws<ArgumentException>(() => new Block(Affine.Scaling(2), 1, 1, 1));
            Assert.Throws<ArgumentNullException>(() => new CsgSphere(null, 1));
        }

        [Fact]
        public void Primitives_MoveRigidly_ScaleUniformly_AndFacetOtherwise()
        {
            var cylinder = new RightCircularCylinder(At(1, 0, 0), 2, 0.5, new Colour(0, 1, 0));
            var turned = new Affine(new[] { 0.0, 0, 5 }, new[] { 0, 1.0, 0 }, new[] { -1.0, 0, 0 }, Up);
            var moved = Assert.IsType<RightCircularCylinder>(cylinder.Transform(turned));
            Assert.Equal(new[] { 0.0, 1, 5 }, moved.Position.Origin.Select(c => Math.Round(c, 12)));
            Assert.Equal(new[] { 0.0, 1, 0 }, moved.Position.X.Select(c => Math.Round(c, 12)));
            Assert.Equal(new Colour(0, 1, 0), moved.Colour);

            var doubled = Assert.IsType<RightCircularCylinder>(cylinder.Transform(new Affine(new[] { 0.0, 0, 0 }, new[] { 2.0, 0, 0 }, new[] { 0, 2.0, 0 }, new[] { 0, 0, 2.0 })));
            Assert.Equal(4, doubled.Height, 12);
            Assert.Equal(1, doubled.Radius, 12);
            Assert.Equal(2, doubled.Position.Origin[0], 12);

            Assert.IsType<MeshGeometry>(cylinder.Transform(new Affine(new[] { 0.0, 0, 0 }, new[] { 2.0, 0, 0 }, new[] { 0, 1.0, 0 }, Up)));
            Assert.Equal(new Colour(0, 0, 1), Assert.IsType<RightCircularCylinder>(cylinder.WithColour(new Colour(0, 0, 1))).Colour);
            Assert.Equal(new[] { 2.0, 0.5 }, cylinder.Dimensions);
            Assert.Equal("IfcRightCircularCylinder", cylinder.Kind);
        }

        [Theory]
        [InlineData(IfcSchema.Ifc4x3)]
        [InlineData(IfcSchema.Ifc4)]
        [InlineData(IfcSchema.Ifc2x3)]
        public void Primitives_AreWrittenAsCsg_AndReadBack(IfcSchema schema)
        {
            var turned = new Affine(new[] { 14.0, 21, 1 }, new[] { 0, 1.0, 0 }, new[] { -1.0, 0, 0 }, Up);
            var element = Element(
                new Block(At(10, 20, 0), 1, 2, 3, new Colour(1, 0, 0)),
                new RectangularPyramid(At(12, 20, 0), 1, 2, 3),
                new RightCircularCone(At(13, 21, 0), 3, 0.5),
                new RightCircularCylinder(turned, 2, 0.25),
                new CsgSphere(At(16, 21, 1), 0.75));
            var model = TestModel.WithElements(element);
            model.Project.Units = new Units { Length = Units.Find(UnitKind.Length, "mm") };
            var path = TestFiles.NewPath();
            Assert.Empty(IfcBackend.Writer.Write(model, path, schema));

            using (var ifc = MemoryModel.OpenRead(path))
            {
                var body = BodyOf(ifc);
                // IFC2X3's CSG type takes only boolean results: primitives are IfcCsgSolids there, a SolidModel.
                Assert.Equal(schema == IfcSchema.Ifc2x3 ? "SolidModel" : "CSG", body.RepresentationType.ToString());
                Assert.Collection(body.Items.Select(i => i is IIfcCsgSolid csg ? (IIfcRepresentationItem)csg.TreeRootExpression : i),
                    i => Assert.Equal(3000, (double)Assert.IsAssignableFrom<IIfcBlock>(i).ZLength.Value, 6),
                    i => Assert.IsAssignableFrom<IIfcRectangularPyramid>(i),
                    i => Assert.IsAssignableFrom<IIfcRightCircularCone>(i),
                    i => Assert.Equal(250, (double)Assert.IsAssignableFrom<IIfcRightCircularCylinder>(i).Radius.Value, 6),
                    i => Assert.IsAssignableFrom<IIfcSphere>(i));
            }

            var read = GeometryReadTests.ReadElement(path);
            Assert.Empty(read.SkippedGeometry);
            Assert.Collection(read.Body,
                i => Assert.Equal(new[] { 1.0, 2, 3 }, Assert.IsType<Block>(i).Dimensions.Select(d => Math.Round(d, 9))),
                i => Assert.Equal(new[] { 1.0, 2, 3 }, Assert.IsType<RectangularPyramid>(i).Dimensions.Select(d => Math.Round(d, 9))),
                i => Assert.Equal(new[] { 3.0, 0.5 }, Assert.IsType<RightCircularCone>(i).Dimensions.Select(d => Math.Round(d, 9))),
                i =>
                {
                    var c = Assert.IsType<RightCircularCylinder>(i);
                    Assert.Equal(new[] { 14.0, 21, 1 }, c.Position.Origin.Select(v => Math.Round(v, 9)));
                    Assert.Equal(new[] { 0.0, 1, 0 }, c.Position.X.Select(v => Math.Round(v, 9)));
                },
                i => Assert.Equal(0.75, Assert.IsType<CsgSphere>(i).Radius, 9));
            Assert.Equal(new Colour(1, 0, 0), read.Body[0].Colour);
            Assert.Equal(new[] { 10.0, 20, 0 }, Min(read.Body[0]).Select(c => Math.Round(c, 9)));
        }

        [Theory]
        [InlineData(IfcSchema.Ifc4x3, "SurfaceOrSolidModel")]
        [InlineData(IfcSchema.Ifc2x3, "SolidModel")]
        public void PrimitivesWithOtherItems_AreCsgSolids(IfcSchema schema, string type)
        {
            var path = GeometryTests.Write(Element(new CsgSphere(At(12, 21, 1), 0.5, new Colour(0, 0, 1)), GeometryTests.Cube(30)), schema: schema);
            using (var ifc = MemoryModel.OpenRead(path))
            {
                var body = BodyOf(ifc);
                Assert.Equal(type, body.RepresentationType.ToString());
                var csg = Assert.IsAssignableFrom<IIfcCsgSolid>(body.Items.First());
                Assert.IsAssignableFrom<IIfcSphere>(csg.TreeRootExpression);
                Assert.Single(ifc.Instances.OfType<IIfcStyledItem>(), s => s.Item.EntityLabel == csg.EntityLabel);
            }
            var read = GeometryReadTests.ReadElement(path).Body;
            Assert.Equal(new Colour(0, 0, 1), Assert.IsType<CsgSphere>(read[0]).Colour);
            Assert.IsType<MeshGeometry>(read[1]);
        }

        [Theory]
        [InlineData(IfcSchema.Ifc4x3)]
        [InlineData(IfcSchema.Ifc2x3)]
        public void UnionsAndIntersections_AreWrittenAsBooleans_AndReadBack(IfcSchema schema)
        {
            var union = new BooleanResult(BooleanOperation.Union, Box(), new CsgSphere(At(11, 21, 1), 0.5));
            var intersection = new BooleanResult(BooleanOperation.Intersection, new Block(At(10, 20, 0), 1, 1, 1), GeometryTests.Cube(10).Transform(At(0.5, 20.5, 0.5)));
            var path = GeometryTests.Write(Element(union, intersection), schema: schema);
            using (var ifc = MemoryModel.OpenRead(path))
            {
                var body = BodyOf(ifc);
                Assert.Equal("CSG", body.RepresentationType.ToString());
                var first = Assert.IsAssignableFrom<IIfcBooleanResult>(body.Items[0]);
                Assert.Equal(IfcBooleanOperator.UNION, first.Operator);
                Assert.IsAssignableFrom<IIfcExtrudedAreaSolid>(first.FirstOperand);
                Assert.IsAssignableFrom<IIfcSphere>(first.SecondOperand);
                Assert.Equal(IfcBooleanOperator.INTERSECTION, Assert.IsAssignableFrom<IIfcBooleanResult>(body.Items[1]).Operator);
            }
            var read = GeometryReadTests.ReadElement(path);
            Assert.Empty(read.SkippedGeometry);
            var u = Assert.IsType<BooleanResult>(read.Body[0]);
            Assert.Equal(BooleanOperation.Union, u.Operation);
            Assert.IsType<ExtrudedAreaSolid>(u.First);
            Assert.Equal(new[] { 11.0, 21, 1 }, Assert.IsType<CsgSphere>(u.Second).Position.Origin.Select(c => Math.Round(c, 9)));
            Assert.Equal(new Colour(1, 0, 0), u.Colour);
            var i = Assert.IsType<BooleanResult>(read.Body[1]);
            Assert.Equal(BooleanOperation.Intersection, i.Operation);
            Assert.IsType<Block>(i.First);
            Assert.True(Assert.IsType<MeshGeometry>(i.Second).IsClosed);
        }

        [Fact]
        public void WithoutAHost_BooleansFacetApproximately()
        {
            var a = new Block(Affine.Identity, 1, 1, 1);
            var b = new Block(At(0.5, 0, 0), 1, 1, 1);
            var union = new BooleanResult(BooleanOperation.Union, a, b);
            Assert.Equal(2, union.ToMesh().SignedVolume(), 9);
            Assert.True(union.IsUnresolved);
            var intersection = new BooleanResult(BooleanOperation.Intersection, a, b);
            Assert.Equal(1, intersection.ToMesh().SignedVolume(), 9);
            Assert.Throws<ArgumentException>(() => new BooleanResult((BooleanOperation)7, a, b));
            Assert.Throws<ArgumentNullException>(() => new BooleanResult(BooleanOperation.Union, a, null));

            var moved = Assert.IsType<BooleanResult>(union.Transform(At(1, 0, 0)));
            Assert.Equal(1, Assert.IsType<Block>(moved.First).Position.Origin[0], 12);
            Assert.Equal(1.5, Assert.IsType<Block>(moved.Second).Position.Origin[0], 12);
        }

        [Fact]
        public void Clipping_KeepsTheSideAwayFromTheHalfSpace()
        {
            // AgreementFlag false: the half space is the side the normal points into (above), so the box keeps what lies below.
            var below = new ClippedSolid(new Block(Affine.Identity, 1, 1, 1), new[] { new HalfSpace(Level(0.25), false) });
            Assert.Equal(0.25, below.ToMesh().SignedVolume(), 9);
            Assert.Equal(0.25, Max(below)[2], 12);
            Assert.True(below.ToMesh().IsClosed);
            // AgreementFlag true: the half space is below, so the box keeps what lies above (as IfcOpenShell 0.9 draws it).
            var above = new ClippedSolid(new Block(Affine.Identity, 1, 1, 1), new[] { new HalfSpace(Level(0.25), true) });
            Assert.Equal(0.75, above.ToMesh().SignedVolume(), 9);
            Assert.Equal(0.25, Min(above)[2], 12);
            // A boxed half space clips as the plain one.
            var boxed = new ClippedSolid(new Block(Affine.Identity, 1, 1, 1), new[] { new BoxedHalfSpace(Level(0.25), false, new[] { -1.0, -1, -1 }, new[] { 3.0, 3, 3 }) });
            Assert.Equal(0.25, boxed.ToMesh().SignedVolume(), 9);
            // Two half spaces in turn: a slice.
            var slice = new ClippedSolid(new Block(Affine.Identity, 1, 1, 1), new[] { new HalfSpace(Level(0.75), false), new HalfSpace(Level(0.25), true) });
            Assert.Equal(0.5, slice.ToMesh().SignedVolume(), 9);
        }

        [Fact]
        public void PolygonalBoundedHalfSpaces_AreCutInCore()
        {
            // A notch at the corner of the block, flush with two of its faces: below 0.25 m within the square, IfcOpenShell 0.9 gives 0.9375 m³.
            var square = new[] { new[] { 0.0, 0 }, new[] { 0.5, 0 }, new[] { 0.5, 0.5 }, new[] { 0, 0.5 } };
            var notch = new ClippedSolid(new Block(Affine.Identity, 1, 1, 1), new[] { new PolygonalBoundedHalfSpace(Level(0.25), true, Affine.Identity, square) });
            Assert.Equal(0.9375, notch.ToMesh().SignedVolume(), 9);
            Assert.True(notch.ToMesh().IsClosed);
            // Above 0.25 m within the square: 0.8125 m³ (IfcOpenShell 0.9 likewise).
            var above = new ClippedSolid(new Block(Affine.Identity, 1, 1, 1), new[] { new PolygonalBoundedHalfSpace(Level(0.25), false, Affine.Identity, square) });
            Assert.Equal(0.8125, above.ToMesh().SignedVolume(), 9);
            // An L-shaped boundary (not convex), clockwise, on a slanted plane, inside the block: the prism's volume under the plane goes.
            var ell = new[] { new[] { 0.1, 0.1 }, new[] { 0.1, 0.9 }, new[] { 0.5, 0.9 }, new[] { 0.5, 0.5 }, new[] { 0.9, 0.5 }, new[] { 0.9, 0.1 } };
            var slant = new Affine(new[] { 0.0, 0, 0.5 }, new[] { Math.Sqrt(0.5), 0, Math.Sqrt(0.5) }, new[] { 0, 1.0, 0 }, new[] { -Math.Sqrt(0.5), 0, Math.Sqrt(0.5) });
            var cut = new ClippedSolid(new Block(Affine.Identity, 1, 1, 1), new[] { new PolygonalBoundedHalfSpace(slant, true, Affine.Identity, ell) });
            // Under z = 0.5 + x within the L: the L's area (0.48 m²) times its mean height 0.5 + mean x, clipped at the block's top (1 m) where x > 0.5.
            double Height(double x) => Math.Min(1, 0.5 + x);
            var expected = 0.8 * Integrate(0.1, 0.5, Height) + 0.4 * Integrate(0.5, 0.9, Height);
            Assert.Equal(1 - expected, cut.ToMesh().SignedVolume(), 9);

            Assert.Throws<ArgumentException>(() => new PolygonalBoundedHalfSpace(Level(0), true, Affine.Identity, square.Take(2)));
            Assert.Throws<ArgumentException>(() => new PolygonalBoundedHalfSpace(new Affine(new[] { 0.0, 0, 0 }, new[] { 0, 1.0, 0 }, Up, new[] { 1.0, 0, 0 }), true, Affine.Identity, square));
            Assert.Throws<ArgumentException>(() => new BoxedHalfSpace(Level(0), true, new[] { 0.0, 0, 0 }, new[] { 1.0, 0, 1 }));
            Assert.Throws<ArgumentException>(() => new ClippedSolid(new Block(Affine.Identity, 1, 1, 1), Array.Empty<HalfSpace>()));
        }

        /// <summary>Integral of a piecewise-linear function by the trapezium rule on a fine grid (exact at its breaks for these tests).</summary>
        private static double Integrate(double from, double to, Func<double, double> f)
        {
            const int n = 4000;
            var h = (to - from) / n;
            return Enumerable.Range(0, n).Sum(i => (f(from + i * h) + f(from + (i + 1) * h)) / 2 * h);
        }

        [Theory]
        [InlineData(IfcSchema.Ifc4x3)]
        [InlineData(IfcSchema.Ifc4)]
        [InlineData(IfcSchema.Ifc2x3)]
        public void ClippedSweeps_AreClippingResults_AndReadBack(IfcSchema schema)
        {
            var square = new[] { new[] { 0.0, 0 }, new[] { 1, 0.0 }, new[] { 1.0, 1 }, new[] { 0, 1.0 } };
            var clipped = new ClippedSolid(Box(), new HalfSpace[]
            {
                new HalfSpace(At(10, 20, 0.75), false),
                new BoxedHalfSpace(At(10, 20, 0.25), true, new[] { 9.0, 19, -1 }, new[] { 4.0, 4, 3 }),
                new PolygonalBoundedHalfSpace(At(10, 20, 0.5), true, At(10, 20, 0), square),
            });
            var model = TestModel.WithElements(Element(clipped));
            model.Project.Units = new Units { Length = Units.Find(UnitKind.Length, "mm") };
            var path = TestFiles.NewPath();
            Assert.Empty(IfcBackend.Writer.Write(model, path, schema));
            using (var ifc = MemoryModel.OpenRead(path))
            {
                var body = BodyOf(ifc);
                Assert.Equal("Clipping", body.RepresentationType.ToString());
                var outer = Assert.IsAssignableFrom<IIfcBooleanClippingResult>(Assert.Single(body.Items));
                var bounded = Assert.IsAssignableFrom<IIfcPolygonalBoundedHalfSpace>(outer.SecondOperand);
                Assert.Equal(5, Assert.IsAssignableFrom<IIfcPolyline>(bounded.PolygonalBoundary).Points.Count);
                var middle = Assert.IsAssignableFrom<IIfcBooleanClippingResult>(outer.FirstOperand);
                Assert.Equal(4000, (double)Assert.IsAssignableFrom<IIfcBoxedHalfSpace>(middle.SecondOperand).Enclosure.XDim.Value, 6);
                var inner = Assert.IsAssignableFrom<IIfcBooleanClippingResult>(middle.FirstOperand);
                Assert.False(Assert.IsAssignableFrom<IIfcHalfSpaceSolid>(inner.SecondOperand).AgreementFlag);
                Assert.IsAssignableFrom<IIfcExtrudedAreaSolid>(inner.FirstOperand);
            }

            var read = GeometryReadTests.ReadElement(path);
            Assert.Empty(read.SkippedGeometry);
            var back = Assert.IsType<ClippedSolid>(Assert.Single(read.Body));
            Assert.IsType<ExtrudedAreaSolid>(back.Body);
            Assert.Equal(new Colour(1, 0, 0), back.Colour);
            Assert.Collection(back.HalfSpaces,
                h => Assert.False(h.AgreementFlag),
                h => Assert.Equal(new[] { 9.0, 19, -1 }, Assert.IsType<BoxedHalfSpace>(h).Corner.Select(c => Math.Round(c, 9))),
                h =>
                {
                    var b = Assert.IsType<PolygonalBoundedHalfSpace>(h);
                    Assert.Equal(4, b.Boundary.Count);
                    Assert.Equal(0.5, b.Plane.Origin[2], 9);
                });
            // The box between 0.25 and 0.75 m, less the unit square's prism between 0.25 and 0.5 m.
            Assert.Equal(2 - 0.25, back.ToMesh().SignedVolume(), 9);
        }

        [Theory]
        [InlineData(IfcSchema.Ifc4x3)]
        [InlineData(IfcSchema.Ifc4)]
        [InlineData(IfcSchema.Ifc2x3)]
        public void BoundariesWithArcs_AreWrittenAndReadExact(IfcSchema schema)
        {
            // A quarter disc of radius 0.5 m at the block's corner, below 0.25 m: π r² / 4 × 0.25 m goes.
            var quarter = new CompositeCurve(new CurveSegment[]
            {
                new PolylineSegment(new[] { new[] { 0.0, 0, 0 }, new[] { 0.5, 0, 0 } }),
                new ArcSegment(Affine.Identity, 0.5, 0.5, 0, Math.PI / 2),
                new PolylineSegment(new[] { new[] { 0.0, 0.5, 0 }, new[] { 0.0, 0, 0 } }),
            });
            var halfSpace = new PolygonalBoundedHalfSpace(At(10, 20, 0.25), true, At(10, 20, 0), quarter);
            Assert.NotNull(halfSpace.BoundaryCurve);
            var clipped = new ClippedSolid(new Block(At(10, 20, 0), 1, 1, 1), new[] { halfSpace });
            var exact = 1 - Math.PI * 0.25 / 4 * 0.25;
            // Core facets the arc: a little less is cut.
            Assert.Equal(exact, clipped.ToMesh().SignedVolume(), 3);

            var model = TestModel.WithElements(Element(clipped));
            model.Project.Units = new Units { Length = Units.Find(UnitKind.Length, "mm") };
            var path = TestFiles.NewPath();
            Assert.Empty(IfcBackend.Writer.Write(model, path, schema));
            using (var ifc = MemoryModel.OpenRead(path))
            {
                var bounded = ifc.Instances.OfType<IIfcPolygonalBoundedHalfSpace>().Single();
                Assert.False(bounded.PolygonalBoundary is IIfcPolyline);
                if (schema == IfcSchema.Ifc4) Assert.True(bounded.PolygonalBoundary is IIfcCompositeCurve, "IFC4 takes an IfcPolyline or an IfcCompositeCurve only.");
                Assert.Equal(2L, (long)bounded.PolygonalBoundary.Dim.Value);
            }
            var back = Assert.IsType<ClippedSolid>(Assert.Single(GeometryReadTests.ReadElement(path).Body));
            var read = Assert.IsType<PolygonalBoundedHalfSpace>(Assert.Single(back.HalfSpaces));
            var arc = Assert.IsType<ArcSegment>(Assert.Single(read.BoundaryCurve.Segments, s => s is ArcSegment));
            Assert.Equal(0.5, arc.SemiAxis1, 9);
            Assert.Equal(Math.PI / 2, Math.Abs(arc.Sweep), 9);
            Assert.Equal(exact, back.ToMesh().SignedVolume(), 3);
            // Moving it moves the exact boundary too.
            var moved = (ClippedSolid)back.Transform(new Affine(new[] { 1.0, 0, 0 }, new[] { 1.0, 0, 0 }, new[] { 0, 1.0, 0 }, Up));
            Assert.NotNull(((PolygonalBoundedHalfSpace)moved.HalfSpaces[0]).BoundaryCurve);
            Assert.Equal(exact, moved.ToMesh().SignedVolume(), 3);
        }

        [Fact]
        public void ClippedPrimitives_AreBooleanResults()
        {
            var clipped = new ClippedSolid(new Block(At(10, 20, 0), 1, 1, 1), new[] { new HalfSpace(At(10, 20, 0.5), false) });
            var path = GeometryTests.Write(Element(clipped));
            using (var ifc = MemoryModel.OpenRead(path))
            {
                var body = BodyOf(ifc);
                Assert.Equal("CSG", body.RepresentationType.ToString());
                var result = Assert.IsAssignableFrom<IIfcBooleanResult>(Assert.Single(body.Items));
                Assert.False(result is IIfcBooleanClippingResult);
                Assert.IsAssignableFrom<IIfcBlock>(result.FirstOperand);
            }
            var back = Assert.IsType<ClippedSolid>(Assert.Single(GeometryReadTests.ReadElement(path).Body));
            Assert.Equal(0.5, back.ToMesh().SignedVolume(), 9);
        }

        [Fact]
        public void ClippedSolids_MoveScaleAndRecolourAsAWhole()
        {
            var clipped = new ClippedSolid(new Block(Affine.Identity, 1, 1, 1), new[] { new HalfSpace(Level(0.25), false) });
            var moved = Assert.IsType<ClippedSolid>(clipped.Transform(At(0, 0, 1)));
            Assert.Equal(1.25, moved.HalfSpaces[0].Plane.Origin[2], 12);
            Assert.Equal(1.25, Max(moved)[2], 12);
            var scaled = Assert.IsType<ClippedSolid>(clipped.Transform(new Affine(new[] { 0.0, 0, 0 }, new[] { 2.0, 0, 0 }, new[] { 0, 2.0, 0 }, new[] { 0, 0, 2.0 })));
            Assert.Equal(0.5, scaled.HalfSpaces[0].Plane.Origin[2], 12);
            Assert.Equal(8 * 0.25, scaled.ToMesh().SignedVolume(), 9);
            Assert.IsType<MeshGeometry>(clipped.Transform(new Affine(new[] { 0.0, 0, 0 }, new[] { 2.0, 0, 0 }, new[] { 0, 1.0, 0 }, Up)));
            Assert.Equal(new Colour(0, 0, 1), clipped.WithColour(new Colour(0, 0, 1)).Colour);
        }

        [Fact]
        public void CsgItems_AreSavedAsText_AndReadBack()
        {
            var cone = new RightCircularCone(At(1, 2, 3), 2, 0.5, new Colour(0, 1, 0));
            var back = Assert.IsType<RightCircularCone>(IfcBackend.SolidText.Read(IfcBackend.SolidText.Write(cone, out var changes)));
            Assert.Empty(changes);
            Assert.Equal(new[] { 1.0, 2, 3 }, back.Position.Origin);
            Assert.Equal(0.5, back.BottomRadius, 12);
            Assert.Equal(new Colour(0, 1, 0), back.Colour);

            var clipped = new ClippedSolid(new BooleanResult(BooleanOperation.Union, Box(), cone), new[] { new HalfSpace(Level(0.5), true) });
            Assert.True(IfcBackend.SolidText.CanWrite(clipped));
            var text = IfcBackend.SolidText.Write(clipped, out _);
            Assert.StartsWith("IfcHopperSolid 2", text);
            var read = Assert.IsType<ClippedSolid>(IfcBackend.SolidText.Read(text));
            var union = Assert.IsType<BooleanResult>(read.Body);
            Assert.IsType<ExtrudedAreaSolid>(union.First);
            Assert.IsType<RightCircularCone>(union.Second);
            Assert.True(read.HalfSpaces[0].AgreementFlag);
            Assert.Equal(new Colour(1, 0, 0), read.Colour);

            var difference = new CutBody(Box(), new[] { new CsgSphere(At(11, 21, 1), 0.5) });
            Assert.IsType<CsgSphere>(Assert.Single(Assert.IsType<CutBody>(IfcBackend.SolidText.Read(IfcBackend.SolidText.Write(difference, out _))).Cuts));

            // Meshes are not saved as text.
            Assert.False(IfcBackend.SolidText.CanWrite(new BooleanResult(BooleanOperation.Union, Box(), GeometryTests.Cube())));
        }

        /// <summary>The label of the block in the Body, inside its IfcCsgSolid.</summary>
        private static int UsedBlock(MemoryModel ifc) =>
            ((IIfcBlock)Assert.IsAssignableFrom<IIfcCsgSolid>(BodyOf(ifc).Items.First()).TreeRootExpression).EntityLabel;

        [Fact]
        public void InPlace_UnchangedCsgItemsKeepTheirEntities()
        {
            var clipped = new ClippedSolid(Box(), new[] { new HalfSpace(At(10, 20, 0.5), false) });
            var source = GeometryTests.Write(Element(new Block(At(10, 20, 0), 1, 1, 1), clipped, GeometryTests.Cube(30)));
            int block, clipping;
            using (var ifc = MemoryModel.OpenRead(source))
            {
                block = UsedBlock(ifc);
                clipping = ifc.Instances.OfType<IIfcBooleanClippingResult>().Single().EntityLabel;
            }

            var model = IfcBackend.Reader.Read(source);
            var read = TestModel.FirstStorey(model).Elements[0];
            Assert.IsType<Block>(read.Body[0]);
            Assert.IsType<ClippedSolid>(read.Body[1]);
            read.Body[2] = read.Body[2].WithColour(new Colour(0, 1, 0));
            var edited = TestFiles.NewPath();
            Assert.Empty(IfcBackend.Writer.Write(model, edited));
            using (var ifc = MemoryModel.OpenRead(edited))
            {
                Assert.Equal(block, UsedBlock(ifc));
                Assert.Equal(clipping, ifc.Instances.OfType<IIfcBooleanClippingResult>().Single().EntityLabel);
            }

            // Moving the block relative to the element writes it again (the old one is left unused, as deeper data of deleted items is).
            model = IfcBackend.Reader.Read(edited);
            read = TestModel.FirstStorey(model).Elements[0];
            read.Body[0] = read.Body[0].Transform(At(0, 0, 1));
            var moved = TestFiles.NewPath();
            IfcBackend.Writer.Write(model, moved);
            using (var ifc = MemoryModel.OpenRead(moved))
                Assert.NotEqual(block, UsedBlock(ifc));
            Assert.Equal(1, Min(GeometryReadTests.ReadElement(moved).Body[0])[2], 9);
        }
    }
}
