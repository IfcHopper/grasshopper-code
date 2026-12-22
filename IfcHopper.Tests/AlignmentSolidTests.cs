using System;
using System.Collections.Generic;
using System.Linq;
using IfcHopper.Core.Geometry;
using IfcHopper.Core.IO;
using IfcHopper.Core.Model;
using Xbim.Ifc4.Interfaces;
using Xbim.Ifc4x3.GeometricModelResource;
using Xbim.Ifc4x3.GeometryResource;
using Xbim.IO.Memory;
using Xunit;

namespace IfcHopper.Tests
{
    /// <summary>
    /// Solids along an alignment (1.2 step 7): IfcSectionedSolidHorizontal and IfcDirectrixDerivedReferenceSweptAreaSolid in Core, faceting,
    /// writing, reading, in place and moved models.
    /// </summary>
    public class AlignmentSolidTests
    {
        /// <summary>A straight, level alignment along +X from the origin, 100 m long.</summary>
        private static Alignment Straight() => new Alignment("Straight", HorizontalLayout.Create(0, 0, 0, new[] { ("LINE", 100.0, 0.0, 0.0) }),
            VerticalLayout.Create(0, 10, new[] { ("CONSTANTGRADIENT", 100.0, 0.0, 0.0) })) { GlobalId = GlobalIds.FromSeed("straight") };

        /// <summary>A line and a left-turning arc of radius 200 m, rising at 2 %, with 0.15 m of cant on the arc (the right rail higher).</summary>
        private static Alignment Curved() => new Alignment("Curved",
            HorizontalLayout.Create(0, 0, 0, new[] { ("LINE", 100.0, 0.0, 0.0), ("CIRCULARARC", 100, 200, 200) }),
            VerticalLayout.Create(0, 10, new[] { ("CONSTANTGRADIENT", 200.0, 0.02, 0.02) }),
            CantLayout.Create(0, 1.5, new[] { ("CONSTANTCANT", 80.0, 0.0, 0.0, 0.0, 0.0), ("LINEARTRANSITION", 20, 0, 0, 0, 0.15), ("CONSTANTCANT", 100, 0, 0, 0.15, 0.15) }))
        { GlobalId = GlobalIds.FromSeed("curved") };

        private static RectangleProfile Rectangle(double x, double y, double offsetX = 0) =>
            new RectangleProfile(x, y, new Affine(new[] { offsetX, 0, 0 }, new[] { 1.0, 0, 0 }, new[] { 0, 1.0, 0 }, new[] { 0, 0, 1.0 }));

        private static double Volume(BodyItem item) => item.ToMesh().SignedVolume();

        private static (double[] Min, double[] Max) Bounds(BodyItem item)
        {
            var v = item.ToMesh().Vertices;
            return (Enumerable.Range(0, 3).Select(i => v.Min(p => p[i])).ToArray(), Enumerable.Range(0, 3).Select(i => v.Max(p => p[i])).ToArray());
        }

        private static IfcHopperModel ModelWith(Alignment alignment, params BodyItem[] items)
        {
            var element = new Element("E");
            foreach (var item in items) element.Body.Add(item);
            var model = TestModel.WithElements(element);
            model.Project.Alignments.Add(alignment);
            return model;
        }

        [Fact]
        public void Sections_LieAcrossTheLine_XToTheLeft_YUp()
        {
            // A 2 x 0.5 m rectangle whose profile origin is 1 m to its right: the solid lies from 0 to 2 m left of the line.
            var solid = new SectionedSolidHorizontal(Straight(), new[] { new AlignmentCrossSection(Rectangle(2, 0.5, 1), 10), new AlignmentCrossSection(Rectangle(2, 0.5, 1), 60) });
            Assert.Equal(50 * 2 * 0.5, Volume(solid), 9);
            var (min, max) = Bounds(solid);
            Assert.Equal(new[] { 10, 0, 9.75 }, min.Select(c => Math.Round(c, 9)));
            Assert.Equal(new[] { 60, 2, 10.25 }, max.Select(c => Math.Round(c, 9)));
        }

        /// <summary>A level start, then a line rising at 10 % (gradient 0.1 throughout).</summary>
        private static Alignment Steep() => new Alignment("Steep", HorizontalLayout.Create(0, 0, 0, new[] { ("LINE", 100.0, 0.0, 0.0) }),
            VerticalLayout.Create(0, 10, new[] { ("CONSTANTGRADIENT", 100.0, 0.1, 0.1) })) { GlobalId = GlobalIds.FromSeed("steep") };

        [Fact]
        public void Sections_LieAcrossTheLineIn3D_OrInVerticalPlanes()
        {
            // A 2 x 4 m rectangle centred on the line from 20 to 80 m along a 10 % gradient.
            var sections = new[] { new AlignmentCrossSection(Rectangle(2, 4), 20), new AlignmentCrossSection(Rectangle(2, 4), 80) };
            var perpendicular = new SectionedSolidHorizontal(Steep(), sections);
            var vertical = new SectionedSolidHorizontal(Steep(), sections, verticalSections: true);
            Assert.False(perpendicular.VerticalSections);
            Assert.True(vertical.VerticalSections);

            // Across the line: a prism of the full section along the sloping length; its start section leans back by the gradient's angle.
            var pitch = Math.Atan(0.1);
            Assert.Equal(8 * 60 * Math.Sqrt(1.01), Volume(perpendicular), 9);
            var (min, max) = Bounds(perpendicular);
            Assert.Equal(20 - 2 * Math.Sin(pitch), min[0], 9);
            Assert.Equal(12 - 2 * Math.Cos(pitch), min[2], 9);
            // In vertical planes: the section measured vertically, sheared along the slope.
            Assert.Equal(8 * 60, Volume(vertical), 9);
            (min, max) = Bounds(vertical);
            Assert.Equal(20, min[0], 9);
            Assert.Equal(80, max[0], 9);
            Assert.Equal(10, min[2], 9);

            // A sweep lies across the line, as a perpendicular sectioned solid with its profile at both ends.
            var sweep = new AlignmentSweptAreaSolid(Rectangle(2, 4), Steep(), 20, 80);
            Assert.Equal(Volume(perpendicular), Volume(sweep), 9);

            // Placements of the sections pitch the same way; linear placements stay level.
            var path = Steep().Path;
            var placement = path.PlacementAt(50, perpendicular: true);
            Assert.Equal(new[] { Math.Cos(pitch), 0, Math.Sin(pitch) }, placement.XAxis.Select(c => Math.Round(c, 12)), new Close(1e-12));
            Assert.Equal(new[] { 1.0, 0, 0 }, path.PlacementAt(50).XAxis.Select(c => Math.Round(c, 12)));
        }

        private sealed class Close : IEqualityComparer<double>
        {
            private readonly double _tolerance;
            public Close(double tolerance) => _tolerance = tolerance;
            public bool Equals(double a, double b) => Math.Abs(a - b) <= _tolerance;
            public int GetHashCode(double value) => 0;
        }

        [Theory]
        [InlineData(false, false)]
        [InlineData(true, false)]
        [InlineData(false, true)]
        [InlineData(true, true)]
        public void Ifc4x3_WritesAndReadsBack_PerpendicularAndVerticalSections(bool vertical, bool cant)
        {
            var alignment = Curved();
            var sectioned = new SectionedSolidHorizontal(alignment, new[]
            {
                new AlignmentCrossSection(Rectangle(2, 4), 20, 0.5, 1), new AlignmentCrossSection(Rectangle(3, 4), 120), new AlignmentCrossSection(Rectangle(2, 5), 190, -1),
            }, cant, verticalSections: vertical);
            var model = ModelWith(alignment, sectioned);
            model.Project.Units = new Units { Length = Units.Find(UnitKind.Length, "mm"), Angle = Units.Find(UnitKind.Angle, "deg") };
            var path = TestFiles.NewPath();
            Assert.Empty(IfcBackend.Writer.Write(model, path, IfcSchema.Ifc4x3));

            using (var ifc = MemoryModel.OpenRead(path))
            {
                var positions = ifc.Instances.OfType<IfcSectionedSolidHorizontal>().Single().CrossSectionPositions;
                // Vertical sections give their axes; sections across the line take IFC's defaults.
                Assert.All(positions, p => Assert.Equal(vertical, p.Axis != null && p.RefDirection != null));
                if (vertical) Assert.All(positions, p => Assert.Equal(0, p.RefDirection.DirectionRatios[2], 12));
            }

            var back = Assert.IsType<SectionedSolidHorizontal>(Assert.Single(GeometryReadTests.ReadElement(path).Body));
            Assert.Equal(vertical, back.VerticalSections);
            Assert.Equal(cant, back.FollowsCant);
            Assert.Equal(1, Volume(back) / Volume(sectioned), 6);
            var (min, max) = Bounds(back);
            var (writtenMin, writtenMax) = Bounds(sectioned);
            for (int i = 0; i < 3; i++)
            {
                Assert.Equal(writtenMin[i], min[i], 4);
                Assert.Equal(writtenMax[i], max[i], 4);
            }
        }

        [Fact]
        public void Sections_AreInterpolatedLinearly_AndOffset()
        {
            // Widening from 2 to 4 m: the mean width is 3 m. Offsets move the sections 1 m left and 2 m up.
            var solid = new SectionedSolidHorizontal(Straight(), new[] { new AlignmentCrossSection(Rectangle(2, 0.5), 0, 1, 2), new AlignmentCrossSection(Rectangle(4, 0.5), 100, 1, 2) });
            Assert.Equal(100 * 3 * 0.5, Volume(solid), 9);
            var (min, max) = Bounds(solid);
            Assert.Equal(-1, min[1], 9);
            Assert.Equal(3, max[1], 9);
            Assert.Equal(11.75, min[2], 9);
        }

        [Fact]
        public void TheSweep_IsTwoEqualSections_BetweenItsDistances()
        {
            var alignment = Straight();
            Assert.Equal(100 * 1.0, Volume(new AlignmentSweptAreaSolid(Rectangle(2, 0.5), alignment)), 9);
            var part = new AlignmentSweptAreaSolid(Rectangle(2, 0.5), alignment, 20, 70);
            Assert.Equal(50 * 1.0, Volume(part), 9);
            Assert.Equal(20, Bounds(part).Min[0], 9);
            Assert.Equal(70, Bounds(part).Max[0], 9);
            var sectioned = new SectionedSolidHorizontal(alignment, new[] { new AlignmentCrossSection(Rectangle(2, 0.5), 20), new AlignmentCrossSection(Rectangle(2, 0.5), 70) });
            Assert.Equal(Volume(sectioned), Volume(part), 12);
        }

        [Fact]
        public void FollowingCant_TiltsTheSections()
        {
            var alignment = Curved();
            var upright = new AlignmentSweptAreaSolid(Rectangle(2, 0.5), alignment, 150, 200);
            var tilted = new AlignmentSweptAreaSolid(Rectangle(2, 0.5), alignment, 150, 200, followCant: true);
            Assert.False(upright.FollowsCant);
            Assert.True(tilted.FollowsCant);
            // Tilted by 0.15 m over 1.5 m, the 2 m wide section spans about 0.2 m more in height; the rails' centre rises half the cant.
            var uprightHeight = Bounds(upright).Max[2] - Bounds(upright).Min[2];
            var tiltedHeight = Bounds(tilted).Max[2] - Bounds(tilted).Min[2];
            Assert.InRange(tiltedHeight - uprightHeight, 0.15, 0.25);
            // Volumes along an arc: Pappus for a section centred on the line, within the chords (0.005 m from the arc).
            Assert.InRange(Volume(upright) / 50, 1 - 1e-3, 1);
            Assert.False(new AlignmentSweptAreaSolid(Rectangle(2, 0.5), Straight(), followCant: true).FollowsCant);
        }

        [Fact]
        public void Refusals()
        {
            var alignment = Straight();
            var rectangle = Rectangle(2, 0.5);
            Assert.Throws<ArgumentException>(() => new SectionedSolidHorizontal(alignment, new[] { new AlignmentCrossSection(rectangle, 10) }));
            Assert.Throws<ArgumentException>(() => new SectionedSolidHorizontal(alignment, new[] { new AlignmentCrossSection(rectangle, 50), new AlignmentCrossSection(rectangle, 10) }));
            Assert.Throws<ArgumentException>(() => new SectionedSolidHorizontal(alignment, new[] { new AlignmentCrossSection(rectangle, 10), new AlignmentCrossSection(new CircleProfile(1), 50) }));
            Assert.Throws<ArgumentException>(() => new SectionedSolidHorizontal(alignment, new[] { new AlignmentCrossSection(rectangle, 10), new AlignmentCrossSection(rectangle, 150) }));
            Assert.Throws<ArgumentException>(() => new AlignmentSweptAreaSolid(rectangle, alignment, 60, 40));
            Assert.Throws<ArgumentException>(() => new AlignmentSweptAreaSolid(rectangle, new Alignment("Plan", HorizontalLayout.Create(0, 0, 0, new[] { ("LINE", 100.0, 0.0, 0.0) }))));
            Assert.Throws<ArgumentException>(() => new AlignmentCrossSection(rectangle, double.NaN));
        }

        [Fact]
        public void Transforms_OtherThanTheIdentity_GiveMeshes()
        {
            var solid = new AlignmentSweptAreaSolid(Rectangle(2, 0.5), Straight());
            Assert.Same(solid, solid.Transform(Affine.Identity));
            var moved = Assert.IsType<MeshGeometry>(solid.Transform(new Affine(new[] { 0.0, 0, 1 }, new[] { 1.0, 0, 0 }, new[] { 0, 1.0, 0 }, new[] { 0, 0, 1.0 })));
            Assert.Equal(Bounds(solid).Min[2] + 1, moved.Vertices.Min(v => v[2]), 9);
            var colour = new Colour(1, 0, 0);
            var recoloured = Assert.IsType<AlignmentSweptAreaSolid>(solid.WithColour(colour));
            Assert.Equal(colour, recoloured.Colour);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void Ifc4x3_WritesAndReadsBack_TheSolidsAlongTheAlignment(bool cant)
        {
            var alignment = Curved();
            var colour = new Colour(0, 0.5, 1);
            var sectioned = new SectionedSolidHorizontal(alignment, new[]
            {
                new AlignmentCrossSection(Rectangle(2, 0.5), 20, 0.5, 1), new AlignmentCrossSection(Rectangle(3, 0.5), 120), new AlignmentCrossSection(Rectangle(2, 1), 190, -1),
            }, cant, colour);
            var sweep = new AlignmentSweptAreaSolid(new CircleProfile(0.3), alignment, 30, 170, cant);
            var whole = new AlignmentSweptAreaSolid(Rectangle(1, 0.2), alignment, followCant: cant);
            var model = ModelWith(alignment, sectioned, sweep, whole);
            model.Project.Units = new Units { Length = Units.Find(UnitKind.Length, "mm"), Angle = Units.Find(UnitKind.Angle, "deg") };
            var path = TestFiles.NewPath();
            Assert.Empty(IfcBackend.Writer.Write(model, path, IfcSchema.Ifc4x3));

            using (var ifc = MemoryModel.OpenRead(path))
            {
                var written = ifc.Instances.OfType<IfcSectionedSolidHorizontal>().Single();
                Assert.Equal(cant ? "IfcSegmentedReferenceCurve" : "IfcGradientCurve", written.Directrix.GetType().Name);
                Assert.Equal(2, ifc.Instances.OfType<IfcDirectrixDerivedReferenceSweptAreaSolid>().Count());
                var representation = ifc.Instances.OfType<IIfcShapeRepresentation>().Single(r => r.RepresentationIdentifier == "Body");
                Assert.Equal("AdvancedSweptSolid", representation.RepresentationType.ToString());
            }

            var read = GeometryReadTests.ReadElement(path).Body;
            var back = Assert.IsType<SectionedSolidHorizontal>(read[0]);
            Assert.Equal(cant, back.FollowsCant);
            Assert.Equal(colour, back.Colour);
            Assert.Equal(alignment.GlobalId, back.AlignmentId);
            Assert.Equal(new[] { 20.0, 120, 190 }, back.CrossSections.Select(c => Math.Round(c.DistanceAlong, 9)));
            Assert.Equal(new[] { 0.5, 0, -1 }, back.CrossSections.Select(c => Math.Round(c.OffsetLateral, 9)));
            // With cant, the file gives the tilt as an angle where the layout gives its sine (AlignmentWriteTests.TiltTolerance).
            Assert.Equal(1, Volume(back) / Volume(sectioned), 6);
            var backSweep = Assert.IsType<AlignmentSweptAreaSolid>(read[1]);
            Assert.Equal(30, backSweep.StartDistance.Value, 9);
            Assert.Equal(170, backSweep.EndDistance.Value, 9);
            Assert.Equal(1, Volume(backSweep) / Volume(sweep), 6);
            var backWhole = Assert.IsType<AlignmentSweptAreaSolid>(read[2]);
            Assert.Null(backWhole.StartDistance);
            Assert.Null(backWhole.EndDistance);
            Assert.Equal(1, Volume(backWhole) / Volume(whole), 6);
        }

        [Theory]
        [InlineData(IfcSchema.Ifc4)]
        [InlineData(IfcSchema.Ifc2x3)]
        public void OtherSchemas_FacetTheSolids_WithAWarning(IfcSchema schema)
        {
            var alignment = Curved();
            var sweep = new AlignmentSweptAreaSolid(Rectangle(2, 0.5), alignment, 30, 170, followCant: true);
            var path = TestFiles.NewPath();
            var warnings = IfcBackend.Writer.Write(ModelWith(alignment, sweep), path, schema);
            Assert.Contains(warnings, w => w.Contains("faceted") && w.Contains("no alignments"));
            var read = Assert.IsType<MeshGeometry>(Assert.Single(GeometryReadTests.ReadElement(path).Body));
            Assert.Equal(Volume(sweep), read.SignedVolume(), 6);
        }

        [Fact]
        public void AnElementPlacedElsewhere_FacetsTheSolid_WithAWarning()
        {
            var alignment = Straight();
            var sweep = new AlignmentSweptAreaSolid(Rectangle(2, 0.5), alignment, 10, 60);
            var model = ModelWith(alignment, sweep);
            TestModel.FirstStorey(model).Elements[0].Placement = Placement.Translation(5, 0, 0);
            var path = TestFiles.NewPath();
            var warnings = IfcBackend.Writer.Write(model, path);
            Assert.Contains(warnings, w => w.Contains("not placed where the alignment is"));
            var read = Assert.IsType<MeshGeometry>(Assert.Single(GeometryReadTests.ReadElement(path).Body));
            Assert.Equal(Volume(sweep), read.SignedVolume(), 6);
            Assert.Equal(10, read.Vertices.Min(v => v[0]), 6);
        }

        [Fact]
        public void AnUncappedSolid_IsWrittenAsAnOpenMesh()
        {
            var alignment = Straight();
            var open = new AlignmentSweptAreaSolid(Rectangle(2, 0.5), alignment, 10, 60).WithCapped(false);
            Assert.False(open.ToMesh().IsClosed);
            var path = TestFiles.NewPath();
            Assert.Contains(IfcBackend.Writer.Write(ModelWith(alignment, open), path), w => w.Contains("Uncapped"));
            Assert.False(Assert.IsType<MeshGeometry>(Assert.Single(GeometryReadTests.ReadElement(path).Body)).IsClosed);
        }

        [Fact]
        public void AnAlignmentNotInTheModel_IsAnError()
        {
            var sweep = new AlignmentSweptAreaSolid(Rectangle(2, 0.5), Straight());
            var element = new Element("E");
            element.Body.Add(sweep);
            var error = Assert.ThrowsAny<Exception>(() => IfcBackend.Writer.Write(TestModel.WithElements(element), TestFiles.NewPath()));
            Assert.Contains("is not in the model", error.ToString());
        }

        [Fact]
        public void InPlace_AnUnchangedSolidKeepsItsEntity()
        {
            var alignment = Straight();
            var source = TestFiles.NewPath();
            Assert.Empty(IfcBackend.Writer.Write(ModelWith(alignment, new AlignmentSweptAreaSolid(Rectangle(2, 0.5), alignment, 10, 60), GeometryTests.Cube(1)), source));
            int label;
            using (var ifc = MemoryModel.OpenRead(source)) label = ifc.Instances.OfType<IfcDirectrixDerivedReferenceSweptAreaSolid>().Single().EntityLabel;

            var model = IfcBackend.Reader.Read(source);
            var read = TestModel.FirstStorey(model).Elements[0];
            Assert.IsType<AlignmentSweptAreaSolid>(read.Body[0]);
            read.Body[1] = read.Body[1].WithColour(new Colour(0, 1, 0));
            var edited = TestFiles.NewPath();
            Assert.Empty(IfcBackend.Writer.Write(model, edited));
            using (var ifc = MemoryModel.OpenRead(edited)) Assert.Equal(label, ifc.Instances.OfType<IfcDirectrixDerivedReferenceSweptAreaSolid>().Single().EntityLabel);
        }

        [Fact]
        public void InPlace_SwitchingToVerticalSections_RewritesThePositions()
        {
            var alignment = Steep();
            var sections = new[] { new AlignmentCrossSection(Rectangle(2, 4), 20), new AlignmentCrossSection(Rectangle(2, 4), 80) };
            var source = TestFiles.NewPath();
            Assert.Empty(IfcBackend.Writer.Write(ModelWith(alignment, new SectionedSolidHorizontal(alignment, sections), GeometryTests.Cube(1)), source));

            var model = IfcBackend.Reader.Read(source);
            var read = TestModel.FirstStorey(model).Elements[0];
            var perpendicular = Assert.IsType<SectionedSolidHorizontal>(read.Body[0]);
            Assert.False(perpendicular.VerticalSections);
            var vertical = new SectionedSolidHorizontal(perpendicular.Alignment, perpendicular.CrossSections, verticalSections: true);
            read.Body[0] = vertical;
            var edited = TestFiles.NewPath();
            Assert.Empty(IfcBackend.Writer.Write(model, edited));
            using (var ifc = MemoryModel.OpenRead(edited))
                Assert.All(ifc.Instances.OfType<IfcSectionedSolidHorizontal>().Single().CrossSectionPositions, p => Assert.NotNull(p.Axis));
            var back = Assert.IsType<SectionedSolidHorizontal>(GeometryReadTests.ReadElement(edited).Body[0]);
            Assert.True(back.VerticalSections);
            Assert.Equal(Volume(vertical), Volume(back), 6);
        }

        [Fact]
        public void MovingTheModel_KeepsTheSolidOnTheMovedAlignment()
        {
            var alignment = Straight();
            var sweep = new AlignmentSweptAreaSolid(Rectangle(2, 0.5), alignment, 10, 60);
            var moved = ModelTranslation.Move(ModelWith(alignment, sweep), 1000, 2000, keepMapLocation: false);
            var item = Assert.IsType<AlignmentSweptAreaSolid>(Assert.Single(TestModel.FirstStorey(moved).Elements[0].Body));
            Assert.Same(moved.Project.Alignments[0], item.Alignment);
            Assert.Equal(Bounds(sweep).Min[0] + 1000, Bounds(item).Min[0], 6);
            Assert.Equal(Bounds(sweep).Min[1] + 2000, Bounds(item).Min[1], 6);
        }
    }
}
