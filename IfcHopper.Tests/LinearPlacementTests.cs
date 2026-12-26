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
using Xbim.Ifc4x3.RepresentationResource;
using Xbim.IO.Memory;
using Xunit;

// These tests also cover ProductDefinition.Geometry, the obsolete mesh view of Body, which scripts written before 1.2 still use.
#pragma warning disable CS0618
namespace IfcHopper.Tests
{
    /// <summary>
    /// Objects placed along an alignment: read, placed, moved and written to the file that has the alignment. Also alignments stored in a
    /// spatial object. The public fixture has two signals on the gradient curve under an alignment with cant.
    /// </summary>
    public class LinearPlacementTests
    {
        private static readonly string Fixture = TestFiles.PublicFixture("linear-placement-of-signal.ifc");

        [Fact]
        public void Signal_IsReadWithItsPositionOnTheAlignment()
        {
            var model = IfcBackend.Reader.Read(Fixture);
            var signal = Signal(model.Project);
            var linear = signal.Placement.Linear;

            Assert.Equal(353.1, linear.DistanceAlong, 1e-9);
            Assert.Equal(3, linear.OffsetLateral, 1e-9);
            Assert.Equal(2.5, linear.OffsetVertical, 1e-9);
            Assert.Null(linear.Axes);
            Assert.False(linear.FollowsCant);
            Assert.Same(model.Project.Alignments[0], linear.Alignment);
            AssertSame(signal.Placement, LinearPlacement.Place(linear.Alignment, 353.1, 3, 2.5), 1e-9);
        }

        [Fact]
        public void Place_FollowsCantOnlyWhenAsked()
        {
            var alignment = IfcBackend.Reader.Read(Fixture).Project.Alignments[0];
            Placement upright = LinearPlacement.Place(alignment, 500), tilted = LinearPlacement.Place(alignment, 500, followCant: true);

            AssertClose(new[] { 0, 0, 1.0 }, upright.ZAxis, 1e-12);
            AssertSame(alignment.Path.PlacementAt(500), tilted, 1e-12);
            Assert.True(tilted.Linear.FollowsCant);
            // The right rail is 60 mm higher here. The lateral offset stays horizontal.
            Assert.Equal(-0.06 / 1.435, tilted.YAxis[2], 1e-4);
            Assert.Equal(tilted.Origin[2], LinearPlacement.Place(alignment, 500, 10, followCant: true).Origin[2], 1e-12);

            var turned = LinearPlacement.Place(alignment, 500, axes: new Placement(new[] { 7.0, 8, 9 }, new[] { 0, 1.0, 0 }, new[] { 0, 0, 1.0 }));
            AssertClose(upright.Origin, turned.Origin, 1e-12);
            AssertClose(upright.YAxis, turned.XAxis, 1e-12);
        }

        [Fact]
        public void Place_RefusesAnAlignmentWithoutALine()
        {
            Assert.Throws<InvalidOperationException>(() => LinearPlacement.Place(new Alignment("Empty"), 10));
            Assert.Throws<ArgumentException>(() => LinearPlacement.Place(IfcBackend.Reader.Read(Fixture).Project.Alignments[0], double.NaN));
        }

        [Fact]
        public void PlacementsDerivedFromALinearOne_AreFree()
        {
            var placement = Signal(IfcBackend.Reader.Read(Fixture).Project).Placement;
            Assert.Null(placement.RelativeTo(Placement.World).Linear);
            Assert.Null(Placement.World.Compose(placement).Linear);
        }

        /// <summary>The object moves with its geometry, stays linked, and the replaced entities do not stay behind.</summary>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void MovedSignal_IsWrittenAsLinearPlacement(bool followCant)
        {
            var model = IfcBackend.Reader.Read(Fixture);
            var (project, signal) = Edit(model, Signal);
            var axes = new Placement(new double[3], new[] { -1.0, 0, 0 }, new[] { 0, 0, 1.0 });
            var target = LinearPlacement.Place(project.Alignments[0], 480, -2, 1.5, axes, followCant);
            var expected = signal.Geometry[0].Vertices.Select(v => target.PointToWorld(signal.Placement.PointToLocal(v))).ToList();
            signal.MoveGeometry(signal.Placement, target);
            signal.Placement = target;
            var path = Write(model, project);

            var read = Signal(IfcBackend.Reader.Read(path).Project);
            AssertSame(target, read.Placement, 1e-9);
            Assert.Equal(480, read.Placement.Linear.DistanceAlong, 1e-9);
            Assert.Equal(-2, read.Placement.Linear.OffsetLateral, 1e-9);
            Assert.Equal(1.5, read.Placement.Linear.OffsetVertical, 1e-9);
            Assert.Equal(followCant, read.Placement.Linear.FollowsCant);
            AssertClose(new[] { -1.0, 0, 0 }, read.Placement.Linear.Axes.XAxis, 1e-12);
            for (int i = 0; i < expected.Count; i++) AssertClose(expected[i], read.Geometry[0].Vertices[i], 1e-6);

            using (MemoryModel before = MemoryModel.OpenRead(Fixture), after = MemoryModel.OpenRead(path))
            {
                var placement = (IfcLinearPlacement)Product(after, read.GlobalId).ObjectPlacement;
                Assert.Equal(followCant, ((IfcPointByDistanceExpression)placement.RelativePlacement.Location).BasisCurve is IfcSegmentedReferenceCurve);
                Assert.Same(after.Instances.OfType<IfcAlignment>().Single().ObjectPlacement, placement.PlacementRelTo);
                // The alignment is at the origin of the file, so the fallback position is the world position.
                AssertClose(target.Origin, ((IfcCartesianPoint)placement.CartesianPosition.Location).Coordinates.Select(c => (double)c).ToArray(), 1e-9);
                AssertClose(target.XAxis, placement.CartesianPosition.RefDirection.DirectionRatios.Select(c => (double)c).ToArray(), 1e-9);

                Assert.Equal(before.Instances.OfType<IfcLinearPlacement>().Count(), after.Instances.OfType<IfcLinearPlacement>().Count());
                Assert.Equal(before.Instances.OfType<IfcAxis2PlacementLinear>().Count(), after.Instances.OfType<IfcAxis2PlacementLinear>().Count());
                Assert.Equal(before.Instances.OfType<IfcPointByDistanceExpression>().Count(), after.Instances.OfType<IfcPointByDistanceExpression>().Count());
                Assert.Equal(before.Instances.OfType<IfcAxis2Placement3D>().Count(), after.Instances.OfType<IfcAxis2Placement3D>().Count());
                var positions = Assert.Single(after.Instances.OfType<IfcRelPositions>());
                Assert.Equal(before.Instances.OfType<IfcRelPositions>().Single().RelatedProducts.Count, positions.RelatedProducts.Count);
            }
        }

        [Fact]
        public void UnchangedLink_KeepsThePlacementEntity()
        {
            var model = IfcBackend.Reader.Read(Fixture);
            var (project, signal) = Edit(model, Signal);
            signal.Name = "Renamed";
            signal.Placement = LinearPlacement.Place(project.Alignments[0], 353.1, 3, 2.5);
            var path = Write(model, project);
            using (MemoryModel before = MemoryModel.OpenRead(Fixture), after = MemoryModel.OpenRead(path))
            {
                Assert.Equal("Renamed", Product(after, signal.GlobalId).Name);
                Assert.Equal(Product(before, signal.GlobalId).ObjectPlacement.EntityLabel, Product(after, signal.GlobalId).ObjectPlacement.EntityLabel);
            }
        }

        [Fact]
        public void FreePlacement_RemovesTheLink()
        {
            var model = IfcBackend.Reader.Read(Fixture);
            var (project, signal) = Edit(model, Signal);
            var target = Placement.Translation(10, 20, 30);
            signal.MoveGeometry(signal.Placement, target);
            signal.Placement = target;
            var path = Write(model, project);

            var read = Signal(IfcBackend.Reader.Read(path).Project);
            AssertSame(target, read.Placement, 1e-9);
            Assert.Null(read.Placement.Linear);
            using (var ifc = MemoryModel.OpenRead(path))
            {
                Assert.IsType<IfcLocalPlacement>(Product(ifc, read.GlobalId).ObjectPlacement);
                var positions = Assert.Single(ifc.Instances.OfType<IfcRelPositions>());
                Assert.Equal(24, positions.RelatedProducts.Count);
                Assert.DoesNotContain(positions.RelatedProducts, p => p.GlobalId == read.GlobalId);
            }
        }

        [Fact]
        public void NewObject_IsPlacedOnTheAlignment()
        {
            var model = IfcBackend.Reader.Read(Fixture);
            var (project, railway) = Edit(model, p => p.Sites[0].Facilities[0]);
            var target = LinearPlacement.Place(project.Alignments[0], 100, followCant: true);
            var sleeper = new Element("Sleeper", "IfcTrackElement") { Placement = target };
            // Without a placement of its own, a part takes over the position but not the link.
            sleeper.Parts.Add(new Element("Pad", "IfcDiscreteAccessory"));
            railway.Elements.Add(sleeper);
            var path = Write(model, project);

            var read = IfcBackend.Reader.Read(path).Project.Sites[0].Facilities[0].Elements.Single(e => e.Name == "Sleeper");
            AssertSame(target, read.Placement, 1e-9);
            Assert.Equal(100, read.Placement.Linear.DistanceAlong, 1e-12);
            AssertSame(target, read.Parts[0].Placement, 1e-9);
            Assert.Null(read.Parts[0].Placement.Linear);
            using (var ifc = MemoryModel.OpenRead(path))
                Assert.Contains(Assert.Single(ifc.Instances.OfType<IfcRelPositions>()).RelatedProducts, p => p.Name == "Sleeper");
        }

        [Fact]
        public void DeletedSignal_LeavesNoPlacementData()
        {
            var model = IfcBackend.Reader.Read(Fixture);
            var (project, railway) = Edit(model, p => p.Sites[0].Facilities[0]);
            railway.Elements.RemoveAt(0);
            var path = Write(model, project);
            using (MemoryModel before = MemoryModel.OpenRead(Fixture), after = MemoryModel.OpenRead(path))
            {
                Assert.Equal(before.Instances.OfType<IfcLinearPlacement>().Count() - 1, after.Instances.OfType<IfcLinearPlacement>().Count());
                Assert.Equal(before.Instances.OfType<IfcPointByDistanceExpression>().Count() - 1, after.Instances.OfType<IfcPointByDistanceExpression>().Count());
                Assert.Equal(before.Instances.OfType<IfcGradientCurve>().Count(), after.Instances.OfType<IfcGradientCurve>().Count());
            }
        }

        [Fact]
        public void AlignmentOfAnotherFile_IsRefused()
        {
            var other = IfcBackend.Reader.Read(WriteStraight()).Project.Alignments[0];
            var model = IfcBackend.Reader.Read(Fixture);
            var (project, signal) = Edit(model, Signal);
            signal.Placement = LinearPlacement.Place(other, 5);
            var error = Assert.Throws<ArgumentException>(() => Write(model, project));
            Assert.Contains("'Straight'", error.Message);
        }

        /// <summary>Files that cannot have the alignment get the object at the same position.</summary>
        [Theory]
        [InlineData(IfcSchema.Ifc2x3)]
        [InlineData(IfcSchema.Ifc4)]
        public void OlderSchemas_GetAFixedPosition(IfcSchema schema)
        {
            var target = LinearPlacement.Place(IfcBackend.Reader.Read(Fixture).Project.Alignments[0], 353.1, 3, 2.5);
            var path = TestFiles.NewPath();
            var warnings = IfcBackend.Writer.Write(TestModel.WithElements(new Element("Signal", "IfcBuildingElementProxy") { Placement = target }), path, schema);
            Assert.Contains("fixed position", Assert.Single(warnings));
            var read = TestModel.ElementsByName(path)["Signal"];
            AssertSame(target, read.Placement, 1e-9);
            Assert.Null(read.Placement.Linear);
        }

        /// <summary>A file in millimetres, with a straight alignment at (100, 200, 5) that runs along world Y and rises by 10 %.</summary>
        [Fact]
        public void MillimetreFile_PlacesRelativeToTheAlignment()
        {
            var model = IfcBackend.Reader.Read(WriteStraight());
            var (project, beam) = Edit(model, BeamOf);
            Assert.Empty(project.Alignments[0].PathWarnings);
            // Perpendicular to the line, the vertical offset of 1 m lies 0.1 / √1.01 m back along it and 1 / √1.01 m up.
            var norm = Math.Sqrt(1.01);
            AssertClose(new[] { 98.0, 230 - 0.1 / norm, 8 + 1 / norm }, LinearPlacement.Place(project.Alignments[0], 30, 2, 1).Origin, 1e-9);
            var target = LinearPlacement.Place(project.Alignments[0], 30, 2, 1, verticalDirection: VerticalOffsetDirection.StraightUp);
            AssertClose(new[] { 98.0, 230, 9 }, target.Origin, 1e-9);
            AssertClose(new[] { 0, 1.0, 0 }, target.XAxis, 1e-12);
            beam.Placement = target;
            var path = Write(model, project);

            var read = BeamOf(IfcBackend.Reader.Read(path).Project);
            AssertSame(target, read.Placement, 1e-9);
            Assert.Equal(30, read.Placement.Linear.DistanceAlong, 1e-9);
            Assert.Equal(1, read.Placement.Linear.OffsetVertical, 1e-9);
            Assert.Equal(VerticalOffsetDirection.StraightUp, read.Placement.Linear.VerticalDirection);
            // Parts and openings were placed relative to the beam, at 1 m and 2 m from it.
            AssertClose(target.PointToWorld(new[] { 1.0, 0, 0 }), read.Parts[0].Placement.Origin, 1e-9);
            AssertClose(target.PointToWorld(new[] { 2.0, 0, 0 }), read.Openings[0].Placement.Origin, 1e-9);
            using (var ifc = MemoryModel.OpenRead(path))
            {
                var placement = (IfcLinearPlacement)Product(ifc, beam.GlobalId).ObjectPlacement;
                var point = (IfcPointByDistanceExpression)placement.RelativePlacement.Location;
                Assert.Equal(30000, (double)(IfcLengthMeasure)point.DistanceAlong, 1e-6);
                Assert.Equal(2000, (double)point.OffsetLateral.Value, 1e-6);
                // Straight up: perpendicular to the line and along it.
                Assert.Equal(1000 / norm, (double)point.OffsetVertical.Value, 1e-6);
                Assert.Equal(100 / norm, (double)point.OffsetLongitudinal.Value, 1e-6);
                AssertClose(new[] { 30000.0, 2000, 4000 }, ((IfcCartesianPoint)placement.CartesianPosition.Location).Coordinates.Select(c => (double)c).ToArray(), 1e-6);
                var positions = Assert.Single(ifc.Instances.OfType<IfcRelPositions>());
                Assert.Equal(beam.GlobalId, (string)Assert.Single(positions.RelatedProducts).GlobalId);
            }

            // Free again: the relationship has no products left.
            model = IfcBackend.Reader.Read(path);
            (project, beam) = Edit(model, BeamOf);
            beam.Placement = Placement.Translation(1, 2, 3);
            path = Write(model, project);
            read = BeamOf(IfcBackend.Reader.Read(path).Project);
            AssertClose(new[] { 2.0, 2, 3 }, read.Parts[0].Placement.Origin, 1e-9);
            using (var ifc = MemoryModel.OpenRead(path))
            {
                Assert.Empty(ifc.Instances.OfType<IfcRelPositions>());
                Assert.Empty(ifc.Instances.OfType<IfcLinearPlacement>());
            }
        }

        /// <summary>Two signals using one placement entity: only the edited one moves.</summary>
        [Fact]
        public void SharedPlacement_MovesOnlyTheEditedObject()
        {
            var shared = Change(Fixture, ifc =>
            {
                var signals = ifc.Instances.OfType<IfcProduct>().Where(p => p.Name.ToString().StartsWith("Route Indicator")).ToList();
                signals[1].ObjectPlacement = signals[0].ObjectPlacement;
            });
            var model = IfcBackend.Reader.Read(shared);
            var (project, signal) = Edit(model, Signal);
            var old = signal.Placement;
            signal.Placement = LinearPlacement.Place(project.Alignments[0], 20);
            var read = IfcBackend.Reader.Read(Write(model, project)).Project;
            Assert.Equal(20, Signal(read).Placement.Linear.DistanceAlong, 1e-9);
            AssertSame(old, read.Sites[0].Facilities[0].Elements.Single(e => e.Name == "Route Indicator_02").Placement, 1e-9);
        }

        /// <summary>An object on the alignment stays there when its site moves, and new parts get their own world position.</summary>
        [Fact]
        public void MovedSite_LeavesObjectsOnTheAlignment()
        {
            var model = IfcBackend.Reader.Read(WriteStraight());
            var (project, beam) = Edit(model, BeamOf);
            var target = LinearPlacement.Place(project.Alignments[0], 30);
            beam.Placement = target;
            model = IfcBackend.Reader.Read(Write(model, project));

            (project, beam) = Edit(model, BeamOf);
            project.Sites[0].Placement = Placement.Translation(1000, 0, 0);
            beam.Parts.Add(new Element("New", "IfcPlate") { Placement = Placement.Translation(50, 60, 70) });
            var read = BeamOf(IfcBackend.Reader.Read(Write(model, project)).Project);
            AssertSame(target, read.Placement, 1e-9);
            AssertClose(new[] { 50.0, 60, 70 }, read.Parts.Single(p => p.Name == "New").Placement.Origin, 1e-9);
        }

        /// <summary>The alignment in the file was moved after the object was placed on it: the object follows, with a warning.</summary>
        [Fact]
        public void AlignmentThatDiffersFromTheFile_IsReported()
        {
            var old = IfcBackend.Reader.Read(Fixture).Project.Alignments[0];
            var changed = Change(Fixture, ifc =>
            {
                var position = (IfcAxis2Placement3D)((IfcLocalPlacement)ifc.Instances.OfType<IfcAlignment>().Single().ObjectPlacement).RelativePlacement;
                position.Location = ifc.Instances.New<IfcCartesianPoint>(p => p.Coordinates.AddRange(new IfcLengthMeasure[] { 0, 0, 1 }));
            });
            var model = IfcBackend.Reader.Read(changed);
            var (project, signal) = Edit(model, Signal);
            signal.Placement = LinearPlacement.Place(old, 200);
            var path = TestFiles.NewPath();
            Assert.Contains("another position", Assert.Single(IfcBackend.Writer.Write(new IfcHopperModel(project) { SourcePath = model.SourcePath }, path)));
            Assert.Equal(signal.Placement.Origin[2] + 1, Signal(IfcBackend.Reader.Read(path).Project).Placement.Origin[2], 1e-9);
        }

        /// <summary>Placed on the horizontal curve under the alignment: the missing height goes into the vertical offset.</summary>
        [Fact]
        public void ObjectOnTheHorizontalCurve_KeepsItsHeight()
        {
            var path = Change(Fixture, ifc =>
            {
                var signal = ifc.Instances.OfType<IfcLinearPlacement>().Select(p => p.RelativePlacement.Location).OfType<IfcPointByDistanceExpression>().Single(p => p.OffsetLateral == 3);
                signal.BasisCurve = ((IfcGradientCurve)signal.BasisCurve).BaseCurve;
            });
            var read = Signal(IfcBackend.Reader.Read(path).Project);
            Assert.Equal(2.5, read.Placement.Origin[2], 1e-9);
            var linear = read.Placement.Linear;
            AssertSame(read.Placement, LinearPlacement.Place(linear.Alignment, linear.DistanceAlong, linear.OffsetLateral, linear.OffsetVertical), 1e-9);
        }

        public enum Storage { Contained, Aggregated, None }

        [Theory]
        [InlineData(Storage.Contained)]
        [InlineData(Storage.Aggregated)]
        [InlineData(Storage.None)]
        public void AlignmentOutsideTheProject_IsReadWithAWarning(Storage storage)
        {
            var model = IfcBackend.Reader.Read(Misplaced(storage));
            var alignment = Assert.Single(model.Project.Alignments);
            Assert.Equal(1029.372, alignment.Path.Length, 0.001);
            Assert.Same(alignment, Signal(model.Project).Placement.Linear.Alignment);
            Assert.DoesNotContain(TestModel.Descendants(model.Project.Sites[0]), o => o is Alignment);
            Assert.Equal(new[] { model.Project.GlobalId }, IfcBackend.Reader.GetAncestorIds(alignment));

            var warning = Assert.Single(model.ReadWarnings, w => w.StartsWith("IfcAlignment"));
            Assert.Contains(storage == Storage.None ? "'Track alignment' (no parent)" : "'Track alignment' (in IfcRailway 'Default Railway Name')", warning);
            Assert.DoesNotContain(model.ReadWarnings, w => w.Contains("omitted"));
        }

        [Fact]
        public void ContainedAlignment_StaysWhereItIsWhenEdited()
        {
            var model = IfcBackend.Reader.Read(Misplaced(Storage.Contained));
            var (project, alignment) = Edit(model, p => p.Alignments[0]);
            alignment.Name = "Renamed";
            var (_, signal) = (project, Edit(project, Signal));
            signal.Placement = LinearPlacement.Place(alignment, 480);
            var path = Write(model, project);
            using (var ifc = MemoryModel.OpenRead(path))
            {
                var entity = Assert.Single(ifc.Instances.OfType<IfcAlignment>());
                Assert.Equal("Renamed", entity.Name);
                Assert.Equal("IfcRailway", Assert.Single(entity.ContainedInStructure).RelatingStructure.GetType().Name);
                Assert.Empty(entity.Decomposes);
            }
            Assert.Equal(480, Signal(IfcBackend.Reader.Read(path).Project).Placement.Linear.DistanceAlong, 1e-9);
        }

        [Theory]
        [InlineData(Storage.Contained)]
        [InlineData(Storage.Aggregated)]
        public void DeletingTheRailway_KeepsTheAlignmentStoredInIt(Storage storage)
        {
            var model = IfcBackend.Reader.Read(Misplaced(storage));
            var (project, site) = Edit(model, p => p.Sites[0]);
            site.Facilities.Clear();
            var path = TestFiles.NewPath();
            var remarks = new List<string>();
            Assert.Empty(IfcBackend.Writer.Write(new IfcHopperModel(project) { SourcePath = model.SourcePath }, path, null, remarks));
            Assert.Contains(remarks, r => r.StartsWith("1 alignment(s)"));

            var read = IfcBackend.Reader.Read(path);
            var alignment = Assert.Single(read.Project.Alignments);
            Assert.Equal(23, alignment.Referents.Count);
            AssertSame(model.Project.Alignments[0].Path.PlacementAt(300), alignment.Path.PlacementAt(300), 1e-9);
            Assert.DoesNotContain(read.ReadWarnings, w => w.StartsWith("IfcAlignment"));
        }

        private static Element Signal(Project project) => project.Sites[0].Facilities[0].Elements.Single(e => e.Name == "Route Indicator_01");

        private static Element BeamOf(Project project) => project.Sites[0].Elements[0];

        private static IfcProduct Product(MemoryModel ifc, string globalId) => ifc.Instances.OfType<IfcProduct>().Single(p => p.GlobalId == globalId);

        private static (Project Project, T Object) Edit<T>(IfcHopperModel model, Func<Project, T> find) where T : ModelObject
        {
            var project = (Project)model.Project.Copy();
            return (project, Edit(project, find));
        }

        /// <summary>Replaces an object of the copied project and its parents by copies, which can then be edited.</summary>
        private static T Edit<T>(Project project, Func<Project, T> find) where T : ModelObject
        {
            var wanted = find(project);
            T result = null;
            bool CopyPath(ModelObject parent)
            {
                for (int i = 0; i < parent.Children.Count; i++)
                {
                    var child = parent.Children[i];
                    if (child != wanted && !TestModel.Descendants(child).Contains(wanted)) continue;
                    var copy = parent.Children[i] = child.Copy();
                    if (child != wanted) return CopyPath(copy);
                    result = (T)copy;
                    return true;
                }
                return false;
            }
            Assert.True(CopyPath(project));
            return result;
        }

        private static string Write(IfcHopperModel model, Project project)
        {
            var path = TestFiles.NewPath();
            Assert.Empty(IfcBackend.Writer.Write(new IfcHopperModel(project) { SourcePath = model.SourcePath }, path));
            return path;
        }

        private static string Change(string source, Action<MemoryModel> change)
        {
            var path = TestFiles.NewPath();
            using (var ifc = MemoryModel.OpenRead(source))
            {
                using (var txn = ifc.BeginTransaction("Change"))
                {
                    change(ifc);
                    txn.Commit();
                }
                using (var stream = System.IO.File.Create(path)) ifc.SaveAsStep21(stream);
            }
            return path;
        }

        /// <summary>The public fixture with its alignment moved from the project to the railway, or left without a parent.</summary>
        private static string Misplaced(Storage storage) => Change(Fixture, ifc =>
        {
            var alignment = ifc.Instances.OfType<IfcAlignment>().Single();
            ifc.Delete(alignment.Decomposes.Single());
            var railway = ifc.Instances.OfType<IfcFacility>().Single();
            if (storage == Storage.Contained) railway.ContainsElements.Single().RelatedElements.Add(alignment);
            if (storage == Storage.Aggregated)
                ifc.Instances.New<IfcRelAggregates>(r => { r.GlobalId = GlobalIds.New(); r.RelatingObject = railway; r.RelatedObjects.Add(alignment); });
        });

        /// <summary>A millimetre file with a beam that has a part and an opening, and a straight alignment given as a 3D polyline.</summary>
        private static string WriteStraight()
        {
            var beam = new Element("Beam", "IfcBeam") { Placement = Placement.Translation(5, 5, 5) };
            beam.Parts.Add(new Element("Part", "IfcPlate") { Placement = Placement.Translation(6, 5, 5) });
            beam.Openings.Add(new Opening("Opening") { Placement = Placement.Translation(7, 5, 5) });
            var site = new Site("Site");
            site.Elements.Add(beam);
            var project = new Project("Project") { Units = new Units { Length = Units.Find(UnitKind.Length, "mm") } };
            project.Sites.Add(site);
            var path = TestFiles.NewPath();
            IfcBackend.Writer.Write(new IfcHopperModel(project), path, IfcSchema.Ifc4x3);
            return Change(path, ifc =>
            {
                var i = ifc.Instances;
                IfcCartesianPoint Point(params double[] values) => i.New<IfcCartesianPoint>(p => p.Coordinates.AddRange(values.Select(v => new IfcLengthMeasure(v))));
                var alignment = i.New<IfcAlignment>(a =>
                {
                    a.GlobalId = GlobalIds.New();
                    a.Name = "Straight";
                    a.ObjectPlacement = i.New<IfcLocalPlacement>(p => p.RelativePlacement = i.New<IfcAxis2Placement3D>(x =>
                    {
                        x.Location = Point(1e5, 2e5, 5e3);
                        x.Axis = i.New<IfcDirection>(d => d.DirectionRatios.AddRange(new IfcReal[] { 0, 0, 1 }));
                        x.RefDirection = i.New<IfcDirection>(d => d.DirectionRatios.AddRange(new IfcReal[] { 0, 1, 0 }));
                    }));
                    a.Representation = i.New<IfcProductDefinitionShape>(s => s.Representations.Add(i.New<IfcShapeRepresentation>(r =>
                    {
                        r.ContextOfItems = i.OfType<IfcGeometricRepresentationContext>().First();
                        r.RepresentationIdentifier = "Axis";
                        r.RepresentationType = "Curve3D";
                        r.Items.Add(i.New<IfcPolyline>(l => l.Points.AddRange(new[] { Point(0, 0, 0), Point(5e4, 0, 5e3) })));
                    })));
                });
                i.New<IfcRelAggregates>(r => { r.GlobalId = GlobalIds.New(); r.RelatingObject = i.OfType<IfcProject>().Single(); r.RelatedObjects.Add(alignment); });
            });
        }

        private static void AssertSame(Placement expected, Placement actual, double tolerance)
        {
            AssertClose(expected.Origin, actual.Origin, tolerance);
            AssertClose(expected.XAxis, actual.XAxis, tolerance);
            AssertClose(expected.ZAxis, actual.ZAxis, tolerance);
        }

        private static void AssertClose(double[] expected, double[] actual, double tolerance)
        {
            Assert.Equal(expected.Length, actual.Length);
            for (int i = 0; i < expected.Length; i++) Assert.Equal(expected[i], actual[i], tolerance);
        }
    }
}
