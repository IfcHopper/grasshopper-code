using System;
using System.Linq;
using IfcHopper.Core.Geometry;
using IfcHopper.Core.IO;
using IfcHopper.Core.Model;
using Xbim.Ifc4x3.GeometricModelResource;
using Xbim.Ifc4x3.GeometryResource;
using Xbim.IO.Memory;
using Xunit;

namespace IfcHopper.Tests
{
    /// <summary>
    /// Axes on the positions of IfcSectionedSolidHorizontal (step 11b): IFC 4.3 leaves open how they turn a section, so they are read as
    /// IfcOpenShell 0.9 draws them, in the coordinates of the element; IfcHopper writes them the same way.
    /// </summary>
    public class SectionAxesTests
    {
        private static readonly double S = Math.Sin(0.5), C = Math.Cos(0.5);

        private static Alignment Straight() =>
            new Alignment("Straight", HorizontalLayout.Create(0, 0, 0, new[] { ("LINE", 100.0, 0.0, 0.0) }),
                VerticalLayout.Create(0, 10, new[] { ("CONSTANTGRADIENT", 100.0, 0.0, 0.0) })) { GlobalId = GlobalIds.FromSeed("straight") };

        /// <summary>The curved, rising alignment of the IfcOpenShell comparison: a line of 100 m, then a left arc of 100 m and radius 200; 2 % up from 10 m.</summary>
        private static Alignment Curved() =>
            new Alignment("Curved", HorizontalLayout.Create(0, 0, 0, new[] { ("LINE", 100.0, 0.0, 0.0), ("CIRCULARARC", 100, 200, 200) }),
                VerticalLayout.Create(0, 10, new[] { ("CONSTANTGRADIENT", 200.0, 0.02, 0.02) })) { GlobalId = GlobalIds.FromSeed("sectioned surface") };

        private static string Write(Alignment alignment, SectionedSolidHorizontal solid)
        {
            var element = new Element("E");
            element.Body.Add(solid);
            var model = TestModel.WithElements(element);
            model.Project.Alignments.Add(alignment);
            var path = TestFiles.NewPath();
            Assert.Empty(IfcBackend.Writer.Write(model, path, IfcSchema.Ifc4x3));
            return path;
        }

        [Fact]
        public void SectionsWithAxes_AreTurnedByThem_AndReadBackWithThem()
        {
            // Tilted half a radian about the tangent: the profile's Y axis is the Axis, its X axis Axis × RefDirection.
            var alignment = Straight();
            var axis = new[] { 0, S, C };
            var solid = new SectionedSolidHorizontal(alignment, new[]
            {
                new AlignmentCrossSection(new RectangleProfile(2, 0.5), 10, axis: axis, refDirection: new[] { 1.0, 0, 0 }),
                new AlignmentCrossSection(new RectangleProfile(2, 0.5), 60, axis: axis, refDirection: new[] { 1.0, 0, 0 }),
            });
            Assert.True(solid.HasAxes);
            var mesh = solid.ToMesh();
            Assert.Equal(50, mesh.SignedVolume(), 9);
            double[] Corner(double x, double px, double py) => new[] { x, px * C + py * S, 10 - px * S + py * C };
            foreach (var corner in new[] { Corner(10, 1, 0.25), Corner(10, -1, -0.25), Corner(60, 1, -0.25) })
                Assert.Contains(mesh.Vertices, v => Vector3.Distance(v, corner) < 1e-9);

            var read = Assert.IsType<SectionedSolidHorizontal>(Assert.Single(GeometryReadTests.ReadElement(Write(alignment, solid)).Body));
            Assert.True(read.HasAxes);
            foreach (var section in read.CrossSections)
            {
                Assert.Equal(axis, section.Axis.Select(c => Math.Round(c, 12)), new DoubleComparer(1e-12));
                Assert.Equal(new[] { 1.0, 0, 0 }, section.RefDirection, new DoubleComparer(1e-12));
            }
            Assert.Equal(50, read.ToMesh().SignedVolume(), 9);
        }

        [Fact]
        public void AFixedAxisAndRefDirection_KeepTheirHeading_AsIfcOpenShellDrawsThem()
        {
            // Axis up and RefDirection along world X at both positions of the curve, in the coordinates of the element: every section faces X,
            // as IfcOpenShell 0.9.0.post1 draws it (2026-12-23; its end sections are those below, within 0.1 mm). Its volumes of these solids
            // are not usable (149.96 m³ for sections of 1 m² along 70 m), so the volume is checked against the exact one instead.
            var alignment = Curved();
            var path = Write(alignment, new SectionedSolidHorizontal(alignment, new[] { new AlignmentCrossSection(new RectangleProfile(2, 0.5), 120), new AlignmentCrossSection(new RectangleProfile(2, 0.5), 190) }));
            var edited = TestFiles.NewPath();
            using (var ifc = MemoryModel.OpenRead(path))
            {
                using (var transaction = ifc.BeginTransaction("Axes"))
                {
                    foreach (var position in ifc.Instances.OfType<IfcSectionedSolidHorizontal>().Single().CrossSectionPositions)
                    {
                        position.Axis = ifc.Instances.New<IfcDirection>(d => d.DirectionRatios.AddRange(new Xbim.Ifc4x3.MeasureResource.IfcReal[] { 0, 0, 1 }));
                        position.RefDirection = ifc.Instances.New<IfcDirection>(d => d.DirectionRatios.AddRange(new Xbim.Ifc4x3.MeasureResource.IfcReal[] { 1, 0, 0 }));
                    }
                    transaction.Commit();
                }
                using (var stream = System.IO.File.Create(edited)) ifc.SaveAsStep21(stream);
            }

            var read = Assert.IsType<SectionedSolidHorizontal>(Assert.Single(GeometryReadTests.ReadElement(edited).Body));
            Assert.True(read.HasAxes);
            var mesh = read.ToMesh();
            foreach (var corner in new[]
            {
                new[] { 119.9667, -0.0008, 12.15 }, new[] { 119.9667, 1.9992, 12.65 },
                new[] { 186.9931, 18.9106, 13.55 }, new[] { 186.9931, 20.9106, 14.05 },
            })
                Assert.Contains(mesh.Vertices, v => Vector3.Distance(v, corner) < 1e-4);
            // Every section lies in a plane of constant X, so the solid holds its area of 1 m² times its length in X.
            var length = mesh.Vertices.Max(v => v[0]) - mesh.Vertices.Min(v => v[0]);
            Assert.Equal(length, mesh.SignedVolume(), 6);
            for (int i = 0; i < mesh.Vertices.Count; i += 4)
                Assert.All(Enumerable.Range(i, 4), j => Assert.Equal(mesh.Vertices[i][0], mesh.Vertices[j][0], 9));
        }

        [Fact]
        public void ASectionWithoutAxesAmongSectionsWithAxes_IsVertical_AndStaysWithout()
        {
            var alignment = Straight();
            var solid = new SectionedSolidHorizontal(alignment, new[]
            {
                new AlignmentCrossSection(new RectangleProfile(2, 0.5), 10, axis: new[] { 0, S, C }),
                new AlignmentCrossSection(new RectangleProfile(2, 0.5), 60),
            });
            var read = Assert.IsType<SectionedSolidHorizontal>(Assert.Single(GeometryReadTests.ReadElement(Write(alignment, solid)).Body));
            Assert.True(read.CrossSections[0].HasAxes);
            Assert.Null(read.CrossSections[0].RefDirection);
            Assert.False(read.CrossSections[1].HasAxes);
            // The last section is upright: its corners 0.25 above and below the line at 10 m.
            var end = read.ToMesh().Vertices.Where(v => v[0] > 59.999).ToList();
            Assert.Equal(new[] { 9.75, 10.25 }, end.Select(v => Math.Round(v[2], 9)).Distinct().OrderBy(z => z));
        }

        [Fact]
        public void Axes_AreChecked()
        {
            Assert.Throws<ArgumentException>(() => new AlignmentCrossSection(new RectangleProfile(2, 0.5), 10, axis: new[] { 0.0, 0, 0 }));
            Assert.Throws<ArgumentException>(() => new AlignmentCrossSection(new RectangleProfile(2, 0.5), 10, axis: new[] { 0.0, 0, 2 }, refDirection: new[] { 0.0, 0, -1 }));
            Assert.Throws<ArgumentException>(() => new AlignmentCrossSection(new RectangleProfile(2, 0.5), 10, axis: new[] { double.NaN, 0, 1 }));
            var unit = new AlignmentCrossSection(new RectangleProfile(2, 0.5), 10, axis: new[] { 0.0, 0, 2 });
            Assert.Equal(new[] { 0.0, 0, 1 }, unit.Axis);
        }

        private sealed class DoubleComparer : System.Collections.Generic.IEqualityComparer<double>
        {
            private readonly double _tolerance;
            public DoubleComparer(double tolerance) => _tolerance = tolerance;
            public bool Equals(double a, double b) => Math.Abs(a - b) <= _tolerance;
            public int GetHashCode(double value) => 0;
        }
    }
}
