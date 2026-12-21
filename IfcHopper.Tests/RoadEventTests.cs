using System;
using System.Linq;
using IfcHopper.Core.IO;
using IfcHopper.Core.Model;
using Xbim.Ifc4.Interfaces;
using Xbim.IO.Memory;
using Xunit;
using static IfcHopper.Tests.AlignmentWriteTests;

namespace IfcHopper.Tests
{
    /// <summary>Width and superelevation events (IfcReferent with Pset_Width and Pset_Superelevation), and the road edges they give.</summary>
    public class RoadEventTests
    {
        [Fact]
        public void Events_HaveTheirTypeAndPropertySet()
        {
            var width = Referent.NewWidthEvent("W1", 20, EventSide.Left, 3.5, WidthTransition.Constant);
            Assert.Equal(Referent.WidthEventType, width.PredefinedType);
            Assert.Equal(new WidthEvent(EventSide.Left, 3.5, WidthTransition.Constant), width.Width);
            Assert.Null(width.Superelevation);
            var slope = Referent.NewSuperelevationEvent("S1", 20, EventSide.Both, -0.025);
            Assert.Equal(Referent.SuperelevationEventType, slope.PredefinedType);
            Assert.Equal(new SuperelevationEvent(EventSide.Both, -0.025), slope.Superelevation);
            Assert.Null(new Referent("km 1", 0).Width);
            Assert.Throws<ArgumentException>(() => Referent.NewWidthEvent("W", 0, EventSide.Both, -1));
            Assert.Throws<ArgumentException>(() => Referent.NewSuperelevationEvent("S", 0, EventSide.Both, double.NaN));
        }

        [Fact]
        public void Events_AreWrittenAndReadBack()
        {
            var road = new Alignment("Road", Curves(), Profile());
            road.AddReferents(new[]
            {
                Referent.NewWidthEvent("W1", 0, EventSide.Both, 3.5), Referent.NewWidthEvent("W2", 100, EventSide.Right, 4, WidthTransition.Constant),
                Referent.NewSuperelevationEvent("S1", 50, EventSide.Left, 0.04),
            });
            var project = NewProject("mm");
            project.Alignments.Add(road);
            var path = Write(project);

            var read = IfcBackend.Reader.Read(path).Project.Alignments.Single().Referents;
            Assert.Equal(new WidthEvent(EventSide.Both, 3.5, WidthTransition.Linear), read.Single(r => r.Name == "W1").Width);
            Assert.Equal(new WidthEvent(EventSide.Right, 4, WidthTransition.Constant), read.Single(r => r.Name == "W2").Width);
            Assert.Equal(new SuperelevationEvent(EventSide.Left, 0.04), read.Single(r => r.Name == "S1").Superelevation);
            Assert.Equal(new[] { "WIDTHEVENT", "SUPERELEVATIONEVENT", "WIDTHEVENT" }, read.Select(r => r.PredefinedType));
            using (var model = MemoryModel.OpenRead(path))
            {
                var side = model.Instances.OfType<IIfcPropertyEnumeratedValue>().First(p => p.Name == "Side");
                Assert.Equal("BOTH", side.EnumerationValues.Single().ToString());
                // Lengths in file units.
                Assert.Equal(3500, (double)model.Instances.OfType<IIfcPropertySingleValue>().First(p => p.Name == "NominalWidth").NominalValue.Value, 6);
            }
        }

        /// <summary>A road 3.5 m wide each side, widened linearly on the left and at once on the right, with a cross slope changing on the left.</summary>
        private static Referent[] Events() => new[]
        {
            Referent.NewWidthEvent("W1", 0, EventSide.Both, 3.5), Referent.NewWidthEvent("W2", 100, EventSide.Left, 5),
            Referent.NewWidthEvent("W3", 150, EventSide.Right, 4, WidthTransition.Constant),
            Referent.NewSuperelevationEvent("S1", 0, EventSide.Both, -0.025), Referent.NewSuperelevationEvent("S2", 100, EventSide.Left, 0.04),
            new Referent("km 0", 0),
        };

        [Fact]
        public void Edges_FollowTheWidthsAndCrossSlopes()
        {
            var (left, right) = RoadEdges.Of(Events());
            double LeftWidth(double d) => d <= 0 ? 3.5 : d >= 100 ? 5 : 3.5 + 1.5 * d / 100;
            double LeftSlope(double d) => d <= 0 ? -0.025 : d >= 100 ? 0.04 : -0.025 + 0.065 * d / 100;
            for (var d = -10.0; d <= 200; d += 0.7)
            {
                var (lateral, vertical) = left.At(d);
                Assert.Equal(LeftWidth(d), lateral, 9);
                Assert.True(Math.Abs(LeftWidth(d) * LeftSlope(d) - vertical) <= 0.001, $"{d}: {vertical}");
                var (rightLateral, rightVertical) = right.At(d);
                var rightWidth = d < 150 - RoadEdges.Step ? 3.5 : d >= 150 ? 4 : rightLateral * -1;
                Assert.Equal(-rightWidth, rightLateral, 9);
                Assert.Equal(-0.025 * rightWidth, rightVertical, 9);
            }
            // The right edge widens at once at W3.
            Assert.Equal(-3.5, right.At(150 - RoadEdges.Step).Lateral, 9);
            Assert.Equal(-4, right.At(150).Lateral, 9);
        }

        [Fact]
        public void Edges_NeedWidthEventsAndDistinctDistances()
        {
            var (left, right) = RoadEdges.Of(new[] { Referent.NewWidthEvent("W", 0, EventSide.Right, 3) });
            Assert.Null(left);
            Assert.Equal(-3, right.At(50).Lateral);
            var error = Assert.Throws<ArgumentException>(() => RoadEdges.Of(new[] { Referent.NewWidthEvent("A", 10, EventSide.Both, 3), Referent.NewWidthEvent("B", 10, EventSide.Left, 4) }));
            Assert.Contains("'A' and 'B'", error.Message);
        }

        /// <summary>The edges as offset alignments of the road, written and read back.</summary>
        [Fact]
        public void Edges_AreOffsetAlignmentsOfTheRoad()
        {
            var road = new Alignment("Road", Curves(), Profile());
            var events = Events();
            road.AddReferents(events);
            var (left, right) = RoadEdges.Of(events);
            road.AddChild(new Alignment("Left edge", left));
            road.AddChild(new Alignment("Right edge", right));
            var project = NewProject("m");
            project.Alignments.Add(road);

            var read = IfcBackend.Reader.Read(Write(project)).Project.Alignments.Single();
            Assert.Equal(new[] { "Left edge", "Right edge" }, read.Alignments.Select(a => a.Name));
            foreach (var edge in read.Alignments)
            {
                Assert.Empty(edge.PathWarnings);
                Assert.Equal(VerticalOffsetDirection.StraightUp, edge.Offsets.Direction);
            }
            AssertSame(read.Path.PlacementAt(120, 5, 5 * 0.04, false, VerticalOffsetDirection.StraightUp), read.Alignments[0].Path.PlacementAt(120), 1e-6);
            AssertSame(read.Path.PlacementAt(160, -4, -4 * 0.025, false, VerticalOffsetDirection.StraightUp), read.Alignments[1].Path.PlacementAt(160), 1e-6);
        }
    }
}
