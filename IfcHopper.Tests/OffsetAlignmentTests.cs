using System;
using System.Collections.Generic;
using System.Linq;
using IfcHopper.Core.Geometry;
using IfcHopper.Core.IO;
using IfcHopper.Core.Model;
using Xbim.Common.Enumerations;
using Xbim.Common.ExpressValidation;
using Xbim.Ifc4x3.GeometricConstraintResource;
using Xbim.Ifc4x3.GeometryResource;
using Xbim.Ifc4x3.Kernel;
using Xbim.Ifc4x3.ProductExtension;
using Xbim.IO.Memory;
using Xunit;
using static IfcHopper.Tests.AlignmentWriteTests;

namespace IfcHopper.Tests
{
    /// <summary>Offset alignments: lines at offsets from their parent (IfcOffsetCurveByDistances), written, read back and edited.</summary>
    public class OffsetAlignmentTests
    {
        /// <summary>From 3 m to the left to 5 m and 0.2 m up between 200 and 300 m, then constant.</summary>
        private static AlignmentOffsets Widening() => new AlignmentOffsets(new[] { new OffsetPoint(200, 3), new OffsetPoint(300, 5, 0.2) });

        private static (Alignment Parent, Alignment Offset) Track(AlignmentOffsets offsets, bool heights = true)
        {
            var parent = new Alignment("Track", Curves(), heights ? Profile() : null, heights ? Cant() : null);
            var offset = parent.AddChild(new Alignment("Edge", offsets));
            return (parent, offset);
        }

        [Fact]
        public void Offsets_AreLinearBetweenTheirPointsAndConstantBeyond()
        {
            var offsets = Widening();
            Assert.Equal((3.0, 0.0), offsets.At(0));
            Assert.Equal((4.0, 0.1), (Math.Round(offsets.At(250).Lateral, 12), Math.Round(offsets.At(250).Vertical, 12)));
            Assert.Equal((5.0, 0.2), offsets.At(900));
            Assert.Throws<ArgumentException>(() => new AlignmentOffsets(new OffsetPoint[0]));
            Assert.Throws<ArgumentException>(() => new AlignmentOffsets(new[] { new OffsetPoint(10, 1), new OffsetPoint(10, 2) }));
            Assert.Throws<ArgumentException>(() => new AlignmentOffsets(new[] { new OffsetPoint(double.NaN, 1) }));
            Assert.True(AlignmentOffsets.Same(AlignmentOffsets.Constant(2), new AlignmentOffsets(new[] { new OffsetPoint(0, 2), new OffsetPoint(50, 2) })));
            Assert.False(AlignmentOffsets.Same(AlignmentOffsets.Constant(2), Widening()));
        }

        /// <summary>The line is the parent's without cant, moved horizontally and vertically; frames keep the parent's axes.</summary>
        [Fact]
        public void Line_IsThatOfTheParentMovedByTheOffsets()
        {
            var (parent, offset) = Track(Widening());
            Assert.Empty(offset.PathWarnings);
            Assert.True(offset.Path.IsOffset);
            Assert.False(offset.Path.HasCant);
            Assert.Equal(parent.Path.Length, offset.Path.Length, 9);
            Assert.Null(offset.Horizontal);
            Assert.Same(offset, Assert.Single(parent.Alignments));
            for (var d = -20.0; d <= parent.Path.Length + 20; d += 7.5)
            {
                var (lateral, vertical) = Widening().At(d);
                AssertSame(parent.Path.PlacementAt(d, lateral + 1, vertical - 0.5, cant: false), offset.Path.PlacementAt(d, 1, -0.5), 1e-9);
            }
        }

        [Theory]
        [InlineData(0.001)]
        [InlineData(0.0001)]
        public void Segments_FollowTheLineWithinTheTolerance(double tolerance)
        {
            var (_, offset) = Track(Widening());
            var segments = offset.Path.Segments(tolerance);
            Assert.Contains(segments, s => s.Kind == PathSegmentKind.Spline);
            for (int i = 1; i < segments.Count; i++) AssertClose(segments[i - 1].Points.Last(), segments[i].Points[0], 1e-9);
            foreach (var segment in segments.Where(s => s.EndDistance > s.StartDistance))
                for (int k = 0; k <= 16; k++)
                {
                    var d = segment.StartDistance + (segment.EndDistance - segment.StartDistance) * k / 16;
                    Assert.True(PathSegmentTests.Deviation(segment, d, offset.Path.PlacementAt(d).Origin) <= tolerance * 1.01, $"{segment.Kind} at {d}");
                }
        }

        /// <summary>A constant offset in plan keeps lines and arcs.</summary>
        [Fact]
        public void ConstantOffsetInPlan_KeepsLinesAndArcs()
        {
            var parent = new Alignment("Road", Curves());
            var offset = parent.AddChild(new Alignment("Kerb", AlignmentOffsets.Constant(-3.5)));
            var segments = offset.Path.Segments(0.001);
            Assert.Equal(parent.Path.Segments(0.001).Select(s => s.Kind), segments.Select(s => s.Kind));
        }

        [Fact]
        public void OffsetsBeyondTheCentreOfACurve_AreRefused()
        {
            // The curves turn left with a radius of 400 m and right with one of 300 m.
            var parent = new Alignment("Track", Curves());
            var error = Assert.Throws<ArgumentException>(() => parent.AddChild(new Alignment("Left", AlignmentOffsets.Constant(450))));
            Assert.Contains("reaches the centre", error.Message);
            Assert.Throws<ArgumentException>(() => parent.AddChild(new Alignment("Right", AlignmentOffsets.Constant(-350))));
            // Inside the left curve and outside the right one.
            Assert.NotNull(parent.AddChild(new Alignment("Fits", AlignmentOffsets.Constant(350))).Path);
            Assert.Throws<ArgumentException>(() => parent.Alignments[0].AddChild(new Alignment("Twice", AlignmentOffsets.Constant(1))));
        }

        [Fact]
        public void Alignment_IsWrittenAsAnOffsetCurveAndReadBack()
        {
            var (parent, offset) = Track(Widening());
            offset.SetType("Kerb");
            offset.AddReferents(new[] { new Referent("Gully", 120) { IdSeed = "g" } });
            var path = Write(Project(parent));

            var read = Assert.Single(IfcBackend.Reader.Read(path).Project.Alignments);
            var edge = Assert.Single(read.Alignments);
            Assert.Equal(("Edge", "Kerb", offset.GlobalId), (edge.Name, edge.ObjectType, edge.GlobalId));
            Assert.Empty(edge.PathWarnings);
            Assert.True(AlignmentOffsets.Same(Widening(), edge.Offsets));
            Assert.Null(edge.Horizontal);
            Assert.Null(edge.Vertical);
            AssertSameLine(offset.Path, edge.Path, 1e-6);
            var gully = Assert.Single(edge.Referents);
            Assert.Equal(120, gully.DistanceAlong.Value, 9);
            AssertSame(offset.Path.PlacementAt(120), gully.Placement, 1e-6);

            using (var model = MemoryModel.OpenRead(path))
            {
                var curve = model.Instances.OfType<IfcOffsetCurveByDistances>().Single();
                Assert.IsType<IfcGradientCurve>(curve.BasisCurve);
                Assert.Equal(2, curve.OffsetValues.Count);
                Assert.All(curve.OffsetValues, p => Assert.Same(curve.BasisCurve, p.BasisCurve));
                var entity = model.Instances.OfType<IfcAlignment>().Single(a => a.Name == "Edge");
                Assert.Equal("Track", (string)((IfcAlignment)Assert.Single(entity.Decomposes).RelatingObject).Name);
                var axis = Assert.Single(entity.Representation.Representations);
                Assert.Equal(("Axis", "Curve3D"), ((string)axis.RepresentationIdentifier, (string)axis.RepresentationType));
                Assert.Empty(entity.IsNestedBy.SelectMany(r => r.RelatedObjects).OfType<IfcAlignmentHorizontal>());
            }
        }

        /// <summary>Along a parent without heights the offset curve is 2D; vertical offsets cannot be written there.</summary>
        [Fact]
        public void PlanOnlyParent_GivesA2DCurve()
        {
            var (parent, _) = Track(AlignmentOffsets.Constant(2), heights: false);
            using (var model = MemoryModel.OpenRead(Write(Project(parent))))
            {
                Assert.IsType<IfcCompositeCurve>(model.Instances.OfType<IfcOffsetCurveByDistances>().Single().BasisCurve);
                Assert.Equal("Curve2D", (string)model.Instances.OfType<IfcAlignment>().Single(a => a.Name == "Edge").Representation.Representations.Single().RepresentationType);
            }

            var (raised, _) = Track(AlignmentOffsets.Constant(2, 0.1), heights: false);
            var warnings = IfcBackend.Writer.Write(new IfcHopperModel(Project(raised)), TestFiles.NewPath());
            Assert.Contains(warnings, w => w.Contains("'Edge' is not written") && w.Contains("no heights"));
        }

        [Fact]
        public void OffsetAlignmentOfTheProject_IsLeftOut()
        {
            var project = Project(new Alignment("Track", Curves()));
            project.Alignments.Add(new Alignment("Loose", AlignmentOffsets.Constant(2)));
            var warnings = IfcBackend.Writer.Write(new IfcHopperModel(project), TestFiles.NewPath());
            Assert.Contains(warnings, w => w.Contains("'Loose' is not written") && w.Contains("follows another alignment"));
        }

        /// <summary>Objects on an offset alignment are written along its parent, with the offsets added, and read back as placed along the parent.</summary>
        [Fact]
        public void ObjectsAlongAnOffsetAlignment_AreWrittenAlongItsParent()
        {
            var (parent, offset) = Track(Widening());
            var target = LinearPlacement.Place(offset, 250, 0.5, 0.1);
            var project = Project(parent);
            project.Sites.Add(new Site("Site"));
            project.Sites[0].Elements.Add(new Element("Post", "IfcBuildingElementProxy") { Placement = target });
            var path = Write(project);

            var read = IfcBackend.Reader.Read(path).Project;
            var post = read.Sites[0].Elements[0];
            AssertSame(target, post.Placement, 1e-6);
            var linear = post.Placement.Linear;
            Assert.Same(read.Alignments[0], linear.Alignment);
            Assert.Equal((250.0, 4.5, 0.2), (Math.Round(linear.DistanceAlong, 6), Math.Round(linear.OffsetLateral, 6), Math.Round(linear.OffsetVertical, 6)));
            using (var model = MemoryModel.OpenRead(path))
            {
                var positions = model.Instances.OfType<IfcRelPositions>().Single(r => r.RelatedProducts.Any(p => p.Name == "Post"));
                Assert.Equal("Edge", (string)((IfcAlignment)positions.RelatingPositioningElement).Name);
            }
        }

        [Fact]
        public void File_IsValidByTheSchema()
        {
            var (parent, offset) = Track(Widening());
            offset.AddStartStation(0);
            using (var ifc = MemoryModel.OpenRead(Write(Project(parent))))
            {
                var results = new Validator { ValidateLevel = ValidationFlags.All, CreateEntityHierarchy = true }.Validate(ifc).ToList();
                Assert.True(results.Count == 0, string.Join(Environment.NewLine, results.Select(r => r.Report()).Take(20)));
            }
        }

        /// <summary>A new offset alignment with the GlobalId of one in the file gives it other offsets.</summary>
        [Fact]
        public void Offsets_AreEditedInPlace()
        {
            var (parent, offset) = Track(Widening());
            var model = IfcBackend.Reader.Read(Write(Project(parent)));
            var project = (Project)model.Project.Copy();
            var track = project.Alignments[0] = (Alignment)project.Alignments[0].Copy();
            track.Alignments.Clear();
            var replaced = new Alignment("Edge", AlignmentOffsets.Constant(-2.5)) { GlobalId = offset.GlobalId };
            track.AddChild(replaced);
            var path = TestFiles.NewPath();
            Assert.Empty(IfcBackend.Writer.Write(new IfcHopperModel(project) { SourcePath = model.SourcePath }, path));

            var edge = IfcBackend.Reader.Read(path).Project.Alignments[0].Alignments.Single();
            Assert.Equal(offset.GlobalId, edge.GlobalId);
            Assert.True(AlignmentOffsets.Same(AlignmentOffsets.Constant(-2.5), edge.Offsets));
            AssertSame(model.Project.Alignments[0].Path.PlacementAt(100, -2.5, 0, cant: false), edge.Path.PlacementAt(100), 1e-6);
            using (var ifc = MemoryModel.OpenRead(path))
            {
                Assert.Single(ifc.Instances.OfType<IfcOffsetCurveByDistances>());
                Assert.Single(ifc.Instances.OfType<IfcPointByDistanceExpression>(), p => p.OffsetLateral.HasValue && Math.Abs((double)p.OffsetLateral.Value + 2.5) < 1e-9);
            }
        }

        /// <summary>When the parent's layouts change in place, the offset curve follows its new line.</summary>
        [Fact]
        public void OffsetAlignment_FollowsAnEditedParent()
        {
            var (parent, _) = Track(AlignmentOffsets.Constant(3));
            var model = IfcBackend.Reader.Read(Write(Project(parent)));
            var project = (Project)model.Project.Copy();
            var track = project.Alignments[0] = (Alignment)project.Alignments[0].Copy();
            var profile = VerticalLayout.Create(0, 260, new[] { ("CONSTANTGRADIENT", 720.0, 0.004, 0.004) });
            track.SetLayouts(track.Horizontal, profile, null);
            var path = TestFiles.NewPath();
            IfcBackend.Writer.Write(new IfcHopperModel(project) { SourcePath = model.SourcePath }, path);

            var read = IfcBackend.Reader.Read(path).Project.Alignments[0];
            var edge = read.Alignments.Single();
            Assert.Empty(edge.PathWarnings);
            foreach (var d in new[] { 0.0, 150, 400, 700 })
                AssertSame(read.Path.PlacementAt(d, 3, 0, cant: false), edge.Path.PlacementAt(d), 1e-6);
            Assert.Equal(260 + 0.004 * 400, edge.Path.PlacementAt(400).Origin[2], 6);
        }

        [Fact]
        public void DeletedParent_DeletesItsOffsetAlignments()
        {
            var (parent, _) = Track(Widening());
            var model = IfcBackend.Reader.Read(Write(Project(parent)));
            var project = (Project)model.Project.Copy();
            project.Alignments.Clear();
            var path = TestFiles.NewPath();
            IfcBackend.Writer.Write(new IfcHopperModel(project) { SourcePath = model.SourcePath }, path);
            using (var ifc = MemoryModel.OpenRead(path))
            {
                Assert.Empty(ifc.Instances.OfType<IfcAlignment>());
                Assert.Empty(ifc.Instances.OfType<IfcOffsetCurveByDistances>());
            }
        }

        /// <summary>Move Model moves an offset alignment once, with its parent, and the objects along it.</summary>
        [Fact]
        public void OffsetAlignment_MovesOnce()
        {
            var (parent, offset) = Track(Widening());
            var project = Project(parent);
            project.Sites.Add(new Site("Site"));
            project.Sites[0].Elements.Add(new Element("Post", "IfcBuildingElementProxy") { Placement = LinearPlacement.Place(offset, 250, 0.5) });
            var model = IfcBackend.Reader.Read(Write(project));
            var path = TestFiles.NewPath();
            var moved = ModelTranslation.Move(model, -400, 250);
            Assert.Empty(IfcBackend.Writer.Write(moved, path));

            var read = IfcBackend.Reader.Read(path).Project;
            double[] Moved(double[] p) => new[] { p[0] - 400, p[1] + 250, p[2] };
            var edge = read.Alignments[0].Alignments.Single();
            foreach (var d in new[] { 0.0, 250, 600 })
                AssertClose(Moved(model.Project.Alignments[0].Alignments[0].Path.PlacementAt(d).Origin), edge.Path.PlacementAt(d).Origin, 1e-6);
            AssertClose(Moved(model.Project.Sites[0].Elements[0].Placement.Origin), read.Sites[0].Elements[0].Placement.Origin, 1e-6);
        }

        private static Project Project(Alignment alignment)
        {
            var project = NewProject("m");
            project.Alignments.Add(alignment);
            return project;
        }
    }
}
