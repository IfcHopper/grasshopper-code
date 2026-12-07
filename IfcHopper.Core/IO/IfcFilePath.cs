using System;
using System.IO;

namespace IfcHopper.Core.IO
{
    /// <summary>Default names and path resolution for IFC STEP files.</summary>
    public static class IfcFilePath
    {
        /// <summary>File extension for an IFC STEP file, including the leading dot.</summary>
        public const string Extension = ".ifc";
        /// <summary>File name used when no name is supplied.</summary>
        public const string DefaultFileName = "IfcHopperFile" + Extension;

        /// <summary>%USERPROFILE%/IfcHopper</summary>
        public static string DefaultDirectory =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "IfcHopper");

        /// <summary>
        /// Full path from a file name and directory, using defaults for empty values
        /// and appending ".ifc" when missing.
        /// </summary>
        /// <param name="fileName">File name without a directory, or blank for the default name.</param>
        /// <param name="directory">Absolute or working-directory-relative folder, or blank for the default folder.</param>
        /// <returns>Absolute IFC path. No file or directory is created.</returns>
        /// <exception cref="ArgumentException">The file name or path contains invalid characters.</exception>
        public static string Resolve(string fileName, string directory)
        {
            if (string.IsNullOrWhiteSpace(fileName)) fileName = DefaultFileName;
            if (string.IsNullOrWhiteSpace(directory)) directory = DefaultDirectory;

            fileName = fileName.Trim();
            if (fileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                throw new ArgumentException($"Invalid file name: '{fileName}'.", nameof(fileName));
            if (!fileName.EndsWith(Extension, StringComparison.OrdinalIgnoreCase))
                fileName += Extension;

            return Path.GetFullPath(Path.Combine(directory.Trim(), fileName));
        }
    }
}
