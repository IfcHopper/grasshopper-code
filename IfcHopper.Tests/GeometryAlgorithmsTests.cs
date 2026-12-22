using System.Linq;
using IfcHopper.Core.Geometry;
using IfcHopper.Core.Model;
using Xunit;

namespace IfcHopper.Tests
{
    public class GeometryAlgorithmsTests
    {
        [Theory]
        [InlineData(0)]
        [InlineData(1000)]
        public void Clip_CapsTheKeptHalfOfAClosedCube(double x)
        {
            var cube = GeometryTests.Cube(x);
            var mesh = new LocalMesh { Closed = true };
            mesh.Vertices.AddRange(cube.Vertices);
            mesh.Faces.AddRange(cube.Faces);

            var clipped = MeshClipper.Clip(mesh, new[] { x + 0.5, 0, 0 }, new[] { 1.0, 0, 0 });
            var result = new MeshGeometry(clipped.Vertices, clipped.Faces, clipped.Closed);

            Assert.True(result.IsClosed);
            Assert.Equal(x + 0.5, result.Vertices.Max(v => v[0]), 8);
            Assert.Equal(0.5, result.SignedVolume(), 8);
        }

        [Fact]
        public void ProfileOutlines_PreserveAreaAndWinding()
        {
            var section = new IShapeProfile(6, 10, 1, 1).Regions().Single();
            Assert.Equal(12, section.Outer.Count);
            Assert.Equal(20, ProfileOutlines.Area(section.Outer));
            Assert.Equal(-20, ProfileOutlines.Area(ProfileOutlines.Oriented(section.Outer, false)));
        }
    }
}
