using System;
using IfcHopper.Core.Geometry;
using IfcHopper.Core.Model;
using Xunit;

namespace IfcHopper.Tests
{
    public class MeshContainmentTests
    {
        private const double Tolerance = 1e-6;

        /// <summary>Closed box (metres) from <paramref name="min"/> to <paramref name="max"/>, faces outward.</summary>
        private static MeshGeometry Box(double[] min, double[] max, bool closed = true)
        {
            var vertices = new[]
            {
                new[] { min[0], min[1], min[2] }, new[] { max[0], min[1], min[2] }, new[] { max[0], max[1], min[2] }, new[] { min[0], max[1], min[2] },
                new[] { min[0], min[1], max[2] }, new[] { max[0], min[1], max[2] }, new[] { max[0], max[1], max[2] }, new[] { min[0], max[1], max[2] },
            };
            var faces = new[]
            {
                new[] { 0, 3, 2, 1 }, new[] { 4, 5, 6, 7 }, new[] { 0, 1, 5, 4 },
                new[] { 1, 2, 6, 5 }, new[] { 2, 3, 7, 6 }, new[] { 3, 0, 4, 7 },
            };
            return new MeshGeometry(vertices, faces, closed);
        }

        // Schependomlaan-like case: a 114 mm wall piece in a window hole, voided by an opening deeper than the wall.
        private static readonly MeshGeometry WallPiece = Box(new[] { 5.12, 7.65, 0.78 }, new[] { 5.234, 8.86, 2.63 });

        [Fact]
        public void WallInsideADeeperOpening_IsInside()
        {
            var opening = Box(new[] { 4.949, 7.65, 0.78 }, new[] { 5.291, 8.86, 2.63 });

            Assert.True(MeshContainment.IsInside(WallPiece, new[] { opening }, Tolerance));
        }

        [Fact]
        public void BodyEqualToTheOpening_IsInside()
        {
            Assert.True(MeshContainment.IsInside(WallPiece, new[] { WallPiece }, Tolerance));
        }

        [Fact]
        public void BodyReachingOutOfTheOpening_IsNotInside()
        {
            var window = Box(new[] { 5.0, 8.0, 1.0 }, new[] { 5.3, 8.5, 2.0 });

            Assert.False(MeshContainment.IsInside(WallPiece, new[] { window }, Tolerance));
        }

        [Fact]
        public void BodyBeyondTheOpeningByLessThanTheTolerance_IsInside()
        {
            var opening = Box(new[] { 5.12, 7.65, 0.78 }, new[] { 5.234, 8.86, 2.6295 });

            Assert.True(MeshContainment.IsInside(WallPiece, new[] { opening }, 0.001));
            Assert.False(MeshContainment.IsInside(WallPiece, new[] { opening }, Tolerance));
        }

        [Fact]
        public void BodySplitBetweenTwoTouchingOpenings_IsInside()
        {
            var lower = Box(new[] { 5.0, 7.6, 0.7 }, new[] { 5.3, 8.9, 1.5 });
            var upper = Box(new[] { 5.0, 7.6, 1.5 }, new[] { 5.3, 8.9, 2.7 });

            Assert.True(MeshContainment.IsInside(WallPiece, new[] { lower, upper }, Tolerance));
            Assert.False(MeshContainment.IsInside(WallPiece, new[] { lower }, Tolerance));
        }

        [Fact]
        public void MullionsBetweenOpenings_KeepTheBody()
        {
            // Schependomlaan-like window band: openings deeper than the wall, 131 mm mullions between them, no vertex or face centroid in a mullion.
            var band = Box(new[] { 9.516, 15.350, 9.686 }, new[] { 12.603, 15.464, 11.446 });
            var openings = new[]
            {
                Box(new[] { 9.516, 15.293, 9.686 }, new[] { 10.456, 15.635, 11.446 }),
                Box(new[] { 10.587, 15.293, 9.686 }, new[] { 11.527, 15.635, 11.446 }),
                Box(new[] { 11.663, 15.293, 9.686 }, new[] { 12.603, 15.635, 11.446 }),
            };
            var joined = new[] { Box(new[] { 9.516, 15.293, 9.686 }, new[] { 12.603, 15.635, 11.446 }) };

            Assert.False(MeshContainment.IsInside(band, openings, 0.001));
            Assert.True(MeshContainment.IsInside(band, joined, 0.001));
        }

        [Fact]
        public void InwardFacingOpening_IsUsedLikeAnOutwardOne()
        {
            var opening = Box(new[] { 4.949, 7.65, 0.78 }, new[] { 5.291, 8.86, 2.63 }).Flip();

            Assert.True(MeshContainment.IsInside(WallPiece, new[] { opening }, Tolerance));
        }

        [Fact]
        public void OpenMeshes_ContainNothing()
        {
            var open = Box(new[] { 4.949, 7.65, 0.78 }, new[] { 5.291, 8.86, 2.63 }, closed: false);

            Assert.False(MeshContainment.IsInside(WallPiece, new[] { open }, Tolerance));
            Assert.False(MeshContainment.IsInside(WallPiece, Array.Empty<MeshGeometry>(), Tolerance));
        }

        [Fact]
        public void SurveyCoordinates_KeepMillimetreDetail()
        {
            var origin = new[] { 155000.0, 463000.0, 0.0 };
            MeshGeometry At(MeshGeometry mesh) => mesh.Transform(v => new[] { v[0] + origin[0], v[1] + origin[1], v[2] + origin[2] });
            var opening = At(Box(new[] { 0.0, 0.0, 0.0 }, new[] { 0.3, 1.2, 2.0 }));

            Assert.True(MeshContainment.IsInside(At(Box(new[] { 0.1, 0.0, 0.0 }, new[] { 0.2, 1.2, 2.0 })), new[] { opening }, Tolerance));
            Assert.False(MeshContainment.IsInside(At(Box(new[] { 0.1, 0.0, 0.0 }, new[] { 0.2, 1.201, 2.0 })), new[] { opening }, Tolerance));
        }

        [Fact]
        public void InvalidArguments_Throw()
        {
            Assert.Throws<ArgumentNullException>(() => MeshContainment.IsInside(null, new[] { WallPiece }, Tolerance));
            Assert.Throws<ArgumentNullException>(() => MeshContainment.IsInside(WallPiece, null, Tolerance));
            Assert.Throws<ArgumentNullException>(() => MeshContainment.IsInside(WallPiece, new MeshGeometry[] { null }, Tolerance));
            Assert.Throws<ArgumentOutOfRangeException>(() => MeshContainment.IsInside(WallPiece, new[] { WallPiece }, -1));
            Assert.Throws<ArgumentOutOfRangeException>(() => MeshContainment.IsInside(WallPiece, new[] { WallPiece }, double.NaN));
        }
    }
}
