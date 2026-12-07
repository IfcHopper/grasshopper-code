using System;
using System.IO;
using IfcHopper.Core.IO;
using IfcHopper.Core.Model;
using Xunit;

namespace IfcHopper.Tests
{
    /// <summary>
    /// Reading and writing when files are corrupt or cannot be written (#54). Writing onto the read model's own source is
    /// covered by <see cref="InPlaceEditTests.WritingOntoItsOwnSource_IsStable"/>.
    /// </summary>
    public class IoFailureTests
    {
        private static string WriteSource(string fileName = "source.ifc")
        {
            var project = new Project("Project");
            project.Sites.Add(new Site("Site"));
            var path = TestFiles.NewPath(fileName);
            IfcBackend.Writer.Write(new IfcHopperModel(project), path);
            return path;
        }

        /// <summary>xBIM reads the entities before a cut without an error, so a truncated file must be rejected explicitly.</summary>
        [Fact]
        public void Read_TruncatedFile_IsRejected()
        {
            var path = WriteSource();
            var text = File.ReadAllText(path);
            File.WriteAllText(path, text.Substring(0, text.IndexOf("IFCSITE", StringComparison.Ordinal)));

            var error = Assert.Throws<InvalidDataException>(() => IfcBackend.Reader.Read(path));
            Assert.Contains("incomplete", error.Message);
            Assert.Contains(Path.GetFileName(path), error.Message);
        }

        [Theory]
        [InlineData("These are not IFC data.\nEND-ISO-10303-21;\n")]
        [InlineData("")]
        public void Read_NonIfcText_IsRejected(string text)
        {
            var path = TestFiles.NewPath("notes.ifc");
            File.WriteAllText(path, text);

            var error = Assert.Throws<InvalidDataException>(() => IfcBackend.Reader.Read(path));
            Assert.Contains(Path.GetFileName(path), error.Message);
        }

        [Fact]
        public void Read_ValidFileWithTrailingWhiteSpace_IsRead()
        {
            var path = WriteSource();
            File.AppendAllText(path, "\r\n\r\n  ");

            Assert.Equal("Site", IfcBackend.Reader.Read(path).Project.Sites[0].Name);
        }

        /// <summary>A failed write leaves an existing destination byte-identical and no temporary file behind.</summary>
        [Fact]
        public void Write_ToReadOnlyFile_LeavesItUnchanged()
        {
            var path = WriteSource("read-only.ifc");
            var before = File.ReadAllBytes(path);
            File.SetAttributes(path, FileAttributes.ReadOnly);
            try
            {
                var project = new Project("Other");
                Assert.ThrowsAny<Exception>(() => IfcBackend.Writer.Write(new IfcHopperModel(project), path));

                Assert.Equal(before, File.ReadAllBytes(path));
                Assert.Equal(new[] { path }, Directory.GetFiles(Path.GetDirectoryName(path)));
            }
            finally
            {
                File.SetAttributes(path, FileAttributes.Normal);
            }
        }

        /// <summary>An in-place write rejected for an unsupported change does not touch an existing destination.</summary>
        [Fact]
        public void InPlaceWrite_WithUnsupportedChange_LeavesTheDestinationUntouched()
        {
            var source = WriteSource();
            var destination = WriteSource("destination.ifc");
            var before = File.ReadAllBytes(destination);
            var project = (Project)IfcBackend.Reader.Read(source).Project.Copy();
            project.Units = new Units { Length = Units.Find(UnitKind.Length, "mm") };

            Assert.Throws<NotSupportedException>(() => IfcBackend.Writer.Write(new IfcHopperModel(project), destination));

            Assert.Equal(before, File.ReadAllBytes(destination));
            Assert.Equal(new[] { destination }, Directory.GetFiles(Path.GetDirectoryName(destination)));
        }
    }
}
