using System;
using System.Collections.Generic;
using System.Linq;
using IfcHopper.Core.Geometry;
using IfcHopper.Core.IO;
using IfcHopper.Core.Model;
using Xbim.Ifc4.Interfaces;
using Xbim.IO.Memory;
using Xunit;

namespace IfcHopper.Tests
{
    /// <summary>Sweeps along a directrix (fixed reference, surface curve) and swept disks (1.2 step 6): faceting, rules, writing, reading, saving and in place.</summary>
    public class SweepTests
    {
        private static readonly double[] X = { 1.0, 0, 0 };
        private static readonly double[] Y = { 0, 1.0, 0 };
        private static readonly double[] Z = { 0, 0, 1.0 };

        /// <summary>The volume measured from a vertex of the mesh, so coordinates far from the origin do not cancel out.</summary>
        private static double Volume(BodyItem item)
        {
            var mesh = item.ToMesh();
            Assert.True(mesh.IsClosed);
            var o = mesh.Vertices[0];
            return new MeshGeometry(mesh.Vertices.Select(v => new[] { v[0] - o[0], v[1] - o[1], v[2] - o[2] }).ToList(), mesh.Faces, true).SignedVolume();
        }

        private static CompositeCurve Polyline(params double[][] points) => new CompositeCurve(new[] { new PolylineSegment(points) });

        /// <summary>A quarter circle of <paramref name="radius"/> about the origin in the XY plane, counterclockwise from +X.</summary>
        private static CompositeCurve QuarterCircle(double radius) =>
            new CompositeCurve(new[] { new ArcSegment(Affine.Identity, radius, radius, 0, Math.PI / 2) });

        private static RectangleProfile Rectangle(double x, double y) => new RectangleProfile(x, y, Affine.Identity);

        /// <summary>The area of the 24-gon a disk of <paramref name="radius"/> is faceted with.</summary>
        private static double Polygon(double radius) => 0.5 * ProfileOutlines.CircleSegments * radius * radius * Math.Sin(2 * Math.PI / ProfileOutlines.CircleSegments);

        [Fact]
        public void FixedReference_PutsTheProfileXAxisTowardsTheReference_AndMitresCorners()
        {
            // Along X with the reference up: the profile's X (0.4) stands vertical, its Y (0.2) lies across.
            var straight = new FixedReferenceSweptAreaSolid(Rectangle(0.4, 0.2), Affine.Identity, Polyline(new[] { 0.0, 0, 0 }, new[] { 3.0, 0, 0 }), Z);
            var vertices = straight.ToMesh().Vertices;
            Assert.Equal(0.4, vertices.Max(v => v[2]) - vertices.Min(v => v[2]), 9);
            Assert.Equal(0.2, vertices.Max(v => v[1]) - vertices.Min(v => v[1]), 9);
            Assert.Equal(0.4 * 0.2 * 3, Volume(straight), 9);
            Assert.Equal(new[] { 0.0, 0, 1 }, straight.StartXAxis.Select(c => Math.Round(c, 12)));

            // An L with legs of 3 and 2 from the corner: a mitred prism of the profile centred on the path has the volume of its centre line.
            var bent = new FixedReferenceSweptAreaSolid(Rectangle(0.4, 0.2), Affine.Identity, Polyline(new[] { 0.0, 0, 0 }, new[] { 3.0, 0, 0 }, new[] { 3.0, 2, 0 }), Z);
            Assert.Equal(0.4 * 0.2 * 5, Volume(bent), 9);
        }

        [Fact]
        public void Sweeps_AlongArcs_AreWithinTwoPercentOfPappus()
        {
            // A rectangle swept round a quarter circle of radius 3 in the XY plane, kept upright: Pappus gives area × π/2 × 3.
            var sweep = new FixedReferenceSweptAreaSolid(Rectangle(0.5, 0.3), Affine.Identity, QuarterCircle(3), Z);
            Assert.InRange(Volume(sweep) / (0.5 * 0.3 * Math.PI / 2 * 3), 0.98, 1.0);

            // On a plane across the reference the surface curve sweep is the same solid; on a vertical cylinder the profile's X is radial.
            var onPlane = new SurfaceCurveSweptAreaSolid(Rectangle(0.5, 0.3), Affine.Identity, QuarterCircle(3), new ElementarySurface(ElementarySurfaceKind.Plane, Affine.Identity));
            Assert.Equal(Volume(sweep), Volume(onPlane), 9);
            var onCylinder = new SurfaceCurveSweptAreaSolid(Rectangle(0.5, 0.3), Affine.Identity, QuarterCircle(3), new ElementarySurface(ElementarySurfaceKind.Cylinder, Affine.Identity, 3));
            var radii = onCylinder.ToMesh().Vertices.Select(v => Math.Sqrt(v[0] * v[0] + v[1] * v[1])).ToList();
            Assert.Equal(3.25, radii.Max(), 9);
            Assert.Equal(2.75, radii.Min(), 1);
        }

        [Fact]
        public void Sweeps_RefuseWhatIfcCannotOrient()
        {
            var line = Polyline(new[] { 0.0, 0, 0 }, new[] { 3.0, 0, 0 });
            Assert.Throws<ArgumentException>(() => new FixedReferenceSweptAreaSolid(Rectangle(1, 1), Affine.Identity, line, X));
            Assert.Throws<ArgumentException>(() => new FixedReferenceSweptAreaSolid(Rectangle(1, 1), Affine.Identity, Polyline(new[] { 0.0, 0, 0 }, new[] { 3.0, 0, 0 }, new[] { 0.0, 0.01, 0 }), Z));
            Assert.Throws<ArgumentException>(() => new FixedReferenceSweptAreaSolid(Rectangle(1, 1), Affine.Identity, Polyline(new[] { 1.0, 0, 0 }, new[] { 1.0, 0, 0 }), Z));
            var lifted = new ElementarySurface(ElementarySurfaceKind.Plane, new Affine(new[] { 0, 0, 0.01 }, X, Y, Z));
            Assert.Throws<ArgumentException>(() => new SurfaceCurveSweptAreaSolid(Rectangle(1, 1), Affine.Identity, line, lifted));
            // Capped sweeps take areas; open curves need Cap off.
            var curve = new OpenProfile(Polyline(new[] { 0.0, 0, 0 }, new[] { 1.0, 0, 0 }));
            Assert.Throws<ArgumentException>(() => new FixedReferenceSweptAreaSolid(curve, Affine.Identity, line, Z));
            Assert.False(new FixedReferenceSweptAreaSolid(curve, Affine.Identity, line, Z, capped: false).ToMesh().IsClosed);
        }

        [Fact]
        public void SweptDisks_HaveTheVolumeOfTheirFacetedDisk()
        {
            var line = Polyline(new[] { 0.0, 0, 0 }, new[] { 0.0, 0, 4 });
            Assert.Equal(Polygon(0.1) * 4, Volume(new SweptDiskSolid(line, 0.1)), 9);
            Assert.Equal((Polygon(0.1) - Polygon(0.08)) * 4, Volume(new SweptDiskSolid(line, 0.1, 0.08)), 9);

            // An L with sharp corners is mitred; rounded by fillets of 0.5 its path is 2 × (2 − 0.5) + a quarter circle of 0.5.
            var corner = new[] { new[] { 0.0, 0, 0 }, new[] { 2.0, 0, 0 }, new[] { 2.0, 2, 0 } };
            Assert.Equal(Polygon(0.1) * 4, Volume(new SweptDiskSolidPolygonal(corner, 0.1)), 9);
            var rounded = new SweptDiskSolidPolygonal(corner, 0.1, filletRadius: 0.5);
            Assert.Equal(3, rounded.Path.Segments.Count);
            Assert.InRange(Volume(rounded) / (Polygon(0.1) * (3 + Math.PI / 4)), 0.995, 1.005);

            // A closed ring has no ends.
            var ring = new SweptDiskSolid(new CompositeCurve(new[] { new ArcSegment(Affine.Identity, 2, 2, 0, 2 * Math.PI) }), 0.1);
            Assert.InRange(Volume(ring) / (Polygon(0.1) * 2 * Math.PI * 2), 0.98, 1.0);

            Assert.Throws<ArgumentException>(() => new SweptDiskSolid(line, 0.1, 0.1));
            Assert.Throws<ArgumentException>(() => new SweptDiskSolidPolygonal(corner, 0.1, filletRadius: 0.05));
            Assert.Throws<ArgumentException>(() => new SweptDiskSolidPolygonal(corner, 0.1, filletRadius: 2.5));
        }

        [Fact]
        public void Transforms_KeepSweepsUnderSimilarities()
        {
            var sweep = new FixedReferenceSweptAreaSolid(Rectangle(0.5, 0.3), Affine.Identity, QuarterCircle(3), Z);
            var turned = new Affine(new[] { 10.0, 0, 0 }, Y, new[] { -1.0, 0, 0 }, Z);
            var moved = Assert.IsType<FixedReferenceSweptAreaSolid>(sweep.Transform(turned));
            Assert.Equal(Volume(sweep), Volume(moved), 9);
            var scaled = Assert.IsType<FixedReferenceSweptAreaSolid>(sweep.Transform(new Affine(new[] { 0.0, 0, 0 }, new[] { 2.0, 0, 0 }, new[] { 0, 2.0, 0 }, new[] { 0, 0, 2.0 })));
            Assert.Equal(Volume(sweep) * 8, Volume(scaled), 9);

            var disk = new SweptDiskSolidPolygonal(new[] { new[] { 0.0, 0, 0 }, new[] { 2.0, 0, 0 }, new[] { 2.0, 2, 0 } }, 0.1, filletRadius: 0.5);
            var movedDisk = Assert.IsType<SweptDiskSolidPolygonal>(disk.Transform(turned));
            Assert.Equal(new[] { 10.0, 2, 0 }, movedDisk.Points[1].Select(c => Math.Round(c, 9)));
            Assert.Equal(Volume(disk), Volume(movedDisk), 9);
            Assert.IsType<MeshGeometry>(disk.Transform(new Affine(new[] { 0.0, 0, 0 }, new[] { 2.0, 0, 0 }, Y, Z)));
        }

        /// <summary>One of each kind, placed away from the origin, with arcs, B-splines and a fillet.</summary>
        private static BodyItem Make(string kind)
        {
            var place = new Affine(new[] { 1.0, 2, 0.5 }, Y, new[] { -1.0, 0, 0 }, Z);
            var rounded = new RoundedRectangleProfile(0.4, 0.3, 0.05, Affine.Identity, "R");
            // A line, a quarter circle and a B-spline rising out of the XY plane.
            var mixed = new CompositeCurve(new CurveSegment[]
            {
                new PolylineSegment(new[] { new[] { -2.0, 0, 0 }, new[] { 0.0, 0, 0 } }),
                new ArcSegment(new Affine(new[] { 0.0, 3, 0 }, new[] { 0, -1.0, 0 }, X, Z), 3, 3, 0, Math.PI / 2),
                new NurbsSegment(2, new[] { new[] { 3.0, 3, 0 }, new[] { 3.0, 5, 0 }, new[] { 3.0, 6, 1 } }, new[] { 0.0, 0, 0, 1, 1, 1 }),
            });
            var plane = new ElementarySurface(ElementarySurfaceKind.Plane, Affine.Identity);
            switch (kind)
            {
                case "fixed reference": return new FixedReferenceSweptAreaSolid(rounded, place, mixed, Z, new Colour(1, 0, 0));
                case "fixed reference planar": return new FixedReferenceSweptAreaSolid(rounded, place, QuarterCircle(3), Z);
                case "surface curve": return new SurfaceCurveSweptAreaSolid(rounded, place, QuarterCircle(3), plane);
                case "surface curve cylinder":
                    return new SurfaceCurveSweptAreaSolid(rounded, place, QuarterCircle(3), new ElementarySurface(ElementarySurfaceKind.Cylinder, Affine.Identity, 3));
                case "swept disk": return new SweptDiskSolid(mixed.Transform(place), 0.1, 0.05, new Colour(0, 0, 1));
                default:
                    return new SweptDiskSolidPolygonal(new[] { new[] { 0.0, 0, 0 }, new[] { 2.0, 0, 0 }, new[] { 2.0, 2, 1 }, new[] { 0.0, 3, 1 } }.Select(place.Apply), 0.1, filletRadius: 0.4);
            }
        }

        public static IEnumerable<object[]> Kinds() =>
            new[] { "fixed reference", "fixed reference planar", "surface curve", "surface curve cylinder", "swept disk", "polygonal swept disk" }
                .SelectMany(k => new[] { IfcSchema.Ifc4x3, IfcSchema.Ifc4, IfcSchema.Ifc2x3 }.Select(s => new object[] { k, s }));

        [Theory]
        [MemberData(nameof(Kinds))]
        public void Sweeps_AreWrittenAndReadBack_InMillimetres(string kind, IfcSchema schema)
        {
            var item = Make(kind);
            var element = new Element("E") { Placement = Placement.Translation(10, 20, 0) };
            element.Body.Add(item);
            var model = TestModel.WithElements(element);
            model.Project.Units = new Units { Length = Units.Find(UnitKind.Length, "mm"), Angle = Units.Find(UnitKind.Angle, "deg") };
            var path = TestFiles.NewPath();
            var warnings = IfcBackend.Writer.Write(model, path, schema);
            var read = Assert.Single(GeometryReadTests.ReadElement(path).Body);

            // IFC2X3 has no fixed reference sweeps, no cylinders, no polygonal swept disks and no B-spline curves.
            Type expected;
            if (schema != IfcSchema.Ifc2x3) expected = item.GetType();
            else if (kind == "fixed reference" || kind == "surface curve cylinder") expected = typeof(MeshGeometry);
            else if (kind == "fixed reference planar") expected = typeof(SurfaceCurveSweptAreaSolid);
            else expected = kind == "swept disk" || kind == "polygonal swept disk" ? typeof(SweptDiskSolid) : item.GetType();
            Assert.IsType(expected, read);
            if (schema == IfcSchema.Ifc2x3 && expected != item.GetType() || schema == IfcSchema.Ifc2x3 && kind == "swept disk")
                Assert.Contains(warnings, w => w.Contains("IFC2X3"));
            else Assert.Empty(warnings);
            Assert.Equal(item.Colour, read.Colour);
            // The B-spline is faceted into a polyline in IFC2X3, so that disk is only close.
            Assert.Equal(Volume(item), Volume(read), schema == IfcSchema.Ifc2x3 && kind == "swept disk" ? 2 : 6);

            using (var ifc = MemoryModel.OpenRead(path))
            {
                var representation = ifc.Instances.OfType<IIfcShapeRepresentation>().Single(r => r.RepresentationIdentifier == "Body");
                var type = expected == typeof(MeshGeometry) ? (schema == IfcSchema.Ifc2x3 ? "Brep" : "Tessellation") : "AdvancedSweptSolid";
                Assert.Equal(type, representation.RepresentationType.ToString());
            }
        }

        [Fact]
        public void Ifc2x3_GivesParametersSpanningTheWholeDirectrix()
        {
            var element = new Element("E");
            element.Body.Add(Make("surface curve"));
            element.Body.Add(Make("polygonal swept disk"));
            var degrees = new Units { Length = Units.Find(UnitKind.Length, "mm"), Angle = Units.Find(UnitKind.Angle, "deg") };
            var path = GeometryTests.Write(element, degrees, IfcSchema.Ifc2x3);
            using (var ifc = MemoryModel.OpenRead(path))
            {
                var sweep = ifc.Instances.OfType<IIfcSurfaceCurveSweptAreaSolid>().Single();
                Assert.Equal(0, (double)sweep.StartParam.Value.Value, 9);
                // A quarter circle in degrees.
                Assert.Equal(90, (double)sweep.EndParam.Value.Value, 6);
                var disk = ifc.Instances.OfType<IIfcSweptDiskSolid>().Single();
                // Three lines of the polyline and two fillets of the corners, with the angles of their turns.
                Assert.IsAssignableFrom<IIfcCompositeCurve>(disk.Directrix);
                Assert.True((double)disk.EndParam.Value.Value > 3);
            }
            Assert.Equal(2, GeometryReadTests.ReadElement(path).Body.Count);
        }

        [Fact]
        public void ASingleBSplineDirectrix_IsWrittenBare()
        {
            // IfcOpenShell 0.9.0 cannot sweep along a composite curve whose one segment is a B-spline, but can along the bare curve.
            var spline = new CompositeCurve(new[] { new NurbsSegment(2, new[] { new[] { 0.0, 0, 0 }, new[] { 0.0, 2, 0 }, new[] { 1.0, 3, 1 } }, new[] { 0.0, 0, 0, 1, 1, 1 }) });
            var disk = new SweptDiskSolid(spline, 0.1);
            var element = new Element("E");
            element.Body.Add(disk);
            var path = GeometryTests.Write(element, new Units(), IfcSchema.Ifc4x3);
            using (var ifc = MemoryModel.OpenRead(path))
                Assert.IsAssignableFrom<IIfcBSplineCurveWithKnots>(ifc.Instances.OfType<IIfcSweptDiskSolid>().Single().Directrix);
            var read = Assert.IsType<SweptDiskSolid>(Assert.Single(GeometryReadTests.ReadElement(path).Body));
            Assert.Equal(Volume(disk), Volume(read), 9);
        }

        [Theory]
        [InlineData("fixed reference")]
        [InlineData("surface curve cylinder")]
        [InlineData("swept disk")]
        [InlineData("polygonal swept disk")]
        public void SavedText_ReadsBackTheSweep(string kind)
        {
            var item = Make(kind);
            Assert.True(IfcBackend.SolidText.CanWrite(item));
            var text = IfcBackend.SolidText.Write(item, out var changes);
            Assert.Empty(changes);
            var back = IfcBackend.SolidText.Read(text);
            Assert.IsType(item.GetType(), back);
            Assert.Equal(item.Colour, back.Colour);
            Assert.Equal(Volume(item), Volume(back), 9);
        }

        [Fact]
        public void AnUncappedSweep_IsWrittenAsAnOpenMesh_WithAWarning()
        {
            // IFC has no surface swept along a directrix with a fixed reference.
            var element = new Element("E");
            element.Body.Add(((SweptAreaSolid)Make("fixed reference planar")).WithCapped(false));
            var model = TestModel.WithElements(element);
            var path = TestFiles.NewPath();
            var warnings = IfcBackend.Writer.Write(model, path);
            Assert.Contains(warnings, w => w.Contains("faceted") || w.Contains("mesh"));
            var read = Assert.IsType<MeshGeometry>(Assert.Single(GeometryReadTests.ReadElement(path).Body));
            Assert.False(read.IsClosed);
        }

        [Fact]
        public void SavedText_KeepsAnUncappedSweepUncapped()
        {
            var item = ((SweptAreaSolid)Make("fixed reference planar")).WithCapped(false);
            Assert.True(IfcBackend.SolidText.CanWrite(item));
            var back = Assert.IsType<FixedReferenceSweptAreaSolid>(IfcBackend.SolidText.Read(IfcBackend.SolidText.Write(item, out _)));
            Assert.False(back.Capped);
            Assert.False(back.ToMesh().IsClosed);
        }

        [Fact]
        public void InPlace_AnUnchangedSweepKeepsItsEntity()
        {
            var element = new Element("E");
            element.Body.Add(Make("fixed reference"));
            element.Body.Add(Make("swept disk"));
            element.Body.Add(GeometryTests.Cube(30));
            var source = GeometryTests.Write(element);
            int sweepLabel, diskLabel;
            using (var ifc = MemoryModel.OpenRead(source))
            {
                sweepLabel = ifc.Instances.OfType<IIfcFixedReferenceSweptAreaSolid>().Single().EntityLabel;
                diskLabel = ifc.Instances.OfType<IIfcSweptDiskSolid>().Single().EntityLabel;
            }

            var model = IfcBackend.Reader.Read(source);
            var read = TestModel.FirstStorey(model).Elements[0];
            read.Body[2] = read.Body[2].WithColour(new Colour(0, 1, 0));
            var edited = TestFiles.NewPath();
            Assert.Empty(IfcBackend.Writer.Write(model, edited));
            using (var ifc = MemoryModel.OpenRead(edited))
            {
                Assert.Equal(sweepLabel, ifc.Instances.OfType<IIfcFixedReferenceSweptAreaSolid>().Single().EntityLabel);
                Assert.Equal(diskLabel, ifc.Instances.OfType<IIfcSweptDiskSolid>().Single().EntityLabel);
            }

            // Moving the disk relative to the element writes it again, moved.
            model = IfcBackend.Reader.Read(edited);
            read = TestModel.FirstStorey(model).Elements[0];
            read.Body[1] = read.Body[1].Transform(new Affine(new[] { 0.0, 0, 1 }, X, Y, Z));
            var moved = TestFiles.NewPath();
            Assert.Empty(IfcBackend.Writer.Write(model, moved));
            var back = Assert.IsType<SweptDiskSolid>(GeometryReadTests.ReadElement(moved).Body[1]);
            Assert.Equal(Make("swept disk").ToMesh().Vertices.Min(v => v[2]) + 1, back.ToMesh().Vertices.Min(v => v[2]), 9);
        }

        /// <summary>A copy of the file with <paramref name="change"/> applied in one transaction.</summary>
        private static string Edited(string path, Action<MemoryModel> change)
        {
            var edited = TestFiles.NewPath();
            using (var ifc = MemoryModel.OpenRead(path))
            {
                using (var transaction = ifc.BeginTransaction("Trim"))
                {
                    change(ifc);
                    transaction.Commit();
                }
                using (var stream = System.IO.File.Create(edited)) ifc.SaveAsStep21(stream);
            }
            return edited;
        }

        [Fact]
        public void Reading_ParametersOfAnIndexedPolyCurve_AreRefused()
        {
            // IFC4 writes this directrix as an IfcIndexedPolyCurve, whose parameterisation IFC does not define.
            var element = new Element("E");
            element.Body.Add(Make("surface curve"));
            var trimmed = Edited(GeometryTests.Write(element, new Units(), IfcSchema.Ifc4), ifc =>
                ifc.Instances.OfType<IIfcSurfaceCurveSweptAreaSolid>().Single().EndParam = new Xbim.Ifc4.MeasureResource.IfcParameterValue(0.5));
            var read = GeometryReadTests.ReadElement(trimmed);
            Assert.Empty(read.Body);
            Assert.Equal(new[] { "IfcSurfaceCurveSweptAreaSolid (StartParam and EndParam as parameters of an IfcIndexedPolyCurve, which IFC does not parameterise)" }, read.SkippedGeometry);
        }

        [Fact]
        public void Reading_Ifc4x3LengthsAlongAnIndexedPolyCurve_CutIt()
        {
            // A quarter circle of radius 3, from a quarter to three quarters of its length: half the volume.
            var item = (SurfaceCurveSweptAreaSolid)Make("surface curve");
            var element = new Element("E");
            element.Body.Add(item);
            var path = GeometryTests.Write(element, new Units(), IfcSchema.Ifc4x3);
            var quarter = 3 * Math.PI / 2 / 4;
            var trimmed = Edited(path, ifc =>
            {
                var sweep = ifc.Instances.OfType<Xbim.Ifc4x3.GeometricModelResource.IfcSurfaceCurveSweptAreaSolid>().Single();
                Assert.IsAssignableFrom<IIfcIndexedPolyCurve>(sweep.Directrix);
                sweep.StartParam = new Xbim.Ifc4x3.MeasureResource.IfcLengthMeasure(quarter);
                sweep.EndParam = new Xbim.Ifc4x3.MeasureResource.IfcLengthMeasure(3 * quarter);
            });
            var read = GeometryReadTests.ReadElement(trimmed);
            Assert.Empty(read.SkippedGeometry);
            Assert.Equal(Volume(item) / 2, Volume(Assert.Single(read.Body)), 3);
        }

        [Theory]
        [InlineData(IfcSchema.Ifc2x3)]
        public void Reading_ParametersThatTrimTheDirectrix_SweepThePartBetweenThem(IfcSchema schema)
        {
            // A quarter circle in degrees from 22.5 to 67.5: half the turn, so half the volume (Pappus), and the same profile and surface.
            var item = (SurfaceCurveSweptAreaSolid)Make("surface curve");
            var element = new Element("E");
            element.Body.Add(item);
            var degrees = new Units { Length = Units.Find(UnitKind.Length, "mm"), Angle = Units.Find(UnitKind.Angle, "deg") };
            var trimmed = Edited(GeometryTests.Write(element, degrees, schema), ifc =>
            {
                var sweep = ifc.Instances.OfType<IIfcSurfaceCurveSweptAreaSolid>().Single();
                sweep.StartParam = new Xbim.Ifc4.MeasureResource.IfcParameterValue(22.5);
                sweep.EndParam = new Xbim.Ifc4.MeasureResource.IfcParameterValue(67.5);
            });
            var read = GeometryReadTests.ReadElement(trimmed);
            Assert.Empty(read.SkippedGeometry);
            var sweepRead = Assert.IsType<SurfaceCurveSweptAreaSolid>(Assert.Single(read.Body));
            Assert.Equal(Volume(item) / 2, Volume(sweepRead), 3);
            var arc = Assert.IsType<ArcSegment>(Assert.Single(sweepRead.Directrix.Segments));
            Assert.Equal(Math.PI / 4, Math.Abs(arc.Sweep), 9);
        }

        [Fact]
        public void Reading_APolygonalDiskTrimmedInsideEdges_StartsAndEndsThere()
        {
            // Three edges; parameters 0.5 and 2.5 cut the first and last edges in the middle.
            var item = (SweptDiskSolidPolygonal)Make("polygonal swept disk");
            var element = new Element("E");
            element.Body.Add(item);
            var trimmed = Edited(GeometryTests.Write(element, new Units(), IfcSchema.Ifc4x3), ifc =>
            {
                var disk = ifc.Instances.OfType<IIfcSweptDiskSolid>().Single();
                disk.StartParam = new Xbim.Ifc4.MeasureResource.IfcParameterValue(0.5);
                disk.EndParam = new Xbim.Ifc4.MeasureResource.IfcParameterValue(2.5);
            });
            var read = Assert.IsType<SweptDiskSolidPolygonal>(Assert.Single(GeometryReadTests.ReadElement(trimmed).Body));
            var source = item.Points;
            double[] Mid(double[] a, double[] b) => new[] { (a[0] + b[0]) / 2, (a[1] + b[1]) / 2, (a[2] + b[2]) / 2 };
            var expected = new[] { Mid(source[0], source[1]), source[1], source[2], Mid(source[2], source[3]) };
            Assert.Equal(expected.Length, read.Points.Count);
            for (int i = 0; i < expected.Length; i++)
                for (int k = 0; k < 3; k++) Assert.Equal(expected[i][k], read.Points[i][k], 9);
        }

        [Fact]
        public void Reading_Ifc4x3LengthsAlongTheDirectrix_CutItThere()
        {
            // The mixed directrix: a 2 m line, a quarter circle of radius 3 and a B-spline. From 1 m to half way round the arc.
            var element = new Element("E");
            element.Body.Add(Make("fixed reference"));
            var path = GeometryTests.Write(element, new Units(), IfcSchema.Ifc4x3);
            FixedReferenceSweptAreaSolid Read(double start, double end, out IReadOnlyList<string> skipped)
            {
                var trimmed = Edited(path, ifc =>
                {
                    var sweep = ifc.Instances.OfType<Xbim.Ifc4x3.GeometricModelResource.IfcFixedReferenceSweptAreaSolid>().Single();
                    sweep.StartParam = new Xbim.Ifc4x3.MeasureResource.IfcLengthMeasure(start);
                    sweep.EndParam = new Xbim.Ifc4x3.MeasureResource.IfcLengthMeasure(end);
                });
                var read = GeometryReadTests.ReadElement(trimmed);
                skipped = read.SkippedGeometry;
                return read.Body.OfType<FixedReferenceSweptAreaSolid>().SingleOrDefault();
            }

            var cut = Read(1, 2 + 3 * Math.PI / 4, out var none);
            Assert.Empty(none);
            Assert.Equal(2, cut.Directrix.Segments.Count);
            var start = cut.Directrix.Segments[0].StartPoint;
            var end = cut.Directrix.Segments[1].EndPoint;
            Assert.Equal(new[] { -1.0, 0, 0 }, start.Select(v => Math.Round(v, 9)));
            var half = 3 * Math.Sqrt(0.5);
            Assert.Equal(new[] { Math.Round(half, 9), Math.Round(3 - half, 9), 0 }, end.Select(v => Math.Round(v, 9)));

            // A length inside the B-spline, or a start after the end, is not read and says why.
            Assert.Null(Read(1, 2 + 3 * Math.PI / 2 + 0.5, out var inside));
            Assert.Equal(new[] { "IfcFixedReferenceSweptAreaSolid (StartParam or EndParam as a length inside an ellipse or a B-spline)" }, inside);
            Assert.Null(Read(3, 1, out var reversed));
            Assert.Single(reversed);
        }
    }
}
