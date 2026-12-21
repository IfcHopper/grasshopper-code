using System;
using System.Linq;
using IfcHopper.Core.IO;
using IfcHopper.Core.Model;
using Xbim.Ifc4x3.Kernel;
using Xbim.Ifc4x3.ProductExtension;
using Xbim.IO.Memory;
using Xunit;

namespace IfcHopper.Tests
{
    /// <summary>
    /// Facilities and facility parts reference alignments (IfcRelReferencedInSpatialStructure, concept "Alignment Spatial Reference"); the
    /// alignments stay aggregated to the project.
    /// </summary>
    public class AlignmentReferenceTests
    {
        /// <summary>A project with a track alignment, and a railway with a track part on a site.</summary>
        private static (Project Project, Alignment Track, Facility Railway, FacilityPart Part) Railway()
        {
            var track = new Alignment("Track", AlignmentWriteTests.Curves(), AlignmentWriteTests.Profile());
            var railway = new Facility(FacilityType.Railway, "Line 1");
            var part = new FacilityPart(FacilityType.Railway, "Track 1");
            railway.Parts.Add(part);
            railway.ReferencedAlignments.Add(track);
            part.ReferencedAlignments.Add(track);
            var site = new Site("Site");
            site.Facilities.Add(railway);
            var project = new Project("Project");
            project.Sites.Add(site);
            project.Alignments.Add(track);
            return (project, track, railway, part);
        }

        private static string Write(Project project, string source = null)
        {
            var path = TestFiles.NewPath();
            Assert.Empty(IfcBackend.Writer.Write(new IfcHopperModel(project) { SourcePath = source }, path));
            return path;
        }

        [Fact]
        public void References_AreWrittenAndReadBack()
        {
            var (project, track, _, _) = Railway();
            var path = Write(project);

            var read = IfcBackend.Reader.Read(path).Project;
            var alignment = Assert.Single(read.Alignments);
            var railway = read.Sites[0].Facilities[0];
            Assert.Same(alignment, Assert.Single(railway.ReferencedAlignments));
            Assert.Same(alignment, Assert.Single(railway.Parts[0].ReferencedAlignments));
            Assert.Equal(track.GlobalId, alignment.GlobalId);

            using (var model = MemoryModel.OpenRead(path))
            {
                var relations = model.Instances.OfType<IfcRelReferencedInSpatialStructure>().ToList();
                Assert.Equal(new[] { "IfcRailway", "IfcRailwayPart" }, relations.Select(r => r.RelatingStructure.GetType().Name).OrderBy(n => n));
                Assert.All(relations, r => Assert.IsType<IfcAlignment>(Assert.Single(r.RelatedElements)));
                // The alignment stays aggregated to the project and is not contained in a spatial element.
                var entity = model.Instances.OfType<IfcAlignment>().Single();
                Assert.IsType<IfcProject>(Assert.Single(entity.Decomposes).RelatingObject);
                Assert.Empty(entity.ContainedInStructure);
            }
        }

        [Fact]
        public void AlignmentOutsideTheModel_IsRefused()
        {
            var (project, _, _, _) = Railway();
            project.Alignments.Clear();
            var error = Assert.Throws<ArgumentException>(() => IfcBackend.Writer.Write(new IfcHopperModel(project), TestFiles.NewPath()));
            Assert.Contains("'Track'", error.Message);
            Assert.Contains("Alignments input of the project", error.Message);
        }

        [Fact]
        public void OlderSchemas_LeaveTheReferencesOut()
        {
            var (project, _, _, _) = Railway();
            var path = TestFiles.NewPath();
            var warnings = IfcBackend.Writer.Write(new IfcHopperModel(project), path, IfcSchema.Ifc4);
            Assert.Contains(warnings, w => w.Contains("'Line 1' references alignments, which are not written"));
            var read = IfcBackend.Reader.Read(path).Project;
            Assert.Empty(read.Sites[0].Facilities[0].ReferencedAlignments);
        }

        /// <summary>Edited references replace those of the file; objects whose references were not accessed keep theirs.</summary>
        [Fact]
        public void References_AreEditedInPlace()
        {
            var source = Write(Railway().Project);
            var model = IfcBackend.Reader.Read(source);
            var project = (Project)model.Project.Copy();
            var siding = new Alignment("Siding", AlignmentWriteTests.Curves(10, 20));
            project.Alignments.Add(siding);
            var site = project.Sites[0] = (Site)project.Sites[0].Copy();
            var railway = site.Facilities[0] = (Facility)site.Facilities[0].Copy();
            railway.ReferencedAlignments.Add(siding);
            var part = railway.Parts[0] = (FacilityPart)railway.Parts[0].Copy();
            part.ReferencedAlignments.Clear();
            var path = Write(project, model.SourcePath);

            var read = IfcBackend.Reader.Read(path).Project;
            Assert.Equal(new[] { "Track", "Siding" }, read.Sites[0].Facilities[0].ReferencedAlignments.Select(a => a.Name));
            Assert.Empty(read.Sites[0].Facilities[0].Parts[0].ReferencedAlignments);
            using (var file = MemoryModel.OpenRead(path))
                Assert.Equal("IfcRailway", Assert.Single(file.Instances.OfType<IfcRelReferencedInSpatialStructure>()).RelatingStructure.GetType().Name);

            // Not accessed: kept as they are.
            var again = IfcBackend.Reader.Read(path);
            var unchanged = Write((Project)again.Project.Copy(), again.SourcePath);
            Assert.Equal(2, IfcBackend.Reader.Read(unchanged).Project.Sites[0].Facilities[0].ReferencedAlignments.Count);
        }

        [Fact]
        public void DeletedAlignment_IsNoLongerReferenced()
        {
            var model = IfcBackend.Reader.Read(Write(Railway().Project));
            var project = (Project)model.Project.Copy();
            project.Alignments.Clear();
            var path = Write(project, model.SourcePath);

            var read = IfcBackend.Reader.Read(path).Project;
            Assert.Empty(read.Alignments);
            Assert.Empty(read.Sites[0].Facilities[0].ReferencedAlignments);
            using (var file = MemoryModel.OpenRead(path))
                Assert.Empty(file.Instances.OfType<IfcRelReferencedInSpatialStructure>());
        }

        [Fact]
        public void Copies_DoNotShareTheirReferences()
        {
            var (_, track, railway, _) = Railway();
            var copy = (Facility)railway.Copy();
            copy.ReferencedAlignments.Clear();
            Assert.Same(track, Assert.Single(railway.ReferencedAlignments));
        }
    }
}
