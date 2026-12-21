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
            var list = new List<string>();
            try
            {
                list.AddRange(Directory.GetFiles(path, searchPattern));
                foreach (string subDir in Directory.GetDirectories(path))
                    list.AddRange(GetFilesRecursive(subDir, searchPattern));
            }
            catch
            {
                // Ignore IO exceptions
            }
            return list;
        }
    }
}
