using System.Collections.Generic;
using System.IO;

namespace xsoverlay_plugin_loader
{
    /// <summary>
    /// File system and path utility helper methods.
    /// </summary>
    public static class Utils
    {
        /// <summary>
        /// Recursively discovers files matching a search pattern within a directory path.
        /// </summary>
        public static IEnumerable<string> GetFilesRecursive(string path, string searchPattern)
        {
            if (!Directory.Exists(path))
                return [];

            try
            {
                return Directory.EnumerateFiles(path, searchPattern, SearchOption.AllDirectories);
            }
            catch
            {
                return [];
            }
        }
    }
}
