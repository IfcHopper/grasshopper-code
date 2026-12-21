using System;
using System.Linq;
using IfcHopper.Core.Backends.Xbim;
using IfcHopper.Core.Geometry;
using IfcHopper.Core.IO;
using IfcHopper.Core.Model;
using Xbim.Ifc4x3.GeometricConstraintResource;
using Xbim.Ifc4x3.GeometryResource;
using Xbim.IO.Memory;
using Xunit;
using static IfcHopper.Tests.AlignmentWriteTests;

namespace IfcHopper.Tests
{
    /// <summary>
    /// Vertical offsets perpendicular to the line (OffsetVertical of IFC 4.3) or straight up (written with an OffsetLongitudinal), for linear
    /// placements and offset alignments.
    /// </summary>
    public class VerticalOffsetDirectionTests
    {
        private const VerticalOffsetDirection Perpendicular = VerticalOffsetDirection.Perpendicular, StraightUp = VerticalOffsetDirection.StraightUp;

        /// <summary>From 3 m to the left to 5 m and 0.2 m up between 200 and 300 m, then constant.</summary>
        private static AlignmentOffsets Widening(VerticalOffsetDirection direction) =>
            new AlignmentOffsets(new[] { new OffsetPoint(200, 3), new OffsetPoint(300, 5, 0.2) }, direction);

        private static (Alignment Parent, Alignment Offset) Track(AlignmentOffsets offsets)
        {
            var parent = new Alignment("Track", Curves(), Profile(), Cant());
            return (parent, parent.AddChild(new Alignment("Edge", offsets)));
        }

        private static Project Project(Alignment alignment, params (string Name, Placement Placement)[] posts)
        {
            var project = NewProject("m");
            project.Alignments.Add(alignment);
            project.Sites.Add(new Site("Site"));
            foreach (var post in posts) project.Sites[0].Elements.Add(new Element(post.Name, "IfcBuildingElementProxy") { Placement = post.Placement });
            return project;
        }

        private static double GradientAt(AlignmentPath path, double distance)
        {
            const double h = 1e-4;
            return (path.PlacementAt(distance + h, cant: false).Origin[2] - path.PlacementAt(distance - h, cant: false).Origin[2]) / (2 * h);
        }

        /// <summary>A perpendicular offset v lies vÂ·sin Î¸ back along the line, and vÂ·cos Î¸ up, where the line rises at Î¸.</summary>
        [Fact]
        public void Perpendicular_IsTiltedBackByTheGradient()
        {
            var path = new Alignment("Track", Curves(), Profile(), Cant()).Path;
            var sloped = 0;
            foreach (var d in new[] { 30.0, 120, 260, 480, 700 })
            {
                var gradient = GradientAt(path, d);
                if (Math.Abs(gradient) > 1e-3) sloped++;
                var level = path.PlacementAt(d, 1.5, 0, cant: false);
                double sine = gradient / Math.Sqrt(1 + gradient * gradient), cosine = 1 / Math.Sqrt(1 + gradient * gradient);
                var x = level.XAxis;
                AssertClose(new[] { level.Origin[0] - 2 * sine * x[0], level.Origin[1] - 2 * sine * x[1], level.Origin[2] + 2 * cosine },
                    path.PlacementAt(d, 1.5, 2, cant: false).Origin, 1e-6);
                var up = path.PlacementAt(d, 1.5, 2, false, StraightUp);
                AssertClose(new[] { level.Origin[0], level.Origin[1], level.Origin[2] + 2 }, up.Origin, 1e-9);
                AssertClose(level.XAxis, up.XAxis, 1e-12);
                AssertClose(level.ZAxis, up.ZAxis, 1e-12);
            }
            Assert.True(sloped >= 2, "The test line needs gradients.");
        }

        [Fact]
        public void LinearPlacements_KeepTheirDirection()
        {
            var parent = new Alignment("Track", Curves(), Profile());
            var up = LinearPlacement.Place(parent, 120, 1, 2, verticalDirection: StraightUp).Linear;
            Assert.Equal(StraightUp, up.VerticalDirection);
            Assert.Equal(Perpendicular, LinearPlacement.Place(parent, 120, 1, 2).Linear.VerticalDirection);
            Assert.False(up.Matches(LinearPlacement.Place(parent, 120, 1, 2).Linear));
            // Without a vertical offset the direction does not matter.
            Assert.True(LinearPlacement.Place(parent, 120, 1, 0, verticalDirection: StraightUp).Linear.Matches(LinearPlacement.Place(parent, 120, 1).Linear));
            Assert.False(AlignmentOffsets.Same(Widening(Perpendicular), Widening(StraightUp)));
            Assert.True(AlignmentOffsets.Same(AlignmentOffsets.Constant(2), AlignmentOffsets.Constant(2, 0, StraightUp)));
        }

        [Theory]
        [InlineData(Perpendicular)]
        [InlineData(StraightUp)]
        public void OffsetLine_IsTheParentsMovedByTheOffsets(VerticalOffsetDirection direction)
        {
            var (parent, offset) = Track(Widening(direction));
            for (var d = -20.0; d <= parent.Path.Length + 20; d += 7.5)
            {
                var (lateral, vertical) = Widening(direction).At(d);
                AssertSame(parent.Path.PlacementAt(d, lateral, vertical, false, direction), offset.Path.PlacementAt(d), 1e-9);
            }
            foreach (var tolerance in new[] { 0.001, 0.0001 })
            {
                var segments = offset.Path.Segments(tolerance);
                for (int i = 1; i < segments.Count; i++) AssertClose(segments[i - 1].Points.Last(), segments[i].Points[0], 1e-9);
                foreach (var segment in segments.Where(s => s.EndDistance > s.StartDistance))
                    for (int k = 0; k <= 16; k++)
                    {
                        var d = segment.StartDistance + (segment.EndDistance - segment.StartDistance) * k / 16;
                        Assert.True(PathSegmentTests.Deviation(segment, d, offset.Path.PlacementAt(d).Origin) <= tolerance * 1.01, $"{segment.Kind} at {d}");
                    }
            }
        }

        /// <summary>Offsets straight up are written with the OffsetLongitudinal that makes them so, and read back as straight up.</summary>
        [Theory]
        [InlineData(Perpendicular)]
        [InlineData(StraightUp)]
        public void OffsetAlignment_IsReadBackWithItsDirection(VerticalOffsetDirection direction)
        {
            var (parent, offset) = Track(Widening(direction));
            var path = Write(Project(parent));

            var edge = IfcBackend.Reader.Read(path).Project.Alignments[0].Alignments.Single();
            Assert.Equal(direction, edge.Offsets.Direction);
            Assert.True(AlignmentOffsets.Same(Widening(direction), edge.Offsets));
            AssertSameLine(offset.Path, edge.Path, 1e-6);
            using (var model = MemoryModel.OpenRead(path))
            {
                var raised = model.Instances.OfType<IfcOffsetCurveByDistances>().Single().OffsetValues.Single(p => p.OffsetVertical.HasValue);
                var gradient = GradientAt(parent.Path, 300);
                Assert.True(Math.Abs(gradient) > 1e-3, "The test line needs a gradient at 300 m.");
                if (direction == Perpendicular)
                {
                    Assert.Equal(0.2, (double)raised.OffsetVertical.Value, 9);
                    Assert.False(raised.OffsetLongitudinal.HasValue);
                }
                else
                {
                    Assert.Equal(0.2 / Math.Sqrt(1 + gradient * gradient), (double)raised.OffsetVertical.Value, 6);
                    Assert.Equal(0.2 * gradient / Math.Sqrt(1 + gradient * gradient), (double)raised.OffsetLongitudinal.Value, 6);
                }
            }
        }

        /// <summary>Objects along an offset alignment are written along its parent with both offsets, whatever their directions.</summary>
        [Theory]
        [InlineData(Perpendicular, Perpendicular)]
        [InlineData(StraightUp, StraightUp)]
        [InlineData(Perpendicular, StraightUp)]
        [InlineData(StraightUp, Perpendicular)]
        public void ObjectsAlongAnOffsetAlignment_KeepTheirPosition(VerticalOffsetDirection offsets, VerticalOffsetDirection placement)
        {
            var (parent, offset) = Track(Widening(offsets));
            var target = LinearPlacement.Place(offset, 250, 0.5, 0.1, verticalDirection: placement);
            var read = IfcBackend.Reader.Read(Write(Project(parent, ("Post", target)))).Project;

            var post = read.Sites[0].Elements[0].Placement;
            AssertSame(target, post, 1e-6);
            var linear = post.Linear;
            // The model evaluates the read placement to the same point. With two directions it keeps one, and moves the distance for the
            // longitudinal offset of the other: that is exact on a straight grade, and within micrometres on this one.
            AssertClose(target.Origin, LinearPlacement.Place(read.Alignments[0], linear.DistanceAlong, linear.OffsetLateral, linear.OffsetVertical,
                linear.Axes, linear.FollowsCant, linear.VerticalDirection).Origin, offsets == placement ? 1e-6 : 1e-5);
            if (offsets == placement)
            {
                Assert.Equal(placement, linear.VerticalDirection);
                Assert.Equal((250.0, 4.5, 0.2), (Math.Round(linear.DistanceAlong, 6), Math.Round(linear.OffsetLateral, 6), Math.Round(linear.OffsetVertical, 6)));
            }
        }

        [Fact]
        public void LinearPlacement_IsReadBackWithItsDirection()
        {
            var parent = new Alignment("Track", Curves(), Profile(), Cant());
            var up = LinearPlacement.Place(parent, 260, -1, 0.75, verticalDirection: StraightUp);
            var perpendicular = LinearPlacement.Place(parent, 260, -1, 0.75);
            var read = IfcBackend.Reader.Read(Write(Project(parent, ("Up", up), ("Perpendicular", perpendicular)))).Project.Sites[0].Elements;

            foreach (var (element, expected, direction) in new[] { (read[0], up, StraightUp), (read[1], perpendicular, Perpendicular) })
            {
                AssertSame(expected, element.Placement, 1e-6);
                Assert.Equal(direction, element.Placement.Linear.VerticalDirection);
                Assert.Equal(0.75, element.Placement.Linear.OffsetVertical, 9);
                Assert.Equal(260, element.Placement.Linear.DistanceAlong, 9);
            }
        }

        /// <summary>When the heights of the parent change in place, offsets straight up are written again for the new gradient.</summary>
        [Fact]
        public void StraightUpOffsets_StaySoWhenTheGradientChanges()
        {
            var (parent, _) = Track(AlignmentOffsets.Constant(3, 0.5, StraightUp));
            var model = IfcBackend.Reader.Read(Write(Project(parent, ("Post", LinearPlacement.Place(parent, 150, -2, 0.4, verticalDirection: StraightUp)))));
            var project = (Project)model.Project.Copy();
            var track = project.Alignments[0] = (Alignment)project.Alignments[0].Copy();
            track.SetLayouts(track.Horizontal, VerticalLayout.Create(0, 260, new[] { ("CONSTANTGRADIENT", 720.0, 0.04, 0.04) }), null);
            var path = TestFiles.NewPath();
            IfcBackend.Writer.Write(new IfcHopperModel(project) { SourcePath = model.SourcePath }, path);

            var read = IfcBackend.Reader.Read(path).Project;
            var line = read.Alignments[0];
            var edge = line.Alignments.Single();
            Assert.Equal(StraightUp, edge.Offsets.Direction);
            foreach (var d in new[] { 0.0, 150, 400, 700 })
                AssertClose(new[] { 0, 0, 0.5 }, Difference(edge.Path.PlacementAt(d).Origin, line.Path.PlacementAt(d, 3, 0, cant: false).Origin), 1e-6);
            var post = read.Sites[0].Elements[0].Placement;
            Assert.Equal(StraightUp, post.Linear.VerticalDirection);
            Assert.Equal(0.4, post.Linear.OffsetVertical, 9);
            AssertClose(new[] { 0, 0, 0.4 }, Difference(post.Origin, line.Path.PlacementAt(150, -2, 0, cant: false).Origin), 1e-6);
        }

        /// <summary>Another longitudinal offset, as other software may write, moves the distance along: on a straight grade that is the same point.</summary>
        [Fact]
        public void OtherLongitudinalOffsets_MoveTheDistance()
        {
            const double gradient = 0.05;
            var norm = Math.Sqrt(1 + gradient * gradient);
            var (vertical, longitudinal) = XbimAlignments.InFile(2, StraightUp, gradient);
            Assert.Equal((10.0, 2.0, StraightUp), Rounded(XbimAlignments.InModel(10, vertical, longitudinal, gradient)));
            Assert.Equal((10.0, 2.0, Perpendicular), Rounded(XbimAlignments.InModel(10, 2, 0, gradient)));
            Assert.Equal((10 + 3 / norm, 2.0, Perpendicular), XbimAlignments.InModel(10, 2, 3, gradient));
            Assert.Equal((2.0, 0.0), XbimAlignments.InFile(2, StraightUp, 0));
        }

        private static (double, double, VerticalOffsetDirection) Rounded((double Distance, double Vertical, VerticalOffsetDirection Direction) value) =>
            (Math.Round(value.Distance, 12), Math.Round(value.Vertical, 12), value.Direction);

        private static double[] Difference(double[] a, double[] b) => a.Select((v, i) => v - b[i]).ToArray();
    }
}
