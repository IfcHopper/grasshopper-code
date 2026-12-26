using System;
using System.Linq;
using IfcHopper.Core.Geometry;
using IfcHopper.Core.Model;
using Xunit;

// These tests also cover ProductDefinition.Geometry, the obsolete mesh view of Body, which scripts written before 1.2 still use.
#pragma warning disable CS0618
namespace IfcHopper.Tests
{
    /// <summary>Body items (meshes and parametric solids), profiles and curves, and the mesh view of a body.</summary>
    public class BodyItemTests
    {
        private static readonly double[] Up = { 0, 0, 1.0 };

        private static ExtrudedAreaSolid Box(double x = 2, double y = 3, double depth = 4, Affine position = null) =>
            new ExtrudedAreaSolid(new RectangleProfile(x, y), position ?? Affine.Identity, Up, depth);

        /// <summary>Area of a profile, from the volume of a unit-depth extrusion of it.</summary>
        private static double Area(Profile profile) =>
            new ExtrudedAreaSolid(profile, Affine.Identity, Up, 1).ToMesh().SignedVolume();

        /// <summary>Area of the regular polygon of <see cref="ProfileOutlines.CircleSegments"/> sides by which circles are faceted.</summary>
        private static double CircleArea(double radius) =>
            0.5 * ProfileOutlines.CircleSegments * radius * radius * Math.Sin(2 * Math.PI / ProfileOutlines.CircleSegments);

        private static Affine Rotation(double angle, double[] origin) =>
            new Affine(origin, new[] { Math.Cos(angle), Math.Sin(angle), 0 }, new[] { -Math.Sin(angle), Math.Cos(angle), 0 }, Up);

        [Fact]
        public void Extrusion_FacetsToAClosedOutwardMesh_Once()
        {
            var box = Box();
            var mesh = box.ToMesh();

            Assert.True(mesh.IsClosed);
            Assert.Equal(24, mesh.SignedVolume(), 9);
            Assert.Same(mesh, box.ToMesh());
            Assert.Equal(new[] { -1.0, -1.5, 0 }, new[] { 0, 1, 2 }.Select(i => mesh.Vertices.Min(v => v[i])));
            Assert.Equal(new[] { 1.0, 1.5, 4 }, new[] { 0, 1, 2 }.Select(i => mesh.Vertices.Max(v => v[i])));
        }

        [Theory]
        [InlineData(1, 0, 1, 6)]
        [InlineData(0, 0, -1, 24)]
        public void Extrusion_HasTheVolumeOfItsHeightAboveTheProfile(double x, double y, double z, double volume)
        {
            var depth = Math.Sqrt(x * x + y * y + z * z) * (z < 0 ? 4 : 1);
            var solid = new ExtrudedAreaSolid(new RectangleProfile(2, 3), Affine.Identity, new[] { x, y, z }, depth);
            Assert.Equal(volume, solid.ToMesh().SignedVolume(), 9);
            Assert.Equal(1, solid.Direction.Sum(c => c * c), 12);
        }

        [Fact]
        public void ParameterizedProfiles_HaveTheirArea()
        {
            Assert.Equal(6 - 1.8 * 2.8, Area(new RectangleHollowProfile(2, 3, 0.1)), 9);
            Assert.Equal(CircleArea(0.5), Area(new CircleProfile(0.5)), 9);
            Assert.Equal(CircleArea(0.5) - CircleArea(0.4), Area(new CircleHollowProfile(0.5, 0.1)), 9);
            Assert.Equal(2 * 0.2 * 0.02 + 0.01 * 0.26, Area(new IShapeProfile(0.2, 0.3, 0.01, 0.02)), 12);
            Assert.Equal(0.1 * 0.01 + 0.01 * 0.09, Area(new LShapeProfile(0.1, null, 0.01)), 12);
            Assert.Equal(0.2 * 0.02 + 0.01 * 0.28, Area(new TShapeProfile(0.3, 0.2, 0.01, 0.02)), 12);
            Assert.Equal(2 * 0.1 * 0.02 + 0.01 * 0.26, Area(new UShapeProfile(0.3, 0.1, 0.01, 0.02)), 12);
        }

        [Fact]
        public void ProfilePosition_MovesTheShape()
        {
            var position = Rotation(Math.PI / 2, new[] { 5.0, 0, 0 });
            var mesh = new ExtrudedAreaSolid(new RectangleProfile(2, 3, position), Affine.Identity, Up, 1).ToMesh();
            Assert.Equal(3.5, mesh.Vertices.Min(v => v[0]), 9);
            Assert.Equal(-1, mesh.Vertices.Min(v => v[1]), 9);
        }

        [Fact]
        public void ArbitraryProfile_FollowsLinesAndArcs_WithHoles()
        {
            // A half disc of radius 1 above the X axis, with a square hole.
            var outer = new CompositeCurve(new CurveSegment[]
            {
                new PolylineSegment(new[] { new[] { -1.0, 0, 0 }, new[] { 1.0, 0, 0 } }),
                ArcSegment.Through(new[] { 1.0, 0, 0 }, new[] { 0, 1.0, 0 }, new[] { -1.0, 0, 0 }),
            });
            var hole = new CompositeCurve(new[] { new PolylineSegment(new[] { new[] { -0.1, 0.1, 0 }, new[] { 0.1, 0.1, 0 }, new[] { 0.1, 0.3, 0 }, new[] { -0.1, 0.3, 0 }, new[] { -0.1, 0.1, 0 } }) });

            Assert.Equal(CircleArea(1) / 2 - 0.04, Area(new ArbitraryProfile(outer, new[] { hole })), 9);
        }

        [Fact]
        public void ArcThroughThreePoints_HasItsCentreAndSweep_AndCollinearPointsGiveALine()
        {
            var arc = Assert.IsType<ArcSegment>(ArcSegment.Through(new[] { 2.0, 1, 0 }, new[] { 1.0, 2, 0 }, new[] { 0.0, 1, 0 }));
            Assert.Equal(new[] { 1.0, 1, 0 }, arc.Position.Origin.Select(c => Math.Round(c, 12)));
            Assert.Equal(1, arc.SemiAxis1, 12);
            Assert.Equal(Math.PI, arc.Sweep, 12);
            Assert.Equal(new[] { 0.0, 1, 0 }, arc.EndPoint.Select(c => Math.Round(c, 12)));

            var reversed = arc.Reversed();
            Assert.Equal(arc.EndPoint, reversed.StartPoint);
            Assert.Equal(arc.StartPoint.Select(c => Math.Round(c, 12)), reversed.EndPoint.Select(c => Math.Round(c, 12)));

            Assert.IsType<PolylineSegment>(ArcSegment.Through(new[] { 0.0, 0, 0 }, new[] { 1.0, 0, 0 }, new[] { 2.0, 0, 0 }));
        }

        [Fact]
        public void InvalidSolidsAndProfiles_AreRefused()
        {
            Assert.Throws<ArgumentException>(() => new ExtrudedAreaSolid(new RectangleProfile(1, 1), Affine.Identity, new[] { 1.0, 0, 0 }, 1));
            Assert.Throws<ArgumentException>(() => new ExtrudedAreaSolid(new RectangleProfile(1, 1), Affine.Identity, Up, 0));
            Assert.Throws<ArgumentException>(() => new ExtrudedAreaSolid(new RectangleProfile(1, 1),
                new Affine(new[] { 0.0, 0, 0 }, new[] { 2.0, 0, 0 }, new[] { 0, 1.0, 0 }, Up), Up, 1));
            Assert.Throws<ArgumentException>(() => new RectangleProfile(0, 1));
            Assert.Throws<ArgumentException>(() => new RectangleHollowProfile(1, 1, 0.5));
            Assert.Throws<ArgumentException>(() => new CircleHollowProfile(1, 1));
            Assert.Throws<ArgumentException>(() => new ArcSegment(Affine.Identity, 1, 1, 0, 0));
            Assert.Throws<ArgumentException>(() => new PolylineSegment(new[] { new[] { 0.0, 0, 0 } }));
            Assert.Throws<ArgumentException>(() => new CompositeProfile(new[] { new RectangleProfile(1, 1) }));
        }

        [Fact]
        public void RigidTransforms_KeepSolids_OthersFacetThem()
        {
            var moved = Assert.IsType<ExtrudedAreaSolid>(Box().Transform(Rotation(Math.PI / 2, new[] { 10.0, 0, 0 })));
            Assert.Equal(8.5, moved.ToMesh().Vertices.Min(v => v[0]), 9);
            Assert.Equal(24, moved.ToMesh().SignedVolume(), 9);

            var scaled = Assert.IsType<MeshGeometry>(Box().Transform(new Affine(new[] { 0.0, 0, 0 }, new[] { 2.0, 0, 0 }, new[] { 0, 1.0, 0 }, Up)));
            Assert.Equal(48, scaled.SignedVolume(), 9);

            var mirrored = Box().Transform(new Affine(new[] { 0.0, 0, 0 }, new[] { -1.0, 0, 0 }, new[] { 0, 1.0, 0 }, Up));
            Assert.Equal(24, Assert.IsType<MeshGeometry>(mirrored).SignedVolume(), 9);
        }

        [Fact]
        public void Colour_IsKeptWithTheKindOfItem()
        {
            var red = new Colour(1, 0, 0);
            var solid = Assert.IsType<ExtrudedAreaSolid>(Box().WithColour(red));
            Assert.Equal(red, solid.Colour);
            Assert.Equal(red, solid.ToMesh().Colour);
            Assert.Equal(red, solid.Transform(Rotation(1, new[] { 1.0, 2, 3 })).Colour);
        }

        [Fact]
        public void GeometryView_FacetsTheBody_AndStaysTheSameListWhileTheBodyIsUnchanged()
        {
            var element = new Element();
            var box = Box();
            element.Body.Add(box);

            var view = element.Geometry;
            Assert.Same(box.ToMesh(), Assert.Single(view));
            Assert.Same(view, element.Geometry);

            element.Body.Add(GeometryTests.Cube(5));
            Assert.NotSame(view, element.Geometry);
            Assert.Equal(2, element.Geometry.Count);
            Assert.Same(box, element.Body[0]);
        }

        [Fact]
        public void EditsThroughTheGeometryView_ReplaceTheBodyWithMeshes()
        {
            var element = new Element();
            element.Body.Add(Box());
            element.Geometry.Add(GeometryTests.Cube(5));

            Assert.Equal(2, element.Body.Count);
            Assert.All(element.Body, item => Assert.IsType<MeshGeometry>(item));
            Assert.Equal(25, element.Body.Sum(item => item.ToMesh().SignedVolume()), 9);

            element.Geometry.Clear();
            Assert.Empty(element.Body);
        }

        [Fact]
        public void Copies_HaveTheirOwnBody_IncludingPendingViewEdits()
        {
            var element = new Element();
            element.Body.Add(Box());
            element.Geometry.Add(GeometryTests.Cube(5));

            var copy = (Element)element.Copy();
            Assert.Equal(2, copy.Body.Count);
            copy.Body.Clear();
            copy.Geometry.Add(GeometryTests.Cube(9));

            Assert.Equal(2, element.Body.Count);
            Assert.Equal(2, element.Geometry.Count);
            Assert.Single(copy.Body);
        }

        [Fact]
        public void MovingAndColouringAnElement_KeepsItsSolids()
        {
            var element = new Element { Placement = Placement.World };
            element.Body.Add(Box());
            element.MoveGeometry(Placement.World, Placement.Translation(10, 0, 0));
            element.SetColour(new Colour(0, 1, 0));

            var solid = Assert.IsType<ExtrudedAreaSolid>(Assert.Single(element.Body));
            Assert.Equal(9, solid.ToMesh().Vertices.Min(v => v[0]), 9);
            Assert.Equal(new Colour(0, 1, 0), solid.Colour);
        }

        [Fact]
        public void InstancesOfATypeWithSolids_PlaceTheSolids()
        {
            var type = new ElementType("Box", "IfcWallType");
            type.Body.Add(Box());
            var element = new Element(ifcClass: "IfcWall");
            element.PlaceType(type, Rotation(Math.PI / 2, new[] { 10.0, 0, 0 }));

            var solid = Assert.IsType<ExtrudedAreaSolid>(Assert.Single(element.Body));
            Assert.Equal(8.5, solid.ToMesh().Vertices.Min(v => v[0]), 9);
        }

        [Fact]
        public void ExtrusionsThatIfcDoesNotAllow_AreSkippedWhenRead()
        {
            var path = GeometryReadTests.WriteWithBody(ifc => new Xbim.Ifc4x3.GeometryResource.IfcRepresentationItem[]
            {
                GeometryReadTests.Extruded(ifc, ifc.Instances.New<Xbim.Ifc4x3.ProfileResource.IfcRectangleProfileDef>(r =>
                {
                    r.ProfileType = Xbim.Ifc4x3.ProfileResource.IfcProfileTypeEnum.AREA;
                    r.XDim = 1000;
                    r.YDim = 1000;
                }), 0),
            });

            var element = GeometryReadTests.ReadElement(path);
            Assert.Empty(element.Body);
            Assert.Contains(element.SkippedGeometry, s => s.StartsWith("IfcExtrudedAreaSolid", StringComparison.Ordinal));
        }

        [Fact]
        public void Solids_AreWrittenAsSolids_RelativeToThePlacement()
        {
            var element = new Element { Placement = Placement.Translation(1, 0, 0) };
            element.Body.Add(Box(position: Rotation(0, new[] { 1.0, 0, 0 })));

            var read = GeometryReadTests.ReadElement(GeometryTests.Write(element));
            var solid = Assert.IsType<ExtrudedAreaSolid>(Assert.Single(read.Body));
            Assert.Equal(new[] { 1.0, 0, 0 }, solid.Position.Origin);
            var mesh = solid.ToMesh();
            Assert.True(mesh.IsClosed);
            Assert.Equal(24, mesh.SignedVolume(), 6);
            Assert.Equal(0, mesh.Vertices.Min(v => v[0]), 6);
        }
    }
}
