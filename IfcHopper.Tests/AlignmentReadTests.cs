using System;
using System.Collections.Generic;
using System.Linq;
using IfcHopper.Core.Geometry;
using IfcHopper.Core.IO;
using IfcHopper.Core.Model;
using Xbim.Ifc4.Interfaces;
using Xbim.Ifc4x3.GeometricConstraintResource;
using Xbim.Ifc4x3.GeometryResource;
using Xbim.Ifc4x3.Kernel;
using Xbim.Ifc4x3.MeasureResource;
using Xbim.Ifc4x3.ProductExtension;
using Xbim.IO.Memory;
using Xunit;

namespace IfcHopper.Tests
{
    /// <summary>Reading IfcAlignment: the public signal fixture (layouts, curve and referents) and an authored file with layouts only.</summary>
    public class AlignmentReadTests
    {
        private const string Fixture = "linear-placement-of-signal.ifc";

        private static Alignment ReadFixture() => Assert.Single(IfcBackend.Reader.Read(TestFiles.PublicFixture(Fixture)).Project.Alignments);

        [Fact]
        public void PublicAlignment_ReadsLayouts()
        {
            var alignment = ReadFixture();

            Assert.Equal("Track alignment", alignment.Name);
            // The closing zero-length segments (hA, v6, cA in the file) are not listed.
            Assert.Equal(new[] { "LINE", "CLOTHOID", "CIRCULARARC", "CLOTHOID", "LINE", "CLOTHOID", "CIRCULARARC", "CLOTHOID", "LINE" },
                alignment.Horizontal.Segments.Select(s => s.Type));
            Assert.Equal(new[] { "CONSTANTGRADIENT", "CIRCULARARC", "CONSTANTGRADIENT", "CIRCULARARC", "CONSTANTGRADIENT" },
                alignment.Vertical.Segments.Select(s => s.Type));
            Assert.Equal(9, alignment.Cant.Segments.Count);
            Assert.Equal(1.435, alignment.Cant.RailHeadDistance, 1e-12);

            var arc = alignment.Horizontal.Segments[2];
            Assert.Equal(427.723276296957, arc.StartDistance, 1e-6);
            Assert.Equal(1000, arc.StartRadius, 1e-6);
            Assert.Equal(-1000, alignment.Horizontal.Segments[6].EndRadius, 1e-6);
            Assert.Equal(-5000, alignment.Vertical.Segments[1].Radius.Value, 1e-9);
            Assert.Equal(-0.03, alignment.Cant.Segments[1].EndLeft, 1e-12);
            Assert.Equal(0.03, alignment.Cant.Segments[1].EndRight, 1e-12);
        }

        /// <summary>The file gives both the curve and the layouts, so each checks the reading of the other.</summary>
        [Fact]
        public void PublicAlignment_LayoutsMatchTheCurve()
        {
            var alignment = ReadFixture();

            Assert.Empty(alignment.PathWarnings);
            Assert.True(alignment.Path.HasCant);
            Assert.Equal(1029.372, alignment.Path.Length, 0.001);
            var layouts = new AlignmentPath(LayoutCurves.Build(alignment.Horizontal, alignment.Vertical, alignment.Cant), 1, alignment.Placement);
            for (var distance = 0.0; distance < alignment.Path.Length; distance += 7.3)
            {
                Placement actual = alignment.Path.PlacementAt(distance), expected = layouts.PlacementAt(distance);
                AssertClose(expected.Origin, actual.Origin, 0.001);
                // The file rounds the angle in another way (tangent instead of sine).
                AssertClose(expected.ZAxis, actual.ZAxis, 1e-4);
            }
            // In the first curve, which turns left, the right rail is 60 mm higher.
            Assert.Equal(-0.06 / 1.435, alignment.Path.PlacementAt(500).YAxis[2], 1e-4);
        }

        [Fact]
        public void PublicAlignment_ReferentsMatchTheirCartesianPositions()
        {
            var path = TestFiles.PublicFixture(Fixture);
            var alignment = ReadFixture();
            Assert.Equal(23, alignment.Referents.Count);

            var start = alignment.Referents[0];
            Assert.Equal("STATION", start.PredefinedType);
            Assert.Equal(0, start.DistanceAlong);
            Assert.Equal(-153.1, start.Station.Value, 1e-9);
            Assert.Equal(1029.3720713, alignment.Referents[1].DistanceAlong.Value, 1e-9);
            Assert.Equal(876.2720713, alignment.Referents[1].Station.Value, 1e-9);

            using (var ifc = MemoryModel.OpenRead(path))
            {
                var expected = ifc.Instances.OfType<IfcReferent>().ToDictionary(r => (string)r.GlobalId,
                    r => ((IfcCartesianPoint)((IfcLinearPlacement)r.ObjectPlacement).CartesianPosition.Location).Coordinates.Select(c => (double)c).ToArray());
                foreach (var referent in alignment.Referents)
                {
                    AssertClose(expected[referent.GlobalId], referent.Placement.Origin, 0.001);
                    AssertClose(referent.Placement.Origin, alignment.Path.PlacementAt(referent.DistanceAlong.Value).Origin, 1e-6);
                }
            }
        }

        [Fact]
        public void PublicAlignment_IsNotReportedAsOmitted()
        {
            var model = IfcBackend.Reader.Read(TestFiles.PublicFixture(Fixture));
            Assert.DoesNotContain(model.ReadWarnings, w => w.StartsWith("IfcAlignment") || w.StartsWith("IfcReferent"));
        }

        [Fact]
        public void PublicAlignment_IsFoundAndSummarised()
        {
            var project = IfcBackend.Reader.Read(TestFiles.PublicFixture(Fixture)).Project;
            Assert.Contains(ModelSearch.CountByClass(project), c => c.IfcClass == "IfcAlignment" && c.Count == 1);
            Assert.Contains("Track alignment [IfcAlignment]", ModelSearch.Tree(project));
        }

        /// <summary>The line is sampled within the tolerance, with the segment ends included.</summary>
        [Theory]
        [InlineData(0.1)]
        [InlineData(0.001)]
        public void Path_SamplesWithinTheTolerance(double tolerance)
        {
            var path = ReadFixture().Path;
            var points = path.Sample(tolerance);
            AssertClose(path.PlacementAt(0).Origin, points[0], 1e-9);
            AssertClose(path.PlacementAt(path.Length).Origin, points[points.Count - 1], 1e-6);

            for (var distance = 0.5; distance < path.Length; distance += 3.7)
            {
                var point = path.PlacementAt(distance).Origin;
                var nearest = Enumerable.Range(0, points.Count - 1).Min(i => DistanceToSegment(point, points[i], points[i + 1]));
                Assert.True(nearest <= tolerance, $"The polyline is {nearest} m away at {distance} m.");
            }
        }

        /// <summary>
        /// Layouts without a curve, in millimetres and degrees, on a moved and turned alignment: a line, a clothoid and an arc turning
        /// right, with a parabolic crest. Expected values come from integrating the curvature and from the parabola's equation.
        /// </summary>
        [Fact]
        public void LayoutsWithoutCurve_GiveTheLine()
        {
            var parent = Assert.Single(IfcBackend.Reader.Read(WriteLayouts()).Project.Alignments);

            Assert.Null(parent.Vertical);
            Assert.Empty(parent.PathWarnings);
            Assert.Equal(Math.PI / 6, parent.Horizontal.Segments[0].StartDirection, 1e-12);
            Assert.Equal(-200, parent.Horizontal.Segments[1].EndRadius, 1e-9);
            Assert.Equal(210, parent.Path.Length, 1e-9);

            foreach (var distance in new[] { 50.0, 130, 160, 210 })
            {
                var (x, y, heading) = Integrate(distance, s => s < 100 ? 0 : s < 160 ? -(s - 100) / 60 / 200 : -1.0 / 200);
                var actual = parent.Path.PlacementAt(distance);
                // The alignment is at (1000, 500, 10), turned by 90°: local X is world Y.
                AssertClose(new[] { 1000 - y, 500 + x, 10 }, actual.Origin, 1e-5);
                AssertClose(new[] { -Math.Sin(heading), Math.Cos(heading), 0 }, actual.XAxis, 1e-7);
            }

            var child = Assert.Single(parent.Alignments);
            Assert.Equal(3, child.Horizontal.Segments.Count);
            // Both start at height 5 with +2 %; the crest from 100 m falls to -3 % at 210 m.
            Assert.Equal(10 + 5 + 1, child.Path.PlacementAt(50).Origin[2], 1e-6);
            Assert.Equal(10 + 5 + 2 + 0.02 * 60 - 0.05 / (2 * 110) * 60 * 60, child.Path.PlacementAt(160).Origin[2], 1e-6);
            AssertClose(parent.Path.PlacementAt(160).Origin.Take(2).ToArray(), child.Path.PlacementAt(160).Origin.Take(2).ToArray(), 1e-9);
        }

        [Fact]
        public void UnsupportedSegment_IsReported()
        {
            var parent = Assert.Single(IfcBackend.Reader.Read(WriteLayouts(IfcAlignmentVerticalSegmentTypeEnum.CLOTHOID)).Project.Alignments);
            Assert.NotNull(parent.Path);
            var alignment = Assert.Single(parent.Alignments);
            Assert.Equal(2, alignment.Vertical.Segments.Count);
            Assert.Null(alignment.Path);
            Assert.Contains("CLOTHOID", Assert.Single(alignment.PathWarnings));
        }

        [Fact]
        public void CurveThatDiffersFromTheLayouts_IsReportedAndUsed()
        {
            var path = TestFiles.NewPath();
            using (var ifc = MemoryModel.OpenRead(TestFiles.PublicFixture(Fixture)))
            {
                using (var txn = ifc.BeginTransaction("Move a layout point"))
                {
                    var start = ifc.Instances.OfType<IfcAlignmentHorizontalSegment>().First().StartPoint;
                    start.Coordinates[1] = (double)start.Coordinates[1] + 0.5;
                    txn.Commit();
                }
                using (var stream = System.IO.File.Create(path)) ifc.SaveAsStep21(stream);
            }
            var alignment = Assert.Single(IfcBackend.Reader.Read(path).Project.Alignments);
            Assert.Contains("0.5 m", Assert.Single(alignment.PathWarnings));
            AssertClose(ReadFixture().Path.PlacementAt(10).Origin, alignment.Path.PlacementAt(10).Origin, 1e-9);
        }

        [Fact]
        public void EditedModel_KeepsItsAlignment()
        {
            var model = IfcBackend.Reader.Read(TestFiles.PublicFixture(Fixture));
            var project = (Project)model.Project.Copy();
            project.Name = "Renamed";
            _ = project.Alignments[0].Referents;
            var path = TestFiles.NewPath();
            Assert.Empty(IfcBackend.Writer.Write(new IfcHopperModel(project) { SourcePath = model.SourcePath }, path));

            var read = IfcBackend.Reader.Read(path).Project;
            Assert.Equal("Renamed", read.Name);
            Assert.Equal(23, Assert.Single(read.Alignments).Referents.Count);
            Assert.Empty(read.Alignments[0].PathWarnings);
        }

        [Fact]
        public void RemovedOrNewAlignments_AreRefused()
        {
            var model = IfcBackend.Reader.Read(TestFiles.PublicFixture(Fixture));
            var removed = (Project)model.Project.Copy();
            removed.Alignments.Clear();
            Assert.Contains("cannot be deleted", Assert.Throws<NotSupportedException>(() =>
                IfcBackend.Writer.Write(new IfcHopperModel(removed) { SourcePath = model.SourcePath }, TestFiles.NewPath())).Message);

            var added = (Project)model.Project.Copy();
            added.Alignments.Add(new Alignment("New"));
            Assert.Contains("cannot be added", Assert.Throws<NotSupportedException>(() =>
                IfcBackend.Writer.Write(new IfcHopperModel(added) { SourcePath = model.SourcePath }, TestFiles.NewPath())).Message);
        }

        [Fact]
        public void SchemaConversion_LeavesAlignmentsOutWithAWarning()
        {
            var model = IfcBackend.Reader.Read(TestFiles.PublicFixture(Fixture));
            var path = TestFiles.NewPath();
            var warnings = IfcBackend.Writer.Write(model, path, IfcSchema.Ifc4);
            Assert.Contains(warnings, w => w.StartsWith("Alignments are not written"));
            var read = IfcBackend.Reader.Read(path).Project;
            Assert.Empty(read.Alignments);
            Assert.Equal(2, TestModel.Descendants(read).OfType<Element>().Count(e => e.IfcClass == "IfcSignal" || e.ObjectType?.Contains("IfcSignal") == true));
        }

        /// <summary>Point and heading at a distance along a curve starting at the origin with heading 30°, by midpoint integration.</summary>
        private static (double X, double Y, double Heading) Integrate(double distance, Func<double, double> curvature)
        {
            const int steps = 200000;
            double h = distance / steps, x = 0, y = 0, heading = Math.PI / 6;
            for (int i = 0; i < steps; i++)
            {
                var turn = curvature((i + 0.5) * h) * h;
                x += h * Math.Cos(heading + turn / 2);
                y += h * Math.Sin(heading + turn / 2);
                heading += turn;
            }
            return (x, y, heading);
        }

        private static double DistanceToSegment(double[] p, double[] a, double[] b)
        {
            double[] ab = b.Zip(a, (u, v) => u - v).ToArray(), ap = p.Zip(a, (u, v) => u - v).ToArray();
            var t = Math.Max(0, Math.Min(1, ab.Zip(ap, (u, v) => u * v).Sum() / ab.Sum(u => u * u)));
            return Math.Sqrt(ap.Zip(ab, (u, v) => (u - t * v) * (u - t * v)).Sum());
        }

        private static void AssertClose(double[] expected, double[] actual, double tolerance)
        {
            Assert.Equal(expected.Length, actual.Length);
            for (int i = 0; i < expected.Length; i++) Assert.Equal(expected[i], actual[i], tolerance);
        }

        /// <summary>
        /// A file in millimetres and degrees with a parent alignment (horizontal layout) and a child alignment (vertical layout), each closed
        /// by a zero-length segment, and no curves. <paramref name="crest"/> is the type of the second vertical segment.
        /// </summary>
        private static string WriteLayouts(IfcAlignmentVerticalSegmentTypeEnum crest = IfcAlignmentVerticalSegmentTypeEnum.PARABOLICARC)
        {
            var model = IfcHopperModel.CreateDefault();
            model.Project.Units = new Units { Length = Units.Find(UnitKind.Length, "mm"), Angle = Units.Find(UnitKind.Angle, "deg") };
            var path = TestFiles.NewPath();
            IfcBackend.Writer.Write(model, path, IfcSchema.Ifc4x3);

            using (var ifc = MemoryModel.OpenRead(path))
            {
                using (var txn = ifc.BeginTransaction("Alignment"))
                {
                    var i = ifc.Instances;
                    var ids = 0;
                    T Root<T>(Action<T> init = null) where T : IfcRoot, Xbim.Common.IInstantiableEntity =>
                        i.New<T>(r => { r.GlobalId = GlobalIds.FromGuid(new Guid(++ids, 1, 1, new byte[8])); init?.Invoke(r); });
                    IfcCartesianPoint Point(params double[] values) => i.New<IfcCartesianPoint>(p => p.Coordinates.AddRange(values.Select(v => new IfcLengthMeasure(v))));
                    IfcDirection Direction(params double[] values) => i.New<IfcDirection>(d => d.DirectionRatios.AddRange(values.Select(v => new IfcReal(v))));
                    void Nest(IfcObjectDefinition parent, params IfcObjectDefinition[] children) =>
                        Root<IfcRelNests>(r => { r.RelatingObject = parent; r.RelatedObjects.AddRange(children); });
                    void Aggregate(IfcObjectDefinition parent, IfcObjectDefinition child) =>
                        Root<IfcRelAggregates>(r => { r.RelatingObject = parent; r.RelatedObjects.Add(child); });
                    IfcAlignmentSegment Segment(IfcAlignmentParameterSegment parameters) => Root<IfcAlignmentSegment>(s => s.DesignParameters = parameters);

                    IfcAlignmentSegment Horizontal(double x, double y, double degrees, double r0, double r1, double length, IfcAlignmentHorizontalSegmentTypeEnum type) =>
                        Segment(i.New<IfcAlignmentHorizontalSegment>(s =>
                        {
                            s.StartPoint = Point(x, y);
                            s.StartDirection = degrees;
                            s.StartRadiusOfCurvature = r0;
                            s.EndRadiusOfCurvature = r1;
                            s.SegmentLength = length;
                            s.PredefinedType = type;
                        }));
                    IfcAlignmentSegment Vertical(double start, double length, double height, double g0, double g1, IfcAlignmentVerticalSegmentTypeEnum type) =>
                        Segment(i.New<IfcAlignmentVerticalSegment>(s =>
                        {
                            s.StartDistAlong = start;
                            s.HorizontalLength = length;
                            s.StartHeight = height;
                            s.StartGradient = g0;
                            s.EndGradient = g1;
                            s.PredefinedType = type;
                        }));

                    var placement = i.New<IfcLocalPlacement>(p => p.RelativePlacement = i.New<IfcAxis2Placement3D>(a =>
                    {
                        a.Location = Point(1e6, 5e5, 1e4);
                        a.Axis = Direction(0, 0, 1);
                        a.RefDirection = Direction(0, 1, 0);
                    }));
                    var parent = Root<IfcAlignment>(a => { a.Name = "Parent"; a.ObjectPlacement = placement; });
                    var child = Root<IfcAlignment>(a => { a.Name = "Child"; a.ObjectPlacement = placement; });
                    Aggregate(i.OfType<IfcProject>().Single(), parent);
                    Aggregate(parent, child);

                    var (x1, y1, _) = Integrate(100, s => 0);
                    var (x2, y2, heading) = Integrate(160, s => s < 100 ? 0 : -(s - 100) / 60 / 200);
                    var horizontal = Root<IfcAlignmentHorizontal>();
                    Nest(parent, horizontal);
                    Nest(horizontal,
                        Horizontal(0, 0, 30, 0, 0, 1e5, IfcAlignmentHorizontalSegmentTypeEnum.LINE),
                        Horizontal(x1 * 1000, y1 * 1000, 30, 0, -2e5, 6e4, IfcAlignmentHorizontalSegmentTypeEnum.CLOTHOID),
                        Horizontal(x2 * 1000, y2 * 1000, heading * 180 / Math.PI, -2e5, -2e5, 5e4, IfcAlignmentHorizontalSegmentTypeEnum.CIRCULARARC),
                        Horizontal(0, 0, 0, 0, 0, 0, IfcAlignmentHorizontalSegmentTypeEnum.LINE));
                    var vertical = Root<IfcAlignmentVertical>();
                    Nest(child, vertical);
                    Nest(vertical,
                        Vertical(0, 1e5, 5000, 0.02, 0.02, IfcAlignmentVerticalSegmentTypeEnum.CONSTANTGRADIENT),
                        Vertical(1e5, 1.1e5, 7000, 0.02, -0.03, crest),
                        Vertical(2.1e5, 0, 6450, -0.03, -0.03, IfcAlignmentVerticalSegmentTypeEnum.CONSTANTGRADIENT));
                    txn.Commit();
                }
                using (var stream = System.IO.File.Create(path)) ifc.SaveAsStep21(stream);
            }
            return path;
        }
    }
}
