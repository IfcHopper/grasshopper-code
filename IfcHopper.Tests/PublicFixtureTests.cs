using System.Collections.Generic;
using System.Linq;
using IfcHopper.Core.IO;
using IfcHopper.Core.Model;
using Xbim.IO.Memory;
using Xunit;

// These tests also cover ProductDefinition.Geometry, the obsolete mesh view of Body, which scripts written before 1.2 still use.
#pragma warning disable CS0618
namespace IfcHopper.Tests
{
    public class PublicFixtureTests
    {
        [Theory]
        [InlineData("wall-extruded-solid.ifc", "IfcWall")]
        [InlineData("slab-openings.ifc", "IfcSlab")]
        [InlineData("column-straight-rectangle-tessellation.ifc", "IfcColumn")]
        public void PublicModel_ReadsElementsAndGeometry(string file, string ifcClass)
        {
            var model = IfcBackend.Reader.Read(TestFiles.PublicFixture(file));
            var elements = TestModel.Descendants(model.Project).OfType<Element>().Where(e => e.IfcClass == ifcClass).ToList();
            Assert.NotEmpty(elements);
            Assert.All(elements, e => Assert.NotEmpty(e.Geometry));
            Assert.All(elements, e => Assert.NotNull(e.Placement));
        }

        [Theory]
        [InlineData("wall-extruded-solid.ifc")]
        [InlineData("mapped-shape-with-transformation.ifc")]
        [InlineData("linear-placement-of-signal.ifc")]
        [InlineData("segmented-reference-curve.ifc")]
        public void PublicModel_UnchangedWritePreservesEntitiesAndIdentity(string file)
        {
            var source = TestFiles.PublicFixture(file);
            var model = IfcBackend.Reader.Read(source);
            var ids = TestModel.Descendants(model.Project).Select(o => o.GlobalId).OrderBy(id => id).ToArray();
            var output = TestFiles.NewPath();
            Assert.Empty(IfcBackend.Writer.Write(model, output));
            // STEP writers normalize comments and line wrapping; compare entities, not text lines.
            using (var original = MemoryModel.OpenRead(source))
            using (var written = MemoryModel.OpenRead(output))
                Assert.Equal(original.Instances.Select(e => (e.EntityLabel, e.GetType().Name)).OrderBy(e => e.EntityLabel),
                    written.Instances.Select(e => (e.EntityLabel, e.GetType().Name)).OrderBy(e => e.EntityLabel));
            Assert.Equal(ids, TestModel.Descendants(IfcBackend.Reader.Read(output).Project).Select(o => o.GlobalId).OrderBy(id => id));
        }

        [Fact]
        public void PublicSlab_ReadsOpenings()
        {
            var model = IfcBackend.Reader.Read(TestFiles.PublicFixture("slab-openings.ifc"));
            var slabs = TestModel.Descendants(model.Project).OfType<Element>().Where(e => e.IfcClass == "IfcSlab");
            Assert.Contains(slabs, e => e.Openings.Count > 0);
        }

        /// <summary>
        /// The signals are placed by IfcLinearPlacement along the gradient curve of the track alignment (lines, circular arcs and
        /// clothoids, with a vertical profile), at a distance along with lateral and vertical offsets (#53). The expected values
        /// are the file's own IfcLinearPlacement.CartesianPosition (#6303, #6307), computed by the authoring tool, so they check
        /// the curve evaluation, offsets and frames independently of IfcHopper's code. They are placed on the gradient curve,
        /// so the cant of the alignment does not tilt them.
        /// </summary>
        [Theory]
        [InlineData("Route Indicator_01", 452600.861459492, 4539527.81761349, 7.50000000000003, 0.939398720423267, 0.342826550995001)]
        [InlineData("Route Indicator_02", 453043.983513108, 4539754.92863765, 4.49999999999926, 0.900181207129064, 0.435515550045759)]
        public void PublicSignal_LinearPlacementMatchesTheFileCartesianPosition(string name, double x, double y, double z, double dx, double dy)
        {
            var model = IfcBackend.Reader.Read(TestFiles.PublicFixture("linear-placement-of-signal.ifc"));
            var signal = TestModel.Descendants(model.Project).OfType<Element>().Single(e => e.Name == name);

            Assert.Equal("IfcSignal", signal.IfcClass);
            Assert.NotNull(signal.Placement);
            // Metres (the file's length unit); 1 mm over about a kilometre of alignment.
            Assert.Equal(x, signal.Placement.Origin[0], 0.001);
            Assert.Equal(y, signal.Placement.Origin[1], 0.001);
            Assert.Equal(z, signal.Placement.Origin[2], 0.001);
            Assert.Equal(dx, signal.Placement.XAxis[0], 1e-6);
            Assert.Equal(dy, signal.Placement.XAxis[1], 1e-6);
            Assert.Equal(1, signal.Placement.ZAxis[2], 1e-9);
        }

    }
}
