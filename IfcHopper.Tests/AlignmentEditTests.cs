using System;
using System.Collections.Generic;
using System.Linq;
using IfcHopper.Core.Geometry;
using IfcHopper.Core.IO;
using IfcHopper.Core.Model;
using Xbim.Common;
using Xbim.Common.Enumerations;
using Xbim.Common.ExpressValidation;
using Xbim.Ifc4x3.GeometricConstraintResource;
using Xbim.Ifc4x3.GeometricModelResource;
using Xbim.Ifc4x3.GeometryResource;
using Xbim.Ifc4x3.Kernel;
using Xbim.Ifc4x3.ProductExtension;
using Xbim.Ifc4x3.ProfileResource;
using Xbim.IO.Memory;
using Xunit;
using static IfcHopper.Tests.AlignmentWriteTests;

// These tests also cover ProductDefinition.Geometry, the obsolete mesh view of Body, which scripts written before 1.2 still use.
#pragma warning disable CS0618
namespace IfcHopper.Tests
{
    /// <summary>Alignments of a file that are edited, replaced and deleted in place, and what happens to the objects along them.</summary>
    public class AlignmentEditTests
    {
        private static readonly string Fixture = TestFiles.PublicFixture("linear-placement-of-signal.ifc");

        internal static HorizontalLayout OtherCurves() => HorizontalLayout.Create(5, -3, 0.1, new[] { ("LINE", 40.0, 0.0, 0.0), ("CLOTHOID", 50, 0, -250), ("CIRCULARARC", 400, -250, -250) });

        internal static VerticalLayout OtherProfile() => VerticalLayout.Create(0, 100, new[] { ("CONSTANTGRADIENT", 60.0, -0.01, -0.01), ("CIRCULARARC", 90, -0.01, 0.02), ("CONSTANTGRADIENT", 300, 0.02, 0.02) });

        private static CantLayout OtherCant() => CantLayout.Create(0, 1.435, new[] { ("CONSTANTCANT", 40.0, 0.0, 0.0, 0.0, 0.0), ("LINEARTRANSITION", 50, 0, 0.08, 0, 0), ("CONSTANTCANT", 400, 0.08, 0.08, 0, 0) });

        public static IEnumerable<object[]> Edits()
        {
            foreach (var length in new[] { "m", "mm" })
                foreach (var start in new[] { "H", "HV", "HVC" })
                    foreach (var edit in new[] { "h", "hv", "hvc", "Hv", "hV", "HVc", "hVC", "H", "HV" })
                        if (edit != start && (!edit.Contains("V") || start.Contains("V")) && (!edit.Contains("C") || start.Contains("C")))
                            yield return new object[] { length, start, edit };
        }

        /// <summary>
        /// Every change of layouts: capitals are the layouts of the file, small letters other ones, missing letters no layout. The file must then be
        /// like one written with these layouts at once, and everything along the alignment must be where it would have been placed.
        /// </summary>
        [Theory]
        [MemberData(nameof(Edits))]
        public void ObjectsFollowEditedLayouts(string length, string start, string edit)
        {
            var original = NewAlignment(start);
            var path = WriteObjects(original, length);
            var model = IfcBackend.Reader.Read(path);
            var project = (Project)model.Project.Copy();
            var edited = (Alignment)project.Alignments[0].Copy();
            project.Alignments[0] = edited;
            // Unchanged layouts are those read from the file, as Modify Alignment passes them on.
            edited.SetLayouts(edit.Contains("H") ? edited.Horizontal : OtherCurves(),
                edit.Contains("V") ? edited.Vertical : edit.Contains("v") ? OtherProfile() : null,
                edit.Contains("C") ? edited.Cant : edit.Contains("c") ? OtherCant() : null);
            var remarks = new List<string>();
            var written = TestFiles.NewPath();
            Assert.Empty(IfcBackend.Writer.Write(new IfcHopperModel(project) { SourcePath = path }, written, null, remarks));
            // The cant only moves the plate, and only when the plate was placed on the line with cant.
            var upright = edit.StartsWith("HV");
            if (!upright || start != "HV") Assert.Contains(remarks, r => r.StartsWith($"{(upright && start == "HVC" ? 1 : 3)} object(s) placed along alignment 'Track' moved"));
            else Assert.Empty(remarks);

            var expected = NewAlignment(edit, original.GlobalId);
            var read = IfcBackend.Reader.Read(written).Project;
            var alignment = Assert.Single(read.Alignments);
            Assert.Empty(alignment.PathWarnings);
            AssertSameLine(expected.Path, alignment.Path, 1e-5);
            AssertSameLine(expected.Path, edited.Path, 1e-5);
            Assert.Equal(new[] { "Start", "Sign" }, alignment.Referents.Select(r => r.Name));
            AssertSame(LinearPlacement.Place(expected, 70, 3), alignment.Referents[1].Placement, 1e-5);

            AssertObjects(expected, read, followsCant: start.Contains("C"));
            using (var ifc = MemoryModel.OpenRead(written))
            {
                AssertValid(ifc);
                AssertCartesianPositions(ifc);
                // Nothing is left of the replaced segments, and nothing is there twice.
                using (var fresh = MemoryModel.OpenRead(WriteObjects(expected, length, followsCant: start.Contains("C"))))
                    Assert.Equal(Counts(fresh), Counts(ifc));
            }
        }

        internal static Alignment NewAlignment(string layouts, string id = null)
        {
            var alignment = new Alignment("Track", layouts.Contains("H") ? Curves() : OtherCurves(), layouts.Contains("V") ? Profile() : layouts.Contains("v") ? OtherProfile() : null,
                layouts.Contains("C") ? Cant() : layouts.Contains("c") ? OtherCant() : null);
            if (id != null) alignment.GlobalId = id;
            alignment.AddReferents(new[] { new Referent("Sign", 70) { Placement = LinearPlacement.Place(alignment, 70, 3) } });
            alignment.AddStartStation(1000);
            return alignment;
        }

        /// <summary>
        /// A site with a post upright at 50 m that has a part, a plate following the cant at 160 m, a lamp on the post placed along the alignment
        /// itself, and a fixed bench. All but the bench are placed along the alignment.
        /// </summary>
        internal static string WriteObjects(Alignment alignment, string length, bool followsCant = true)
        {
            var project = NewProject(length);
            var site = new Site("Site") { Placement = Placement.Translation(10, 20, 30) };
            Element New(string name, Placement placement)
            {
                var element = new Element(name, "IfcBuildingElementProxy") { Placement = placement };
                var corners = new[] { new[] { 0.0, 0, 0 }, new[] { 1.0, 0, 0 }, new[] { 0, 1.0, 0 }, new[] { 0, 0, 2.0 } };
                element.Geometry.Add(new MeshGeometry(corners.Select(c => placement.PointToWorld(c)), new[] { new[] { 0, 2, 1 }, new[] { 0, 1, 3 }, new[] { 1, 2, 3 }, new[] { 2, 0, 3 } }, true));
                return element;
            }
            var post = New("Post", LinearPlacement.Place(alignment, 50, 2, 0.5));
            post.Parts.Add(New("Arm", post.Placement.WithLinear(null).Compose(Placement.Translation(0, 0, 2))));
            post.Parts.Add(New("Lamp", LinearPlacement.Place(alignment, 52, 2, 5)));
            site.Elements.Add(post);
            site.Elements.Add(New("Plate", LinearPlacement.Place(alignment, 160, -1, 0, new Placement(new double[3], new[] { 0, 1.0, 0 }, new[] { 0, 0, 1.0 }), followsCant)));
            site.Elements.Add(New("Bench", Placement.Translation(1, 2, 3)));
            project.Sites.Add(site);
            project.Alignments.Add(alignment);
            var path = TestFiles.NewPath();
            Assert.Empty(IfcBackend.Writer.Write(new IfcHopperModel(project), path));
            return path;
        }

        /// <summary>The objects are where they would be when placed along the alignment, with their geometry.</summary>
        internal static void AssertObjects(Alignment expected, Project read, bool followsCant = true)
        {
            var elements = TestModel.Descendants(read).OfType<Element>().ToDictionary(e => e.Name);
            var post = LinearPlacement.Place(expected, 50, 2, 0.5);
            AssertElement(elements["Post"], post);
            AssertElement(elements["Arm"], post.WithLinear(null).Compose(Placement.Translation(0, 0, 2)));
            AssertElement(elements["Lamp"], LinearPlacement.Place(expected, 52, 2, 5));
            AssertElement(elements["Plate"], LinearPlacement.Place(expected, 160, -1, 0, new Placement(new double[3], new[] { 0, 1.0, 0 }, new[] { 0, 0, 1.0 }), followsCant));
            AssertElement(elements["Bench"], Placement.Translation(1, 2, 3));
        }

        private static void AssertElement(Element element, Placement expected)
        {
            // See TiltTolerance in AlignmentWriteTests.
            AssertSame(expected, element.Placement, 5e-5);
            Assert.Equal(expected.Linear?.AlignmentId, element.Placement.Linear?.AlignmentId);
            AssertClose(expected.PointToWorld(new[] { 0, 0, 2.0 }), Assert.Single(element.Geometry).Vertices[3], 2e-4);
        }

        internal static void AssertValid(MemoryModel ifc)
        {
            var results = new Validator { ValidateLevel = ValidationFlags.All, CreateEntityHierarchy = true }.Validate(ifc).ToList();
            Assert.True(results.Count == 0, string.Join(Environment.NewLine, results.Select(r => r.Report()).Take(20)));
        }

        /// <summary>
        /// The Cartesian fallback of every linear placement is that of the curve, and its Axis and RefDirection, when given, are the same directions
        /// in the coordinate system of PlacementRelTo (as IfcOpenShell reads them).
        /// </summary>
        internal static void AssertCartesianPositions(MemoryModel ifc)
        {
            var curves = new Core.Backends.Xbim.XbimAlignments();
            var scale = ifc.ModelFactors.OneMetre;
            foreach (var placement in ifc.Instances.OfType<IfcLinearPlacement>())
            {
                var expected = curves.Frame(placement);
                var actual = placement.CartesianPosition;
                AssertClose(expected.Origin, ((IfcCartesianPoint)actual.Location).Coordinates.Select(c => (double)c).ToArray(), 1e-5 * scale);
                AssertClose(expected.X, actual.RefDirection?.DirectionRatios.Select(c => (double)c).ToArray() ?? new[] { 1.0, 0, 0 }, 1e-7);
                AssertClose(expected.Z, actual.Axis?.DirectionRatios.Select(c => (double)c).ToArray() ?? new[] { 0, 0, 1.0 }, 1e-7);
                var linear = placement.RelativePlacement;
                if (linear.RefDirection != null) AssertClose(expected.X, Normal(linear.RefDirection.DirectionRatios.Select(c => (double)c).ToArray()), 1e-7);
                if (linear.Axis != null) AssertClose(expected.Z, Normal(linear.Axis.DirectionRatios.Select(c => (double)c).ToArray()), 1e-7);
            }
        }

        private static double[] Normal(double[] v)
        {
            var length = Math.Sqrt(v.Sum(c => c * c));
            return v.Select(c => c / length).ToArray();
        }

        internal static Dictionary<string, int> Counts(MemoryModel ifc) =>
            ifc.Instances.GroupBy(e => e.ExpressType.Name).OrderBy(g => g.Key).ToDictionary(g => g.Key, g => g.Count());

        private static (Project Project, string Path) ReadCopy(string path) => ((Project)IfcBackend.Reader.Read(path).Project.Copy(), path);

        private static string Write(Project project, string source, out IReadOnlyList<string> warnings, List<string> remarks = null)
        {
            var path = TestFiles.NewPath();
            warnings = IfcBackend.Writer.Write(new IfcHopperModel(project) { SourcePath = source }, path, null, remarks);
            return path;
        }

        /// <summary>Only the edited layout is rewritten: everything else keeps its entity, and the ids are those of the first write.</summary>
        [Fact]
        public void OtherLayoutsKeepTheirEntities()
        {
            var (project, source) = ReadCopy(Fixture);
            var edited = (Alignment)project.Alignments[0].Copy();
            edited.Name = "Edited";
            edited.SetLayouts(edited.Horizontal, OtherProfile(), edited.Cant);
            project.Alignments[0] = edited;
            var path = Write(project, source, out var warnings);
            Assert.Empty(warnings);

            using (MemoryModel before = MemoryModel.OpenRead(source), after = MemoryModel.OpenRead(path))
            {
                var alignment = after.Instances.OfType<IfcAlignment>().Single();
                Assert.Equal("Edited", (string)alignment.Name);
                Assert.Equal(before.Instances.OfType<IfcAlignment>().Single().EntityLabel, alignment.EntityLabel);
                foreach (var kind in new[] { typeof(IfcAlignmentHorizontal), typeof(IfcAlignmentCant), typeof(IfcAlignmentHorizontalSegment), typeof(IfcAlignmentCantSegment), typeof(IfcAlignmentVertical), typeof(IfcGradientCurve), typeof(IfcReferent) })
                    Assert.Equal(Labels(before, kind), Labels(after, kind));
                Assert.Empty(Labels(before, typeof(IfcAlignmentVerticalSegment)).Intersect(Labels(after, typeof(IfcAlignmentVerticalSegment))));
                Assert.Equal(4, Labels(after, typeof(IfcAlignmentVerticalSegment)).Count);
                AssertCartesianPositions(after);
            }
            var read = IfcBackend.Reader.Read(path).Project;
            var signals = TestModel.Descendants(read).OfType<Element>().Where(e => e.IfcClass == "IfcSignal").ToList();
            var old = TestModel.Descendants(project).OfType<Element>().Where(e => e.IfcClass == "IfcSignal").ToDictionary(e => e.GlobalId);
            Assert.Equal(2, signals.Count);
            foreach (var signal in signals)
            {
                var linear = old[signal.GlobalId].Placement.Linear;
                AssertSame(LinearPlacement.Place(edited, linear.DistanceAlong, linear.OffsetLateral, linear.OffsetVertical, linear.Axes, linear.FollowsCant), signal.Placement, 5e-5);
            }
        }

        private static List<int> Labels(MemoryModel ifc, Type type) => ifc.Instances.Where(type.IsInstanceOfType).Select(e => e.EntityLabel).OrderBy(l => l).ToList();

        /// <summary>Layouts with the values of the file are no edit, and an edit that is written again gives the same file.</summary>
        [Fact]
        public void RepeatedEdits_GiveTheSameFile()
        {
            var first = WriteObjects(NewAlignment("HVC"), "mm");
            var (project, _) = ReadCopy(first);
            var alignment = (Alignment)project.Alignments[0].Copy();
            project.Alignments[0] = alignment;
            alignment.SetLayouts(Curves(), Profile(), Cant());
            Assert.Equal(Entities(first), Entities(Write(project, first, out _)));

            alignment.SetLayouts(OtherCurves(), OtherProfile(), OtherCant());
            string one = Write(project, first, out _), two = Write(project, first, out _);
            Assert.Equal(Entities(one), Entities(two));
            string[] Ids(string path)
            {
                using (var ifc = MemoryModel.OpenRead(path)) return ifc.Instances.OfType<IfcObjectDefinition>().Where(o => !(o is IfcProject)).Select(o => (string)o.GlobalId).OrderBy(i => i, StringComparer.Ordinal).ToArray();
            }
            // The segments take over the ids of the ones they replace: both layouts have ids derived from that of the alignment.
            Assert.All(Ids(two).Where(id => !Ids(first).Contains(id)), id => Assert.Fail(id));
        }

        private static string[] Entities(string path) => System.IO.File.ReadAllLines(path).Where(l => l.StartsWith("#")).ToArray();

        /// <summary>Solids and other curves along the line refer to its curve, also when that is another entity after the edit.</summary>
        [Theory]
        [InlineData("H", "hv")]
        [InlineData("HVC", "h")]
        [InlineData("HVC", "HVc")]
        public void SolidsAlongTheLine_FollowIt(string start, string edit)
        {
            var source = WriteObjects(NewAlignment(start), "m");
            var path = TestFiles.NewPath();
            using (var ifc = MemoryModel.OpenRead(source))
            {
                using (var transaction = ifc.BeginTransaction("Solid"))
                {
                    var curve = (IfcCurve)ifc.Instances.OfType<IfcAlignment>().Single().Representation.Representations.First(r => r.RepresentationIdentifier == "Axis").Items[0];
                    var bench = ifc.Instances.OfType<IfcElement>().Single(p => p.Name == "Bench");
                    var body = bench.Representation.Representations.Single(r => r.RepresentationIdentifier == "Body");
                    body.Items.Clear();
                    body.RepresentationType = "AdvancedSweptSolid";
                    body.Items.Add(ifc.Instances.New<IfcSectionedSolidHorizontal>(s =>
                    {
                        s.Directrix = curve;
                        foreach (var distance in new[] { 10.0, 30 })
                        {
                            s.CrossSections.Add(ifc.Instances.New<IfcRectangleProfileDef>(p =>
                            {
                                p.ProfileType = IfcProfileTypeEnum.AREA;
                                p.XDim = 2;
                                p.YDim = 1;
                            }));
                            s.CrossSectionPositions.Add(ifc.Instances.New<IfcAxis2PlacementLinear>(a => a.Location = ifc.Instances.New<IfcPointByDistanceExpression>(p =>
                            {
                                p.DistanceAlong = new Xbim.Ifc4x3.MeasureResource.IfcLengthMeasure(distance);
                                p.BasisCurve = curve;
                            })));
                        }
                    }));
                    transaction.Commit();
                }
                using (var stream = System.IO.File.Create(path)) ifc.SaveAsStep21(stream);
            }

            var (project, _) = ReadCopy(path);
            var edited = (Alignment)project.Alignments[0].Copy();
            var target = NewAlignment(edit);
            edited.SetLayouts(target.Horizontal, target.Vertical, target.Cant);
            project.Alignments[0] = edited;
            var read = IfcBackend.Reader.Read(Write(project, path, out var warnings)).Project;
            // A solid needs a line with heights.
            if (edit == "h") Assert.Contains("1 solid(s)", Assert.Single(warnings));
            else Assert.Empty(warnings);
            var solid = TestModel.Descendants(read).OfType<Element>().Single(e => e.Name == "Bench");
            var offset = solid.Placement.Origin;
            var middle = new double[3];
            var vertices = Assert.Single(solid.Geometry).Vertices;
            // The first section is a rectangle around the line at 10 m.
            for (int i = 0; i < 3; i++) middle[i] = vertices.Take(4).Average(v => v[i]) - offset[i];
            AssertClose(target.Path.PlacementAt(10).Origin, middle, 1e-3);
        }

        [Fact]
        public void ObjectsBeyondTheNewEnd_AreReported()
        {
            var (project, source) = ReadCopy(WriteObjects(NewAlignment("HV"), "m"));
            var edited = (Alignment)project.Alignments[0].Copy();
            edited.SetLayouts(HorizontalLayout.Create(0, 0, 0, new[] { ("LINE", 51.0, 0.0, 0.0) }), edited.Vertical, null);
            project.Alignments[0] = edited;
            Write(project, source, out var warnings);
            Assert.StartsWith("2 object(s) are now beyond the ends of alignment 'Track'", Assert.Single(warnings));
        }

        /// <summary>An object moved along the edited alignment, next to ones that only follow.</summary>
        [Fact]
        public void ObjectsCanMoveInTheSameEdit()
        {
            var (project, source) = ReadCopy(WriteObjects(NewAlignment("HV"), "mm"));
            var edited = (Alignment)project.Alignments[0].Copy();
            edited.SetLayouts(OtherCurves(), OtherProfile(), null);
            project.Alignments[0] = edited;
            var site = project.Sites[0] = (Site)project.Sites[0].Copy();
            var index = site.Elements.ToList().FindIndex(e => e.Name == "Plate");
            var plate = site.Elements[index] = (Element)site.Elements[index].Copy();
            var target = LinearPlacement.Place(edited, 20, 4);
            plate.MoveGeometry(plate.Placement, target);
            plate.Placement = target;

            var read = IfcBackend.Reader.Read(Write(project, source, out var warnings)).Project;
            Assert.Empty(warnings);
            AssertSame(target, TestModel.Descendants(read).OfType<Element>().Single(e => e.Name == "Plate").Placement, 1e-6);
            AssertSame(LinearPlacement.Place(edited, 50, 2, 0.5), TestModel.Descendants(read).OfType<Element>().Single(e => e.Name == "Post").Placement, 1e-6);
        }

        [Fact]
        public void Referents_AreEditedAddedAndDeleted()
        {
            var (project, source) = ReadCopy(Fixture);
            var alignment = (Alignment)project.Alignments[0].Copy();
            project.Alignments[0] = alignment;
            var kept = alignment.Referents.Take(5).Select(r => (Referent)r.Copy()).ToList();
            var ids = kept.Select(r => r.GlobalId).ToList();
            kept[2].Name = "Renamed";
            kept[3].SetStation(1234.5);
            kept[4] = new Referent("Moved", 12.5) { GlobalId = kept[4].GlobalId };
            var landmark = new Referent("New", 300);
            landmark.SetType("LANDMARK");
            kept.Insert(0, landmark);
            alignment.SetReferents(kept);
            alignment.SetStartStation(500);

            var path = Write(project, source, out var warnings);
            Assert.Empty(warnings);
            var read = IfcBackend.Reader.Read(path).Project.Alignments[0].Referents;
            Assert.Equal(6, read.Count);
            Assert.Equal(read.OrderBy(r => r.DistanceAlong).Select(r => r.Name), read.Select(r => r.Name));
            Assert.Equal(500, read[0].Station.Value, 1e-9);
            Assert.Equal(0, read[0].DistanceAlong.Value, 1e-9);
            Assert.Equal("Renamed", read.Single(r => r.GlobalId == ids[2]).Name);
            Assert.Equal(1234.5, read.Single(r => r.GlobalId == ids[3]).Station.Value, 1e-9);
            var moved = read.Single(r => r.GlobalId == ids[4]);
            Assert.Equal(("Moved", 12.5), (moved.Name, Math.Round(moved.DistanceAlong.Value, 9)));
            Assert.Equal("LANDMARK", read.Single(r => r.Name == "New").PredefinedType);
            using (MemoryModel before = MemoryModel.OpenRead(source), after = MemoryModel.OpenRead(path))
            {
                AssertCartesianPositions(after);
                AssertValid(after);
                // The signals stay related to the alignment, also when the referent that positioned them is gone.
                Assert.Equal(before.Instances.OfType<IfcRelPositions>().SelectMany(r => r.RelatedProducts).OfType<IfcElement>().Select(p => p.EntityLabel).Distinct().OrderBy(l => l),
                    after.Instances.OfType<IfcRelPositions>().SelectMany(r => r.RelatedProducts).OfType<IfcElement>().Select(p => p.EntityLabel).Distinct().OrderBy(l => l));
            }
        }

        [Fact]
        public void StartStation_IsAddedOrChanged()
        {
            var alignment = new Alignment("Track", Curves());
            alignment.SetStartStation(10);
            var id = Assert.Single(alignment.Referents).GlobalId;
            alignment.SetStartStation(20);
            Assert.Equal((id, 20.0), (Assert.Single(alignment.Referents).GlobalId, alignment.Referents[0].Station.Value));
        }

        /// <summary>Deleting an alignment leaves the objects along it where they are, without a trace of the alignment.</summary>
        [Theory]
        [InlineData("m")]
        [InlineData("mm")]
        public void DeletedAlignment_LeavesObjectsInPlace(string length)
        {
            var alignment = NewAlignment("HVC");
            var source = WriteObjects(alignment, length);
            var (project, _) = ReadCopy(source);
            project.Alignments.Clear();
            var remarks = new List<string>();
            var path = Write(project, source, out var warnings, remarks);
            Assert.StartsWith("3 object(s) placed along deleted alignment 'Track' keep their position", Assert.Single(warnings));
            Assert.Contains(remarks, r => r.StartsWith("Deleted 1 IfcAlignment, 1 IfcAlignmentCant"));

            var read = IfcBackend.Reader.Read(path).Project;
            Assert.Empty(read.Alignments);
            Assert.All(TestModel.Descendants(read).OfType<Element>(), e => Assert.Null(e.Placement.Linear));
            var old = TestModel.Descendants(IfcBackend.Reader.Read(source).Project).OfType<Element>().ToDictionary(e => e.Name);
            foreach (var element in TestModel.Descendants(read).OfType<Element>())
            {
                AssertSame(old[element.Name].Placement, element.Placement, 1e-7);
                AssertClose(old[element.Name].Geometry[0].Vertices[3], element.Geometry[0].Vertices[3], 1e-6);
            }
            using (var ifc = MemoryModel.OpenRead(path))
            {
                AssertValid(ifc);
                var left = Counts(ifc).Keys.Where(name => name.Contains("Alignment") || name.Contains("Linear") || name.Contains("Curve") || name.Contains("Spiral") || name.Contains("Segment") ||
                    name == "IfcReferent" || name == "IfcRelPositions" || name == "IfcRelNests" || name == "IfcPointByDistanceExpression" || name == "IfcClothoid" || name == "IfcCircle" || name == "IfcLine" || name == "IfcVector");
                Assert.Empty(left);
            }
        }

        [Fact]
        public void DeletedAlignmentOfAnotherTool_LeavesObjectsInPlace()
        {
            var (project, source) = ReadCopy(Fixture);
            var old = TestModel.Descendants(IfcBackend.Reader.Read(source).Project).OfType<Element>().ToDictionary(e => e.GlobalId);
            project.Alignments.Clear();
            var read = IfcBackend.Reader.Read(Write(project, source, out var warnings)).Project;
            Assert.Contains("2 object(s)", Assert.Single(warnings));
            Assert.Empty(read.Alignments);
            foreach (var element in TestModel.Descendants(read).OfType<Element>()) AssertSame(old[element.GlobalId].Placement, element.Placement, 1e-7);
        }

        /// <summary>An object moves from a deleted alignment to a new one, with its part.</summary>
        [Fact]
        public void ObjectsCanMoveFromADeletedAlignment()
        {
            var (project, source) = ReadCopy(WriteObjects(NewAlignment("HV"), "m"));
            var other = new Alignment("Other", OtherCurves(), OtherProfile());
            project.Alignments.Clear();
            project.Alignments.Add(other);
            var site = project.Sites[0] = (Site)project.Sites[0].Copy();
            var index = site.Elements.ToList().FindIndex(e => e.Name == "Post");
            var post = site.Elements[index] = (Element)site.Elements[index].Copy();
            var target = LinearPlacement.Place(other, 30);
            post.MoveGeometry(post.Placement, target);
            post.Placement = target;

            var path = Write(project, source, out _);
            var read = TestModel.Descendants(IfcBackend.Reader.Read(path).Project).OfType<Element>().ToDictionary(e => e.Name);
            AssertSame(target, read["Post"].Placement, 1e-6);
            AssertSame(target.WithLinear(null).Compose(Placement.Translation(0, 0, 2)), read["Arm"].Placement, 1e-6);
            Assert.Equal(other.GlobalId, read["Post"].Placement.Linear.AlignmentId);
            using (var ifc = MemoryModel.OpenRead(path)) AssertValid(ifc);
        }

        [Fact]
        public void NewAlignmentWithTheIdOfAnExistingOne_ReplacesIt()
        {
            var (project, source) = ReadCopy(WriteObjects(NewAlignment("HVC"), "mm"));
            var expected = NewAlignment("hv", project.Alignments[0].GlobalId);
            expected.Name = "Replacement";
            project.Alignments[0] = expected;
            var read = IfcBackend.Reader.Read(Write(project, source, out var warnings)).Project;
            Assert.Empty(warnings);
            Assert.Equal("Replacement", Assert.Single(read.Alignments).Name);
            AssertSameLine(expected.Path, read.Alignments[0].Path, 1e-5);
            AssertObjects(expected, read);
        }

        /// <summary>Two profiles on one horizontal layout: the child alignment has only a vertical layout, and its curve is based on that of the parent.</summary>
        internal static string WriteChildAlignment()
        {
            var parent = NewAlignment("HV");
            var child = new Alignment("Child", Curves(), OtherProfile());
            var project = NewProject("m");
            var site = new Site("Site");
            site.Elements.Add(new Element("On parent", "IfcBuildingElementProxy") { Placement = LinearPlacement.Place(parent, 100) });
            site.Elements.Add(new Element("On child", "IfcBuildingElementProxy") { Placement = LinearPlacement.Place(child, 100) });
            project.Sites.Add(site);
            project.Alignments.Add(parent);
            project.Alignments.Add(child);
            var path = TestFiles.NewPath();
            using (var ifc = MemoryModel.OpenRead(AlignmentWriteTests.Write(project)))
            {
                using (var transaction = ifc.BeginTransaction("Child"))
                {
                    IfcAlignment Find(string name) => ifc.Instances.OfType<IfcAlignment>().Single(a => a.Name == name);
                    IfcAlignment a = Find("Track"), b = Find("Child");
                    var layout = b.IsNestedBy.SelectMany(r => r.RelatedObjects).OfType<IfcAlignmentHorizontal>().Single();
                    foreach (var segment in layout.IsNestedBy.SelectMany(r => r.RelatedObjects).Cast<IfcAlignmentSegment>().ToList())
                    {
                        var shape = segment.Representation;
                        foreach (var item in shape.Representations[0].Items.ToList()) ifc.Delete(item);
                        ifc.Delete(shape.Representations[0]);
                        ifc.Delete(shape);
                        ifc.Delete(segment);
                    }
                    foreach (var relation in layout.IsNestedBy.ToList()) ifc.Delete(relation);
                    ifc.Delete(layout);
                    IfcGradientCurve Gradient(IfcAlignment alignment) => (IfcGradientCurve)alignment.Representation.Representations.SelectMany(r => r.Items).First(i => i is IfcGradientCurve);
                    var plan = Gradient(b).BaseCurve;
                    Gradient(b).BaseCurve = Gradient(a).BaseCurve;
                    ifc.Delete(b.Representation.Representations.Single(r => r.RepresentationIdentifier == "FootPrint"));
                    ifc.Delete(plan);
                    ifc.Instances.OfType<IfcRelAggregates>().Single(r => r.RelatedObjects.Contains(b)).RelatedObjects.Remove(b);
                    ifc.Instances.New<IfcRelAggregates>(r =>
                    {
                        r.GlobalId = GlobalIds.New();
                        r.RelatingObject = a;
                        r.RelatedObjects.Add(b);
                    });
                    transaction.Commit();
                }
                using (var stream = System.IO.File.Create(path)) ifc.SaveAsStep21(stream);
            }
            return path;
        }

        [Fact]
        public void ChildAlignment_FollowsTheHorizontalLayoutOfItsParent()
        {
            var (project, source) = ReadCopy(WriteChildAlignment());
            var parent = (Alignment)project.Alignments[0].Copy();
            project.Alignments[0] = parent;
            parent.SetLayouts(OtherCurves(), parent.Vertical, null);
            // The heights of the child change in the same edit.
            var child = (Alignment)parent.Alignments[0].Copy();
            child.SetLayouts(child.Horizontal, Profile(), null);
            parent.Alignments[0] = child;

            var read = IfcBackend.Reader.Read(Write(project, source, out var warnings)).Project;
            Assert.Empty(warnings);
            var expected = new Alignment("Child", OtherCurves(), Profile());
            Assert.Empty(read.Alignments[0].Alignments[0].PathWarnings);
            AssertSameLine(expected.Path, read.Alignments[0].Alignments[0].Path, 1e-6);
            AssertSame(expected.Path.PlacementAt(100), TestModel.Descendants(read).OfType<Element>().Single(e => e.Name == "On child").Placement, 1e-6);

            child.SetLayouts(Curves(50), Profile(), null);
            Assert.Contains("horizontal layout of its parent", Assert.Throws<NotSupportedException>(() => Write(project, source, out _)).Message);
        }

        /// <summary>A child added to an alignment of a file uses the horizontal curve that is in the file; the rest of the file stays.</summary>
        [Fact]
        public void NewChildAlignment_IsAddedToAnAlignmentOfTheFile()
        {
            var (project, source) = ReadCopy(WriteObjects(NewAlignment("HV"), "mm"));
            var parent = project.Alignments[0] = (Alignment)project.Alignments[0].Copy();
            var child = parent.AddChild(new Alignment("Child", AlignmentWriteTests.ChildProfile()));
            var site = project.Sites[0];
            site.Elements.Add(new Element("On new child", "IfcBuildingElementProxy") { Placement = LinearPlacement.Place(child, 120, -1) });

            var path = Write(project, source, out var warnings);
            Assert.Empty(warnings);
            var read = IfcBackend.Reader.Read(path).Project;
            var readChild = Assert.Single(read.Alignments[0].Alignments);
            Assert.Empty(readChild.PathWarnings);
            AssertSameLine(new Alignment("Expected", Curves(), AlignmentWriteTests.ChildProfile()).Path, readChild.Path, 1e-6);
            var element = TestModel.Descendants(read).OfType<Element>().Single(e => e.Name == "On new child");
            Assert.Equal(readChild.GlobalId, element.Placement.Linear.AlignmentId);
            using (var ifc = MemoryModel.OpenRead(path))
            {
                Assert.Single(ifc.Instances.OfType<IfcAlignmentHorizontal>());
                Assert.Single(ifc.Instances.OfType<IfcGradientCurve>().Select(g => g.BaseCurve.EntityLabel).Distinct());
                AssertValid(ifc);
            }
        }

        [Fact]
        public void DeletedChildAlignment_LeavesItsParentAlone()
        {
            var (project, source) = ReadCopy(WriteChildAlignment());
            var parent = project.Alignments[0] = (Alignment)project.Alignments[0].Copy();
            var old = TestModel.Descendants(IfcBackend.Reader.Read(source).Project).OfType<Element>().ToDictionary(e => e.Name);
            parent.Alignments.Clear();
            var path = Write(project, source, out var warnings);
            Assert.Contains("1 object(s) placed along deleted alignment 'Child'", Assert.Single(warnings));
            var read = IfcBackend.Reader.Read(path).Project;
            Assert.Empty(Assert.Single(read.Alignments).Alignments);
            AssertSameLine(NewAlignment("HV").Path, read.Alignments[0].Path, 1e-6);
            var elements = TestModel.Descendants(read).OfType<Element>().ToDictionary(e => e.Name);
            Assert.NotNull(elements["On parent"].Placement.Linear);
            Assert.Null(elements["On child"].Placement.Linear);
            foreach (var element in elements.Values) AssertSame(old[element.Name].Placement, element.Placement, 1e-7);
            using (var ifc = MemoryModel.OpenRead(path))
            {
                Assert.Single(ifc.Instances.OfType<IfcGradientCurve>());
                AssertValid(ifc);
            }
        }

        /// <summary>A line given as a polyline cannot carry heights: it is replaced by curves of the layouts, and the objects follow.</summary>
        [Fact]
        public void PolylineBecomesTheCurveOfTheLayouts()
        {
            var source = WriteObjects(NewAlignment("H"), "m");
            var path = TestFiles.NewPath();
            using (var ifc = MemoryModel.OpenRead(source))
            {
                using (var transaction = ifc.BeginTransaction("Polyline"))
                {
                    var alignment = ifc.Instances.OfType<IfcAlignment>().Single();
                    var plan = ifc.Instances.OfType<IfcCompositeCurve>().Single();
                    var polyline = ifc.Instances.New<IfcPolyline>(p =>
                    {
                        foreach (var (x, y) in new[] { (0.0, 0.0), (300, 0) }) p.Points.Add(ifc.Instances.New<IfcCartesianPoint>(c => c.SetXY(x, y)));
                    });
                    foreach (var point in ifc.Instances.OfType<IfcPointByDistanceExpression>().ToList()) point.BasisCurve = polyline;
                    // Like a file of other software along the new line: no Cartesian positions, upright objects without directions, and the plate
                    // turned to the left of the line (+X), given as a direction of the alignment.
                    foreach (var linear in ifc.Instances.OfType<IfcLinearPlacement>().ToList())
                    {
                        linear.CartesianPosition = null;
                        linear.RelativePlacement.Axis = null;
                        linear.RelativePlacement.RefDirection = null;
                    }
                    var plate = (IfcLinearPlacement)ifc.Instances.OfType<IfcProduct>().Single(p => p.Name == "Plate").ObjectPlacement;
                    plate.RelativePlacement.Axis = ifc.Instances.New<IfcDirection>(d => d.SetXYZ(0, 0, 1));
                    plate.RelativePlacement.RefDirection = ifc.Instances.New<IfcDirection>(d => d.SetXYZ(0, 1, 0));
                    var axis = alignment.Representation.Representations.Single();
                    axis.Items.Clear();
                    axis.Items.Add(polyline);
                    ifc.Delete(plan);
                    foreach (var relation in alignment.IsNestedBy.Where(r => r.RelatedObjects.Any(o => o is IfcAlignmentHorizontal)).ToList()) ifc.Delete(relation);
                    foreach (var layout in ifc.Instances.OfType<IfcAlignmentHorizontal>().ToList()) ifc.Delete(layout);
                    transaction.Commit();
                }
                using (var stream = System.IO.File.Create(path)) ifc.SaveAsStep21(stream);
            }
            var (project, _) = ReadCopy(path);
            var edited = (Alignment)project.Alignments[0].Copy();
            Assert.Null(edited.Horizontal);
            Assert.Contains("no horizontal layout", Assert.Throws<ArgumentException>(() => edited.SetLayouts(null, Profile(), null)).Message);
            edited.SetLayouts(Curves(), Profile(), null);
            project.Alignments[0] = edited;
            var written = Write(project, path, out var warnings);
            Assert.Empty(warnings);
            AssertObjects(NewAlignment("HV", edited.GlobalId), IfcBackend.Reader.Read(written).Project);
            using (var ifc = MemoryModel.OpenRead(written)) Assert.Empty(ifc.Instances.OfType<IfcPolyline>());
        }

        [Fact]
        public void ConversionOfAnEditedAlignment_WarnsThatObjectsStay()
        {
            var (project, source) = ReadCopy(WriteObjects(NewAlignment("H"), "m"));
            var edited = (Alignment)project.Alignments[0].Copy();
            edited.SetLayouts(OtherCurves(), null, null);
            project.Alignments[0] = edited;
            var warnings = IfcBackend.Writer.Write(new IfcHopperModel(project) { SourcePath = source }, TestFiles.NewPath(), IfcSchema.Ifc4);
            Assert.Contains(warnings, w => w.Contains("'Track'") && w.Contains("before the edit"));
        }
    }
}
