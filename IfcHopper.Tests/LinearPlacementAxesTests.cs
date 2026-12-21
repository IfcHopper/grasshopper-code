using System;
using System.Linq;
using IfcHopper.Core.Backends.Xbim;
using IfcHopper.Core.IO;
using IfcHopper.Core.Model;
using Xbim.Ifc4x3.GeometricConstraintResource;
using Xbim.Ifc4x3.GeometryResource;
using Xbim.IO.Memory;
using Xunit;
using static IfcHopper.Tests.AlignmentEditTests;

namespace IfcHopper.Tests
{
    /// <summary>
    /// Axis and RefDirection of linear placements: always written, as directions in the coordinate system of PlacementRelTo (as IfcOpenShell
    /// reads them), and read in either that or the curve frame, as CartesianPosition tells.
    /// </summary>
    public class LinearPlacementAxesTests
    {
        [Theory]
        [InlineData("m")]
        [InlineData("mm")]
        public void AxesAreWrittenAsDirectionsOfTheAlignment(string length)
        {
            var path = WriteObjects(NewAlignment("HVC"), length);
            using (var ifc = MemoryModel.OpenRead(path))
            {
                var placements = ifc.Instances.OfType<IfcAxis2PlacementLinear>().ToList();
                Assert.NotEmpty(placements);
                Assert.All(placements, p => Assert.True(p.Axis != null && p.RefDirection != null));
                // Same as CartesianPosition, also for the post standing upright on a gradient.
                AssertCartesianPositions(ifc);
            }

            var elements = TestModel.Descendants(IfcBackend.Reader.Read(path).Project).OfType<Element>().ToDictionary(e => e.Name);
            Assert.Null(elements["Post"].Placement.Linear.Axes);
            var plate = elements["Plate"].Placement.Linear.Axes;
            AlignmentWriteTests.AssertClose(new[] { 0, 1.0, 0 }, plate.XAxis, 1e-9);
            AlignmentWriteTests.AssertClose(new[] { 0, 0, 1.0 }, plate.ZAxis, 1e-9);
        }

        /// <summary>Files of the 1.1 previews, and maybe other software, give the axes in the curve frame; CartesianPosition tells.</summary>
        [Theory]
        [InlineData("m")]
        [InlineData("mm")]
        public void AxesInTheCurveFrameAreRecognisedByCartesianPosition(string length)
        {
            var original = NewAlignment("HVC");
            var path = Rewrite(WriteObjects(original, length), (ifc, curves, placement, frame) =>
            {
                var axis = placement.RelativePlacement;
                axis.Axis = Direction(ifc, Into(frame, Ratios(axis.Axis)));
                axis.RefDirection = Direction(ifc, Into(frame, Ratios(axis.RefDirection)));
            });
            AssertObjects(NewAlignment("HVC", original.GlobalId), IfcBackend.Reader.Read(path).Project);
        }

        [Fact]
        public void WithoutCartesianPositionTheAxesAreDirectionsOfTheAlignment()
        {
            var original = NewAlignment("HVC");
            var path = Rewrite(WriteObjects(original, "m"), (ifc, curves, placement, frame) => placement.CartesianPosition = null);
            AssertObjects(NewAlignment("HVC", original.GlobalId), IfcBackend.Reader.Read(path).Project);
        }

        /// <summary>Without Axis and RefDirection, as in buildingSMART's examples, objects keep the curve frame: upright, along the tangent.</summary>
        [Fact]
        public void WithoutAxesObjectsFollowTheCurveFrame()
        {
            var path = Rewrite(WriteObjects(NewAlignment("HV"), "m"), (ifc, curves, placement, frame) =>
            {
                placement.RelativePlacement.Axis = null;
                placement.RelativePlacement.RefDirection = null;
            });
            var elements = TestModel.Descendants(IfcBackend.Reader.Read(path).Project).OfType<Element>().ToDictionary(e => e.Name);
            Assert.Null(elements["Post"].Placement.Linear.Axes);
            Assert.Null(elements["Plate"].Placement.Linear.Axes);
            AlignmentWriteTests.AssertSame(LinearPlacement.Place(NewAlignment("HV"), 50, 2, 0.5), elements["Post"].Placement, 1e-6);
        }

        private delegate void Change(MemoryModel ifc, XbimAlignments curves, IfcLinearPlacement placement, Core.Geometry.Affine curveFrame);

        private static string Rewrite(string source, Change change)
        {
            var path = TestFiles.NewPath();
            using (var ifc = MemoryModel.OpenRead(source))
            {
                var curves = new XbimAlignments();
                using (var transaction = ifc.BeginTransaction("Axes"))
                {
                    foreach (var placement in ifc.Instances.OfType<IfcLinearPlacement>().ToList())
                        change(ifc, curves, placement, curves.Frame(placement.RelativePlacement, null));
                    transaction.Commit();
                }
                using (var stream = System.IO.File.Create(path)) ifc.SaveAsStep21(stream);
            }
            return path;
        }

        private static double[] Ratios(IfcDirection direction) => direction.DirectionRatios.Select(c => (double)c).ToArray();

        private static double[] Into(Core.Geometry.Affine frame, double[] v)
        {
            double Dot(double[] a) => a[0] * v[0] + a[1] * v[1] + a[2] * v[2];
            return new[] { Dot(frame.X), Dot(frame.Y), Dot(frame.Z) };
        }

        private static IfcDirection Direction(MemoryModel ifc, double[] v) =>
            ifc.Instances.New<IfcDirection>(d => d.SetXYZ(v[0], v[1], v[2]));
    }
}
