using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using IfcHopper.Core.Backends.Xbim;
using IfcHopper.Core.Geometry;
using IfcHopper.Core.IO;
using IfcHopper.Core.Model;
using Xbim.Common;
using IIfcCartesianPointList3D = Xbim.Ifc4.Interfaces.IIfcCartesianPointList3D;
using IIfcProject = Xbim.Ifc4.Interfaces.IIfcProject;
using Xbim.Ifc4x3.GeometricModelResource;
using Xbim.Ifc4x3.GeometryResource;
using Xbim.Ifc4x3.MeasureResource;
using Xbim.Ifc4x3.ProfileResource;
using Xbim.Ifc4x3.RepresentationResource;
using Xbim.IO.Memory;
using Xunit;

// These tests also cover ProductDefinition.Geometry, the obsolete mesh view of Body, which scripts written before 1.2 still use.
#pragma warning disable CS0618
namespace IfcHopper.Tests
{
    /// <summary>
    /// Read IFC parses files without their 3D point lists and reads each list from the file when geometry is first asked for
    /// (<see cref="XbimRawEntities"/>). The geometry must be exactly that of a full parse.
    /// </summary>
    public class LazyPointListTests
    {
        private static readonly Colour Red = new Colour(1, 0, 0, 0.5);

        [Theory]
        [InlineData("\n")]
        [InlineData("\r\n")]
        public void Scan_FindsEntitiesOutsideStringsAndComments(string newLine)
        {
            var path = WriteStep(newLine,
                "#1=IFCCARTESIANPOINTLIST3D(((0.,0.,0.),(1.E-05,2.5,-3.),",
                "  (4,-0.,6.E+2)),('a);''b','c'));",
                "/* #2=IFCTRIANGULATEDFACESET(#5,$,$,((1,2,3)),$); */",
                "#3 = IFCTRIANGULATEDFACESET ( #1 ,$,.T.,((1,2,3)),$);",
                "#4=IFCLABEL('it''s; #6=IFCPOLYGONALFACESET(#1,$,(#7),$);');",
                "#5=IFCCARTESIANPOINTLIST3D(((7.,7.,7.)) /* tags */ );",
                "#6=ifcPolygonalFaceSet(#5,$,(#7),$);",
                "#8=IFCINDEXEDPOLYCURVE(#9,$,.F.);",
                "#9=IFCCARTESIANPOINTLIST2D(((1.,2.)),$);");
            var raw = Scan(path);

            Assert.Equal(2, raw.Count);
            Assert.Equal(new[] { new[] { 0.0, 0, 0 }, new[] { 1e-5, 2.5, -3 }, new[] { 4.0, -0.0, 600 } }, raw.CoordinatesOf(3));
            Assert.Equal(new[] { new[] { 7.0, 7, 7 } }, raw.CoordinatesOf(6));
            Assert.Null(raw.CoordinatesOf(2));
            Assert.Null(raw.CoordinatesOf(4));
            Assert.Null(raw.CoordinatesOf(8)); // 2D lists stay in the model.
        }

        [Theory]
        [InlineData("((1.,2.))", "three coordinates")]
        [InlineData("((1.,2.,3.,4.))", "three coordinates")]
        [InlineData("((1.,$,3.))", "missing coordinate")]
        [InlineData("((1.,2.,abc))", "malformed number")]
        [InlineData("((1.,2.,1.E))", "malformed number")]
        [InlineData("((1.,2.,1.E400))", "out of range")]
        [InlineData("((1.,2.,99999999999999999999))", "out of range")]
        [InlineData("$", "no coordinates")]
        [InlineData("((1.,2.,3.)", "malformed")]
        [InlineData("((1.,2.,3.)),$) x", "malformed")]
        public void MalformedPointList_IsRejectedNamingFileAndEntity(string coordinates, string problem)
        {
            var path = WriteStep("\n", $"#1=IFCCARTESIANPOINTLIST3D({coordinates});", "#2=IFCTRIANGULATEDFACESET(#1,$,$,((1,2,3)),$);");
            var error = Assert.Throws<InvalidDataException>(() => Scan(path).CoordinatesOf(2));
            Assert.Contains("#1", error.Message);
            Assert.Contains(Path.GetFileName(path), error.Message);
            Assert.Contains(problem, error.Message);
        }

        [Fact]
        public void DuplicateDefinitions_AreRejected()
        {
            var path = WriteStep("\n",
                "#1=IFCCARTESIANPOINTLIST3D(((1.,2.,3.)));", "#1=IFCCARTESIANPOINTLIST3D(((4.,5.,6.)));",
                "#2=IFCTRIANGULATEDFACESET(#1,$,$,((1,2,3)),$);",
                "#3=IFCCARTESIANPOINTLIST3D(((1.,2.,3.)));",
                "#4=IFCTRIANGULATEDFACESET(#3,$,$,((1,2,3)),$);", "#4=IFCTRIANGULATEDFACESET(#1,$,$,((1,2,3)),$);");
            var raw = Scan(path);
            Assert.Contains("more than once", Assert.Throws<InvalidDataException>(() => raw.CoordinatesOf(2)).Message);
            Assert.Contains("#4 more than once", Assert.Throws<InvalidDataException>(() => raw.CoordinatesOf(4)).Message);
        }

        [Fact]
        public void ChangedOrDeletedFile_IsReportedAsChanged()
        {
            var lines = new[] { "#1=IFCCARTESIANPOINTLIST3D(((1.,2.,3.)));", "#2=IFCTRIANGULATEDFACESET(#1,$,$,((1,2,3)),$);" };
            var path = WriteStep("\n", lines);
            var raw = Scan(path);

            // Same length and time stamp, but the entity found by the scan is no longer there.
            var stamp = File.GetLastWriteTimeUtc(path);
            File.WriteAllText(path, File.ReadAllText(path).Replace("#1=IFCCARTESIANPOINTLIST3D", "#7=IFCCARTESIANPOINTLIST3D"));
            File.SetLastWriteTimeUtc(path, stamp);
            Assert.Throws<XbimSourceChangedException>(() => raw.CoordinatesOf(2));

            File.AppendAllText(path, "\n");
            Assert.Contains("Read IFC", Assert.Throws<XbimSourceChangedException>(() => raw.CoordinatesOf(2)).Message);
            File.Delete(path);
            Assert.Throws<XbimSourceChangedException>(() => raw.CoordinatesOf(2));
        }

        [Theory]
        [InlineData("99999.9", 1.0, false)]
        [InlineData("100000.", 1.0, true)]
        [InlineData("-100000", 1.0, true)]
        [InlineData("1.E+05", 1.0, true)]
        [InlineData("9.99999E4", 1.0, false)]
        [InlineData("0.000001E11", 1.0, true)]
        [InlineData("99999999.", 0.001, false)]
        [InlineData("100000000.", 0.001, true)]
        public void LargeCoordinates_AreFoundInPointLists(string value, double toMetres, bool large)
        {
            var path = WriteStep("\n", $"#1=IFCCARTESIANPOINTLIST3D(((0.,0.,0.),(1.,{value},2.)));", "#2=IFCTRIANGULATEDFACESET(#1,$,$,((1,2,1)),$);");
            Assert.Equal(large, Scan(path).HasLargeCoordinates(toMetres, 100000));
        }

        [Fact]
        public void ReadModel_SkipsPointListsButGeometryIsThatOfAFullParse()
        {
            var path = MixedModel(IfcSchema.Ifc4x3);
            var raw = XbimDocumentCache.RawEntitiesOf(XbimDocumentCache.Open(path));
            Assert.NotNull(raw);
            Assert.True(raw.Count >= 4);
            Assert.Empty(XbimDocumentCache.Open(path).Instances.OfType<IIfcCartesianPointList3D>());
            AssertSameAsFullParse(path, expectedElements: 3);
        }

        [Theory]
        [InlineData(IfcSchema.Ifc2x3)]
        [InlineData(IfcSchema.Ifc4)]
        [InlineData(IfcSchema.Ifc4x3)]
        public void EverySchema_ReadsTheSameGeometryAsAFullParse(IfcSchema schema)
        {
            var path = MixedModel(schema);
            var raw = XbimDocumentCache.RawEntitiesOf(XbimDocumentCache.Open(path));
            if (schema == IfcSchema.Ifc2x3) Assert.Null(raw);
            else Assert.True(raw.Count > 0);
            AssertSameAsFullParse(path, expectedElements: 3);
        }

        [Fact]
        public void UnusualNumberFormats_ReadAsInAFullParse()
        {
            var element = new Element("Tri");
            element.Geometry.Add(new MeshGeometry(new[] { new[] { 0.0, 0, 0 }, new[] { 1.0, 0, 0 }, new[] { 0.0, 1, 0 } }, new[] { new[] { 0, 1, 2 } }, false));
            var path = GeometryTests.Write(element, new Units { Length = Units.Find(UnitKind.Length, "m") });
            var text = File.ReadAllText(path);
            var start = text.IndexOf("IFCCARTESIANPOINTLIST3D((", StringComparison.Ordinal) + "IFCCARTESIANPOINTLIST3D(".Length;
            var end = text.IndexOf("))", start, StringComparison.Ordinal) + 2;
            File.WriteAllText(path, text.Substring(0, start) +
                "((0.1000000000000000055511151231257827,-0.,3),(1.5e+3,+2.,.5E-3),(1E2, 123456789012345678,\r\n 2.2250738585072014E-308))" + text.Substring(end));

            var mesh = Assert.Single(AssertSameAsFullParse(path, expectedElements: 1)[0].Geometry);
            Assert.Equal(1500, mesh.Vertices[1][0]);
            Assert.Equal(123456789012345678.0, mesh.Vertices[2][1]);
        }

        [Fact]
        public void IndexedPolyCurveWith3DPoints_ReadsAsInAFullParse()
        {
            var path = GeometryReadTests.WriteWithBody(ifc =>
            {
                var points = ifc.Instances.New<IfcCartesianPointList3D>(l =>
                {
                    foreach (var (x, y) in new[] { (0.0, 0.0), (2000.0, 0.0), (2000.0, 1000.0), (0.0, 1000.0), (0.0, 0.0) })
                        l.CoordList.GetAt(l.CoordList.Count).AddRange(new IfcLengthMeasure[] { x, y, 0 });
                });
                var curve = ifc.Instances.New<IfcIndexedPolyCurve>(c => c.Points = points);
                var profile = ifc.Instances.New<IfcArbitraryClosedProfileDef>(p =>
                {
                    p.ProfileType = IfcProfileTypeEnum.AREA;
                    p.OuterCurve = curve;
                });
                return new IfcRepresentationItem[] { GeometryReadTests.Extruded(ifc, profile, 500) };
            });

            Assert.True(XbimDocumentCache.RawEntitiesOf(XbimDocumentCache.Open(path)).Count > 0);
            var element = AssertSameAsFullParse(path, expectedElements: 1)[0];
            Assert.Empty(element.SkippedGeometry);
            Assert.Equal(2 * 1 * 0.5, Assert.Single(element.Geometry).SignedVolume(), 9);
        }

        [Fact]
        public void LargeCoordinatesOnlyInPointLists_Warn()
        {
            Assert.Single(IfcBackend.Reader.Read(WallAt(100000.5)).ReadWarnings);
            Assert.Empty(IfcBackend.Reader.Read(WallAt(99998.5)).ReadWarnings);
        }

        [Fact]
        public void SourceChangedBeforeGeometryIsRead_ThrowsAnActionableError()
        {
            var element = new Element("Box");
            element.Geometry.Add(GeometryTests.Cube());
            var path = GeometryTests.Write(element);
            var read = GeometryReadTests.ReadElement(path);

            File.AppendAllText(path, "\n");
            var error = Assert.Throws<XbimSourceChangedException>(() => read.Geometry);
            Assert.Contains(path, error.Message);
            Assert.Contains("Read IFC", error.Message);
            Assert.Single(GeometryReadTests.ReadElement(path).Geometry);

            var other = GeometryReadTests.ReadElement(path);
            File.Delete(path);
            Assert.Throws<XbimSourceChangedException>(() => other.Geometry);
        }

        [Fact]
        public void SourceChangedBeforeWritingToAnotherSchema_FailsWithoutWriting()
        {
            var element = new Element("Box");
            element.Geometry.Add(GeometryTests.Cube());
            var path = GeometryTests.Write(element);
            var model = IfcBackend.Reader.Read(path);
            File.AppendAllText(path, "\n");

            var output = TestFiles.NewPath();
            Assert.Throws<XbimSourceChangedException>(() => IfcBackend.Writer.Write(model, output, IfcSchema.Ifc4));
            Assert.False(File.Exists(output));
        }

        [Fact]
        public void GeometryReadBeforeTheSourceChanged_StaysAvailable()
        {
            var element = new Element("Box");
            element.Geometry.Add(GeometryTests.Cube());
            var path = GeometryTests.Write(element);
            var read = GeometryReadTests.ReadElement(path);
            Assert.Single(read.Geometry);
            File.Delete(path);
            Assert.Single(read.Geometry);
        }

        [Theory]
        [InlineData("column-straight-rectangle-tessellation.ifc")]
        [InlineData("mapped-shape-with-transformation.ifc")]
        [InlineData("wall-extruded-solid.ifc")]
        [InlineData("slab-openings.ifc")]
        public void PublicModel_ReadsTheSameGeometryAsAFullParse(string file)
        {
            var path = TestFiles.NewPath(file);
            File.Copy(TestFiles.PublicFixture(file), path);
            AssertSameAsFullParse(path, expectedElements: null);
        }

        /// <summary>An element with coloured face sets, an instance of a type with geometry, and one with its own copy of it.</summary>
        private static string MixedModel(IfcSchema schema)
        {
            var own = new Element("Own");
            own.Geometry.AddRange(new[]
            {
                GeometryTests.Cube(0.1).WithColour(Red),
                new MeshGeometry(new[] { new[] { 1e-5, -2.5, 3 }, new[] { 1234.5678, 0, 0 }, new[] { 0.0, 1, 1e7 } }, new[] { new[] { 0, 1, 2 } }, false),
            });
            var type = new ElementType("Box", "IfcBuildingElementProxyType");
            type.Geometry.Add(GeometryTests.Cube().WithColour(Red));
            var mapped = new Element("Mapped");
            mapped.PlaceType(type, new Affine(new[] { 5.0, 0, 0 }, new[] { 0.0, 1, 0 }, new[] { -1.0, 0, 0 }, new[] { 0, 0, 1.0 }));
            var copied = new Element("Copied");
            copied.PlaceType(type, new Affine(new[] { 9.0, 0, 0 }, new[] { 1.0, 0, 0 }, new[] { 0.5, 1, 0 }, new[] { 0, 0, 1.0 }));
            var model = TestModel.WithElements(own, mapped, copied);
            model.Project.Units = new Units { Length = Units.Find(UnitKind.Length, "mm") };
            var path = TestFiles.NewPath();
            IfcBackend.Writer.Write(model, path, schema);
            return path;
        }

        private static string WallAt(double easting)
        {
            var wall = new Element("Wall", "IfcWall");
            wall.Geometry.Add(GeometryTests.Cube(easting));
            return GeometryTests.Write(wall, new Units { Length = Units.Find(UnitKind.Length, "m") });
        }

        /// <summary>
        /// Reads every element of <paramref name="path"/> through Read IFC (point lists from the file) and through a full parse,
        /// and asserts that geometry, colours, skipped items, type geometry and type transforms are identical.
        /// </summary>
        /// <returns>The elements read through Read IFC.</returns>
        private static List<Element> AssertSameAsFullParse(string path, int? expectedElements)
        {
            var lazy = TestModel.Descendants(IfcBackend.Reader.Read(path).Project).OfType<Element>().ToList();
            List<string> expected;
            using (var ifc = MemoryModel.OpenRead(path))
            {
                Assert.Null(XbimDocumentCache.RawEntitiesOf(ifc));
                var project = new XbimModelLoader(ifc, new XbimSchemaInfo()).LoadProject(ifc.Instances.FirstOrDefault<IIfcProject>());
                expected = TestModel.Descendants(project).OfType<Element>().Select(Describe).ToList();
            }
            if (expectedElements.HasValue) Assert.Equal(expectedElements.Value, lazy.Count);
            Assert.NotEmpty(lazy);
            Assert.Equal(expected, lazy.Select(Describe).ToList());
            Assert.Contains(lazy, e => e.Geometry.Count > 0);
            return lazy;
        }

        // Exact text of everything geometry reading produces; "R" keeps every bit of each double.
        private static string Describe(Element element) =>
            $"{element.IfcClass} '{element.Name}' skipped [{string.Join(", ", element.SkippedGeometry)}]\n" +
            Describe(element.Geometry) +
            (element.Type == null ? "" : $"type '{element.Type.Name}' transform {Describe(element.TypeTransform)}\n{Describe(element.Type.Geometry)}" +
                $"type skipped [{string.Join(", ", element.Type.SkippedGeometry)}]\n");

        private static string Describe(IEnumerable<MeshGeometry> meshes) => string.Concat(meshes.Select(m =>
            $"mesh closed={m.IsClosed} colour={(m.Colour == null ? "none" : Describe(new[] { m.Colour.Red, m.Colour.Green, m.Colour.Blue, m.Colour.Transparency }))}\n" +
            string.Join(" ", m.Vertices.Select(Describe)) + "\n" +
            string.Join(" ", m.Faces.Select(f => string.Join(",", f))) + "\n"));

        private static string Describe(Affine a) => a == null ? "none" : string.Join(" ", new[] { a.Origin, a.X, a.Y, a.Z }.Select(Describe));

        private static string Describe(IEnumerable<double> values) =>
            string.Join(",", values.Select(c => c.ToString("R", System.Globalization.CultureInfo.InvariantCulture)));

        private static XbimRawEntities Scan(string path)
        {
            var info = new FileInfo(path);
            return XbimRawEntities.Scan(info.FullName, info.LastWriteTimeUtc, info.Length);
        }

        private static string WriteStep(string newLine, params string[] data)
        {
            var path = TestFiles.NewPath();
            var lines = new[]
            {
                "ISO-10303-21;", "HEADER;",
                "FILE_DESCRIPTION(('#5=IFCCARTESIANPOINTLIST3D(((9.,9.,9.)));'),'2;1');",
                "FILE_NAME('x.ifc','2026-12-19T00:00:00',(''),(''),'','','');", "FILE_SCHEMA(('IFC4X3_ADD2'));", "ENDSEC;", "DATA;",
            }.Concat(data).Concat(new[] { "ENDSEC;", "END-ISO-10303-21;" });
            File.WriteAllText(path, string.Join(newLine, lines) + newLine);
            return path;
        }
    }
}
