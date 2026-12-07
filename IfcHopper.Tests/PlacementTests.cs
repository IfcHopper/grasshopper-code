using System;
using IfcHopper.Core.Geometry;
using System.IO;
using System.Linq;
using IfcHopper.Core.IO;
using IfcHopper.Core.Model;
using Xunit;

namespace IfcHopper.Tests
{
    public class PlacementTests
    {
        [Fact]
        public void GeometryValues_ProtectTheirCoordinateStorage()
        {
            Placement.World.Origin[0] = 9;
            Placement.World.XAxis[0] = 9;
            Assert.Equal(new[] { 0.0, 0.0, 0.0 }, Placement.World.Origin);
            Assert.Equal(new[] { 1.0, 0.0, 0.0 }, Placement.World.XAxis);

            var origin = new[] { 2.0, 0.0, 0.0 };
            var transform = new Affine(origin, Placement.World.XAxis, Placement.World.YAxis, Placement.World.ZAxis);
            origin[0] = 9;
            transform.Origin[0] = 99;
            Assert.Equal(2, transform.Origin[0]);

            var vertex = new[] { 1.0, 0.0, 0.0 };
            var mesh = new MeshGeometry(new[] { new[] { 0.0, 0.0, 0.0 }, vertex, new[] { 0.0, 1.0, 0.0 } },
                new[] { new[] { 0, 1, 2 } });
            var coloured = mesh.WithColour(new Colour(1, 0, 0));
            vertex[0] = 9;
            coloured.Vertices[1][0] = 99;
            coloured.Faces[0][1] = 99;
            Assert.Equal(1, mesh.Vertices[1][0]);
            Assert.Equal(1, mesh.Faces[0][1]);
        }

        private static readonly Placement Rotated = new Placement(new[] { 10.0, 20.0, 1.0 }, new[] { 0.0, 1.0, 0.0 }, new[] { 0.0, 0.0, 1.0 });

        private static void AssertClose(double[] expected, double[] actual, int digits = 9)
        {
            Assert.Equal(expected.Length, actual.Length);
            for (int i = 0; i < expected.Length; i++) Assert.Equal(expected[i], actual[i], digits);
        }

        private static void AssertSame(Placement expected, Placement actual, int digits = 9)
        {
            Assert.NotNull(actual);
            AssertClose(expected.Origin, actual.Origin, digits);
            AssertClose(expected.XAxis, actual.XAxis, digits);
            AssertClose(expected.ZAxis, actual.ZAxis, digits);
        }

        [Fact]
        public void RelativeToAndCompose_AreInverse()
        {
            var child = new Placement(new[] { 3.0, -2.0, 5.0 }, new[] { 1.0, 1.0, 0.0 }, new[] { 0.0, 0.0, 1.0 });
            var relative = child.RelativeTo(Rotated);
            AssertSame(child, Rotated.Compose(relative));
        }

        [Fact]
        public void Constructor_OrthogonalisesXAndRejectsParallelAxes()
        {
            var placement = new Placement(new double[3], new[] { 1.0, 0.0, 1.0 }, new[] { 0.0, 0.0, 2.0 });
            AssertClose(new[] { 1.0, 0.0, 0.0 }, placement.XAxis);
            AssertClose(new[] { 0.0, 0.0, 1.0 }, placement.ZAxis);
            AssertClose(new[] { 0.0, 1.0, 0.0 }, placement.YAxis);
            Assert.Throws<ArgumentException>(() => new Placement(new double[3], new[] { 0.0, 0.0, 1.0 }, new[] { 0.0, 0.0, 1.0 }));
        }

        [Fact]
        public void Placements_RoundTripInWorldCoordinates()
        {
            var partPlacement = new Placement(new[] { 15.0, 25.0, 3.0 }, new[] { 1.0, 0.0, 0.0 }, new[] { 0.0, 0.0, 1.0 });
            var part = new FacilityPart(FacilityType.Bridge) { Placement = partPlacement };
            var bridge = new Facility(FacilityType.Bridge);
            bridge.Parts.Add(part);
            var building = new Building { Placement = Placement.Translation(100, 0, 0) };
            building.Storeys.Add(new Storey("L1", 3.0));
            var site = new Site { Placement = Rotated };
            site.Facilities.AddRange(new Facility[] { bridge, building });
            var project = new Project { Units = new Units { Length = Units.Find(UnitKind.Length, "mm") } };
            project.Sites.Add(site);

            var path = TestFiles.NewPath();
            IfcBackend.Writer.Write(new IfcHopperModel(project), path);
            var read = IfcBackend.Reader.Read(path).Project.Sites[0];

            AssertSame(Rotated, read.Placement);
            AssertSame(Rotated, read.Facilities[0].Placement);
            AssertSame(partPlacement, read.Facilities[0].Parts[0].Placement);
            AssertSame(Placement.Translation(100, 0, 0), read.Facilities[1].Placement);
            AssertSame(Placement.Translation(100, 0, 3), ((Building)read.Facilities[1]).Storeys.First().Placement);
        }

        [Fact]
        public void Georeference_RoundTripsWithUnitScale()
        {
            var georeference = new Georeference("EPSG:5110")
            {
                GeodeticDatum = "EUREF89",
                VerticalDatum = "NN2000",
                Eastings = 145700,
                Northings = 6566100,
                OrthogonalHeight = 12.5,
                XAxisAbscissa = 0.8,
                XAxisOrdinate = 0.6,
                Scale = 0.9996,
            };
            var project = new Project { Georeference = georeference, Units = new Units { Length = Units.Find(UnitKind.Length, "mm") } };

            var path = TestFiles.NewPath();
            IfcBackend.Writer.Write(new IfcHopperModel(project), path);
            var read = IfcBackend.Reader.Read(path).Project.Georeference;

            Assert.Contains(File.ReadLines(path), l => l.Contains("IFCMAPCONVERSION") && l.Contains(",0.0009996)"));
            Assert.Equal(("EPSG:5110", "EUREF89", "NN2000"), (read.CrsName, read.GeodeticDatum, read.VerticalDatum));
            Assert.Equal(145700, read.Eastings, 6);
            Assert.Equal(6566100, read.Northings, 6);
            Assert.Equal(12.5, read.OrthogonalHeight, 9);
            Assert.Equal((0.8, 0.6), (read.XAxisAbscissa, read.XAxisOrdinate));
            Assert.Equal(0.9996, read.Scale, 12);
        }

        [Fact]
        public void Georeference_IsOptional()
        {
            var path = TestFiles.NewPath();
            IfcBackend.Writer.Write(new IfcHopperModel(new Project()), path);
            Assert.Null(IfcBackend.Reader.Read(path).Project.Georeference);
            Assert.DoesNotContain(File.ReadLines(path), l => l.Contains("IFCMAPCONVERSION"));
        }

    }
}
