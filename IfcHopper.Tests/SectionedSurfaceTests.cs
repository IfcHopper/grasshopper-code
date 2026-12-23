using System;
using System.Linq;
using IfcHopper.Core.Geometry;
using IfcHopper.Core.IO;
using IfcHopper.Core.Model;
using Xbim.Ifc4.Interfaces;
using Xbim.Ifc4x3.GeometricModelResource;
using Xbim.Ifc4x3.GeometryResource;
using Xbim.Ifc4x3.MeasureResource;
using Xbim.Ifc4x3.ProfileResource;
using Xbim.IO.Memory;
using Xunit;

namespace IfcHopper.Tests
{
    /// <summary>
    /// IfcSectionedSurface (IFC 4.3, step 11b): read as an open Brep along the alignment. IfcHopper does not write it, so the files are those
    /// of a sectioned solid with the solid replaced by a surface on the same directrix and positions.
    /// </summary>
    [Collection(BrepMesherCollection.Name)]
    public class SectionedSurfaceTests : IDisposable
    {
        private readonly Func<BrepGeometry, MeshGeometry> _mesher = BrepGeometry.Mesher;

        public SectionedSurfaceTests() => BrepGeometry.Mesher = BrepGeometryTests.PlanarMesh;

        public void Dispose() => BrepGeometry.Mesher = _mesher;

        /// <summary>A file with an IfcSectionedSurface along a straight, level alignment 10 m up, with sections at 10 and 60 m of the given widths to the right.</summary>
        private static string Surface(double[] startWidths, double[] endWidths, string[] startTags = null, string[] endTags = null)
        {
            var alignment = new Alignment("Straight", HorizontalLayout.Create(0, 0, 0, new[] { ("LINE", 100.0, 0.0, 0.0) }),
                VerticalLayout.Create(0, 10, new[] { ("CONSTANTGRADIENT", 100.0, 0.0, 0.0) })) { GlobalId = GlobalIds.FromSeed("straight") };
            var solid = new SectionedSolidHorizontal(alignment, new[] { new AlignmentCrossSection(new RectangleProfile(2, 0.5), 10), new AlignmentCrossSection(new RectangleProfile(2, 0.5), 60) });
            var element = new Element("E");
            element.Body.Add(solid);
            var model = TestModel.WithElements(element);
            model.Project.Alignments.Add(alignment);
            var path = TestFiles.NewPath();
            Assert.Empty(IfcBackend.Writer.Write(model, path, IfcSchema.Ifc4x3));

            var edited = TestFiles.NewPath();
            using (var ifc = MemoryModel.OpenRead(path))
            {
                using (var transaction = ifc.BeginTransaction("Surface"))
                {
                    IfcOpenCrossProfileDef Cross(double[] widths, string[] tags) => ifc.Instances.New<IfcOpenCrossProfileDef>(p =>
                    {
                        p.ProfileType = Xbim.Ifc4x3.ProfileResource.IfcProfileTypeEnum.CURVE;
                        p.HorizontalWidths = true;
                        p.Widths.AddRange(widths.Select(w => new IfcNonNegativeLengthMeasure(w)));
                        p.Slopes.AddRange(widths.Select(_ => new IfcPlaneAngleMeasure(0)));
                        if (tags != null) p.Tags.AddRange(tags.Select(t => new IfcLabel(t)));
                    });
                    var sectioned = ifc.Instances.OfType<IfcSectionedSolidHorizontal>().Single();
                    var surface = ifc.Instances.New<IfcSectionedSurface>(s =>
                    {
                        s.Directrix = sectioned.Directrix;
                        s.CrossSectionPositions.AddRange(sectioned.CrossSectionPositions);
                        s.CrossSections.Add(Cross(startWidths, startTags));
                        s.CrossSections.Add(Cross(endWidths, endTags));
                    });
                    var representation = ifc.Instances.OfType<Xbim.Ifc4x3.RepresentationResource.IfcShapeRepresentation>().Single(r => r.Items.Contains(sectioned));
                    representation.Items.Remove(sectioned);
                    representation.Items.Add(surface);
                    representation.RepresentationType = "Surface3D";
                    transaction.Commit();
                }
                using (var stream = System.IO.File.Create(edited)) ifc.SaveAsStep21(stream);
            }
            return edited;
        }

        [Fact]
        public void Reading_ASectionedSurface_GivesAnOpenBrepBetweenItsSections()
        {
            // From 4 m to the right of the line at 10 m to 6 m at 60 m: a level trapezoid of 250 m².
            var read = GeometryReadTests.ReadElement(Surface(new[] { 2.0, 2 }, new[] { 3.0, 3 }, new[] { "L", "M", "R" }, new[] { "L", "M", "R" }));
            Assert.Empty(read.SkippedGeometry);
            var brep = Assert.IsType<BrepGeometry>(Assert.Single(read.Body));
            Assert.False(brep.IsSolid);
            var face = Assert.IsType<NurbsSurface>(Assert.Single(brep.Faces).Surface);
            Assert.Equal((1, 1, 3), (face.DegreeU, face.DegreeV, face.CountU));
            Assert.Equal(new[] { 10, -2, 10.0 }, face.ControlPoint(1, 0).Select(c => Math.Round(c, 9)));
            Assert.Equal(new[] { 60, -3, 10.0 }, face.ControlPoint(1, face.CountV - 1).Select(c => Math.Round(c, 9)));
            var corners = brep.Vertices.Select(v => v.Select(c => Math.Round(c, 9)).ToArray()).ToList();
            Assert.Equal(new[] { 10, 0, 10.0 }, corners[0]);
            Assert.Equal(new[] { 10, -4, 10.0 }, corners[1]);
            Assert.Equal(new[] { 60, -6, 10.0 }, corners[2]);
            Assert.Equal(new[] { 60, 0, 10.0 }, corners[3]);
            // Faceted by its corners, the face is the trapezoid, pointing up.
            var mesh = brep.ToMesh();
            Assert.False(mesh.IsClosed);
            var f = mesh.Faces.Single();
            var p = f.Select(i => mesh.Vertices[i]).ToList();
            var area = 0.0;
            for (int i = 0; i < p.Count; i++) area += p[i][0] * p[(i + 1) % p.Count][1] - p[(i + 1) % p.Count][0] * p[i][1];
            Assert.Equal(250, area / 2, 9);
        }

        [Fact]
        public void Reading_SectionsThatDoNotMatchPointByPoint_SkipsTheSurface()
        {
            var counts = GeometryReadTests.ReadElement(Surface(new[] { 4.0 }, new[] { 3.0, 3 }));
            Assert.Empty(counts.Body);
            Assert.Equal(new[] { "IfcSectionedSurface (cross sections with different point counts)" }, counts.SkippedGeometry);

            var tags = GeometryReadTests.ReadElement(Surface(new[] { 2.0, 2 }, new[] { 3.0, 3 }, new[] { "L", "M", "R" }, new[] { "L", "R", "M" }));
            Assert.Empty(tags.Body);
            Assert.Equal(new[] { "IfcSectionedSurface (cross sections whose tags do not match point by point (guide curves))" }, tags.SkippedGeometry);
        }
    }
}
