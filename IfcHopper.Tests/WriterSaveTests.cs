using System;
using System.IO;
using System.Threading.Tasks;
using IfcHopper.Core.IO;
using IfcHopper.Core.Model;
using Xunit;

namespace IfcHopper.Tests
{
    public class WriterSaveTests
    {
        [Fact]
        public async Task ConcurrentWritesLeaveOneCompleteFile()
        {
            var path = TestFiles.NewPath();
            File.WriteAllText(path + ".tmp", "user data");
            var first = new IfcHopperModel(new Project("First"));
            var second = new IfcHopperModel(new Project("Second"));

            await Task.WhenAll(Task.Run(() => IfcBackend.Writer.Write(first, path)),
                Task.Run(() => IfcBackend.Writer.Write(second, path)));

            Assert.Contains(IfcBackend.Reader.ReadHeader(path).ProjectName, new[] { "First", "Second" });
            Assert.Equal("user data", File.ReadAllText(path + ".tmp"));
            Assert.Single(Directory.GetFiles(Path.GetDirectoryName(path), "*.tmp"));
        }

        [Fact]
        public void FailedReplacementRemovesItsTemporaryFile()
        {
            var path = TestFiles.NewPath();
            Directory.CreateDirectory(path);

            var error = Record.Exception(() => IfcBackend.Writer.Write(new IfcHopperModel(), path));

            Assert.True(error is IOException || error is UnauthorizedAccessException, error?.ToString());
            Assert.True(Directory.Exists(path));
            Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(path), "*.tmp"));
        }
    }
}
