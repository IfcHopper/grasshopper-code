using System;
using System.Collections.Generic;
using System.Linq;
using IfcHopper.Core.IO;
using IfcHopper.Core.Model;
using Xbim.Ifc4x3.GeometricConstraintResource;
using Xbim.Ifc4x3.GeometryResource;
using Xbim.Ifc4x3.Kernel;
using Xbim.Ifc4x3.MeasureResource;
using Xbim.Ifc4x3.ProductExtension;
using Xbim.IO.Memory;
using Xunit;
using static IfcHopper.Tests.AlignmentEditTests;
using static IfcHopper.Tests.AlignmentWriteTests;

// These tests also cover ProductDefinition.Geometry, the obsolete mesh view of Body, which scripts written before 1.2 still use.
#pragma warning disable CS0618
namespace IfcHopper.Tests
{
    /// <summary>Move Model on models with alignments and objects placed along them.</summary>
    public class AlignmentMoveTests
    {
        private const double X = -400, Y = 250;

        private static readonly Placement Placed = new Placement(new[] { 400.0, -250, 5 }, new[] { 0.6, 0.8, 0 }, new[] { 0, 0, 1.0 });

        /// <summary>An alignment in a placement of its own, like those of files that keep survey coordinates out of the layouts.</summary>
        private static Alignment PlacedAlignment(string layouts)
        {
            var source = NewAlignment(layouts);
            var alignment = new Alignment("Track", source.Horizontal, source.Vertical, source.Cant) { Placement = Placed };
            alignment.AddReferents(new[] { new Referent("Sign", 70) { Placement = LinearPlacement.Place(alignment, 70, 3) } });
            alignment.AddStartStation(1000);
            return alignment;
        }

        private static string Save(IfcHopperModel model, out IReadOnlyList<string> warnings, List<string> remarks = null)
        {
            var path = TestFiles.NewPath();
            warnings = IfcBackend.Writer.Write(model, path, null, remarks);
            return path;
        }

        /// <summary>Everything in the moved project is that of the original, moved once, with the same links to the alignments.</summary>
        private static void AssertMoved(Project original, Project moved, double tolerance = 1e-6, double x = X, double y = Y)
        {
            double[] To(double[] p) => new[] { p[0] + x, p[1] + y, p[2] };
            void Same(Placement expected, Placement actual)
            {
                Assert.Equal(expected == null, actual == null);
                if (expected == null) return;
                AssertSame(new Placement(To(expected.Origin), expected.XAxis, expected.ZAxis), actual, tolerance);
                Assert.Equal(expected.Linear == null, actual.Linear == null);
                if (expected.Linear == null) return;
                Assert.True(expected.Linear.Matches(actual.Linear));
                // The link leads to the moved alignment: placing again gives the same position.
                var linear = actual.Linear;
                AssertSame(LinearPlacement.Place(linear.Alignment, linear.DistanceAlong, linear.OffsetLateral, linear.OffsetVertical, linear.Axes, linear.FollowsCant), actual, 5e-5);
            }
            var expectedObjects = TestModel.Descendants(original).ToList();
            var objects = TestModel.Descendants(moved).ToDictionary(o => o.GlobalId);
            Assert.Equal(expectedObjects.Count, objects.Count);
            foreach (var expected in expectedObjects)
            {
                var actual = objects[expected.GlobalId];
                if (!(expected is Alignment) || expected.Placement != null) Same(expected.Placement, actual.Placement);
                if (expected is Element element)
                {
                    var geometry = ((Element)actual).Geometry;
                    Assert.Equal(element.Geometry.Count, geometry.Count);
                    for (int i = 0; i < geometry.Count; i++)
                        foreach (var (a, b) in element.Geometry[i].Vertices.Zip(geometry[i].Vertices, (a, b) => (a, b))) AssertClose(To(a), b, tolerance);
                }
                if (expected is Alignment alignment)
                {
                    var other = (Alignment)actual;
                    Assert.Equal(alignment.PathWarnings, other.PathWarnings);
                    Assert.Equal(alignment.Path == null, other.Path == null);
                    for (int i = 0; alignment.Path != null && i <= 20; i++)
                        AssertClose(To(alignment.Path.PlacementAt(alignment.Path.Length * i / 20).Origin), other.Path.PlacementAt(alignment.Path.Length * i / 20).Origin, tolerance);
                    Assert.Equal(alignment.Referents.Select(r => (r.GlobalId, r.Name, r.Station)), other.Referents.Select(r => (r.GlobalId, r.Name, r.Station)));
                    foreach (var (a, b) in alignment.Referents.Zip(other.Referents, (a, b) => (a, b))) Same(a.Placement, b.Placement);
                }
            }
        }

        public static IEnumerable<object[]> Alignments() =>
            from length in new[] { "m", "mm" } from layouts in new[] { "H", "HV", "HVC" } from placed in new[] { true, false } select new object[] { length, layouts, placed };

        [Theory]
        [MemberData(nameof(Alignments))]
        public void AlignmentAndObjects_MoveOnce(string length, string layouts, bool placed)
        {
            var source = WriteObjects(placed ? PlacedAlignment(layouts) : NewAlignment(layouts), length, followsCant: layouts.Contains("C"));
            var model = IfcBackend.Reader.Read(source);
            var moved = ModelTranslation.Move(model, X, Y);
            var fresh = IfcBackend.Reader.Read(source).Project;
            AssertMoved(fresh, moved.Project);
            AssertMoved(fresh, model.Project, 1e-9, 0, 0);
            Assert.Same(moved.Project.Alignments[0], TestModel.Descendants(moved.Project).OfType<Element>().Single(e => e.Name == "Lamp").Placement.Linear.Alignment);

            var remarks = new List<string>();
            var written = Save(moved, out var warnings, remarks);
            Assert.Empty(warnings);
            Assert.Empty(remarks);
            AssertMoved(fresh, IfcBackend.Reader.Read(written).Project);
            using (var before = MemoryModel.OpenRead(source))
            using (var after = MemoryModel.OpenRead(written))
            {
                AssertValid(after);
                AssertCartesianPositions(after);
                Assert.Equal(Counts(before), Counts(after));
                // Objects along the line follow it: only the placement of the alignment changes.
                string[] Linear(MemoryModel ifc) => ifc.Instances.OfType<IfcLinearPlacement>().Select(p => p.ToString()).ToArray();
                Assert.Equal(Linear(before), Linear(after));
            }

            // Without geometry loaded, and back again.
            var back = Save(ModelTranslation.Move(IfcBackend.Reader.Read(written), -X, -Y), out warnings);
            Assert.Empty(warnings);
            AssertMoved(fresh, IfcBackend.Reader.Read(back).Project, 1e-6, 0, 0);
            AssertMoved(fresh, ModelTranslation.Move(ModelTranslation.Move(model, 1, 2), X - 1, Y - 2).Project);
        }

        [Theory]
        [InlineData(IfcSchema.Ifc4x3, true)]
        [InlineData(IfcSchema.Ifc4x3, false)]
        [InlineData(IfcSchema.Ifc4, true)]
        public void NewFile_HasTheMovedPositions(IfcSchema schema, bool placed)
        {
            // Read for its objects, then written as a new model without a source file.
            var alignment = placed ? PlacedAlignment("HVC") : NewAlignment("HVC");
            var project = NewProject("m");
            project.Alignments.Add(alignment);
            var site = new Site("Site");
            site.Elements.Add(new Element("Plate", "IfcBuildingElementProxy") { GlobalId = GlobalIds.New(), Placement = LinearPlacement.Place(alignment, 160, -1, 0, null, true) });
            project.Sites.Add(site);
            var moved = ModelTranslation.Move(new IfcHopperModel(project), X, Y);
            var expected = LinearPlacement.Place(alignment, 160, -1, 0, null, true);

            var path = TestFiles.NewPath();
            var warnings = IfcBackend.Writer.Write(moved, path, schema);
            var read = IfcBackend.Reader.Read(path).Project;
            var plate = TestModel.Descendants(read).OfType<Element>().Single();
            AssertSame(new Placement(new[] { expected.Origin[0] + X, expected.Origin[1] + Y, expected.Origin[2] }, expected.XAxis, expected.ZAxis), plate.Placement, 5e-5);
            if (schema == IfcSchema.Ifc4) return;
            Assert.Empty(warnings);
            Assert.Equal(alignment.GlobalId, plate.Placement.Linear.AlignmentId);
            AssertSameLine(moved.Project.Alignments[0].Path, read.Alignments[0].Path, 1e-6);
        }

        /// <summary>Layouts and referents edited before or after the move: both changes reach the file.</summary>
        [Theory]
        [InlineData(true, true)]
        [InlineData(true, false)]
        [InlineData(false, true)]
        [InlineData(false, false)]
        public void MoveAndLayoutEdit_AreBothWritten(bool placed, bool moveFirst)
        {
            var source = WriteObjects(placed ? PlacedAlignment("HVC") : NewAlignment("HVC"), "m");
            IfcHopperModel Edit(IfcHopperModel model)
            {
                var project = (Project)model.Project.Copy();
                var edited = (Alignment)project.Alignments[0].Copy();
                edited.SetLayouts(OtherCurves(), OtherProfile(), edited.Cant);
                edited.SetStartStation(500);
                project.Alignments[0] = edited;
                return model.CopyWithProject(project);
            }
            var read = IfcBackend.Reader.Read(source);
            var onlyEdited = IfcBackend.Reader.Read(Save(Edit(read), out var warnings)).Project;
            Assert.Empty(warnings);
            var written = Save(moveFirst ? Edit(ModelTranslation.Move(read, X, Y)) : ModelTranslation.Move(Edit(read), X, Y), out warnings);
            Assert.Empty(warnings);
            AssertMoved(onlyEdited, IfcBackend.Reader.Read(written).Project);
            using (var ifc = MemoryModel.OpenRead(written))
            {
                AssertValid(ifc);
                AssertCartesianPositions(ifc);
            }
        }

        [Fact]
        public void ChildAlignment_MovesOnce()
        {
            var source = WriteChildAlignment();
            var moved = ModelTranslation.Move(IfcBackend.Reader.Read(source), X, Y);
            AssertMoved(IfcBackend.Reader.Read(source).Project, moved.Project);
            var written = Save(moved, out var warnings);
            Assert.Empty(warnings);
            AssertMoved(IfcBackend.Reader.Read(source).Project, IfcBackend.Reader.Read(written).Project);
        }

        [Theory]
        [InlineData("linear-placement-of-signal.ifc")]
        [InlineData("segmented-reference-curve.ifc")]
        public void FilesOfOtherTools_MoveOnce(string name)
        {
            var source = TestFiles.PublicFixture(name);
            var moved = ModelTranslation.Move(IfcBackend.Reader.Read(source), X, Y);
            AssertMoved(IfcBackend.Reader.Read(source).Project, moved.Project);
            var written = Save(moved, out var warnings);
            Assert.Empty(warnings);
            AssertMoved(IfcBackend.Reader.Read(source).Project, IfcBackend.Reader.Read(written).Project);
            AssertPartsFollow(source, written);
        }

        /// <summary>The world positions of layouts, segments and referents, which are not objects of their own in the model.</summary>
        private static void AssertPartsFollow(string source, string written)
        {
            using (var before = MemoryModel.OpenRead(source))
            using (var after = MemoryModel.OpenRead(written))
            {
                var scale = before.ModelFactors.OneMetre;
                var old = new Core.Backends.Xbim.XbimAlignments();
                var now = new Core.Backends.Xbim.XbimAlignments();
                foreach (var part in before.Instances.OfType<IfcProduct>().Where(p => p.ObjectPlacement != null))
                {
                    var origin = old.Resolve(part.ObjectPlacement).Origin;
                    AssertClose(new[] { origin[0] + X * scale, origin[1] + Y * scale, origin[2] }, now.Resolve(((IfcProduct)after.Instances[part.EntityLabel]).ObjectPlacement).Origin, 1e-6 * scale);
                }
            }
        }

        private static string Change(string source, Action<MemoryModel, IfcAlignment> change)
        {
            var path = TestFiles.NewPath();
            using (var ifc = MemoryModel.OpenRead(source))
            {
                using (var transaction = ifc.BeginTransaction("Change"))
                {
                    change(ifc, ifc.Instances.OfType<IfcAlignment>().Single());
                    transaction.Commit();
                }
                using (var stream = System.IO.File.Create(path)) ifc.SaveAsStep21(stream);
            }
            return path;
        }

        private static IfcLocalPlacement Local(MemoryModel ifc, IfcObjectPlacement parent, double x, double y) => ifc.Instances.New<IfcLocalPlacement>(p =>
        {
            p.PlacementRelTo = parent;
            p.RelativePlacement = ifc.Instances.New<IfcAxis2Placement3D>(a => a.Location = ifc.Instances.New<IfcCartesianPoint>(c => c.Coordinates.AddRange(new IfcLengthMeasure[] { x, y, 0 })));
        });

        /// <summary>The site, alignment, layouts, segments and referents can be placed relative to anything; everything still moves once.</summary>
        [Theory]
        [InlineData("parts in world coordinates")]
        [InlineData("parts relative to the site")]
        [InlineData("alignment in the site")]
        [InlineData("objects in world coordinates")]
        [InlineData("no placements")]
        public void OtherPlacementTrees_MoveOnce(string tree)
        {
            var source = Change(WriteObjects(NewAlignment("HVC"), "m"), (ifc, alignment) =>
            {
                var site = ifc.Instances.OfType<IfcSite>().Single();
                var parts = ifc.Instances.OfType<IfcProduct>().Where(p => p is IfcLinearElement && !(p is IfcAlignment) || p is IfcAlignmentSegment).ToList();
                var linear = ifc.Instances.OfType<IfcLinearPlacement>().ToList();
                switch (tree)
                {
                    case "parts in world coordinates":
                        var world = Local(ifc, null, 0, 0);
                        foreach (var part in parts) part.ObjectPlacement = world;
                        break;
                    case "parts relative to the site":
                        foreach (var part in parts) part.ObjectPlacement = Local(ifc, site.ObjectPlacement, -10, -20);
                        break;
                    case "alignment in the site":
                        ((IfcLocalPlacement)alignment.ObjectPlacement).PlacementRelTo = site.ObjectPlacement;
                        var aggregates = ifc.Instances.OfType<IfcRelAggregates>().Single(r => r.RelatedObjects.Contains(alignment));
                        aggregates.RelatedObjects.Remove(alignment);
                        ifc.Instances.New<IfcRelContainedInSpatialStructure>(r =>
                        {
                            r.GlobalId = GlobalIds.New();
                            r.RelatingStructure = site;
                            r.RelatedElements.Add(alignment);
                        });
                        break;
                    case "objects in world coordinates":
                        foreach (var placement in linear) placement.PlacementRelTo = null;
                        break;
                    case "no placements":
                        foreach (var placement in linear) placement.PlacementRelTo = null;
                        foreach (var part in parts) part.ObjectPlacement = null;
                        alignment.ObjectPlacement = null;
                        break;
                }
            });
            var original = IfcBackend.Reader.Read(source).Project;
            var moved = ModelTranslation.Move(IfcBackend.Reader.Read(source), X, Y);
            AssertMoved(original, moved.Project);
            var written = Save(moved, out var warnings);
            Assert.Empty(warnings);
            AssertMoved(original, IfcBackend.Reader.Read(written).Project);
            AssertPartsFollow(source, written);
        }

        [Fact]
        public void PlacementOnALooseCurve_IsRefused()
        {
            var source = Change(WriteObjects(NewAlignment("H"), "m"), (ifc, alignment) =>
            {
                var line = ifc.Instances.New<IfcPolyline>(p => p.Points.AddRange(new[] { 0.0, 100.0 }.Select(x => ifc.Instances.New<IfcCartesianPoint>(c => c.SetXYZ(x, 0, 0)))));
                var plate = ifc.Instances.OfType<IfcElement>().Single(e => e.Name == "Plate");
                ((IfcPointByDistanceExpression)((IfcLinearPlacement)plate.ObjectPlacement).RelativePlacement.Location).BasisCurve = line;
            });
            var error = Assert.Throws<NotSupportedException>(() => ModelTranslation.Move(IfcBackend.Reader.Read(source), X, Y));
            Assert.Contains("'Plate' is placed along a curve", error.Message);
        }

        [Fact]
        public void PlacementSharedWithAnAlignment_IsRefused()
        {
            var source = Change(WriteObjects(NewAlignment("H"), "m"), (ifc, alignment) => ifc.Instances.OfType<IfcSite>().Single().ObjectPlacement = alignment.ObjectPlacement);
            Assert.Contains("shares its placement", Assert.Throws<NotSupportedException>(() => ModelTranslation.Move(IfcBackend.Reader.Read(source), X, Y)).Message);
        }
    }
}
