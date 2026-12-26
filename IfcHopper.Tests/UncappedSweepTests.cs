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
    /// Uncapped sweeps (Cap off on the solid components): open faceting, open curve profiles, IFC surfaces where IFC has them (bodies of
    /// nothing but such surfaces, IFC4 and later), open meshes elsewhere, and saved text.
    /// </summary>
    public class UncappedSweepTests
    {
        private static readonly double[] Up = { 0, 0, 1.0 };
        private static readonly double[] YAxis = { 0, 1.0, 0 };

        private static ExtrudedAreaSolid Tube(bool capped = false) => new ExtrudedAreaSolid(new RectangleProfile(2, 1), Affine.Identity, Up, 3, capped: capped);

        private static OpenProfile Arc() =>
            new OpenProfile(new CompositeCurve(new CurveSegment[] { new PolylineSegment(new[] { new[] { 1.0, 0, 0 }, new[] { 2.0, 1, 0 }, new[] { 2.0, 2, 0 } }) }));

        /// <summary>The total area of the faces of a mesh (polygons fanned from their first point).</summary>
        private static double Area(BodyItem item)
        {
            var mesh = item.ToMesh();
            double area = 0;
            foreach (var face in mesh.Faces)
                for (int i = 1; i + 1 < face.Length; i++)
                {
                    double[] a = mesh.Vertices[face[0]], b = mesh.Vertices[face[i]], c = mesh.Vertices[face[i + 1]];
                    double[] u = { b[0] - a[0], b[1] - a[1], b[2] - a[2] }, v = { c[0] - a[0], c[1] - a[1], c[2] - a[2] };
                    double x = u[1] * v[2] - u[2] * v[1], y = u[2] * v[0] - u[0] * v[2], z = u[0] * v[1] - u[1] * v[0];
                    area += Math.Sqrt(x * x + y * y + z * z) / 2;
                }
            return area;
        }

        [Fact]
        public void UncappedExtrusion_IsTheOpenSideOfTheSolid()
        {
            var open = Tube();
            Assert.False(open.Capped);
            Assert.False(open.ToMesh().IsClosed);
            Assert.Equal(4, open.ToMesh().Faces.Count);
            Assert.Equal(2 * (2 + 1) * 3, Area(open), 9);
            Assert.Equal(Area(Tube(capped: true)) - 2 * 2 * 1, Area(open), 9);
            Assert.True(open.WithCapped(true).Capped);
            Assert.Same(open, open.WithCapped(false));
        }

        [Fact]
        public void OpenCurves_SweepIntoStrips_OnlyUncapped()
        {
            var strip = new ExtrudedAreaSolid(Arc(), Affine.Identity, Up, 2, capped: false);
            Assert.Equal(2, strip.ToMesh().Faces.Count);
            Assert.Equal((Math.Sqrt(2) + 1) * 2, Area(strip), 9);
            Assert.Throws<ArgumentException>(() => new ExtrudedAreaSolid(Arc(), Affine.Identity, Up, 2));
            Assert.Throws<ArgumentException>(() => strip.WithCapped(true));
            Assert.Throws<ArgumentException>(() => new ExtrudedAreaSolidTapered(Arc(), new DerivedProfile(Arc(), Affine.Scaling(0.5)), Affine.Identity, Up, 2, capped: false));

            var turned = new RevolvedAreaSolid(Arc(), Affine.Identity, new[] { 0.0, 0, 0 }, YAxis, Math.PI, capped: false);
            Assert.False(turned.ToMesh().IsClosed);
            Assert.True(turned.ToMesh().Faces.Count > 0);
        }

        [Fact]
        public void WholeTurnsOfAnArea_HaveNoEnds_AndStayCapped()
        {
            var ring = new RevolvedAreaSolid(new RectangleProfile(0.2, 0.4, new Affine(new[] { 1.0, 0, 0 }, new[] { 1.0, 0, 0 }, YAxis, Up)), Affine.Identity,
                new[] { 0.0, 0, 0 }, YAxis, 2 * Math.PI, capped: false);
            Assert.True(ring.Capped);
            Assert.True(ring.ToMesh().IsClosed);
            var part = new RevolvedAreaSolid(ring.SweptArea, Affine.Identity, new[] { 0.0, 0, 0 }, YAxis, Math.PI, capped: false);
            Assert.False(part.Capped);
            Assert.False(part.ToMesh().IsClosed);
        }

        [Theory]
        [InlineData(IfcSchema.Ifc4x3)]
        [InlineData(IfcSchema.Ifc4)]
        public void BodiesOfSurfaces_AreWrittenAsIfcSurfaces_AndReadBackUncapped(IfcSchema schema)
        {
            var element = new Element("E") { Placement = Placement.Translation(10, 0, 0) };
            element.Body.Add((BodyItem)Tube().Transform(new Affine(new[] { 10.0, 0, 0 }, new[] { 1.0, 0, 0 }, YAxis, Up)));
            element.Body.Add(new RevolvedAreaSolid(Arc(), Affine.Identity, new[] { 0.0, 0, 0 }, YAxis, 2 * Math.PI, capped: false));
            var model = TestModel.WithElements(element);
            var path = TestFiles.NewPath();
            Assert.Empty(IfcBackend.Writer.Write(model, path, schema));

            using (var ifc = MemoryModel.OpenRead(path))
            {
                var body = ifc.Instances.OfType<IIfcShapeRepresentation>().Single(r => r.RepresentationIdentifier == "Body");
                Assert.Equal("Surface3D", body.RepresentationType.ToString());
                var linear = ifc.Instances.OfType<IIfcSurfaceOfLinearExtrusion>().Single();
                Assert.Equal(IfcProfileTypeEnum.CURVE, linear.SweptCurve.ProfileType);
                Assert.Equal(IfcProfileTypeEnum.CURVE, ifc.Instances.OfType<IIfcSurfaceOfRevolution>().Single().SweptCurve.ProfileType);
            }

            var read = GeometryReadTests.ReadElement(path).Body;
            var tube = Assert.IsType<ExtrudedAreaSolid>(read[0]);
            Assert.False(tube.Capped);
            Assert.Equal(10, tube.Position.Origin[0], 9);
            Assert.Equal(Area(Tube()), Area(tube), 9);
            var surface = Assert.IsType<RevolvedAreaSolid>(read[1]);
            Assert.False(surface.Capped);
            Assert.True(surface.SweptArea.IsCurve);
            Assert.Equal(Area(element.Body[1]), Area(surface), 6);
        }

        [Fact]
        public void UncappedSweeps_AmongOtherItems_AreWrittenAsOpenMeshes_WithAWarning()
        {
            var element = new Element("E");
            element.Body.Add(Tube());
            element.Body.Add(GeometryTests.Cube(5));
            var model = TestModel.WithElements(element);
            var path = TestFiles.NewPath();
            var warnings = IfcBackend.Writer.Write(model, path);
            Assert.Contains(warnings, w => w.Contains("Uncapped"));
            using (var ifc = MemoryModel.OpenRead(path))
                Assert.Empty(ifc.Instances.OfType<IIfcSurfaceOfLinearExtrusion>());
            var open = Assert.IsType<MeshGeometry>(GeometryReadTests.ReadElement(path).Body[0]);
            Assert.False(open.IsClosed);
            Assert.Equal(Area(Tube()), Area(open), 6);
        }

        [Theory]
        [InlineData("ifc2x3")]
        [InlineData("tapered")]
        [InlineData("partial turn")]
        [InlineData("holes")]
        public void UncappedSweeps_IfcHasNoSurfaceFor_AreWrittenAsOpenMeshes(string kind)
        {
            var hollow = new ArbitraryProfile(ProfileOutlines.Polygon(-1, -1, 1, -1, 1, 1, -1, 1), new[] { ProfileOutlines.Polygon(-0.5, -0.5, 0.5, -0.5, 0.5, 0.5, -0.5, 0.5) });
            var rectangle = new RectangleProfile(0.2, 0.4, new Affine(new[] { 1.0, 0, 0 }, new[] { 1.0, 0, 0 }, YAxis, Up));
            SweptAreaSolid sweep;
            switch (kind)
            {
                case "tapered": sweep = new ExtrudedAreaSolidTapered(rectangle, new DerivedProfile(rectangle, Affine.Scaling(0.5)), Affine.Identity, Up, 2, capped: false); break;
                case "partial turn": sweep = new RevolvedAreaSolid(rectangle, Affine.Identity, new[] { 0.0, 0, 0 }, YAxis, 1, capped: false); break;
                case "holes": sweep = new ExtrudedAreaSolid(hollow, Affine.Identity, Up, 2, capped: false); break;
                default: sweep = Tube(); break;
            }
            var element = new Element("E");
            element.Body.Add(sweep);
            var path = TestFiles.NewPath();
            var warnings = IfcBackend.Writer.Write(TestModel.WithElements(element), path, kind == "ifc2x3" ? IfcSchema.Ifc2x3 : IfcSchema.Ifc4x3);
            Assert.Contains(warnings, w => w.Contains("Uncapped"));
            var open = Assert.IsType<MeshGeometry>(Assert.Single(GeometryReadTests.ReadElement(path).Body));
            Assert.False(open.IsClosed);
            Assert.Equal(Area(sweep), Area(open), 6);
        }

        [Fact]
        public void SavedUncappedSweeps_ReadBackUncapped()
        {
            var text = IfcBackend.SolidText.Write(Tube(), out var changes);
            Assert.Empty(changes);
            Assert.StartsWith("IfcHopperSolid 2\nIFC4X3_ADD2 #", text, StringComparison.Ordinal);
            var back = Assert.IsType<ExtrudedAreaSolid>(IfcBackend.SolidText.Read(text));
            Assert.False(back.Capped);
            Assert.Equal(Area(Tube()), Area(back), 9);

            var rectangle = new RectangleProfile(2, 1);
            var tapered = new ExtrudedAreaSolidTapered(rectangle, new DerivedProfile(rectangle, Affine.Scaling(0.5)), Affine.Identity, Up, 2, capped: false);
            text = IfcBackend.SolidText.Write(tapered, out changes);
            Assert.StartsWith("IfcHopperUncappedSolid 1\n", text, StringComparison.Ordinal);
            var taper = Assert.IsType<ExtrudedAreaSolidTapered>(IfcBackend.SolidText.Read(text));
            Assert.False(taper.Capped);
            Assert.Equal(Area(tapered), Area(taper), 9);

            // Capped solids keep format 1, which earlier builds read.
            Assert.StartsWith("IfcHopperSolid 1\n", IfcBackend.SolidText.Write(Tube(capped: true), out _), StringComparison.Ordinal);

            var partial = new RevolvedAreaSolid(Arc(), Affine.Identity, new[] { 0.0, 0, 0 }, YAxis, 1, capped: false);
            Assert.Null(IfcBackend.SolidText.Write(partial, out changes));
            Assert.Contains(changes, c => c.Contains("cannot be saved"));
        }
    }
}
