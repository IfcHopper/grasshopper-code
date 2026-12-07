using System.Collections.Generic;

namespace IfcHopper.Core.IO
{
    /// <summary>
    /// STEP header of an IFC file (FILE_DESCRIPTION, FILE_NAME, FILE_SCHEMA) plus the project name.
    /// </summary>
    public class IfcHeader
    {
        // FILE_DESCRIPTION
        /// <summary>FILE_DESCRIPTION description entries.</summary>
        public IReadOnlyList<string> Description { get; set; } = new List<string>();
        /// <summary>STEP implementation level from FILE_DESCRIPTION.</summary>
        public string ImplementationLevel { get; set; }

        // FILE_NAME
        /// <summary>File name stored in FILE_NAME.</summary>
        public string Name { get; set; }
        /// <summary>Timestamp text stored in FILE_NAME.</summary>
        public string TimeStamp { get; set; }
        /// <summary>Author names stored in FILE_NAME.</summary>
        public IReadOnlyList<string> Author { get; set; } = new List<string>();
        /// <summary>Organizations stored in FILE_NAME.</summary>
        public IReadOnlyList<string> Organization { get; set; } = new List<string>();
        /// <summary>Version of the STEP preprocessor recorded by the exporter.</summary>
        public string PreprocessorVersion { get; set; }
        /// <summary>Application that produced the file.</summary>
        public string OriginatingSystem { get; set; }
        /// <summary>Authorization text stored in FILE_NAME.</summary>
        public string Authorization { get; set; }

        // FILE_SCHEMA
        /// <summary>Schema identifiers declared in FILE_SCHEMA.</summary>
        public IReadOnlyList<string> Schemas { get; set; } = new List<string>();

        /// <summary>Name of the IfcProject, null if the file has none.</summary>
        public string ProjectName { get; set; }
    }
}
